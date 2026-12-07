using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Server
{
    /// <summary>
    /// kintone のデータソース 1 つを受け持つコネクター。本体が渡す問い合わせを kintone の REST API (レコードの読み出し・作成・更新・削除) にする。
    /// ホストは DbAccessor の Connectors に渡す: <c>new DbAccessor(dataSources) { Connectors = connections.Select(e => new KintoneConnector(e, metadataFile)).ToArray() }</c>。
    /// kintone への書き込みはトランザクションに入らない (1 件ごとに確定し、ロールバックで戻らない)。
    /// </summary>
    public class KintoneConnector : IDataSourceConnector
    {
        readonly KintoneConnection _connection;
        readonly KintoneMetadataFile? _metadataFile;

        /// <param name="connection">kintone への接続 (<see cref="KintoneConnection.FromDataSources"/>)。</param>
        /// <param name="metadataFile">
        /// アプリの定義の出所。指定するとアプリの定義をこのファイルから読み、kintone に取りに行かない (ファイルに無いアプリ (表) は無い)。
        /// デザイナは <see cref="KintoneMetadataFile.FromProject"/>、Web アプリは <see cref="KintoneMetadataFile.FromDeployedDesign"/>。
        /// null ならアプリごとに最初の 1 回 kintone のフォームの設定 (app/form/fields.json) を読む。
        /// </param>
        public KintoneConnector(KintoneConnection connection, KintoneMetadataFile? metadataFile = null)
        {
            _connection = connection;
            _metadataFile = metadataFile;
        }

        internal KintoneConnection Connection => _connection;

        public string DataSourceName => _connection.Settings.Name;

        //アプリの定義。ファイルから読むときは、接続文字列の Apps にあるアプリだけ (アプリ ID は Apps のものを使う。ファイルにアプリ ID は無い)
        internal Task<KintoneTableDefinition> GetDefinitionAsync(string table)
        {
            if (_metadataFile == null) return _connection.GetTableDefinitionAsync(table);
            if (!_connection.Settings.Apps.Any(e => e.Name == table))
                throw new KintoneException($"kintone data source '{DataSourceName}': table '{table}' is not in Apps of the connection string.", KintoneErrorKind.NotFound);
            var definition = _metadataFile.Load(DataSourceName).FirstOrDefault(e => e.Name == table) ?? throw _metadataFile.TableNotFound(DataSourceName, table);
            return Task.FromResult(definition);
        }

        // ---------------------------------------------------------------- 定義

        public async Task<List<DbTableDefinition>> GetTableDefinitionsAsync()
        {
            //ファイルから読むときは「ファイルにあって Apps にもあるアプリ」
            if (_metadataFile != null)
                return _metadataFile.Load(DataSourceName).Where(e => _connection.Settings.Apps.Any(a => a.Name == e.Name)).Select(e => e.ToTableDefinition()).ToList();
            return (await _connection.GetTableDefinitionsAsync()).Select(e => e.ToTableDefinition()).ToList();
        }

        //表が無いときは、理由 (Apps に無い・メタ情報のファイルに無い) を伝える例外
        public async Task<DbTableDefinition?> GetTableDefinitionAsync(string tableName)
            => (await GetDefinitionAsync(tableName)).ToTableDefinition();

        // ---------------------------------------------------------------- 読み出し

        public async Task<ConnectorSelectResult> SelectAsync(ConnectorSelectQuery query)
            => await KintoneQueryExecutor.ReadAsync(_connection, await KintoneQueryBuilder.SelectAsync(query, GetDefinitionAsync));

        public async Task<ConnectorAggregateResult> AggregateAsync(ConnectorAggregateQuery query)
            => await KintoneQueryExecutor.AggregateAsync(_connection, await KintoneQueryBuilder.AggregateAsync(query, GetDefinitionAsync));

        // ---------------------------------------------------------------- 書き込み

        static KintoneException NotRecordKey(KintoneTableDefinition definition, string column)
            => new($"A record of kintone app '{definition.Name}' cannot be identified by field '{column}'. Bind the Id field to '{KintoneTableDefinition.IdColumn}' (record id) or to a single-line text / number field that prohibits duplicate values.");

        static KintoneException CompositeKey(string table)
            => new($"A table with a composite key cannot be written through a kintone data source (table '{table}').");

        static KintoneColumnDefinition GetColumn(KintoneTableDefinition definition, string name)
            => definition.FindColumn(name) ?? throw new KintoneException($"kintone app '{definition.Name}' has no field '{name}'.");

        static object? Normalize(object? value) => value is DBNull ? null : value;

        static bool IsEmpty(object? value) => value == null || value is string { Length: 0 };

        /// <summary>
        /// 書き込みの前に、送るフィールド (テーブルは行の中のフィールドも) が kintone の今のフォームに同じ種類であることを確かめる。
        /// kintone はフォームに無いフィールドコードの値を黙って捨てて成功を返すので、定義が古いまま (フォームを変えたあとメタ情報を更新していない) だと、入力が保存されずに成功に見える。
        /// 今のフォームは接続が一定時間持つ (書き込みのたびに読まない)。持っているものと合わなければ 1 回読み直してから決める。合わなければ何も書かずにエラー。
        /// </summary>
        async Task CheckFieldsInCurrentFormAsync(KintoneTableDefinition definition, IEnumerable<string> names, JsonObject record)
        {
            var targets = names.Where(e => e != KintoneTableDefinition.IdColumn && e != KintoneTableDefinition.RevisionColumn).Distinct().ToList();
            if (targets.Count == 0) return;

            string? FindMismatch(KintoneTableDefinition form)
            {
                foreach (var name in targets)
                {
                    var column = GetColumn(definition, name);
                    var current = form.FindColumn(name);
                    if (current == null || current.FieldType != column.FieldType) return name;
                    if (!column.IsSubtable || record[name]?["value"] is not JsonArray rows) continue;
                    foreach (var code in rows.Select(e => e?["value"]).OfType<JsonObject>().SelectMany(e => e.Select(f => f.Key)).Distinct())
                    {
                        var currentSub = current.FindSubField(code);
                        if (currentSub == null || currentSub.FieldType != column.FindSubField(code)?.FieldType) return name + "." + code;
                    }
                }
                return null;
            }

            var current = await _connection.GetCurrentFormAsync(definition.Name);
            var mismatch = FindMismatch(current.Form);
            if (mismatch == null) return;
            //持っていたフォームが古いだけかもしれないので、読み直してから決める
            mismatch = FindMismatch((await _connection.GetCurrentFormAsync(definition.Name, current.ReadAt)).Form);
            if (mismatch == null) return;
            throw new KintoneException(
                $"Field '{mismatch}' of kintone app '{definition.Name}' is not in the current form of the app, or its type has changed. Nothing was written. " +
                (_metadataFile != null
                    ? "Update the kintone metadata in the designer and deploy the design again."
                    : "Restart the application to read the form of the app again."),
                KintoneErrorKind.NotFound);
        }

        /// <summary>
        /// 作成。値が null の列は (どの列も) 送らない (新しい行なので送らなければ空で、kintone の初期値・自動入力が潰れない)。
        /// 読み取り専用の列 (計算・ルックアップのコピー先・レコード ID など) は値があればエラー。版 ($revision) は kintone が付けるので送らない。
        /// 戻り値は Id の列の値: レコード ID ($id) なら作成されたレコードの ID、それ以外 (重複禁止のフィールド) なら送った値。
        /// </summary>
        public async Task<ConnectorInsertResult> InsertAsync(ConnectorInsertCommand command)
        {
            var definition = await GetDefinitionAsync(command.TableName);
            if (command.KeyColumnNames.Count != 1) throw CompositeKey(command.TableName);
            var returning = GetColumn(definition, command.KeyColumnNames[0]);
            if (!returning.CanBeRecordKey) throw NotRecordKey(definition, returning.Name);
            var returnsRecordId = returning.Name == KintoneTableDefinition.IdColumn;

            var record = new JsonObject();
            var attachments = new Dictionary<string, KintoneAttachments.Change>(StringComparer.Ordinal);
            object? returningValue = null;
            foreach (var item in command.Values)
            {
                var name = item.ColumnName;
                var column = GetColumn(definition, name);
                var value = Normalize(item.Value);
                if (name == KintoneTableDefinition.RevisionColumn) continue;
                if (column.IsAttachments)
                {
                    attachments[name] = KintoneAttachments.ParseChange(definition.Name, name, value);
                    continue;
                }
                if (value == null) continue;
                if (column.IsReadOnly)
                    throw new KintoneException($"Field '{name}' of kintone app '{definition.Name}' is read-only and cannot be written.");
                if (name == returning.Name) returningValue = value;
                record[name] = KintoneValueConverter.ToRecordField(definition.Name, column, value);
            }
            if (!returnsRecordId && IsEmpty(returningValue))
                throw new KintoneException($"The value of field '{returning.Name}' (the Id of the record) is required to create a record of kintone app '{definition.Name}'.");

            await CheckFieldsInCurrentFormAsync(definition, record.Select(e => e.Key).Concat(attachments.Where(e => e.Value.Additions.Count != 0).Select(e => e.Key)), record);

            //添付: 作成では足すファイルだけ (消す指定は見ない)。アップロードして得た fileKey を並べる
            foreach (var (name, change) in attachments)
            {
                if (change.Additions.Count == 0) continue;
                record[name] = new JsonObject { ["value"] = KintoneAttachments.ToValue(await UploadAsync(change)) };
            }

            var created = await _connection.CreateAsync(command.TableName, record);
            //読み出しで返すのと同じ値 (レコード ID・数値の列は decimal、文字の列は文字)
            return new ConnectorInsertResult { KeyValues = [ToColumnValue(returning, returnsRecordId ? created.Id : returningValue!)] };
        }

        //Id の列の値を、読み出しで返す型にする
        static object ToColumnValue(KintoneColumnDefinition column, object value)
        {
            if (column.Kind != KintoneColumnKind.Number) return KintoneQuery.KeyText(value);
            var number = value is string text ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : KintoneQuery.ToDecimal(value);
            return decimal.Parse(KintoneQuery.NumberText(number), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        //書き込みの対象 (キーの列とその値)。キーの値が無ければエラー
        static (KintoneColumnDefinition Key, object Value) GetTarget(KintoneTableDefinition definition, List<ConnectorColumnValue> keys)
        {
            if (keys.Count != 1) throw CompositeKey(definition.Name);
            var key = GetColumn(definition, keys[0].ColumnName);
            if (!key.CanBeRecordKey) throw NotRecordKey(definition, key.Name);
            var value = Normalize(keys[0].Value);
            if (IsEmpty(value)) throw new KintoneException($"The key of the kintone record to write is missing (app '{definition.Name}').");
            return (key, value!);
        }

        //キー・(kintone の版でない) 楽観ロックの列・ほかの条件 (論理削除など) を 1 つの条件にする。形は本体の約束に合わせる (and の直下に and を置かない・子 1 つなら包まない)
        static ConnectorRowSource CreateTargetSource(ConnectorUpdateCommand command, ConnectorColumnValue? version)
        {
            var conditions = new List<ConnectorCondition>();
            foreach (var key in command.Key) conditions.Add(Equal(key));
            if (version != null) conditions.Add(Equal(version));
            if (command.Where is ConnectorAndCondition and) conditions.AddRange(and.Conditions);
            else if (command.Where != null) conditions.Add(command.Where);
            return new ConnectorRowSource { TableName = command.TableName, Where = conditions.Count == 1 ? conditions[0] : new ConnectorAndCondition { Conditions = conditions } };
        }

        //値が null なら「列が空」(楽観ロックの版)
        static ConnectorCondition Equal(ConnectorColumnValue value)
            => Normalize(value.Value) is { } notNull
                ? new ConnectorCompareCondition { Column = new ConnectorColumnRef { Name = value.ColumnName }, Comparison = ConnectorComparison.Equal, Value = notNull }
                : new ConnectorIsNullCondition { Column = new ConnectorColumnRef { Name = value.ColumnName } };

        //対象の条件 (キー・論理削除など。kintone の版は除く) でレコードを読み、添付の列に今ある fileKey と版を返す。1 件でなければ null
        async Task<(string Revision, Dictionary<string, List<string>> FileKeys)?> ReadStoredAttachmentsAsync(ConnectorRowSource source, List<string> columns)
        {
            var query = new ConnectorSelectQuery { Source = source };
            query.Columns.Add(new ConnectorColumnRef { Name = KintoneTableDefinition.RevisionColumn });
            query.Columns.AddRange(columns.Select(e => new ConnectorColumnRef { Name = e }));
            var rows = (await SelectAsync(query)).Rows;
            if (rows.Count != 1) return null;
            var row = rows[0];
            var revision = row[0] != null ? KintoneQuery.KeyText(row[0]!) : string.Empty;
            if (!KintoneQueryExecutor.IsRecordId(revision)) return null;
            return (revision, columns.Select((e, i) => (Column: e, Value: row[i + 1] as string)).ToDictionary(e => e.Column, e => KintoneAttachments.ReadFileKeys(e.Value)));
        }

        //足すファイルを 1 つずつアップロードして fileKey を並べる。アップロードの後で更新が失敗しても、添付されなかったファイルは kintone が 3 日で消す
        async Task<List<string>> UploadAsync(KintoneAttachments.Change change)
        {
            var keys = new List<string>();
            foreach (var addition in change.Additions) keys.Add(await _connection.UploadFileAsync(addition.Name, addition.ContentType, addition.Content));
            return keys;
        }

        //キーの値からレコード ID を引く。無ければ null
        async Task<string?> FindRecordIdAsync(KintoneTableDefinition definition, KintoneColumnDefinition key, object value)
        {
            if (key.Name == KintoneTableDefinition.IdColumn)
            {
                var id = KintoneQuery.KeyText(value);
                return KintoneQueryExecutor.IsRecordId(id) ? id : null;
            }
            var literal = KintoneQuery.LiteralFor(key, value);
            if (literal == null) return null;
            var filter = KintoneQuery.Render(new ValuesNode(key, new() { new KeyLiteral(KintoneQuery.KeyText(value), literal) }), true);
            //キーの列も読み、1 件だけで値がキーと同じときだけ使う (kintone の一致が思ったより広くても、別のレコードを書かない・消さない)
            var page = await _connection.ReadRecordsAsync(definition.Name, new[] { KintoneTableDefinition.IdColumn, key.Name },
                KintoneQuery.BuildQuery(filter, Array.Empty<string>(), 2, 0), false);
            if (page.Records.Count != 1) return null;
            var record = page.Records[0];
            if (!record.TryGetProperty(key.Name, out var field) || field.ValueKind != JsonValueKind.Object || !field.TryGetProperty("value", out var found)) return null;
            //クエリに書いた値と同じ書き方で比べる。読めない値のレコードは対象にしない
            object? foundValue;
            try
            {
                foundValue = KintoneValueConverter.FromRecordValue(definition.Name, key, found);
            }
            catch (KintoneException)
            {
                return null;
            }
            if (foundValue == null || KintoneQuery.LiteralFor(key, foundValue) != literal) return null;
            return KintoneQueryExecutor.GetRecordId(definition.Name, record);
        }

        /// <summary>
        /// 更新。対象は、Id の列がレコード ID ($id) ならその ID、重複禁止のフィールドならその値 (updateKey)。
        /// 楽観ロックの列が kintone の版 ($revision) なら kintone の revision に渡す (版が違えば false。kintone が原子的に弾く)。書く値の版 ($revision) は送らない (kintone が 1 つ進める)。
        /// キーと版のほかに条件 (論理削除など) があれば、条件に合う行があるかを先に数えて確かめてから書く (その間に入る別の更新は防げない。版の条件があれば kintone が弾く)。
        /// </summary>
        public async Task<ConnectorUpdateResult> UpdateAsync(ConnectorUpdateCommand command)
        {
            var definition = await GetDefinitionAsync(command.TableName);
            var (key, keyValue) = GetTarget(definition, command.Key);

            var record = new JsonObject();
            var attachments = new Dictionary<string, KintoneAttachments.Change>(StringComparer.Ordinal);
            var changesKey = false;
            foreach (var item in command.Values)
            {
                var name = item.ColumnName;
                var column = GetColumn(definition, name);
                var value = Normalize(item.Value);
                if (name == KintoneTableDefinition.RevisionColumn) continue;
                if (column.IsAttachments)
                {
                    attachments[name] = KintoneAttachments.ParseChange(definition.Name, name, value);
                    continue;
                }
                if (name == key.Name)
                {
                    //Id の列を同じ値で書くのは何もしない。別の値に変えるときは、レコード ID で対象を決めて書く
                    if (value != null && KintoneQuery.KeyText(value) == KintoneQuery.KeyText(keyValue)) continue;
                    changesKey = true;
                }
                if (column.IsReadOnly)
                    throw new KintoneException($"Field '{name}' of kintone app '{definition.Name}' is read-only and cannot be written.");
                record[name] = KintoneValueConverter.ToRecordField(definition.Name, column, value);
            }

await CheckFieldsInCurrentFormAsync(definition, record.Select(e => e.Key).Concat(attachments.Where(e => !e.Value.IsEmpty).Select(e => e.Key)), record);

                        //版: kintone の版の列なら revision に渡す。空の版・数字でない版に合う行は無い。ほかの列の楽観ロックは、対象の条件に入れて先に確かめる
            string? revision = null;
            ConnectorColumnValue? otherVersion = null;
            if (command.ExpectedVersion is { } version)
            {
                if (version.ColumnName == KintoneTableDefinition.RevisionColumn)
                {
                    if (IsEmpty(Normalize(version.Value))) return new ConnectorUpdateResult { IsUpdated = false };
                    revision = KintoneQuery.KeyText(version.Value!);
                    if (!KintoneQueryExecutor.IsRecordId(revision)) return new ConnectorUpdateResult { IsUpdated = false };
                }
                else
                {
                    GetColumn(definition, version.ColumnName);
                    otherVersion = version;
                }
            }

            var source = CreateTargetSource(command, otherVersion);
            var hasOtherConditions = otherVersion != null || command.Where != null;
            if (attachments.Count == 0)
            {
                if (hasOtherConditions && await KintoneQueryExecutor.CountAsync(_connection, await KintoneQueryBuilder.SelectAsync(new ConnectorSelectQuery { Source = source }, GetDefinitionAsync)) == 0)
                    return new ConnectorUpdateResult { IsUpdated = false };
            }
            else
            {
                //添付: 存在の確認と同じ条件でレコードの今の fileKey を読み、「今あるもの - 消す指定 (今あるものと一致したものだけ) + 新しいもの」を送る
                var stored = await ReadStoredAttachmentsAsync(source, attachments.Keys.ToList());
                if (stored == null) return new ConnectorUpdateResult { IsUpdated = false };
                var wrote = false;
                foreach (var (name, change) in attachments)
                {
                    var keys = stored.Value.FileKeys[name];
                    var deletions = change.Deletions.Where(e => keys.Contains(e, StringComparer.Ordinal)).ToList();
                    if (change.Additions.Count == 0 && deletions.Count == 0) continue;
                    var uploaded = change.Additions.Count == 0 ? new List<string>() : await UploadAsync(change);
                    var value = KintoneAttachments.ToUpdateValue(keys, deletions, uploaded);
                    if (value == null) continue;
                    record[name] = new JsonObject { ["value"] = value };
                    wrote = true;
                }
                //書くものが無ければ送らない (読んだ値をそのまま書いた・消す指定がどれもこのレコードのものでない)
                if (record.Count == 0) return new ConnectorUpdateResult { IsUpdated = true };
                //読んだ版で書く (読んでから書くまでに別の更新が入ったら kintone が弾く = 間に足された添付を消さない)
                if (wrote && revision == null) revision = stored.Value.Revision;
            }

            if (key.Name == KintoneTableDefinition.IdColumn || changesKey)
            {
                var id = await FindRecordIdAsync(definition, key, keyValue);
                if (id == null) return new ConnectorUpdateResult { IsUpdated = false };
                return new ConnectorUpdateResult { IsUpdated = await _connection.UpdateAsync(command.TableName, id, null, revision, record) };
            }
            var keyNode = KintoneValueConverter.ToRecordField(definition.Name, key, keyValue)["value"]?.DeepClone();
            return new ConnectorUpdateResult { IsUpdated = await _connection.UpdateAsync(command.TableName, null, (key.Name, keyNode), revision, record) };
        }

        /// <summary>削除。Id の列がレコード ID でなければ、先にレコード ID を引く。キーに合う行が無ければ何もしない。</summary>
        public async Task<ConnectorDeleteResult> DeleteAsync(ConnectorDeleteCommand command)
        {
            var definition = await GetDefinitionAsync(command.TableName);
            var (key, keyValue) = GetTarget(definition, command.Key);
            var id = await FindRecordIdAsync(definition, key, keyValue);
            if (id == null) return new ConnectorDeleteResult();
            await _connection.DeleteAsync(command.TableName, id, null);
            return new ConnectorDeleteResult();
        }

        // ---------------------------------------------------------------- 添付ファイルのダウンロード

        /// <summary>添付のフィールド (クライアント用パッケージの KintoneAttachmentsFieldDesign) の型の名前。このパッケージはクライアント用パッケージを参照しないので名前で見る。</summary>
        internal const string AttachmentsFieldDesignTypeFullName = "Codeer.LowCode.Blazor.Connectors.Kintone.KintoneAttachmentsFieldDesign";

        /// <summary>
        /// 添付のフィールドのファイル 1 つの中身を、現在の利用者の権限で読む (ホストのダウンロードの Controller から呼ぶ)。
        /// 手順: モジュールが kintone のデータソース (db のコネクターが <see cref="KintoneConnector"/>) で、フィールドが添付のフィールド (表の添付ファイルの列) で、Id がレコードを決められる列であることを確かめる →
        /// io の通常の読み出し (モジュール・行・フィールドの権限・論理削除が効く) で Id が一致するレコードのそのフィールドだけを読む →
        /// その値に key の fileKey があることを確かめる → レコードの値にあった fileKey で kintone から中身を読む。
        /// どれかが満たせなければ null (理由は区別しない。失敗でも例外を投げない)。
        /// 連携用の認証 (API トークン) はアプリのどの添付も読めるので、fileKey だけで中身を返す口をホストに作らない。
        /// </summary>
        /// <param name="db">io に渡したアクセサ (Connectors に KintoneConnector を渡した DbAccessor)。</param>
        /// <param name="io">現在の利用者の ModuleDataIO。</param>
        /// <param name="designData">io と同じデザイン。</param>
        /// <param name="moduleName">モジュール名。</param>
        /// <param name="id">レコードの Id (モジュールの Id のフィールドの値)。</param>
        /// <param name="fieldName">添付のフィールドの名前。</param>
        /// <param name="key">ファイルの fileKey (レコードを読んだときの値)。</param>
        public static async Task<KintoneAttachmentFile?> GetAttachmentAsync(IDbAccessor db, ModuleDataIO io, DesignData designData, string? moduleName, string? id, string? fieldName, string? key)
        {
            try
            {
                if (string.IsNullOrEmpty(moduleName) || string.IsNullOrEmpty(fieldName) || string.IsNullOrEmpty(id) || !KintoneAttachments.IsFileKey(key)) return null;

                var module = designData.Modules.Find(moduleName);
                if (module == null || string.IsNullOrEmpty(module.DataSourceName)) return null;
                if (db.GetConnector(module.DataSourceName) is not KintoneConnector connector) return null;
                var field = module.Fields.FirstOrDefault(e => e.Name == fieldName);
                if (field?.TypeFullName != AttachmentsFieldDesignTypeFullName) return null;
                var dbColumn = field.GetDbColumn("Value");
                if (string.IsNullOrEmpty(dbColumn)) return null;
                var definition = await connector.GetDefinitionAsync(module.DbTable);
                if (definition.FindColumn(dbColumn) is not { IsAttachments: true }) return null;
                var idField = module.Fields.OfType<IdFieldDesign>().FirstOrDefault();
                if (idField == null || definition.FindColumn(idField.DbColumn) is not { CanBeRecordKey: true }) return null;

                var condition = new SearchCondition(moduleName)
                {
                    Condition = MultiMatchCondition.And(new FieldValueMatchCondition
                    {
                        SearchTargetVariable = idField.Name + ".Value",
                        Comparison = MatchComparison.Equal,
                        Value = MultiTypeValue.Create(id),
                    }),
                };
                condition.SelectFields.Add(fieldName);
                var rows = (await io.GetListAsync(condition, 0)).Items;
                if (rows.Count != 1 || !rows[0].Fields.TryGetValue(fieldName, out var data) || data is not ValueFieldDataBase<string> value) return null;
                //クライアントの文字は突き合わせだけに使い、kintone へはレコードの値にあった fileKey を送る
                var file = KintoneAttachments.ReadFiles(value.Value).FirstOrDefault(e => string.Equals(e.FileKey, key, StringComparison.Ordinal));
                if (file.FileKey == null) return null;

                var content = await connector.Connection.DownloadFileAsync(file.FileKey);
                return new KintoneAttachmentFile(string.IsNullOrEmpty(file.Name) ? "download" : file.Name, content);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
