using Codeer.LowCode.Blazor.Connectors.Kintone.Server;
using Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness;
using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness.Parts;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test
{
    /// <summary>本体が渡す問い合わせの部品 (ConnectorSelectQuery / ConnectorAggregateQuery) → kintone のクエリ。</summary>
    public class KintoneQueryBuilderTest
    {
        static readonly Dictionary<string, KintoneTableDefinition> _definitions = new()
        {
            ["Customer"] = Parse("Customer", TestMetadata.Customer),
            ["Region"] = Parse("Region", TestMetadata.Region),
            ["Country"] = Parse("Country", TestMetadata.Country),
            ["Order"] = Parse("Order", TestMetadata.Order),
        };

        static KintoneTableDefinition Parse(string name, string properties)
        {
            using var document = JsonDocument.Parse("{\"properties\":" + properties + "}");
            return KintoneTableDefinition.ParseFields(name, document.RootElement);
        }

        static Task<KintoneTableDefinition> GetDefinition(string table)
            => _definitions.TryGetValue(table, out var definition) ? Task.FromResult(definition) : throw new KintoneException("no table " + table, KintoneErrorKind.NotFound);

        static Task<KintoneRead> BuildAsync(ConnectorSelectQuery query) => KintoneQueryBuilder.SelectAsync(query, GetDefinition);

        static Task<KintoneAggregate> BuildAsync(ConnectorAggregateQuery query) => KintoneQueryBuilder.AggregateAsync(query, GetDefinition);

        static readonly string[] CustomerColumns = { "$id", "Name" };

        //顧客を条件で読む
        static Task<KintoneRead> ReadAsync(ConnectorCondition? where) => BuildAsync(Select("Customer", CustomerColumns, where));

        //クエリの条件の文字 (条件なし・別の表から値を集める条件は null)
        static string? Filter(KintoneRead read)
            => read.Where == null || KintoneQuery.HasInSet(read.Where) ? null : KintoneQuery.Render(read.Where, true);

        static async Task<string?> FilterAsync(ConnectorCondition where) => Filter(await ReadAsync(where));

        static async Task<string?> FilterAsync(string column, string op, object value) => await FilterAsync(Compare(column, Comparison(op), value));

        // ---------------------------------------------------------------- 読み出しの形

        [Test]
        public async Task IDと版の列は名前のまま読む列になる()
        {
            var read = await BuildAsync(Select("Customer", new[] { "$id", "$revision" }));
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "$id", "$revision" }));
            Assert.That(await FilterAsync(Eq("$id", 5m)), Is.EqualTo("$id = 5"));
        }

        [Test]
        public async Task 一覧の読み出しは列と主表の読む列()
        {
            var read = await BuildAsync(Select("Customer", CustomerColumns, orderBy: new[] { Desc("Name") }, limit: 10, offset: 20));
            Assert.That(read.Table, Is.EqualTo("Customer"));
            Assert.That(read.Columns, Is.EqualTo(new[]
            {
                new KintoneResultColumn(KintoneQueryBuilder.MainAlias, "$id"),
                new KintoneResultColumn(KintoneQueryBuilder.MainAlias, "Name"),
            }));
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "$id", "Name" }));
            Assert.That(read.Where, Is.Null);
            Assert.That(read.IsEmpty, Is.False);
            //ページングつきは並びの最後に $id
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "Name desc", "$id asc" }));
            Assert.That((read.Limit, read.Offset), Is.EqualTo(((int?)10, 20)));
        }

        [Test]
        public async Task ページングなしの並びにはキーを足さない()
        {
            var read = await BuildAsync(Select("Customer", CustomerColumns, orderBy: new[] { Asc("CreditLimit") }));
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "CreditLimit asc" }));
            Assert.That(read.Limit, Is.Null);
            //並びに $id があればもう足さない
            read = await BuildAsync(Select("Customer", CustomerColumns, orderBy: new[] { Desc("$id") }, limit: 5));
            Assert.That(read.OrderBy, Is.EqualTo(new[] { "$id desc" }));
        }

        [Test]
        public async Task 件数つきの読み出しと列なしの読み出し()
        {
            var count = await BuildAsync(Select("Customer", CustomerColumns, Eq("Name", "A"), limit: 10, includeTotalCount: true));
            Assert.That(count.IncludeTotalCount, Is.True);
            Assert.That(Filter(count), Is.EqualTo("Name = \"A\""));

            //列を指定しない読み出し (行があるかだけを確かめる) は読む列なし
            var none = await BuildAsync(Select("Region", Array.Empty<string>()));
            Assert.That(none.Columns, Is.Empty);
            Assert.That(none.SelectColumns, Is.Empty);
            Assert.That(none.IncludeTotalCount, Is.False);
        }

        [Test]
        public async Task 行数の指定が無ければ読み飛ばす数は使わない()
        {
            var read = await BuildAsync(Select("Customer", CustomerColumns, offset: 20));
            Assert.That((read.Limit, read.Offset), Is.EqualTo(((int?)null, 0)));
        }

        [Test]
        public void BuildQueryは条件と並びとlimitとoffset()
        {
            Assert.That(KintoneQuery.BuildQuery(null, Array.Empty<string>(), 500, 0), Is.EqualTo("limit 500"));
            Assert.That(KintoneQuery.BuildQuery("Name = \"A\"", new[] { "Name desc", "$id asc" }, 10, 20),
                Is.EqualTo("Name = \"A\" order by Name desc, $id asc limit 10 offset 20"));
            Assert.That(KintoneQuery.BuildQuery("", new[] { "$id asc" }, 1, 0), Is.EqualTo("order by $id asc limit 1"));
        }

        // ---------------------------------------------------------------- 演算子 (フィールドの種類ごと)

        [TestCase("Name", "=", "A", "Name = \"A\"")]
        [TestCase("Url", "=", "https://example.cybozu.com/x", "Url = \"https://example.cybozu.com/x\"")]
        [TestCase("Name", "<>", "A", "(Name != \"A\" and Name != \"\")")]
        [TestCase("CreditLimit", "=", 100, "CreditLimit = 100")]
        [TestCase("CreditLimit", "<>", 100, "(CreditLimit != 100 and CreditLimit != \"\")")]
        [TestCase("CreditLimit", "<", 100, "(CreditLimit < 100 and CreditLimit != \"\")")]
        [TestCase("CreditLimit", "<=", 100, "(CreditLimit <= 100 and CreditLimit != \"\")")]
        [TestCase("CreditLimit", ">", 100, "(CreditLimit > 100 and CreditLimit != \"\")")]
        [TestCase("CreditLimit", ">=", 100, "(CreditLimit >= 100 and CreditLimit != \"\")")]
        [TestCase("Total", ">", 1, "(Total > 1 and Total != \"\")")]
        [TestCase("$id", "=", 5, "$id = 5")]
        [TestCase("$id", "<>", 5, "$id != 5")]
        [TestCase("$id", ">", 5, "$id > 5")]
        [TestCase("RecordNo", "<>", 3, "RecordNo != \"3\"")]
        [TestCase("Rank", "=", "A", "Rank in (\"A\")")]
        [TestCase("Rank", "<>", "A", "Rank not in (\"A\", \"\")")]
        [TestCase("Tags", "=", "VIP", "Tags in (\"VIP\")")]
        [TestCase("Owner", "=", "sato", "Owner in (\"sato\")")]
        [TestCase("Creator", "<>", "sato", "Creator not in (\"sato\")")]
        [TestCase("Status", "=", "完了", "Status in (\"完了\")")]
        public async Task 比較(string column, string op, object value, string expected)
            => Assert.That(await FilterAsync(column, op, value), Is.EqualTo(expected));

        [Test]
        public async Task 日付と時刻と日時の比較()
        {
            Assert.That(await FilterAsync("StartDate", ">=", new DateOnly(2026, 4, 1)), Is.EqualTo("(StartDate >= \"2026-04-01\" and StartDate != \"\")"));
            Assert.That(await FilterAsync("StartDate", "<>", new DateOnly(2026, 4, 1)), Is.EqualTo("(StartDate != \"2026-04-01\" and StartDate != \"\")"));
            Assert.That(await FilterAsync("OpenTime", "<", new TimeOnly(9, 5)), Is.EqualTo("(OpenTime < \"09:05\" and OpenTime != \"\")"));
            Assert.That(await FilterAsync("LastContact", "=", new DateTime(2026, 4, 1, 9, 0, 0, DateTimeKind.Unspecified)), Is.EqualTo("LastContact = \"2026-04-01T09:00:00Z\""));
            Assert.That(await FilterAsync("LastContact", ">", new DateTimeOffset(2026, 4, 1, 9, 0, 0, TimeSpan.FromHours(9))), Is.EqualTo("(LastContact > \"2026-04-01T00:00:00Z\" and LastContact != \"\")"));
            Assert.That(await FilterAsync("Created", "<", new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc)), Is.EqualTo("Created < \"2026-04-01T00:00:00Z\""));
            //0:00 の日時は日付と同じ
            Assert.That(await FilterAsync("StartDate", "=", new DateTime(2026, 4, 1)), Is.EqualTo("StartDate = \"2026-04-01\""));
        }

        //日付の列に時刻の入った日時・時刻の列に秒のある時刻: 列の値をその日の 0:00・その分の 0 秒として比べる
        [TestCase("StartDate", "=", null)]
        [TestCase("StartDate", "<>", "StartDate != \"\"")]
        [TestCase("StartDate", "<", "(StartDate <= \"2026-04-01\" and StartDate != \"\")")]
        [TestCase("StartDate", "<=", "(StartDate <= \"2026-04-01\" and StartDate != \"\")")]
        [TestCase("StartDate", ">", "(StartDate > \"2026-04-01\" and StartDate != \"\")")]
        [TestCase("StartDate", ">=", "(StartDate > \"2026-04-01\" and StartDate != \"\")")]
        public async Task 日付の列に時刻の入った値の比較(string column, string op, string? expected)
        {
            var read = await ReadAsync(Compare(column, Comparison(op), new DateTime(2026, 4, 1, 15, 30, 0)));
            if (expected == null) Assert.That(read.IsEmpty, Is.True);
            else Assert.That(Filter(read), Is.EqualTo(expected));
        }

        [TestCase("=", null)]
        [TestCase("<>", "OpenTime != \"\"")]
        [TestCase("<", "(OpenTime <= \"09:05\" and OpenTime != \"\")")]
        [TestCase("<=", "(OpenTime <= \"09:05\" and OpenTime != \"\")")]
        [TestCase(">", "(OpenTime > \"09:05\" and OpenTime != \"\")")]
        [TestCase(">=", "(OpenTime > \"09:05\" and OpenTime != \"\")")]
        public async Task 時刻の列に秒のある値の比較(string op, string? expected)
        {
            var read = await ReadAsync(Compare("OpenTime", Comparison(op), new TimeOnly(9, 5, 30)));
            if (expected == null) Assert.That(read.IsEmpty, Is.True);
            else Assert.That(Filter(read), Is.EqualTo(expected));
        }

        [Test]
        public async Task 日付の列に時刻の入った値の否定は空でない行()
        {
            //どの行とも等しくならない値の「含まれない」: 空の行は合わないまま
            Assert.That(await FilterAsync(NotIn("StartDate", new DateTime(2026, 4, 1, 15, 30, 0))), Is.EqualTo("StartDate != \"\""));
        }

        //ユーザー・組織の列に kintone の関数の形の文字を当てても、関数として送らない (その文字のユーザーとして合う行なし)
        [TestCase("Owner", "LOGINUSER()")]
        [TestCase("Creator", "loginuser( )")]
        [TestCase("Owner", "PRIMARY_ORGANIZATION()")]
        public async Task ユーザーの列にkintoneの関数の形の値を当てると合う行なし(string column, string value)
        {
            var read = await ReadAsync(Eq(column, value));
            Assert.That(read.IsEmpty, Is.True);
        }

        [Test]
        public async Task ユーザーの列にkintoneの関数の形の値の等しくないは空でない行()
        {
            Assert.That(await FilterAsync("Owner", "<>", "LOGINUSER()"), Is.EqualTo("Owner not in (\"\")"));
            //ユーザーの列でなければ文字のまま
            Assert.That(await FilterAsync("Name", "=", "LOGINUSER()"), Is.EqualTo("Name = \"LOGINUSER()\""));
        }

        // ---------------------------------------------------------------- どの行とも等しくならない値 (否定しても空の行は合わない)

        //どの行とも等しくならない値 (日付の列に時刻の入った値・ユーザーの列に kintone の関数の形の文字・数値の列に数値でない文字) を 2 つずつ
        static (object First, object Second) NeverEqualValues(string column) => column switch
        {
            "StartDate" => (new DateTime(2026, 4, 1, 15, 30, 0), new DateTime(2026, 5, 2, 1, 0, 0)),
            "Owner" => ("LOGINUSER()", "PRIMARY_ORGANIZATION()"),
            "CreditLimit" => ("abc", "1x"),
            _ => throw new ArgumentException(column),
        };

        //= は真になる行が無く、空の行では不明 (否定しても空の行は合わない)。<> はその否定
        [TestCase("StartDate", "StartDate != \"\"")]
        [TestCase("Owner", "Owner not in (\"\")")]
        [TestCase("CreditLimit", "CreditLimit != \"\"")]
        public async Task どの行とも等しくならない値との比較は空の行を合わない行として扱う(string column, string notEmpty)
        {
            var (first, second) = NeverEqualValues(column);

            //列 not in (値) → 空でない行
            Assert.That(await FilterAsync(NotIn(column, first)), Is.EqualTo(notEmpty));
            //列 not in (合わない値, 合わない値) → 空でない行 (値ごとに「空でない」)
            Assert.That(await FilterAsync(NotIn(column, first, second)), Is.EqualTo(notEmpty + " and " + notEmpty));
            //列 <> 値 → 空でない行
            Assert.That(await FilterAsync(Ne(column, first)), Is.EqualTo(notEmpty));
            //列 = 値 → 0 行
            Assert.That((await ReadAsync(Eq(column, first))).IsEmpty, Is.True);
            //列 in (合わない値, 合わない値) → 0 行
            Assert.That((await ReadAsync(In(column, first, second))).IsEmpty, Is.True);
        }

        [Test]
        public async Task 空になりえない列ではどの行とも等しくならない値の否定は全部の行()
        {
            foreach (var where in new ConnectorCondition[] { Ne("Creator", "LOGINUSER()"), NotIn("Creator", "LOGINUSER()") })
            {
                var read = await ReadAsync(where);
                Assert.That((read.IsEmpty, read.Where), Is.EqualTo((false, (FilterNode?)null)), where.GetType().Name);
            }
            Assert.That((await ReadAsync(Eq("Creator", "LOGINUSER()"))).IsEmpty, Is.True);
        }

        [Test]
        public async Task Inの一部だけが合わない値()
        {
            var bad = new DateTime(2026, 4, 1, 15, 30, 0);
            Assert.That(await FilterAsync(In("StartDate", bad, new DateOnly(2026, 4, 2))), Is.EqualTo("StartDate = \"2026-04-02\""));
            //合わない値の分は「空でない」、合う値の分は「等しくない」
            Assert.That(await FilterAsync(NotIn("StartDate", bad, new DateOnly(2026, 4, 2))),
                Is.EqualTo("StartDate != \"\" and (StartDate != \"2026-04-02\" and StartDate != \"\")"));
            Assert.That(await FilterAsync(NotIn("Owner", "LOGINUSER()", "sato")), Is.EqualTo("Owner not in (\"\") and Owner not in (\"sato\", \"\")"));
        }

        [Test]
        public async Task orとandの中のどの行とも等しくならない値()
        {
            var bad = new DateTime(2026, 4, 1, 15, 30, 0);
            Assert.That(await FilterAsync(Or(Eq("StartDate", bad), Eq("Name", "A"))), Is.EqualTo("Name = \"A\""));
            Assert.That(await FilterAsync(And(Ne("StartDate", bad), Ne("Name", "A"))),
                Is.EqualTo("StartDate != \"\" and (Name != \"A\" and Name != \"\")"));
            Assert.That(await FilterAsync(Or(Ne("CreditLimit", "abc"), Eq("Name", "A"))), Is.EqualTo("CreditLimit != \"\" or Name = \"A\""));
        }

        [TestCase("Note", "=")]
        [TestCase("Note", "<>")]
        [TestCase("Body", "=")]
        [TestCase("Name", "<")]
        [TestCase("Name", ">=")]
        [TestCase("Rank", "<")]
        [TestCase("Attachments", "=")]
        public void クエリに演算子の無い比較はNotSupported(string column, string op)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => FilterAsync(column, op, "A"))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
            Assert.That(e.Message, Does.Contain($"'{column}'"));
        }

        // ---------------------------------------------------------------- 空かどうか

        [TestCase("Name", "Name = \"\"", "Name != \"\"")]
        [TestCase("CreditLimit", "CreditLimit = \"\"", "CreditLimit != \"\"")]
        [TestCase("StartDate", "StartDate = \"\"", "StartDate != \"\"")]
        [TestCase("Note", "Note is empty", "Note is not empty")]
        [TestCase("Rank", "Rank in (\"\")", "Rank not in (\"\")")]
        [TestCase("Tags", "Tags in (\"\")", "Tags not in (\"\")")]
        public async Task 空かどうかは種類ごとの書き方(string column, string isNull, string isNotNull)
        {
            Assert.That(await FilterAsync(IsNull(column)), Is.EqualTo(isNull));
            Assert.That(await FilterAsync(IsNull(column, not: true)), Is.EqualTo(isNotNull));
        }

        [TestCase("$id")]
        [TestCase("RecordNo")]
        [TestCase("Created")]
        [TestCase("Creator")]
        public async Task 空になりえない列の空かどうかは定数(string column)
        {
            var isNull = await ReadAsync(IsNull(column));
            Assert.That((isNull.IsEmpty, isNull.Where), Is.EqualTo((true, (FilterNode?)null)));
            var isNotNull = await ReadAsync(IsNull(column, not: true));
            Assert.That((isNotNull.IsEmpty, isNotNull.Where), Is.EqualTo((false, (FilterNode?)null)));
        }

        [TestCase("Body")]
        [TestCase("Attachments")]
        public void 空かどうかを書けない列はNotSupported(string column)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => FilterAsync(IsNull(column)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        // ---------------------------------------------------------------- 否定 (本体は葉まで押し下げて渡す)

        [Test]
        public async Task 否定の葉は空の行を含めない()
        {
            Assert.That(await FilterAsync(NotIn("Name", "A")), Is.EqualTo("(Name != \"A\" and Name != \"\")"));
            Assert.That(await FilterAsync(NotIn("Rank", "A")), Is.EqualTo("Rank not in (\"A\", \"\")"));
            Assert.That(await FilterAsync(IsNull("Name", not: true)), Is.EqualTo("Name != \"\""));
            //逆の比較も空の行は合わない
            Assert.That(await FilterAsync("CreditLimit", "<=", 5), Is.EqualTo("(CreditLimit <= 5 and CreditLimit != \"\")"));
        }

        [Test]
        public async Task 押し下げた否定のandとor()
        {
            Assert.That(await FilterAsync(Or(Ne("Name", "A"), Compare("CreditLimit", ConnectorComparison.LessThan, 5))),
                Is.EqualTo("(Name != \"A\" and Name != \"\") or (CreditLimit < 5 and CreditLimit != \"\")"));
            Assert.That(await FilterAsync(And(Ne("Name", "A"), IsNull("Note", not: true))),
                Is.EqualTo("(Name != \"A\" and Name != \"\") and Note is not empty"));
        }

        [Test]
        public async Task andとorは括弧を付けて入れ子にする()
        {
            Assert.That(await FilterAsync(And(Or(Eq("Name", "A"), Eq("Name", "B")), Compare("CreditLimit", ConnectorComparison.GreaterThan, 1))),
                Is.EqualTo("(Name = \"A\" or Name = \"B\") and (CreditLimit > 1 and CreditLimit != \"\")"));
        }

        // ---------------------------------------------------------------- 定数

        [Test]
        public async Task 条件なしと合う行なし()
        {
            var always = await ReadAsync(null);
            Assert.That((always.IsEmpty, always.Where), Is.EqualTo((false, (FilterNode?)null)));
            //本体は「合う行なし」を条件の根だけに渡す
            var never = await ReadAsync(NoRows());
            Assert.That((never.IsEmpty, never.Where), Is.EqualTo((true, (FilterNode?)null)));
        }

        [Test]
        public async Task 数値の列に数値でない値()
        {
            Assert.That((await ReadAsync(Eq("CreditLimit", "abc"))).IsEmpty, Is.True);
            Assert.That(await FilterAsync("CreditLimit", "<>", "abc"), Is.EqualTo("CreditLimit != \"\""));
            var e = Assert.ThrowsAsync<KintoneException>(() => FilterAsync("CreditLimit", "<", "abc"))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.InvalidRequest));
            //空になりえない列の <> は定数
            var read = await ReadAsync(Ne("$id", "abc"));
            Assert.That((read.IsEmpty, read.Where), Is.EqualTo((false, (FilterNode?)null)));
        }

        // ---------------------------------------------------------------- 部分一致

        [Test]
        public async Task 部分一致は文字をそのまま書く()
        {
            Assert.That(await FilterAsync(Contains("Name", "abc")), Is.EqualTo("Name like \"abc\""));
            //% と _ は文字のまま (本体は文字そのものを渡す)。引用符は前置する
            Assert.That(await FilterAsync(Contains("Name", "5%_\"x\"")), Is.EqualTo("Name like \"5%_\\\"x\\\"\""));
            Assert.That(await FilterAsync(Contains("Note", "a")), Is.EqualTo("Note like \"a\""));
            Assert.That(await FilterAsync(Contains("Body", "a")), Is.EqualTo("Body like \"a\""));
        }

        [Test]
        public async Task 部分一致の否定は空の行を含めない()
        {
            Assert.That(await FilterAsync(Contains("Name", "a", not: true)), Is.EqualTo("(Name not like \"a\" and Name != \"\")"));
            Assert.That(await FilterAsync(Contains("Note", "a", not: true)), Is.EqualTo("(Note not like \"a\" and Note is not empty)"));
            //リッチエディターは空かどうかを書けないので「含まない」は書けない
            Assert.ThrowsAsync<KintoneException>(() => FilterAsync(Contains("Body", "a", not: true)));
        }

        [TestCase("CreditLimit", "1")]
        [TestCase("Rank", "A")]
        public void 部分一致にできない列は拒否(string column, string text)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => FilterAsync(Contains(column, text)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        // ---------------------------------------------------------------- in / not in

        [Test]
        public async Task inとnotin()
        {
            Assert.That(await FilterAsync(In("Name", "A", "B")), Is.EqualTo("Name = \"A\" or Name = \"B\""));
            Assert.That(await FilterAsync(In("Rank", "A")), Is.EqualTo("Rank in (\"A\")"));
            Assert.That(await FilterAsync(NotIn("CreditLimit", 1, 2)),
                Is.EqualTo("(CreditLimit != 1 and CreditLimit != \"\") and (CreditLimit != 2 and CreditLimit != \"\")"));
        }

        [Test]
        public void 値の無いinは拒否()
        {
            //本体は値の無い in を渡さない (定数に畳む)。来たら条件を落とさずに断る
            Assert.That(Assert.ThrowsAsync<KintoneException>(() => FilterAsync(In("Name")))!.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
            Assert.That(Assert.ThrowsAsync<KintoneException>(() => FilterAsync(NotIn("Name")))!.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        // ---------------------------------------------------------------- 値の書き方

        [TestCase("a\"b\\c", "\"a\\\"b\\\\c\"")]
        [TestCase("顧客 名", "\"顧客 名\"")]
        [TestCase("", "\"\"")]
        public async Task 文字の値は引用符と逆斜線を前置する(string value, string literal)
            => Assert.That(await FilterAsync("Name", "=", value), Is.EqualTo("Name = " + literal));

        [Test]
        public void 文字で突き合わせる所は数値の書き方と同じ文字だけ数値の列に当てる()
        {
            var column = _definitions["Customer"].FindColumn("CreditLimit")!;
            Assert.That(KintoneQuery.LiteralFor(column, "12", true), Is.EqualTo("12"));
            Assert.That(KintoneQuery.LiteralFor(column, "012", true), Is.Null);
            Assert.That(KintoneQuery.LiteralFor(column, "12.0", true), Is.Null);
            Assert.That(KintoneQuery.LiteralFor(column, 12.0m, true), Is.EqualTo("12"));
            //条件の値は数値として読む
            Assert.That(KintoneQuery.LiteralFor(column, "012"), Is.EqualTo("12"));
        }

        [Test]
        public async Task 数値の値は引用符を付けず末尾の0を落とす()
        {
            Assert.That(await FilterAsync("CreditLimit", "=", 1.50m), Is.EqualTo("CreditLimit = 1.5"));
            Assert.That(await FilterAsync("CreditLimit", "=", 100.000m), Is.EqualTo("CreditLimit = 100"));
            Assert.That(await FilterAsync("CreditLimit", "=", -3L), Is.EqualTo("CreditLimit = -3"));
            Assert.That(await FilterAsync("CreditLimit", "=", "12.0"), Is.EqualTo("CreditLimit = 12"));
            Assert.That(await FilterAsync("IsActive", "=", true), Is.EqualTo("IsActive = 1"));
            Assert.That(await FilterAsync("IsActive", "=", false), Is.EqualTo("IsActive = 0"));
        }

        [Test]
        public void 値を書く関数()
        {
            Assert.That(KintoneQuery.FormatTime(new TimeOnly(23, 59, 59)), Is.EqualTo("23:59"));
            Assert.That(KintoneQuery.FormatDateTime(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)), Is.EqualTo("2026-01-02T03:04:05Z"));
            var local = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
            Assert.That(KintoneQuery.FormatDateTime(local), Is.EqualTo(local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")));
            Assert.That(KintoneQuery.KeyText(5.0m), Is.EqualTo("5"));
            Assert.That(KintoneQuery.KeyText(5), Is.EqualTo("5"));
            Assert.That(KintoneQuery.KeyText("5"), Is.EqualTo("5"));
            Assert.That(Assert.Throws<KintoneException>(() => KintoneQuery.ToDecimal(double.NaN))!.Kind, Is.EqualTo(KintoneErrorKind.InvalidRequest));
        }

        [Test]
        public async Task 日付の列の値()
        {
            Assert.That(await FilterAsync("StartDate", "=", new DateTime(2026, 4, 1, 0, 0, 0)), Is.EqualTo("StartDate = \"2026-04-01\""));
            //時刻の入った日時はその日の 0:00 と等しくない
            Assert.That((await ReadAsync(Eq("StartDate", new DateTime(2026, 4, 1, 23, 0, 0)))).IsEmpty, Is.True);
            Assert.That(await FilterAsync("StartDate", "=", "2026-04-01"), Is.EqualTo("StartDate = \"2026-04-01\""));
            //書式の合わない文字は一致する行が無い
            Assert.That((await ReadAsync(Eq("StartDate", "2026/04/01"))).IsEmpty, Is.True);
            Assert.That(await FilterAsync("OpenTime", "=", TimeSpan.FromMinutes(75)), Is.EqualTo("OpenTime = \"01:15\""));
            Assert.That(await FilterAsync("LastContact", "=", new DateOnly(2026, 4, 1)), Is.EqualTo("LastContact = \"2026-04-01T00:00:00Z\""));
        }

        // ---------------------------------------------------------------- 結合・一覧をまたぐ条件

        //顧客 → 地域 (結合 1) → 国 (結合 2。数と文字の結合)
        static ConnectorSelectQuery SelectWithRegion(ConnectorCondition? where = null, params ConnectorColumnOrder[] orderBy) => new()
        {
            Source = Source("Customer", where,
                Join(1, "Region", "RegionCode", "Code"),
                Join(2, "Country", "CountryId", "$id", fromJoinId: 1, compareAsText: true)),
            Columns = { Col("$id"), Col("Name"), Col("RegionName", 1), Col("CountryName", 2) },
            OrderBy = orderBy.ToList(),
        };

        [Test]
        public async Task 結合は結合先ごとに読む列を持つ()
        {
            var read = await BuildAsync(SelectWithRegion());
            Assert.That(read.SelectColumns, Is.EqualTo(new[] { "$id", "Name", "RegionCode" }));
            Assert.That(read.Joins.Select(e => (e.Table, e.Alias, e.SourceAlias, e.SourceColumn, e.DestinationColumn)), Is.EqualTo(new[]
            {
                ("Region", "1", KintoneQueryBuilder.MainAlias, "RegionCode", "Code"),
                ("Country", "2", "1", "CountryId", "$id"),
            }));
            Assert.That(read.Joins[0].SelectColumns, Is.EqualTo(new[] { "Code", "RegionName", "CountryId" }));
            Assert.That(read.Joins[1].SelectColumns, Is.EqualTo(new[] { "$id", "CountryName" }));
            Assert.That(read.Columns.Select(e => (e.Alias, e.Column)), Is.EqualTo(new[] { ("", "$id"), ("", "Name"), ("1", "RegionName"), ("2", "CountryName") }));
        }

        [Test]
        public async Task 結合先の列の条件は値を集める条件になりクエリは実行時に作る()
        {
            var read = await BuildAsync(SelectWithRegion(And(Eq("CountryName", "日本", joinId: 2), Eq("Name", "A"))));
            Assert.That(Filter(read), Is.Null);
            Assert.That(KintoneQuery.HasInSet(read.Where!), Is.True);
            var and = (AndNode)read.Where!;
            var region = (InSetNode)and.Children[0];
            Assert.That((region.Column, region.Source.Table, region.Source.Column), Is.EqualTo(("RegionCode", "Region", "Code")));
            var country = (InSetNode)region.Source.Filter;
            Assert.That((country.Column, country.Source.Table, country.Source.Column), Is.EqualTo(("CountryId", "Country", "$id")));
            Assert.That(and.Children[1], Is.InstanceOf<TermNode>());
        }

        [Test]
        public async Task 結合先の列のどの行とも等しくならない値は結合先の空でない行を集める()
        {
            var read = await BuildAsync(SelectWithRegion(Ne("CountryId", "abc", joinId: 1)));
            //真になる結合先の行 = CountryId が空でない地域。その Code に一致する顧客
            var keys = (InSetNode)read.Where!;
            Assert.That((keys.Column, keys.Source.Table, keys.Source.Column), Is.EqualTo(("RegionCode", "Region", "Code")));
            Assert.That(KintoneQuery.Render(KintoneQuery.Fold(keys.Source.Filter), true), Is.EqualTo("CountryId != \"\""));
            //= は真になる結合先の行が無い (集めると 0 件)
            var equal = await BuildAsync(SelectWithRegion(Eq("CountryId", "abc", joinId: 1)));
            Assert.That(KintoneQuery.Fold(((InSetNode)equal.Where!).Source.Filter), Is.EqualTo(new ConstNode(false)));
        }

        [Test]
        public async Task 結合先の列で並べるときはその列も読む()
        {
            var read = await BuildAsync(SelectWithRegion(null, Asc("RegionName", 1)));
            Assert.That(read.HasJoinedOrder, Is.True);
            Assert.That(read.OrderBy, Is.Empty);
            Assert.That(read.Order, Is.EqualTo(new[] { new KintoneOrder("1", "RegionName", false) }));
        }

        [Test]
        public async Task 一覧をまたぐ条件は子の表から値を集める()
        {
            var read = await ReadAsync(Exists("Order", And(Outer("CustomerCode", "Code"), Eq("OrderNo", "S-1"))));
            Assert.That(Filter(read), Is.Null);
            var keys = (InSetNode)read.Where!;
            Assert.That((keys.Column, keys.Source.Table, keys.Source.Column), Is.EqualTo(("Code", "Order", "CustomerCode")));

            var not = await ReadAsync(Exists("Order", Outer("CustomerCode", "Code"), not: true));
            Assert.That(((NotNode)not.Where!).Child, Is.InstanceOf<InSetNode>());
        }

        static ConnectorCondition BadExists(string kind) => kind switch
        {
            //親への結び付きが無い
            "NoLink" => Exists("Order", Eq("OrderNo", "S-1")),
            "NoCondition" => Exists("Order", null),
            //結び付きが or の中
            "LinkInOr" => Exists("Order", Or(Outer("CustomerCode", "Code"), Eq("OrderNo", "S-1"))),
            //結び付きが = でない
            "LinkNotEqual" => Exists("Order", Outer("CustomerCode", "Code", ConnectorComparison.NotEqual)),
            //結び付きの列が 2 つ
            "TwoLinks" => Exists("Order", And(Outer("CustomerCode", "Code"), Outer("OrderNo", "Name"))),
            //結び付きが結合先の列
            "LinkThroughJoin" => new ConnectorExistsCondition
            {
                Source = Source("Order", new ConnectorOuterColumnCondition { Column = Col("Code", 1), Comparison = ConnectorComparison.Equal, OuterColumn = Col("Code") },
                    Join(1, "Customer", "CustomerCode", "Code")),
            },
            _ => throw new ArgumentException(kind),
        };

        [TestCase("NoLink")]
        [TestCase("NoCondition")]
        [TestCase("LinkInOr")]
        [TestCase("LinkNotEqual")]
        [TestCase("TwoLinks")]
        [TestCase("LinkThroughJoin")]
        public void 値を集める形にできない一覧をまたぐ条件は拒否(string kind)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => FilterAsync(BadExists(kind)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        // ---------------------------------------------------------------- 拒否する形

        static ConnectorSelectQuery BadSelect(string kind) => kind switch
        {
            //結合の元が、先に並んだ結合でも主表でもない
            "JoinFromUnknown" => new() { Source = Source("Customer", null, Join(2, "Country", "CountryId", "$id", fromJoinId: 1)), Columns = { Col("$id") } },
            //同じ番号の結合が 2 つ
            "JoinDuplicated" => new() { Source = Source("Customer", null, Join(1, "Region", "RegionCode", "Code"), Join(1, "Region", "RegionCode", "Code")), Columns = { Col("$id") } },
            //問い合わせに無い結合の列
            "ColumnOfUnknownJoin" => new() { Source = Source("Customer"), Columns = { Col("RegionName", 1) } },
            "ConditionOfUnknownJoin" => new() { Source = Source("Customer", Eq("RegionName", "A", joinId: 1)), Columns = { Col("$id") } },
            "OrderOfUnknownJoin" => new() { Source = Source("Customer"), Columns = { Col("$id") }, OrderBy = { Asc("RegionName", 1) } },
            //外側の列との比較が、一覧をまたぐ条件の外にある
            "OuterColumnAtTop" => Select("Customer", CustomerColumns, Outer("Name", "Code")),
            _ => throw new ArgumentException(kind),
        };

        [TestCase("JoinFromUnknown")]
        [TestCase("JoinDuplicated")]
        [TestCase("ColumnOfUnknownJoin")]
        [TestCase("ConditionOfUnknownJoin")]
        [TestCase("OrderOfUnknownJoin")]
        [TestCase("OuterColumnAtTop")]
        public void 読み替えられない形の読み出しは拒否(string kind)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => BuildAsync(BadSelect(kind)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        //添付 (FILE)・テーブル (SUBTABLE) の列は並び・集計に使えない (値は JSON の文字。kintone 任せにもメモリでの比較にもしない)
        [TestCase("Customer", "Attachments", false)]
        [TestCase("Order", "Lines", false)]
        [TestCase("Order", "Attachments", true)]
        public void 添付とテーブルの列の並びはNotSupported(string table, string column, bool joined)
        {
            var query = joined
                ? new ConnectorSelectQuery { Source = Source(table, null, Join(1, "Customer", "CustomerCode", "Code")), Columns = { Col("$id") }, OrderBy = { Asc(column, 1) } }
                : Select(table, new[] { "$id" }, orderBy: new[] { Desc(column) });
            var e = Assert.ThrowsAsync<KintoneException>(() => BuildAsync(query))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
            Assert.That(e.Message, Does.Contain($"'{column}'"));
        }

        static ConnectorAggregateQuery BadAggregateColumn(string kind) => kind switch
        {
            "GroupAttachments" => new() { Source = Source("Customer"), Groups = { Group("Attachments") }, Measures = { Count() } },
            "GroupLines" => new() { Source = Source("Order"), Groups = { Group("Lines") }, Measures = { Count() } },
            "CountDistinctAttachments" => new() { Source = Source("Customer"), Measures = { Measure(AggregateFunction.CountDistinct, "Attachments") } },
            "MinAttachments" => new() { Source = Source("Customer"), Measures = { Measure(AggregateFunction.Min, "Attachments") } },
            "MaxLines" => new() { Source = Source("Order"), Measures = { Measure(AggregateFunction.Max, "Lines") } },
            "GroupJoinedAttachments" => new() { Source = Source("Order", null, Join(1, "Customer", "CustomerCode", "Code")), Groups = { Group("Attachments", 1) }, Measures = { Count() } },
            "DisplayAttachments" => new() { Source = Source("Customer"), Groups = { Group("Rank", display: Col("Attachments")) }, Measures = { Count() } },
            _ => throw new ArgumentException(kind),
        };

        [TestCase("GroupAttachments", "Attachments")]
        [TestCase("GroupLines", "Lines")]
        [TestCase("CountDistinctAttachments", "Attachments")]
        [TestCase("MinAttachments", "Attachments")]
        [TestCase("MaxLines", "Lines")]
        [TestCase("GroupJoinedAttachments", "Attachments")]
        [TestCase("DisplayAttachments", "Attachments")]
        public void 添付とテーブルの列の集計はNotSupported(string kind, string column)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => BuildAsync(BadAggregateColumn(kind)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
            Assert.That(e.Message, Does.Contain($"'{column}'"));
        }

        static ConnectorAggregateQuery BadAggregate(string kind)
        {
            var query = new ConnectorAggregateQuery { Source = Source("Customer"), Groups = { Group("Rank") }, Measures = { Count() } };
            switch (kind)
            {
                //絞り込み・並びが指す集計値・軸が無い
                case "HavingOutOfRange": query.Having.Add(new ConnectorAggregateHaving { MeasureIndex = 1, Comparison = ConnectorComparison.GreaterThan, Value = 0 }); break;
                case "MeasureOrderOutOfRange": query.OrderBy.Add(new ConnectorMeasureOrder { MeasureIndex = 1 }); break;
                case "GroupOrderOutOfRange": query.OrderBy.Add(new ConnectorGroupValueOrder { GroupIndex = 1 }); break;
                case "DisplayOrderOutOfRange": query.OrderBy.Add(new ConnectorGroupDisplayOrder { GroupIndex = -1 }); break;
                //年度の開始月が月でない
                case "FiscalMonth": query.Groups.Add(new ConnectorAggregateGroup { Column = Col("StartDate"), Bucket = DateBucket.Year, FiscalYearStartMonth = 13 }); break;
                //行を選ぶ集計の入れ子・別の表
                case "NestedWithin":
                    query.WithinGroupsOf = new() { Source = Source("Customer"), Groups = { Group("Rank") }, Measures = { Count() } };
                    query.WithinGroupsOf.WithinGroupsOf = new() { Source = Source("Customer"), Groups = { Group("Rank") }, Measures = { Count() } };
                    break;
                case "WithinOfAnotherTable":
                    query.WithinGroupsOf = new() { Source = Source("Order"), Groups = { Group("OrderNo") }, Measures = { Count() } };
                    break;
                default: throw new ArgumentException(kind);
            }
            return query;
        }

        [TestCase("HavingOutOfRange")]
        [TestCase("MeasureOrderOutOfRange")]
        [TestCase("GroupOrderOutOfRange")]
        [TestCase("DisplayOrderOutOfRange")]
        [TestCase("FiscalMonth")]
        [TestCase("NestedWithin")]
        [TestCase("WithinOfAnotherTable")]
        public void 読み替えられない形の集計は拒否(string kind)
        {
            var e = Assert.ThrowsAsync<KintoneException>(() => BuildAsync(BadAggregate(kind)))!;
            Assert.That(e.Kind, Is.EqualTo(KintoneErrorKind.NotSupported));
        }

        [Test]
        public void 定義に無い表と列はエラー()
        {
            var noField = Assert.ThrowsAsync<KintoneException>(() => FilterAsync("Missing", "=", "A"))!;
            Assert.That(noField.Message, Does.Contain("has no field 'Missing'"));
            //列にしない種類のフィールド (スペースなど) は読む列に指定できない
            Assert.ThrowsAsync<KintoneException>(() => BuildAsync(Select("Customer", new[] { "Spacer" })));
            Assert.That(Assert.ThrowsAsync<KintoneException>(() => BuildAsync(Select("Missing", new[] { "$id" })))!.Kind, Is.EqualTo(KintoneErrorKind.NotFound));
        }

        // ---------------------------------------------------------------- 集計の形

        [Test]
        public async Task 集計は軸と表示名と集計値と結合で読む列()
        {
            var plan = await BuildAsync(new ConnectorAggregateQuery
            {
                Source = Source("Order", Eq("OrderNo", "S-1"), Join(1, "Customer", "CustomerCode", "Code")),
                Groups =
                {
                    new ConnectorAggregateGroup { Column = Col("CustomerCode"), DisplayColumn = Col("Name", 1) },
                    new ConnectorAggregateGroup { Column = Col("StartDate", 1), Bucket = DateBucket.Quarter, FiscalYearStartMonth = 4, UtcOffsetMinutes = 540 },
                },
                Measures = { Count(), Measure(AggregateFunction.Sum, "CreditLimit", 1) },
                Limit = 5,
            });
            Assert.That(plan.Table, Is.EqualTo("Order"));
            Assert.That(plan.Groups, Is.EqualTo(new[]
            {
                new AggregateColumn("", "CustomerCode"),
                new AggregateColumn("1", "StartDate", new DateBucketSpec(DateBucket.Quarter, 540, 3)),
            }));
            Assert.That(plan.Displays, Is.EqualTo(new AggregateColumn?[] { new AggregateColumn("1", "Name"), null }));
            Assert.That(plan.Measures, Is.EqualTo(new[]
            {
                new KintoneMeasure(AggregateFunction.Count, null),
                new KintoneMeasure(AggregateFunction.Sum, new AggregateColumn("1", "CreditLimit")),
            }));
            Assert.That(plan.Joins.Single().SelectColumns, Is.EquivalentTo(new[] { "Code", "Name", "StartDate", "CreditLimit" }));
            Assert.That(KintoneQuery.Render(plan.Where!, true), Is.EqualTo("OrderNo = \"S-1\""));
            Assert.That(plan.Limit, Is.EqualTo(5));
        }

        // ---------------------------------------------------------------- 日付の軸の丸め

        [TestCase("2026-03-31", DateBucket.Year, 0, 3, "2025-04-01")]
        [TestCase("2026-03-31", DateBucket.Quarter, 0, 3, "2026-01-01")]
        [TestCase("2026-04-01", DateBucket.Year, 0, 3, "2026-04-01")]
        [TestCase("2026-12-31", DateBucket.Year, 0, 0, "2026-01-01")]
        [TestCase("2026-03-31", DateBucket.Month, 0, 0, "2026-03-01")]
        [TestCase("2026-11-22", DateBucket.Week, 0, 0, "2026-11-16")]
        [TestCase("2026-11-16", DateBucket.Week, 0, 0, "2026-11-16")]
        [TestCase("2026-03-31", DateBucket.Day, 0, 0, "2026-03-31")]
        //時差 (UTC-5) を足すと前の日・前の年度
        [TestCase("2026-04-01T02:00:00Z", DateBucket.Day, -300, 0, "2026-03-31")]
        [TestCase("2026-04-01T02:45:00Z", DateBucket.Hour, -300, 0, "2026-03-31T21:00:00")]
        [TestCase("2026-04-01T02:00:00Z", DateBucket.Quarter, -300, 3, "2026-01-01")]
        [TestCase("2026-04-01T02:00:00Z", DateBucket.Year, -300, 3, "2025-04-01")]
        [TestCase("2026-12-31T23:30:00Z", DateBucket.Year, 60, 0, "2027-01-01")]
        //月末の日 (年度の月を引くと日が無い月は月末)
        [TestCase("2026-05-31", DateBucket.Quarter, 0, 3, "2026-04-01")]
        [TestCase("2026-08-31", DateBucket.Quarter, 0, 6, "2026-07-01")]
        [TestCase("2026-03-31", DateBucket.Year, 0, 1, "2026-02-01")]
        public void 日付の軸の丸めの固定値(string value, DateBucket unit, int shiftMinutes, int fiscalMonths, string expected)
        {
            object input = value.Contains('T')
                ? DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal)
                : DateOnly.Parse(value, CultureInfo.InvariantCulture);
            Assert.That(KintoneQueryExecutor.Truncate(input, new DateBucketSpec(unit, shiftMinutes, fiscalMonths)),
                Is.EqualTo(DateTime.Parse(expected, CultureInfo.InvariantCulture)));
        }

        [Test]
        public void 日付の軸の丸めの空と日付でない値()
        {
            Assert.That(KintoneQueryExecutor.Truncate(null, new DateBucketSpec(DateBucket.Month, 0, 0)), Is.Null);
            Assert.That(Assert.Throws<KintoneException>(() => KintoneQueryExecutor.Truncate("2026-01-01", new DateBucketSpec(DateBucket.Month, 0, 0)))!.Kind,
                Is.EqualTo(KintoneErrorKind.NotSupported));
        }
    }
}
