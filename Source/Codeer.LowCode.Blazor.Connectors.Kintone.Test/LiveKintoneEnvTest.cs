using Codeer.LowCode.Blazor.Connectors.Kintone.Server;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;
using System.Data.Common;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness.Parts;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test
{
    /// <summary>
    /// 実物の kintone の追加の環境 (パスワード認証・ゲストスペース・件数の多いアプリ・フォームを変えるアプリ) でのテスト。明示的に選んだときだけ動く (--filter Category=Live)。
    /// 環境変数: ConnectionStrings__Kintone (Apps に Bulk と FormChange を含む)・ConnectionStrings__KintoneGuest・LiveTest__KintoneUser・LiveTest__KintonePassword。
    /// 接続文字列・トークン・パスワードは出力しない。
    /// </summary>
    [Explicit("実物の kintone につなぐ")]
    [Category("Live")]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public class LiveKintoneEnvTest
    {
        string _run = null!;
        string _main = null!;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _main = Env("ConnectionStrings__Kintone") ?? "";
            if (_main.Length == 0) Assert.Ignore("ConnectionStrings__Kintone が無い");
            _run = DateTime.UtcNow.ToString("MMddHHmmss");
            Log($"run = {_run}");
        }

        static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

        static void Log(string text) => TestContext.Progress.WriteLine(text);

        static string Describe(Exception e) => e is KintoneException k
            ? $"KintoneException Kind={k.Kind} Status={(k.StatusCode == null ? "-" : ((int)k.StatusCode).ToString())} Code={k.ErrorCode} Message={k.Message}"
            : $"{e.GetType().Name}: {e.Message}";

        static DbConnectionStringBuilder Parse(string connectionString) => new() { ConnectionString = connectionString };

        /// <summary>主の接続文字列のキーを差し替えた接続文字列 (null の値はキーを外す)。</summary>
        string Derive(params (string Key, string? Value)[] changes)
        {
            var builder = Parse(_main);
            foreach (var (key, value) in changes)
            {
                if (value == null) builder.Remove(key);
                else builder[key] = value;
            }
            return builder.ConnectionString;
        }

        static KintoneConnection Connect(string name, string connectionString)
            => KintoneConnection.FromDataSources(new[] { new DataSource { Name = name, DataSourceType = DataSourceType.Connector, ConnectionString = connectionString } }).Single();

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

        static async Task<Exception?> CatchAsync(Func<Task> action)
        {
            try
            {
                await action();
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        // ---------------------------------------------------------------- 1. パスワード認証

        [Test, Order(1)]
        public async Task パスワード認証()
        {
            var user = Env("LiveTest__KintoneUser");
            var password = Env("LiveTest__KintonePassword");
            if (user == null || password == null) Assert.Ignore("LiveTest__KintoneUser / LiveTest__KintonePassword が無い");
            var failures = new List<string>();

            //ログインの確認 (VerifyAccountAsync)
            var token = Connect("Kintone", _main);
            var ok = await token.VerifyAccountAsync(user!, password!);
            var wrong = await token.VerifyAccountAsync(user!, password + "x");
            var unknown = await token.VerifyAccountAsync("clb-no-such-user-" + _run, "x");
            Log($"VerifyAccount: correct={ok.Status} wrong password={wrong.Status} unknown user={unknown.Status}");
            if (ok.Status != KintoneAccountStatus.Succeeded) failures.Add("正しいパスワード");
            if (wrong.Status != KintoneAccountStatus.InvalidCredentials) failures.Add("違うパスワード");
            if (unknown.Status != KintoneAccountStatus.InvalidCredentials) failures.Add("無い利用者");

            //API トークンの代わりにパスワード認証でつなぐ (メタ情報は Example のもの)
            var byPassword = new KintoneConnector(Connect("Kintone", Derive(("ApiTokens", null), ("User", user), ("Password", password))), KintoneMetadataFile.FromProject(FindDesignProject()));
            foreach (var (table, column, key, nameColumn, expected) in new[]
            {
                ("Customer", "CustomerCode", "C-001", "CustomerName", "青葉商事株式会社"),
                ("Product", "ProductCode", "P-001", "ProductName", "A4 コピー用紙 500 枚"),
                ("Order", "OrderNo", "SO-CLB-001", "CustomerNameCopy", "青葉商事株式会社"),
            })
            {
                var e = await CatchAsync(async () =>
                {
                    var rows = (await byPassword.SelectAsync(Select(table, new[] { "$id", nameColumn }, Eq(column, key)))).Rows;
                    Log($"password read {table} {key}: rows={rows.Count} value={rows.FirstOrDefault()?[1]}");
                    if (rows.Count != 1 || !Equals(rows[0][1], expected)) failures.Add($"read {table}");
                });
                if (e != null)
                {
                    Log($"password read {table}: {Describe(e)}");
                    failures.Add($"read {table}");
                }
            }

            //違うパスワードの接続の読み出し
            var bad = new KintoneConnector(Connect("Kintone", Derive(("ApiTokens", null), ("User", user), ("Password", password + "x"))), KintoneMetadataFile.FromProject(FindDesignProject()));
            var badError = await CatchAsync(() => bad.SelectAsync(Select("Customer", new[] { "$id" }, Eq("CustomerCode", "C-001"))));
            Log($"password read with wrong password: {(badError == null ? "成功してしまった" : Describe(badError))}");
            if ((badError as KintoneException)?.Kind != KintoneErrorKind.Authentication) failures.Add("違うパスワードの読み出し");

            Assert.That(failures, Is.Empty);
        }

        // ---------------------------------------------------------------- 2. ゲストスペース

        [Test, Order(2)]
        public async Task ゲストスペース()
        {
            var guest = Env("ConnectionStrings__KintoneGuest");
            if (guest == null) Assert.Ignore("ConnectionStrings__KintoneGuest が無い");
            //メタ情報のファイルなし (フォームの設定を kintone から読む)
            var connector = new KintoneConnector(Connect("KintoneGuest", guest!));
            var failures = new List<string>();

            var definition = await connector.GetTableDefinitionAsync("Customer");
            Log($"guest definition: columns={definition?.Columns.Count} [{string.Join(",", definition?.Columns.Select(e => e.Name) ?? Array.Empty<string>())}]");

            var sample = (await connector.SelectAsync(Select("Customer", new[] { "$id", "CustomerName" }, Eq("CustomerCode", "G-001")))).Rows;
            Log($"guest read G-001: rows={sample.Count} name={sample.FirstOrDefault()?[1]}");
            if (sample.Count != 1 || !Equals(sample[0][1], "ゲスト商事")) failures.Add("G-001");

            //一時レコードの作成・更新・削除
            var code = $"LT-{_run}-G1";
            string? id = null;
            try
            {
                var inserted = await connector.InsertAsync(Insert("Customer", "$id", ("CustomerCode", code), ("CustomerName", "ゲストの一時"), ("Rank", "C")));
                id = Convert.ToString(inserted.KeyValues.Single())!;
                Log($"guest insert {code} -> $id={id}");
                var updated = await connector.UpdateAsync(Update("Customer", ("$id", decimal.Parse(id)), ("CustomerName", "ゲストの一時 (更新)")));
                var read = (await connector.SelectAsync(Select("Customer", new[] { "$id", "CustomerName", "$revision" }, Eq("$id", decimal.Parse(id))))).Rows.SingleOrDefault();
                Log($"guest update: IsUpdated={updated.IsUpdated} name={read?[1]} rev={read?[2]}");
                if (!updated.IsUpdated || !Equals(read?[1], "ゲストの一時 (更新)")) failures.Add("guest update");
            }
            catch (Exception e)
            {
                Log($"guest write: {Describe(e)}");
                failures.Add("guest write");
            }
            finally
            {
                if (id != null)
                {
                    var e = await CatchAsync(() => connector.DeleteAsync(Delete("Customer", "$id", decimal.Parse(id))));
                    var left = (await connector.SelectAsync(Select("Customer", new[] { "$id" }, Eq("$id", decimal.Parse(id))))).Rows.Count;
                    Log($"cleanup guest $id={id}: {(e == null ? "deleted" : Describe(e))} remaining={left}");
                    if (left != 0) failures.Add("guest cleanup");
                }
            }

            //ゲストスペースの ID なしで同じアプリを読む (通常の API ではゲストスペースのアプリは読めない)
            var noGuest = new KintoneConnector(Connect("KintoneGuestWrong", new DbConnectionStringBuilder { ConnectionString = guest! }.Also(b => b.Remove("GuestSpaceId")).ConnectionString));
            var wrong = await CatchAsync(() => noGuest.SelectAsync(Select("Customer", new[] { "$id" }, Eq("CustomerCode", "G-001"))));
            Log($"guest app without GuestSpaceId: {(wrong == null ? "成功してしまった" : Describe(wrong))}");
            if (wrong == null) failures.Add("GuestSpaceId なしで読めた");

            Assert.That(failures, Is.Empty);
        }

        // ---------------------------------------------------------------- 3. ページ送り (Bulk: 10,050 件)

        [Test, Order(3)]
        public async Task 件数の多いアプリのページ送り()
        {
            if (!Parse(_main).TryGetValue("Apps", out var apps) || !apps!.ToString()!.Contains("Bulk:")) Assert.Ignore("Apps に Bulk が無い");
            //メタ情報のファイルなし (Example の定義ファイルに Bulk を足さない)
            var standard = new KintoneConnector(Connect("KintoneBulk", _main));
            var large = new KintoneConnector(Connect("KintoneBulkLarge", Derive(("MaxRows", "20000"))));
            var failures = new List<string>();
            var columns = new[] { "$id", "Code", "Num", "Day" };

            async Task CheckAsync(string name, Func<Task<string>> action, Func<string, bool> expect)
            {
                string actual;
                try
                {
                    actual = await action();
                }
                catch (Exception e)
                {
                    actual = "ERR " + Describe(e);
                }
                var ok = expect(actual);
                Log($"{(ok ? "OK " : "NG ")} {name}: {actual}");
                if (!ok) failures.Add(name);
            }

            await CheckAsync("総件数 (limit 1 + totalCount)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", new[] { "$id" }, limit: 1, includeTotalCount: true));
                return $"total={r.TotalCount}";
            }, a => a == "total=10050");

            await CheckAsync("offset 9990 limit 10 (Num 昇順)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", columns, orderBy: new[] { Asc("Num") }, limit: 10, offset: 9990));
                return $"rows={r.Rows.Count} first={r.Rows.FirstOrDefault()?[1]} last={r.Rows.LastOrDefault()?[1]}";
            }, a => a == "rows=10 first=B-09991 last=B-10000");

            await CheckAsync("offset 10000 limit 10 (境界)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", columns, orderBy: new[] { Asc("Num") }, limit: 10, offset: 10000));
                return $"rows={r.Rows.Count} first={r.Rows.FirstOrDefault()?[1]} last={r.Rows.LastOrDefault()?[1]}";
            }, a => a == "rows=10 first=B-10001 last=B-10010");

            await CheckAsync("offset 10010 limit 10 (上限超え = エラー)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", columns, orderBy: new[] { Asc("Num") }, limit: 10, offset: 10010));
                return $"rows={r.Rows.Count}";
            }, a => a.StartsWith("ERR ") && a.Contains("Kind=InvalidRequest"));

            await CheckAsync("limit なし・MaxRows 既定 10000 (超過 = エラー)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", new[] { "$id", "Code" }));
                return $"rows={r.Rows.Count}";
            }, a => a.StartsWith("ERR "));

            await CheckAsync("limit なし・並びなし・MaxRows 20000 ($id で読み進める)", async () =>
            {
                var r = await large.SelectAsync(Select("Bulk", new[] { "$id", "Code" }));
                var codes = r.Rows.Select(e => (string)e[1]!).ToList();
                return $"rows={r.Rows.Count} distinct={codes.Distinct().Count()} hasLast={codes.Contains("B-10050")}";
            }, a => a == "rows=10050 distinct=10050 hasLast=True");

            await CheckAsync("limit なし・並びあり (Num 降順)・MaxRows 20000", async () =>
            {
                var r = await large.SelectAsync(Select("Bulk", new[] { "$id", "Code" }, orderBy: new[] { Desc("Num") }));
                return $"rows={r.Rows.Count} first={r.Rows.FirstOrDefault()?[1]} last={r.Rows.LastOrDefault()?[1]}";
            }, a => a == "rows=10050 first=B-10050 last=B-00001" || a.StartsWith("ERR "));

            await CheckAsync("日付の空欄 (件数と最初の行)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", columns, IsNull("Day"), new[] { Asc("Num") }, limit: 1, includeTotalCount: true));
                return $"total={r.TotalCount} first={r.Rows.FirstOrDefault()?[1]}";
            }, a => a == "total=100 first=B-00100");

            await CheckAsync("日付が値あり (件数)", async () =>
            {
                var r = await standard.SelectAsync(Select("Bulk", new[] { "$id" }, IsNull("Day", not: true), limit: 1, includeTotalCount: true));
                return $"total={r.TotalCount}";
            }, a => a == "total=9950");

            await CheckAsync("in に 250 個の値 (100 個ずつに分ける)", async () =>
            {
                var values = Enumerable.Range(1, 250).Select(i => (object)$"B-{i * 37:00000}").ToArray();
                var r = await standard.SelectAsync(Select("Bulk", new[] { "$id", "Code" }, In("Code", values)));
                return $"rows={r.Rows.Count} distinct={r.Rows.Select(e => e[1]).Distinct().Count()}";
            }, a => a == "rows=250 distinct=250");

            await CheckAsync("集計 (件数・既定の MaxRows = エラー)", async () =>
            {
                var r = await standard.AggregateAsync(new ConnectorAggregateQuery { Source = Source("Bulk"), Measures = new() { Count() } });
                return $"count={r.Rows.FirstOrDefault()?.MeasureValues.FirstOrDefault()}";
            }, a => a.StartsWith("ERR "));

            await CheckAsync("集計 (件数と Num の合計・MaxRows 20000)", async () =>
            {
                var r = await large.AggregateAsync(new ConnectorAggregateQuery { Source = Source("Bulk"), Measures = new() { Count(), Measure(AggregateFunction.Sum, "Num") } });
                var row = r.Rows.Single();
                return $"count={Convert.ToDecimal(row.MeasureValues[0])} sum={Convert.ToDecimal(row.MeasureValues[1])}";
            }, a => a == $"count=10050 sum={10050m * 10051m / 2m}");

            //並びで空欄がどこに来るか (記録だけ)
            await CheckAsync("並び: Day 昇順の先頭 3 件 (空欄の位置の記録)", async () =>
            {
                var asc = await standard.SelectAsync(Select("Bulk", columns, orderBy: new[] { Asc("Day"), Asc("Num") }, limit: 3));
                var desc = await standard.SelectAsync(Select("Bulk", columns, orderBy: new[] { Desc("Day"), Asc("Num") }, limit: 3));
                return $"asc=[{string.Join(",", asc.Rows.Select(e => $"{e[1]}:{e[3] ?? "null"}"))}] desc=[{string.Join(",", desc.Rows.Select(e => $"{e[1]}:{e[3] ?? "null"}"))}]";
            }, _ => true);

            Assert.That(failures, Is.Empty);
        }

        // ---------------------------------------------------------------- 4. フォームの変更 (FormChange)

        [Test, Order(4)]
        public async Task フォームを変えたあと古い定義のまま書く()
        {
            var builder = Parse(_main);
            var appsText = builder["Apps"]!.ToString()!;
            var formChange = appsText.Split(',').Select(e => e.Trim()).FirstOrDefault(e => e.StartsWith("FormChange:"));
            if (formChange == null) Assert.Ignore("Apps に FormChange が無い");
            var appId = long.Parse(formChange!.Split(':')[1]);
            var host = builder["Host"]!.ToString()!.TrimEnd('/');
            var tokens = builder["ApiTokens"]!.ToString()!;
            using var admin = new KintoneAdmin(host, tokens);

            //変更前の定義を一時フォルダに取る (Example の定義ファイルは変えない)
            var project = Path.Combine(Path.GetTempPath(), "kintone-live-" + _run);
            Directory.CreateDirectory(project);
            var connection = Connect("KintoneFormChange", Derive(("Apps", formChange)));
            await KintoneMetadataFile.UpdateAsync(connection, project);
            var stale = new KintoneConnector(connection, KintoneMetadataFile.FromProject(project));
            var staleColumns = (await stale.GetTableDefinitionAsync("FormChange"))!.Columns.Select(e => $"{e.Name}:{e.NetTypeFullName}");
            Log($"stale definition: [{string.Join(",", staleColumns)}]");

            var originalFields = (await admin.GetJsonAsync($"/k/v1/app/form/fields.json?app={appId}"))!["properties"]!.AsObject();
            var removedProperty = originalFields["Removed"]!.DeepClone();
            var retypedProperty = originalFields["Retyped"]!.DeepClone();
            Log($"original: Removed={removedProperty["type"]} Retyped={retypedProperty["type"]}");

            var failures = new List<string>();
            string? id = null;
            var changed = false;
            try
            {
                var inserted = await stale.InsertAsync(Insert("FormChange", "$id", ("Code", $"LT-{_run}-F1"), ("Removed", "消す前"), ("Retyped", "123")));
                id = Convert.ToString(inserted.KeyValues.Single())!;
                Log($"insert before change -> $id={id}");

                //Removed を消し、Retyped を数値に作り直して運用環境に反映する
                await admin.SendAsync(HttpMethod.Delete, "/k/v1/preview/app/form/fields.json", new JsonObject { ["app"] = appId, ["fields"] = new JsonArray("Removed", "Retyped") });
                changed = true;
                await admin.SendAsync(HttpMethod.Post, "/k/v1/preview/app/form/fields.json", new JsonObject
                {
                    ["app"] = appId,
                    ["properties"] = new JsonObject { ["Retyped"] = new JsonObject { ["type"] = "NUMBER", ["code"] = "Retyped", ["label"] = retypedProperty["label"]!.DeepClone() } },
                });
                await admin.DeployAsync(appId);
                var nowFields = (await admin.GetJsonAsync($"/k/v1/app/form/fields.json?app={appId}"))!["properties"]!.AsObject();
                Log($"changed form: Removed exists={nowFields.ContainsKey("Removed")} Retyped={nowFields["Retyped"]?["type"]}");

                //コネクターは今のフォームを一定時間持つ (変更の直前に読んだものが残っている) ので、その時間が過ぎたことにする
                connection.UtcNow = () => DateTime.UtcNow + KintoneConnection.CurrentFormLifetime;

                //古い定義のまま: 無くなったフィールドへの書き込み
                var e1 = await CatchAsync(async () =>
                {
                    var r = await stale.UpdateAsync(Update("FormChange", ("$id", decimal.Parse(id)), ("Removed", "消した後に書く")));
                    Log($"update removed field: IsUpdated={r.IsUpdated}");
                });
                if (e1 != null) Log($"update removed field: {Describe(e1)}");

                //古い定義のまま: 文字 → 数値に変わったフィールドへ数値でない文字を書く
                var e2 = await CatchAsync(async () =>
                {
                    var r = await stale.UpdateAsync(Update("FormChange", ("$id", decimal.Parse(id)), ("Retyped", "abc")));
                    Log($"update retyped field with text: IsUpdated={r.IsUpdated}");
                });
                if (e2 != null) Log($"update retyped field with text: {Describe(e2)}");

                //古い定義のまま: 数値として読める文字を書く
                var e3 = await CatchAsync(async () =>
                {
                    var r = await stale.UpdateAsync(Update("FormChange", ("$id", decimal.Parse(id)), ("Retyped", "456")));
                    Log($"update retyped field with digits: IsUpdated={r.IsUpdated}");
                });
                if (e3 != null) Log($"update retyped field with digits: {Describe(e3)}");

                //古い定義のまま: 無くなったフィールドを含む作成
                string? id2 = null;
                var e4 = await CatchAsync(async () =>
                {
                    var r = await stale.InsertAsync(Insert("FormChange", "$id", ("Code", $"LT-{_run}-F2"), ("Removed", "x")));
                    id2 = Convert.ToString(r.KeyValues.Single());
                    Log($"insert with removed field: $id={id2}");
                });
                if (e4 != null) Log($"insert with removed field: {Describe(e4)}");
                if (id2 != null)
                {
                    await stale.DeleteAsync(Delete("FormChange", "$id", decimal.Parse(id2)));
                    Log($"cleanup FormChange $id={id2}");
                }

                //古い定義のまま: 無くなったフィールドを読む
                var e5 = await CatchAsync(async () =>
                {
                    var r = await stale.SelectAsync(Select("FormChange", new[] { "$id", "Code", "Removed", "Retyped" }, Eq("$id", decimal.Parse(id))));
                    Log($"read with removed field: rows={r.Rows.Count} values=[{string.Join(",", r.Rows.FirstOrDefault()?.Select(v => v?.ToString() ?? "null") ?? Array.Empty<string>())}]");
                });
                if (e5 != null) Log($"read with removed field: {Describe(e5)}");

                //古い定義のまま: 無くなったフィールドで検索
                var e6 = await CatchAsync(async () =>
                {
                    var r = await stale.SelectAsync(Select("FormChange", new[] { "$id" }, Eq("Removed", "消す前")));
                    Log($"search by removed field: rows={r.Rows.Count}");
                });
                if (e6 != null) Log($"search by removed field: {Describe(e6)}");

                //書き込みが成功に見えないこと (例外か IsUpdated = false か)
                if (e1 == null) failures.Add("無くなったフィールドへの更新が成功に見える");
                if (e2 == null) failures.Add("種類の変わったフィールドへの更新 (文字) が成功に見える");
                if (e3 == null) failures.Add("種類の変わったフィールドへの更新 (数字) が成功に見える");
                if (e4 == null) failures.Add("無くなったフィールドを含む作成が成功に見える");

                var actual = await admin.GetJsonAsync($"/k/v1/record.json?app={appId}&id={id}");
                Log($"record after: Retyped={actual!["record"]?["Retyped"]?["value"]} Removed exists={actual["record"]!.AsObject().ContainsKey("Removed")}");
            }
            finally
            {
                if (id != null)
                {
                    var e = await CatchAsync(() => admin.SendAsync(HttpMethod.Delete, "/k/v1/records.json", new JsonObject { ["app"] = appId, ["ids"] = new JsonArray(long.Parse(id)) }));
                    Log($"cleanup FormChange $id={id}: {(e == null ? "deleted" : e.Message)}");
                }
                if (changed)
                {
                    //フォームを元に戻す (Removed・Retyped を元の設定で作り直す)
                    var e = await CatchAsync(async () =>
                    {
                        var now = (await admin.GetJsonAsync($"/k/v1/preview/app/form/fields.json?app={appId}"))!["properties"]!.AsObject();
                        var remove = new JsonArray();
                        foreach (var name in new[] { "Removed", "Retyped" }) if (now.ContainsKey(name)) remove.Add(name);
                        if (remove.Count > 0) await admin.SendAsync(HttpMethod.Delete, "/k/v1/preview/app/form/fields.json", new JsonObject { ["app"] = appId, ["fields"] = remove });
                        await admin.SendAsync(HttpMethod.Post, "/k/v1/preview/app/form/fields.json", new JsonObject
                        {
                            ["app"] = appId,
                            ["properties"] = new JsonObject { ["Removed"] = removedProperty.DeepClone(), ["Retyped"] = retypedProperty.DeepClone() },
                        });
                        await admin.DeployAsync(appId);
                        var restored = (await admin.GetJsonAsync($"/k/v1/app/form/fields.json?app={appId}"))!["properties"]!.AsObject();
                        Log($"restored form: Removed={restored["Removed"]?["type"]} Retyped={restored["Retyped"]?["type"]}");
                    });
                    if (e != null)
                    {
                        Log($"restore form FAILED: {e.Message}");
                        failures.Add("フォームの復元");
                    }
                }
                var left = await admin.GetJsonAsync($"/k/v1/records.json?app={appId}&query={Uri.EscapeDataString($"Code like \"LT-{_run}\"")}");
                Log($"FormChange leftover records for this run: {left!["records"]!.AsArray().Count}");
                try { Directory.Delete(project, true); } catch { }
            }
            Assert.That(failures, Is.Empty);
        }

        /// <summary>フォームの変更に使う kintone の REST API の呼び出し (テストだけ)。トークンは出力しない。</summary>
        sealed class KintoneAdmin : IDisposable
        {
            readonly HttpClient _http = new();
            readonly string _host;
            readonly string _tokens;

            public KintoneAdmin(string host, string tokens)
            {
                _host = host;
                _tokens = tokens;
            }

            public void Dispose() => _http.Dispose();

            async Task<JsonNode?> SendCoreAsync(HttpMethod method, string path, JsonObject? body)
            {
                using var request = new HttpRequestMessage(method, _host + path);
                request.Headers.Add("X-Cybozu-API-Token", _tokens);
                if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                using var response = await _http.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                {
                    var code = "";
                    try { code = JsonNode.Parse(text)?["code"]?.ToString() ?? ""; } catch (JsonException) { }
                    var message = "";
                    try { message = JsonNode.Parse(text)?["message"]?.ToString() ?? ""; } catch (JsonException) { }
                    throw new InvalidOperationException($"{method} {path.Split('?')[0]}: HTTP {(int)response.StatusCode} {code} {message}");
                }
                return JsonNode.Parse(text);
            }

            public Task<JsonNode?> GetJsonAsync(string path) => SendCoreAsync(HttpMethod.Get, path, null);

            public Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonObject body) => SendCoreAsync(method, path, body);

            public async Task DeployAsync(long appId)
            {
                await SendAsync(HttpMethod.Post, "/k/v1/preview/app/deploy.json", new JsonObject { ["apps"] = new JsonArray(new JsonObject { ["app"] = appId }) });
                for (var i = 0; i < 120; i++)
                {
                    await Task.Delay(1000);
                    var status = (await GetJsonAsync($"/k/v1/preview/app/deploy.json?apps[0]={appId}"))!["apps"]![0]!["status"]!.ToString();
                    if (status == "SUCCESS") return;
                    if (status is "FAIL" or "CANCEL") throw new InvalidOperationException("deploy " + status);
                }
                throw new TimeoutException("deploy");
            }
        }
    }

    static class BuilderExtensions
    {
        public static T Also<T>(this T value, Action<T> action)
        {
            action(value);
            return value;
        }
    }
}
