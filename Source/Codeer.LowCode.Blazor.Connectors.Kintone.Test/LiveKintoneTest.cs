using Codeer.LowCode.Blazor.Connectors.Kintone.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness.Parts;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test
{
    /// <summary>
    /// 実物の kintone につなぐテスト。明示的に選んだときだけ動く (dotnet test --filter Category=Live)。
    /// 接続文字列は環境変数 ConnectionStrings__Kintone から読む (データソース名は Kintone。列の定義は Example のメタ情報のファイル)。
    /// 接続文字列・トークンは出力しない。作った一時レコードは最後に消す。
    /// </summary>
    [Explicit("実物の kintone につなぐ")]
    [Category("Live")]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public class LiveKintoneTest
    {
        KintoneConnector _connector = null!;
        string _run = null!;
        readonly List<string> _orders = new();
        readonly List<string> _customers = new();

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Kintone");
            if (string.IsNullOrWhiteSpace(connectionString)) Assert.Ignore("ConnectionStrings__Kintone が無い");
            var dataSource = new DataSource { Name = "Kintone", DataSourceType = DataSourceType.Connector, ConnectionString = connectionString };
            var connection = KintoneConnection.FromDataSources(new[] { dataSource }).Single();
            _connector = new KintoneConnector(connection, KintoneMetadataFile.FromProject(FindDesignProject()));
            _run = DateTime.UtcNow.ToString("MMddHHmmss");
            Log($"run = {_run}");
        }

        [OneTimeTearDown]
        public async Task OneTimeTearDown()
        {
            if (_connector == null) return;
            //参照元の受注を先に消す
            foreach (var (table, ids) in new[] { ("Order", _orders), ("Customer", _customers) })
            {
                foreach (var id in ids)
                {
                    try
                    {
                        await _connector.DeleteAsync(Delete(table, "$id", decimal.Parse(id)));
                        Log($"cleanup: delete {table} $id={id} sent");
                    }
                    catch (Exception e)
                    {
                        Log($"cleanup: delete {table} $id={id} FAILED {Describe(e)}");
                    }
                }
                if (ids.Count == 0) continue;
                var left = await _connector.SelectAsync(Select(table, new[] { "$id" }, In("$id", ids.Select(e => (object)decimal.Parse(e)).ToArray())));
                Log($"cleanup: {table} remaining = {left.Rows.Count} (ids {string.Join(",", ids)})");
            }
        }

        static string FindDesignProject()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null)
            {
                var path = Path.Combine(dir.FullName, "Example", "Design");
                if (Directory.Exists(Path.Combine(path, "ServerFiles"))) return path;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Example/Design");
        }

        static void Log(string text) => TestContext.Progress.WriteLine(text);

        static string Describe(Exception e) => e is KintoneException k
            ? $"KintoneException Kind={k.Kind} Status={(k.StatusCode == null ? "-" : ((int)k.StatusCode).ToString())} Code={k.ErrorCode} Message={k.Message}"
            : $"{e.GetType().Name}: {e.Message}";

        async Task<object?[]?> ReadOneAsync(string table, string[] columns, ConnectorCondition where)
        {
            var result = await _connector.SelectAsync(Select(table, columns, where));
            Assert.That(result.Rows, Has.Count.LessThanOrEqualTo(1), $"{table}: 2 件以上");
            return result.Rows.SingleOrDefault();
        }

        async Task<List<string>> IdsAsync(string table, ConnectorCondition where)
            => (await _connector.SelectAsync(Select(table, new[] { "$id" }, where, new[] { Asc("$id") }))).Rows.Select(e => Convert.ToString(e[0])!).ToList();

        async Task<string> InsertCustomerAsync(string code, params (string Column, object? Value)[] values)
        {
            var all = new List<(string, object?)> { ("CustomerCode", code), ("CustomerName", $"ライブテスト {code}"), ("Rank", "B") };
            all.AddRange(values);
            var result = await _connector.InsertAsync(Insert("Customer", "$id", all.ToArray()));
            var id = Convert.ToString(result.KeyValues.Single())!;
            _customers.Add(id);
            Log($"insert Customer {code} -> $id={id}");
            return id;
        }

        async Task<string> InsertOrderAsync(string orderNo, params (string Column, object? Value)[] values)
        {
            var all = new List<(string, object?)> { ("OrderNo", orderNo) };
            all.AddRange(values);
            var result = await _connector.InsertAsync(Insert("Order", "$id", all.ToArray()));
            var id = Convert.ToString(result.KeyValues.Single())!;
            _orders.Add(id);
            Log($"insert Order {orderNo} -> $id={id}");
            return id;
        }

        static JsonArray Rows(object? value) => value == null ? new JsonArray() : JsonNode.Parse((string)value)!.AsArray();

        static string RowsText(JsonArray rows) => string.Join(" | ", rows.Select(r => $"Product={r!["Product"]} Qty={r["Quantity"]} Price={r["UnitPrice"]} Sub={r["Subtotal"]}"));

        // ---------------------------------------------------------------- 0. 前回の一時レコードの残り

        [Test, Order(0)]
        public async Task 前回の一時レコードが残っていない()
        {
            var customers = (await _connector.SelectAsync(Select("Customer", new[] { "$id", "CustomerCode" }, Contains("CustomerCode", "LT-")))).Rows;
            var orders = (await _connector.SelectAsync(Select("Order", new[] { "$id", "OrderNo" }, Contains("OrderNo", "LT-")))).Rows;
            Log($"leftover Customer: [{string.Join(",", customers.Select(e => $"{e[0]}:{e[1]}"))}] Order: [{string.Join(",", orders.Select(e => $"{e[0]}:{e[1]}"))}]");
            var all = (await _connector.SelectAsync(Select("Customer", new[] { "$id", "CustomerCode" }))).Rows.Concat((await _connector.SelectAsync(Select("Order", new[] { "$id", "OrderNo" }))).Rows);
            Log($"all Customer/Order rows: [{string.Join(",", all.Select(e => $"{e[0]}:{e[1]}"))}]");
            Assert.That(customers.Concat(orders), Is.Empty);
        }

        // ---------------------------------------------------------------- 1. サンプルの読み取り

        [Test, Order(1)]
        public async Task サンプルを業務キーで読む()
        {
            var customer = await ReadOneAsync("Customer", new[] { "$id", "CustomerCode", "CustomerName" }, Eq("CustomerCode", "C-001"));
            Log($"Customer C-001: {(customer == null ? "なし" : $"$id={customer[0]} name={customer[2]}")}");

            var product = await ReadOneAsync("Product", new[] { "$id", "ProductCode", "ProductName", "UnitPrice" }, Eq("ProductCode", "P-001"));
            Log($"Product P-001: {(product == null ? "なし" : $"$id={product[0]} name={product[2]} price={product[3]}")}");

            var order = await ReadOneAsync("Order", new[] { "$id", "OrderNo", "CustomerCode", "CustomerNameCopy", "Lines", "Total" }, Eq("OrderNo", "SO-CLB-001"));
            var lines = Rows(order?[4]);
            Log($"Order SO-CLB-001: {(order == null ? "なし" : $"$id={order[0]} customer={order[2]} copy={order[3]} total={order[5]} lines=[{RowsText(lines)}]")}");

            Assert.Multiple(() =>
            {
                Assert.That(customer?[2], Is.EqualTo("青葉商事株式会社"), "顧客名");
                Assert.That(product?[2], Is.EqualTo("A4 コピー用紙 500 枚"), "商品名");
                Assert.That(product?[3], Is.EqualTo(480m), "単価");
                Assert.That(order?[2], Is.EqualTo("C-001"), "受注の顧客コード");
                Assert.That(order?[3], Is.EqualTo("青葉商事株式会社"), "受注の顧客名のコピー");
                Assert.That(lines, Has.Count.EqualTo(1), "明細の行数");
                if (lines.Count == 1)
                {
                    Assert.That(lines[0]!["Quantity"]!.GetValue<decimal>(), Is.EqualTo(2m), "数量");
                    Assert.That(lines[0]!["UnitPrice"]!.GetValue<decimal>(), Is.EqualTo(480m), "明細の単価");
                    Assert.That(lines[0]!["Subtotal"]!.GetValue<decimal>(), Is.EqualTo(960m), "小計");
                }
                Assert.That(order?[5], Is.EqualTo(960m), "受注合計");
            });
        }

        // ---------------------------------------------------------------- 2. 顧客の作成・再読込・更新・エラー

        [Test, Order(2)]
        public async Task 顧客の作成と更新と版の衝突と重複キー()
        {
            var code = $"LT-{_run}-C1";
            var id = await InsertCustomerAsync(code, ("CreditLimit", 1000m), ("Since", new DateOnly(2026, 4, 1)), ("Note", "改行あり\n2 行目"));
            var columns = new[] { "$id", "$revision", "CustomerCode", "CustomerName", "CreditLimit", "Since", "Note", "Rank" };

            var read = await ReadOneAsync("Customer", columns, Eq("$id", decimal.Parse(id)));
            Log($"reread: rev={read?[1]} code={read?[2]} name={read?[3]} limit={read?[4]} since={read?[5]} rank={read?[7]}");
            Assert.That(read, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(read![2], Is.EqualTo(code));
                Assert.That(read[4], Is.EqualTo(1000m));
                Assert.That(read[5], Is.EqualTo(new DateOnly(2026, 4, 1)));
                Assert.That(read[6], Is.EqualTo("改行あり\n2 行目"));
                Assert.That(read[7], Is.EqualTo("B"));
            });
            var oldRevision = read![1];

            //版つきの更新
            var update = Update("Customer", ("$id", decimal.Parse(id)), ("CustomerName", "更新後の名前"), ("CreditLimit", 2000m));
            update.ExpectedVersion = Value("$revision", oldRevision);
            var updated = await _connector.UpdateAsync(update);
            var after = await ReadOneAsync("Customer", columns, Eq("$id", decimal.Parse(id)));
            Log($"update with revision {oldRevision}: IsUpdated={updated.IsUpdated} -> rev={after?[1]} name={after?[3]} limit={after?[4]}");
            Assert.Multiple(() =>
            {
                Assert.That(updated.IsUpdated, Is.True);
                Assert.That(after?[3], Is.EqualTo("更新後の名前"));
                Assert.That(after?[4], Is.EqualTo(2000m));
                Assert.That(Convert.ToDecimal(after?[1]), Is.GreaterThan(Convert.ToDecimal(oldRevision)));
            });

            //古い版での更新 (GAIA_CO02 → IsUpdated = false)
            var stale = Update("Customer", ("$id", decimal.Parse(id)), ("CustomerName", "古い版での更新"));
            stale.ExpectedVersion = Value("$revision", oldRevision);
            var staleResult = await _connector.UpdateAsync(stale);
            var afterStale = await ReadOneAsync("Customer", columns, Eq("$id", decimal.Parse(id)));
            Log($"update with stale revision {oldRevision}: IsUpdated={staleResult.IsUpdated} name={afterStale?[3]}");
            Assert.That(staleResult.IsUpdated, Is.False);
            Assert.That(afterStale?[3], Is.EqualTo("更新後の名前"));

            //重複禁止のキーで更新 (updateKey)
            var byKey = Update("Customer", ("CustomerCode", code), ("Note", "updateKey で更新"));
            var byKeyResult = await _connector.UpdateAsync(byKey);
            var afterKey = await ReadOneAsync("Customer", columns, Eq("$id", decimal.Parse(id)));
            Log($"update by updateKey: IsUpdated={byKeyResult.IsUpdated} note={afterKey?[6]}");
            Assert.That(byKeyResult.IsUpdated, Is.True);
            Assert.That(afterKey?[6], Is.EqualTo("updateKey で更新"));

            //無いレコードの更新 (GAIA_RE01 → false)
            var missing = await _connector.UpdateAsync(Update("Customer", ("$id", 999999999m), ("CustomerName", "x")));
            Log($"update missing record: IsUpdated={missing.IsUpdated}");
            Assert.That(missing.IsUpdated, Is.False);

            //重複キーの作成
            Exception? duplicate = null;
            try
            {
                var result = await _connector.InsertAsync(Insert("Customer", "$id", ("CustomerCode", code), ("CustomerName", "重複"), ("Rank", "B")));
                _customers.Add(Convert.ToString(result.KeyValues.Single())!);
            }
            catch (Exception e)
            {
                duplicate = e;
            }
            Log($"duplicate insert: {(duplicate == null ? "成功してしまった" : Describe(duplicate))}");
            Assert.That(duplicate, Is.InstanceOf<KintoneException>());
            Assert.That(((KintoneException)duplicate!).Kind, Is.EqualTo(KintoneErrorKind.InvalidRequest));
        }

        // ---------------------------------------------------------------- 3. 空欄の検索

        [Test, Order(3)]
        public async Task 数値と日付の空欄の検索()
        {
            var empty = await InsertCustomerAsync($"LT-{_run}-E0");
            var filled = await InsertCustomerAsync($"LT-{_run}-E1", ("CreditLimit", 500m), ("Since", new DateOnly(2026, 1, 15)));
            var scope = In("CustomerCode", $"LT-{_run}-E0", $"LT-{_run}-E1");
            //送らなかった列に kintone のフィールドの初期値が入るか
            var created = await ReadOneAsync("Customer", new[] { "$id", "CreditLimit", "Since" }, Eq("$id", decimal.Parse(empty)));
            Log($"created without values: CreditLimit={created?[1] ?? "null"} Since={created?[2] ?? "null"}");
            if (created?[1] != null || created?[2] != null)
            {
                //初期値が入っていれば空欄を明示して書く (null の更新は空を送る)
                var cleared = await _connector.UpdateAsync(Update("Customer", ("$id", decimal.Parse(empty)), ("CreditLimit", null), ("Since", null)));
                created = await ReadOneAsync("Customer", new[] { "$id", "CreditLimit", "Since" }, Eq("$id", decimal.Parse(empty)));
                Log($"cleared: IsUpdated={cleared.IsUpdated} CreditLimit={created?[1] ?? "null"} Since={created?[2] ?? "null"}");
            }

            var cases = new (string Name, ConnectorCondition Where, string[] Expected)[]
            {
                ("CreditLimit is null", IsNull("CreditLimit"), new[] { empty }),
                ("CreditLimit is not null", IsNull("CreditLimit", not: true), new[] { filled }),
                ("Since is null", IsNull("Since"), new[] { empty }),
                ("Since is not null", IsNull("Since", not: true), new[] { filled }),
                ("CreditLimit > 100", Compare("CreditLimit", ConnectorComparison.GreaterThan, 100m), new[] { filled }),
                ("CreditLimit <= 100", Compare("CreditLimit", ConnectorComparison.LessThanOrEqual, 100m), Array.Empty<string>()),
                ("CreditLimit <> 999", Ne("CreditLimit", 999m), new[] { filled }),
                ("CreditLimit = 500", Eq("CreditLimit", 500m), new[] { filled }),
                ("Since < 2026-02-01", Compare("Since", ConnectorComparison.LessThan, new DateOnly(2026, 2, 1)), new[] { filled }),
                ("Since <> 2026-01-15", Ne("Since", new DateOnly(2026, 1, 15)), Array.Empty<string>()),
                ("CreditLimit in (500, 600)", In("CreditLimit", 500m, 600m), new[] { filled }),
                ("CreditLimit not in (600)", NotIn("CreditLimit", 600m), new[] { filled }),
            };
            var failures = new List<string>();
            foreach (var c in cases)
            {
                try
                {
                    var ids = await IdsAsync("Customer", And(scope, c.Where));
                    var ok = ids.SequenceEqual(c.Expected.OrderBy(decimal.Parse));
                    Log($"{(ok ? "OK " : "NG ")} {c.Name}: expected [{string.Join(",", c.Expected)}] actual [{string.Join(",", ids)}]");
                    if (!ok) failures.Add(c.Name);
                }
                catch (Exception e)
                {
                    Log($"ERR {c.Name}: {Describe(e)}");
                    failures.Add(c.Name);
                }
            }
            //件数
            var count = await _connector.SelectAsync(Select("Customer", new[] { "$id" }, scope, limit: 1, includeTotalCount: true));
            Log($"totalCount (limit 1) = {count.TotalCount}, rows = {count.Rows.Count}");
            if (count.TotalCount != 2) failures.Add("totalCount");
            Assert.That(failures, Is.Empty);
        }

        // ---------------------------------------------------------------- 4. 受注の明細 (テーブル)

        [Test, Order(4)]
        public async Task 受注の明細の追加と変更と削除()
        {
            var orderNo = $"LT-{_run}-O1";
            var lines = new JsonArray { new JsonObject { ["Product"] = "P-001", ["Quantity"] = 2, ["UnitPrice"] = 480 } };
            var id = await InsertOrderAsync(orderNo, ("CustomerCode", "C-001"), ("OrderDate", new DateOnly(2026, 12, 7)), ("Lines", lines.ToJsonString()));
            var columns = new[] { "$id", "$revision", "CustomerCode", "CustomerNameCopy", "Lines", "Total" };

            var read = await ReadOneAsync("Order", columns, Eq("$id", decimal.Parse(id)));
            var rows = Rows(read?[4]);
            Log($"created: copy={read?[3]} total={read?[5]} lines=[{RowsText(rows)}]");
            Assert.Multiple(() =>
            {
                Assert.That(read?[3], Is.EqualTo("青葉商事株式会社"), "ルックアップのコピー");
                Assert.That(rows, Has.Count.EqualTo(1));
                Assert.That(read?[5], Is.EqualTo(960m));
            });
            var firstRowId = rows[0]!["$id"]!.ToString();

            //既存行の数量を変え (送った項目だけ変わる)、行を足す
            var change = new JsonArray
            {
                new JsonObject { ["$id"] = firstRowId, ["Quantity"] = 3 },
                new JsonObject { ["Product"] = "P-002", ["Quantity"] = 1, ["UnitPrice"] = 100 },
            };
            var r1 = await _connector.UpdateAsync(Update("Order", ("$id", decimal.Parse(id)), ("Lines", change.ToJsonString())));
            read = await ReadOneAsync("Order", columns, Eq("$id", decimal.Parse(id)));
            rows = Rows(read?[4]);
            Log($"add+change: IsUpdated={r1.IsUpdated} total={read?[5]} lines=[{RowsText(rows)}]");
            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(2));
                Assert.That(rows.FirstOrDefault(r => r!["$id"]!.ToString() == firstRowId)?["Product"]?.ToString(), Is.EqualTo("P-001"), "送らなかった項目は残る");
                Assert.That(rows.FirstOrDefault(r => r!["$id"]!.ToString() == firstRowId)?["Subtotal"]?.GetValue<decimal>(), Is.EqualTo(1440m));
                Assert.That(read?[5], Is.EqualTo(1540m));
            });

            //最初の行を消す (配列に無い行は kintone が消す)
            var secondRowId = rows.First(r => r!["$id"]!.ToString() != firstRowId)!["$id"]!.ToString();
            var remove = new JsonArray { new JsonObject { ["$id"] = secondRowId } };
            var r2 = await _connector.UpdateAsync(Update("Order", ("$id", decimal.Parse(id)), ("Lines", remove.ToJsonString())));
            read = await ReadOneAsync("Order", columns, Eq("$id", decimal.Parse(id)));
            rows = Rows(read?[4]);
            Log($"delete row: IsUpdated={r2.IsUpdated} total={read?[5]} lines=[{RowsText(rows)}]");
            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(1));
                Assert.That(rows[0]!["Product"]!.ToString(), Is.EqualTo("P-002"));
                Assert.That(read?[5], Is.EqualTo(100m));
            });
        }

        // ---------------------------------------------------------------- 5. 添付ファイル

        [Test, Order(5)]
        public async Task 受注の添付の登録と読み出しと削除()
        {
            var id = await InsertOrderAsync($"LT-{_run}-O2", ("CustomerCode", "C-001"));
            const string fileName = "ライブテスト_添付 (1).txt";
            var content = Encoding.UTF8.GetBytes("kintone 添付のテスト\r\n2 行目");
            var add = new JsonArray { new JsonObject { ["name"] = fileName, ["contentType"] = "text/plain", ["base64"] = Convert.ToBase64String(content) } };
            var added = await _connector.UpdateAsync(Update("Order", ("$id", decimal.Parse(id)), ("Attachments", add.ToJsonString())));
            Log($"attach: IsUpdated={added.IsUpdated}");
            Assert.That(added.IsUpdated, Is.True);

            async Task<JsonArray> ReadFilesAsync()
                => Rows((await ReadOneAsync("Order", new[] { "$id", "Attachments" }, Eq("$id", decimal.Parse(id))))?[1]);

            var first = await ReadFilesAsync();
            var second = await ReadFilesAsync();
            Log($"read 1: {first.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}");
            Log($"read 2: {second.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}");
            Assert.That(first, Has.Count.EqualTo(1));
            var key1 = first[0]!["fileKey"]!.ToString();
            var key2 = second[0]!["fileKey"]!.ToString();
            Log($"fileKey same across reads: {key1 == key2}");

            var failures = new List<string>();
            if (first[0]!["name"]!.ToString() != fileName) failures.Add($"name: {first[0]!["name"]}");
            foreach (var (label, key) in new[] { ("key1", key1), ("key2", key2), ("key1 again", key1) })
            {
                try
                {
                    var bytes = await _connector.Connection.DownloadFileAsync(key);
                    var same = bytes.SequenceEqual(content);
                    Log($"download {label}: {bytes.Length} bytes, same content = {same}");
                    if (!same) failures.Add($"download {label} content");
                }
                catch (Exception e)
                {
                    Log($"download {label}: {Describe(e)}");
                    failures.Add($"download {label}");
                }
            }

            //画面と同じく、前に読んだ fileKey (1 回目) で削除を指示する
            var delete = new JsonArray { new JsonObject { ["fileKey"] = key1, ["deleted"] = true } };
            var deleted = await _connector.UpdateAsync(Update("Order", ("$id", decimal.Parse(id)), ("Attachments", delete.ToJsonString())));
            var afterDelete = await ReadFilesAsync();
            Log($"delete with key1: IsUpdated={deleted.IsUpdated} remaining files = {afterDelete.Count}");
            if (afterDelete.Count != 0) failures.Add("削除後も添付が残る");

            //無い fileKey のダウンロード
            try
            {
                await _connector.Connection.DownloadFileAsync("00000000000000000000000000000000000000");
                Log("download unknown fileKey: 成功してしまった");
            }
            catch (Exception e)
            {
                Log($"download unknown fileKey: {Describe(e)}");
            }
            Assert.That(failures, Is.Empty);
        }
    }
}
