using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Server
{
    /// <summary>読み出しの結果の 1 列 (どの表のどの列か)。</summary>
    record KintoneResultColumn(string Alias, string Column);

    /// <summary>
    /// 結合 1 つ (本体の ConnectorJoin)。kintone では結合できないので、主表を読んだあと値を集めて読み、メモリで突き合わせる。
    /// 別名は結合の番号 (JoinId) の文字。主表は <see cref="KintoneQueryBuilder.MainAlias"/>。
    /// </summary>
    class KintoneJoin
    {
        public string Table { get; init; } = string.Empty;
        public string Alias { get; init; } = string.Empty;
        public string SourceAlias { get; init; } = string.Empty;
        public string SourceColumn { get; init; } = string.Empty;
        public string DestinationColumn { get; init; } = string.Empty;
        public KintoneTableDefinition Definition { get; init; } = new();
        /// <summary>読む列 (結合先の列・結果の列・並びの列・この結合を元にする結合の元の列)。</summary>
        public List<string> SelectColumns { get; } = new();

        internal void AddSelectColumn(string column)
        {
            if (!SelectColumns.Contains(column)) SelectColumns.Add(column);
        }
    }

    /// <summary>並びの 1 項目。</summary>
    record KintoneOrder(string Alias, string Column, bool Descending);

    /// <summary>読み出しの計画。</summary>
    class KintoneRead
    {
        public string Table { get; init; } = string.Empty;
        public KintoneTableDefinition Definition { get; init; } = new();
        /// <summary>読む列 (本体に返す行の値の順)。</summary>
        public List<KintoneResultColumn> Columns { get; } = new();
        public List<KintoneJoin> Joins { get; } = new();
        /// <summary>主表から読むフィールド (空なら全部)。</summary>
        public List<string> SelectColumns { get; } = new();
        /// <summary>
        /// 条件 (畳んだ構文木)。条件なしは null。結合先の列・一覧をまたぐ条件は、別の表を読んで集めた値との一致 (<see cref="InSetNode"/>) になっている。
        /// </summary>
        public FilterNode? Where { get; set; }
        /// <summary>条件が必ず偽。要求を送らずに 0 行を返す。</summary>
        public bool IsEmpty { get; set; }
        /// <summary>kintone のクエリの order by の項目 (列名 asc / desc)。主表の列だけ。ページングつきなら最後にキーの列。</summary>
        public List<string> OrderBy { get; } = new();
        /// <summary>並び (結合先の列を含む。メモリで並べるときに使う)。</summary>
        public List<KintoneOrder> Order { get; } = new();
        /// <summary>結合先の列で並べる (主表の行を全部読んで結合してからメモリで並べる)。</summary>
        public bool HasJoinedOrder => Order.Any(e => e.Alias != KintoneQueryBuilder.MainAlias);
        /// <summary>読む行数 (本体がページングを付けたとき)。null なら全部。</summary>
        public int? Limit { get; init; }
        public int Offset { get; init; }
        /// <summary>条件に合う行の数も返す。</summary>
        public bool IncludeTotalCount { get; init; }
    }

    // ---------------------------------------------------------------- 条件の構文木

    /// <summary>条件の構文木 (クエリの条件 にする前)。</summary>
    abstract record FilterNode;
    record ConstNode(bool Value) : FilterNode;
    record AndNode(List<FilterNode> Children) : FilterNode;
    record OrNode(List<FilterNode> Children) : FilterNode;
    record NotNode(FilterNode Child) : FilterNode;
    enum TermOperator
    {
        Equal,
        NotEqual,
        Less,
        LessOrEqual,
        Greater,
        GreaterOrEqual,
        IsNull,
        IsNotNull,
        Like,
        NotLike,
    }

    /// <summary>
    /// 1 つの比較 (列 演算子 値)。意味は本体の条件のまま: NotEqual・NotLike・大小比較は列が空の行では真にならない。
    /// kintone のクエリにするとき、フィールドの種類に合わせた書き方にする (<see cref="KintoneQuery.Render"/>)。
    /// </summary>
    record TermNode(KintoneColumnDefinition Column, TermOperator Operator, object? Value) : FilterNode;
    /// <summary>
    /// 真になる行の条件と偽になる行の条件を別に持つ比較 (結合先の列の比較・一覧をまたぐ条件・どの行とも等しくならない値との比較)。どちらにも入らない行は「不明」(合わない)。
    /// not の中では False を使う (否定しても、列が空の行は合わないまま)。
    /// </summary>
    record TriNode(FilterNode True, FilterNode False) : FilterNode;
    /// <summary>
    /// 列の値が、別の表を読んで集める値 (<see cref="KeySource"/>) のどれかに一致する。真か偽 (不明にならない): 列が空の行は偽、
    /// その not は列が空の行も真 (結合先・子の行が無い行を拾うのに使う)。
    /// </summary>
    record InSetNode(string Column, KeySource Source) : FilterNode;
    /// <summary>列の値が Values のどれかに一致する (<see cref="InSetNode"/> の値を集めたあと)。列が空の行は偽、not は列が空の行も真。</summary>
    sealed record ValuesNode(KintoneColumnDefinition Definition, List<KeyLiteral> Values) : FilterNode
    {
        public string Column => Definition.Name;

        readonly HashSet<string> _keys = Values.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);

        /// <summary>行の値が一致するか (値の文字 = <see cref="KintoneQuery.KeyText"/> で比べる)。</summary>
        public bool Contains(object? value) => value != null && _keys.Contains(KintoneQuery.KeyText(value));
    }
    /// <summary>一覧をまたぐ条件の結び付き (子の列 = 親の列)。exists の中でだけ現れ、読み替えで取り除く。</summary>
    record CorrelationNode(string InnerColumn, string OuterColumn) : FilterNode;

    /// <summary>集めた値 1 つ (突き合わせの文字と、クエリの条件 のリテラル)。</summary>
    record KeyLiteral(string Key, string Literal);

    /// <summary>別の表を条件で読んで、1 つの列の値を集める (結合先の列の条件・一覧をまたぐ条件)。</summary>
    sealed class KeySource
    {
        public string Table { get; init; } = string.Empty;
        public KintoneTableDefinition Definition { get; init; } = new();
        /// <summary>その表の条件 (畳む前)。</summary>
        public FilterNode Filter { get; init; } = new ConstNode(true);
        /// <summary>集める列。</summary>
        public string Column { get; init; } = string.Empty;
    }

    // ---------------------------------------------------------------- 集計

    /// <summary>集計で使う列。Bucket があれば、日付・日時の列を期間の開始に丸めた値 (日付の軸)。</summary>
    record AggregateColumn(string Alias, string Column, DateBucketSpec? Bucket = null);

    /// <summary>
    /// 日付の丸め。ShiftMinutes は丸める前に足す分 (UTC の日時を利用者の時刻にする)。FiscalMonths は年度の開始月までのずれ (月。Quarter / Year だけ)。
    /// </summary>
    record DateBucketSpec(DateBucket Unit, int ShiftMinutes, int FiscalMonths);

    /// <summary>集計する値。Column が null なら行の数。</summary>
    record KintoneMeasure(AggregateFunction Function, AggregateColumn? Column);

    /// <summary>集計の計画 (本体の ConnectorAggregateQuery)。</summary>
    class KintoneAggregate
    {
        public string Table { get; init; } = string.Empty;
        public KintoneTableDefinition Definition { get; init; } = new();
        public List<KintoneJoin> Joins { get; } = new();
        /// <summary>条件 (畳んだもの)。条件なしは null。</summary>
        public FilterNode? Where { get; set; }
        /// <summary>条件が必ず偽。要求を送らない。</summary>
        public bool IsEmpty { get; set; }
        /// <summary>軸。</summary>
        public List<AggregateColumn> Groups { get; } = new();
        /// <summary>軸の表示名の列 (Groups と同じ数。無い軸は null)。</summary>
        public List<AggregateColumn?> Displays { get; } = new();
        /// <summary>集計する値。</summary>
        public List<KintoneMeasure> Measures { get; } = new();
        /// <summary>集計した値での絞り込み。</summary>
        public List<ConnectorAggregateHaving> Having { get; init; } = new();
        /// <summary>並び (先頭から順に比べる)。</summary>
        public List<ConnectorAggregateOrder> OrderBy { get; init; } = new();
        public int? Limit { get; init; }
        /// <summary>
        /// 行を選ぶ集計 (本体の WithinGroupsOf): この集計 (同じ表) の結果の軸の値の組と一致する行だけを集計する。無ければ null。
        /// その軸の列は、集計する側の行 (同じ番号の結合) から読む。空の値は空の値と一致する。
        /// </summary>
        public KintoneAggregate? Within { get; set; }
    }

    /// <summary>
    /// kintone のクエリの書き方 (値の書式・条件の構文木を畳む・文字にする)。
    /// </summary>
    static class KintoneQuery
    {
        /// <summary>結合先を読むときに 1 回の クエリの条件 に入れる値の数。</summary>
        internal const int JoinBatchSize = 100;

        // ---------------------------------------------------------------- kintone のクエリの書き方

        /// <summary>クエリに書くフィールドコード (そのまま書く)。</summary>
        internal static string Name(string name) => name;

        //値の書式 (条件・キー・書き込みの全部でこの関数を使う)
        const string DateFormat = "yyyy-MM-dd";
        const string TimeFormat = "HH:mm";
        const string DateTimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        internal static string FormatDate(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
        /// <summary>kintone の時刻は分まで。</summary>
        internal static string FormatTime(TimeOnly time) => time.ToString(TimeFormat, CultureInfo.InvariantCulture);
        /// <summary>kintone の日時は UTC の瞬間。種類の無い DateTime は UTC として扱う (DateTimeField の SaveAsUtc)。</summary>
        internal static string FormatDateTime(DateTime dateTime)
            => (dateTime.Kind == DateTimeKind.Local ? dateTime.ToUniversalTime() : dateTime).ToString(DateTimeFormat, CultureInfo.InvariantCulture);

        /// <summary>数値を decimal にする。decimal に入らない値 (桁あふれ・NaN・無限大) は KintoneException。</summary>
        internal static decimal ToDecimal(object value)
        {
            try
            {
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is OverflowException || e is FormatException || e is InvalidCastException)
            {
                throw new KintoneException($"The value '{Convert.ToString(value, CultureInfo.InvariantCulture)}' cannot be used as a kintone number.", KintoneErrorKind.InvalidRequest, e);
            }
        }

        /// <summary>数値の文字 (末尾の 0 を落とす: 1.0 と 1 を同じにする)。</summary>
        internal static string NumberText(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

        /// <summary>クエリの文字の値 ("..."。" と \ は \ を前に付ける)。</summary>
        internal static string StringLiteral(string text) => "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>
        /// 列の種類に合わせたクエリの値。数値の列に数値でない文字を当てるなど、合う行が無いと決まる値は null。
        /// ユーザー・組織の列に kintone の関数の形の文字 (LOGINUSER() など) を当てた値も null (kintone に関数として読ませない。<see cref="IsQueryFunctionText"/>)。
        /// </summary>
        /// <param name="exactNumberText">
        /// 値をそのまま突き合わせる所 (結合・集めた値との一致) で true。数値の列に当てる文字は、数値の文字 (NumberText) と同じ書き方のものだけ通し
        /// ("01" は 1 と一致しない)、日付・時刻の列に当てる値は、列が持てる細かさのもの (日付は 0:00 の日時・時刻は秒の無いもの) だけ通す。
        /// 条件の値 (比較) は false = 数値として読む・日付と時刻は切り捨てる (細かい値の比較は <see cref="CreateTerm"/> が先に読み替える)。
        /// </param>
        internal static string? LiteralFor(KintoneColumnDefinition column, object value, bool exactNumberText = false)
        {
            if (exactNumberText && Coarser(column, value) != null) return null;
            switch (column.Kind)
            {
                case KintoneColumnKind.Number:
                    if (value is string text)
                    {
                        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return null;
                        return exactNumberText && NumberText(number) != text ? null : NumberText(number);
                    }
                    if (value is bool b) return b ? "1" : "0";
                    if (value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal) return NumberText(ToDecimal(value));
                    return null;
                case KintoneColumnKind.Date:
                    return value switch
                    {
                        DateOnly date => StringLiteral(FormatDate(date)),
                        DateTime dateTime => StringLiteral(FormatDate(DateOnly.FromDateTime(dateTime))),
                        string s when DateOnly.TryParseExact(s, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) => StringLiteral(FormatDate(d)),
                        _ => null,
                    };
                case KintoneColumnKind.Time:
                    return value switch
                    {
                        TimeOnly time => StringLiteral(FormatTime(time)),
                        TimeSpan span => StringLiteral(FormatTime(TimeOnly.FromTimeSpan(span))),
                        DateTime dateTime => StringLiteral(FormatTime(TimeOnly.FromDateTime(dateTime))),
                        string s when TimeOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) => StringLiteral(FormatTime(t)),
                        _ => null,
                    };
                case KintoneColumnKind.DateTime:
                    return value switch
                    {
                        DateTime dateTime => StringLiteral(FormatDateTime(dateTime)),
                        DateTimeOffset offset => StringLiteral(FormatDateTime(offset.UtcDateTime)),
                        DateOnly date => StringLiteral(FormatDateTime(date.ToDateTime(TimeOnly.MinValue))),
                        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var o) => StringLiteral(FormatDateTime(o.UtcDateTime)),
                        _ => null,
                    };
                default:
                    {
                        var keyText = KeyText(value);
                        return IsQueryFunctionText(column, keyText) ? null : StringLiteral(keyText);
                    }
            }
        }

        static readonly System.Text.RegularExpressions.Regex QueryFunctionText = new(@"^\s*(LOGINUSER|PRIMARY_ORGANIZATION)\s*\(\s*\)\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// ユーザー・組織の列 (作成者・更新者・ユーザー選択・組織選択・作業者) の条件の値が、kintone のクエリの関数 (LOGINUSER() = API を実行したユーザー・
        /// PRIMARY_ORGANIZATION() = その優先する組織) の形か。そういう値は条件に書かない (合う行なし): 利用者の文字のつもりの値を、kintone が
        /// 連携用のアカウントに読み替えないようにする (コネクターは値を "..." で書くが、kintone が "..." の中を関数として読まないことを実物で確かめていない)。
        /// </summary>
        internal static bool IsQueryFunctionText(KintoneColumnDefinition column, string text)
            => column.FieldType is "CREATOR" or "MODIFIER" or "USER_SELECT" or "ORGANIZATION_SELECT" or "STATUS_ASSIGNEE" && QueryFunctionText.IsMatch(text);

        /// <summary>
        /// 日付・時刻の列が持てない細かさの値 (日付の列に時刻の入った日時・時刻の列に分より細かい時刻) なら、列の細かさに切り捨てた値。そうでなければ null。
        /// </summary>
        internal static object? Coarser(KintoneColumnDefinition column, object? value) => column.Kind switch
        {
            KintoneColumnKind.Date => value is DateTime dateTime && dateTime.TimeOfDay != TimeSpan.Zero ? DateOnly.FromDateTime(dateTime) : null,
            KintoneColumnKind.Time => value switch
            {
                TimeOnly time when time.Ticks % TimeSpan.TicksPerMinute != 0 => new TimeOnly(time.Hour, time.Minute),
                TimeSpan span when TimeSpan.Zero <= span && span < TimeSpan.FromDays(1) && span.Ticks % TimeSpan.TicksPerMinute != 0
                    => new TimeOnly(span.Hours, span.Minutes),
                _ => null,
            },
            _ => null,
        };

        /// <summary>突き合わせ・Id に使う値の文字 (数値は末尾の 0 を落とす: 1.0 と 1 を同じにする)。</summary>
        internal static string KeyText(object value)
        {
            switch (value)
            {
                case decimal d:
                    return NumberText(d);
                case sbyte or byte or short or ushort or int or uint or long or ulong or float or double:
                    return NumberText(ToDecimal(value));
                case DateOnly date:
                    return FormatDate(date);
                case TimeOnly time:
                    return FormatTime(time);
                case DateTime dateTime:
                    return FormatDateTime(dateTime);
                case DateTimeOffset offset:
                    return FormatDateTime(offset.UtcDateTime);
                default:
                    return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
            }
        }

        /// <summary>レコードを読む要求のクエリ (条件 order by ... limit N [offset M])。</summary>
        internal static string BuildQuery(string? filter, IReadOnlyCollection<string> orderBy, int limit, int offset)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(filter)) parts.Add(filter);
            if (orderBy.Count != 0) parts.Add("order by " + string.Join(", ", orderBy));
            parts.Add("limit " + limit.ToString(CultureInfo.InvariantCulture));
            if (offset != 0) parts.Add("offset " + offset.ToString(CultureInfo.InvariantCulture));
            return string.Join(" ", parts);
        }

        /// <summary>
        /// 定数を畳む (and / or / not の中の定数を消す)。positive = 式が真になる条件、false = 式が偽になる条件。
        /// 真の条件と偽の条件を別に持つ比較 (TriNode) は向きに合う方を使う。それらを含まない部分は not をそのまま残す。
        /// </summary>
        internal static FilterNode Fold(FilterNode node, bool positive = true)
        {
            if (!positive && !HasUnknown(node))
            {
                var folded = Fold(node, true);
                return folded is ConstNode c ? new ConstNode(!c.Value) : new NotNode(folded);
            }
            switch (node)
            {
                case TriNode tri:
                    return Fold(positive ? tri.True : tri.False, true);
                case NotNode not:
                    return Fold(not.Child, !positive);
                case AndNode and:
                    //偽になる条件は「どれかが偽」
                    return positive ? FoldAnd(and.Children.Select(e => Fold(e, true))) : FoldOr(and.Children.Select(e => Fold(e, false)));
                case OrNode or:
                    return positive ? FoldOr(or.Children.Select(e => Fold(e, true))) : FoldAnd(or.Children.Select(e => Fold(e, false)));
                default:
                    return node;
            }
        }

        static bool HasUnknown(FilterNode node) => node switch
        {
            TriNode => true,
            NotNode not => HasUnknown(not.Child),
            AndNode and => and.Children.Any(HasUnknown),
            OrNode or => or.Children.Any(HasUnknown),
            _ => false,
        };

        /// <summary>別の表を読んで値を集める条件を含むか。</summary>
        internal static bool HasInSet(FilterNode node) => node switch
        {
            InSetNode => true,
            TriNode tri => HasInSet(tri.True) || HasInSet(tri.False),
            NotNode not => HasInSet(not.Child),
            AndNode and => and.Children.Any(HasInSet),
            OrNode or => or.Children.Any(HasInSet),
            _ => false,
        };

        static FilterNode FoldAnd(IEnumerable<FilterNode> folded)
        {
            var children = new List<FilterNode>();
            foreach (var child in folded)
            {
                if (child is ConstNode c)
                {
                    if (!c.Value) return new ConstNode(false);
                    continue;
                }
                children.Add(child);
            }
            return children.Count == 0 ? new ConstNode(true) : children.Count == 1 ? children[0] : new AndNode(children);
        }

        static FilterNode FoldOr(IEnumerable<FilterNode> folded)
        {
            var children = new List<FilterNode>();
            foreach (var child in folded)
            {
                if (child is ConstNode c)
                {
                    if (c.Value) return new ConstNode(true);
                    continue;
                }
                children.Add(child);
            }
            return children.Count == 0 ? new ConstNode(false) : children.Count == 1 ? children[0] : new OrNode(children);
        }

        /// <summary>集めた値との一致 (<see cref="ValuesNode"/>) を含むか。</summary>
        internal static bool HasValues(FilterNode node) => node switch
        {
            ValuesNode => true,
            NotNode not => HasValues(not.Child),
            AndNode and => and.Children.Any(HasValues),
            OrNode or => or.Children.Any(HasValues),
            _ => false,
        };

        /// <summary>
        /// 1 つの比較を作る。空になりえない列 ($id・レコード番号・作成日時など) の「空か」は定数にする。
        /// 数値の列に数値でない値を当てた比較など、合う行が無いと決まるものも定数にする。
        /// </summary>
        internal static FilterNode CreateTerm(KintoneColumnDefinition column, TermOperator op, object? value)
        {
            if (op == TermOperator.IsNull) return column.IsNeverEmpty ? new ConstNode(false) : new TermNode(column, op, null);
            if (op == TermOperator.IsNotNull) return column.IsNeverEmpty ? new ConstNode(true) : new TermNode(column, op, null);
            if (op is TermOperator.Like or TermOperator.NotLike) return new TermNode(column, op, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
            if (Coarser(column, value) is { } coarse)
            {
                //列が持てない細かさの値との比較 (列の値はその日の 0:00・その分の 0 秒として比べる):
                //= は合う行なし、<> は空でない行、< と <= は「切り捨てた値以下」、> と >= は「切り捨てた値より後」
                return op switch
                {
                    TermOperator.Equal => NeverEqual(column),
                    TermOperator.NotEqual => new NotNode(NeverEqual(column)),
                    TermOperator.Less or TermOperator.LessOrEqual => new TermNode(column, TermOperator.LessOrEqual, coarse),
                    _ => new TermNode(column, TermOperator.Greater, coarse),
                };
            }
            if (LiteralFor(column, value!) == null)
            {
                //列の種類で書けない値: 等しい行は無い。等しくない行は空でない行の全部。大小は比べられない
                return op switch
                {
                    TermOperator.Equal => NeverEqual(column),
                    TermOperator.NotEqual => new NotNode(NeverEqual(column)),
                    _ => throw new KintoneException($"The value '{KeyText(value!)}' cannot be compared with kintone field '{column.Name}'.", KintoneErrorKind.InvalidRequest),
                };
            }
            return new TermNode(column, op, value);
        }

        //どの行とも等しくならない値との「等しい」: 真になる行は無く、偽になるのは空でない行 (空の行は不明。否定の中でも空の行は合わない)
        static FilterNode NeverEqual(KintoneColumnDefinition column) => new TriNode(new ConstNode(false), CreateTerm(column, TermOperator.IsNotNull, null));

        static TermNode Negate(TermNode term) => term with
        {
            Operator = term.Operator switch
            {
                TermOperator.Equal => TermOperator.NotEqual,
                TermOperator.NotEqual => TermOperator.Equal,
                TermOperator.Less => TermOperator.GreaterOrEqual,
                TermOperator.LessOrEqual => TermOperator.Greater,
                TermOperator.Greater => TermOperator.LessOrEqual,
                TermOperator.GreaterOrEqual => TermOperator.Less,
                TermOperator.IsNull => TermOperator.IsNotNull,
                TermOperator.IsNotNull => TermOperator.IsNull,
                TermOperator.Like => TermOperator.NotLike,
                _ => TermOperator.Like,
            },
        };

        /// <summary>
        /// not を比較まで押し下げる (ド・モルガン)。kintone のクエリには not (...) が無いので、
        /// 比較は逆の演算子にし (逆の比較も列が空の行では真にならない)、集めた値との一致は「not (一致)」のまま残す。
        /// 結果の not は「not (集めた値との一致)」だけ。
        /// </summary>
        internal static FilterNode PushNot(FilterNode node, bool negate = false)
        {
            switch (node)
            {
                case ConstNode constant:
                    return negate ? new ConstNode(!constant.Value) : node;
                case TermNode term:
                    return negate ? Negate(term) : node;
                case ValuesNode:
                    return negate ? new NotNode(node) : node;
                case NotNode not:
                    return PushNot(not.Child, !negate);
                case AndNode and:
                    {
                        var children = and.Children.Select(e => PushNot(e, negate)).ToList();
                        return negate ? new OrNode(children) : new AndNode(children);
                    }
                case OrNode or:
                    {
                        var children = or.Children.Select(e => PushNot(e, negate)).ToList();
                        return negate ? new AndNode(children) : new OrNode(children);
                    }
                default:
                    throw new InvalidOperationException();
            }
        }

        /// <summary>
        /// 畳んだ条件 → kintone のクエリの条件。値を集める前の条件 (InSetNode) は書けない。
        /// 集めた値との一致 (<see cref="ValuesNode"/>) は真か偽 (列が空なら偽 = 一致しない) で、その not は列が空の行も真にする。
        /// kintone の != / not in / not like が空の行をどう扱うかに頼らないよう、空の行を含めるか除くかを毎回明示して書く。
        /// </summary>
        internal static string Render(FilterNode node, bool isRoot)
        {
            switch (node)
            {
                case NotNode { Child: ValuesNode values }:
                    return RenderNotValues(values);
                case NotNode not:
                    return Render(PushNot(not), isRoot);
                case AndNode and:
                    {
                        var text = string.Join(" and ", and.Children.Select(e => Render(e, false)));
                        return isRoot ? text : "(" + text + ")";
                    }
                case OrNode or:
                    {
                        var text = string.Join(" or ", or.Children.Select(e => Render(e, false)));
                        return isRoot ? text : "(" + text + ")";
                    }
                case TermNode term:
                    return RenderTerm(term);
                case ValuesNode values:
                    return RenderValues(values);
                default:
                    throw new InvalidOperationException();
            }
        }

        static KintoneException OperatorNotSupported(KintoneColumnDefinition column, string what)
            => new($"kintone field '{column.Name}' ({column.FieldType}) cannot be used in a condition of '{what}' (the kintone query has no operator for it).", KintoneErrorKind.NotSupported);

        //列が空か / 空でないか
        static string RenderEmpty(KintoneColumnDefinition column, bool isEmpty)
        {
            var name = Name(column.Name);
            return column.QueryKind switch
            {
                KintoneQueryKind.Text or KintoneQueryKind.Number or KintoneQueryKind.DateTime => $"{name} {(isEmpty ? "=" : "!=")} \"\"",
                KintoneQueryKind.LongText => $"{name} {(isEmpty ? "is empty" : "is not empty")}",
                KintoneQueryKind.Selection => $"{name} {(isEmpty ? "in" : "not in")} (\"\")",
                _ => throw OperatorNotSupported(column, isEmpty ? "is empty" : "is not empty"),
            };
        }

        static string RenderTerm(TermNode term)
        {
            var column = term.Column;
            var name = Name(column.Name);
            var kind = column.QueryKind;
            var canBeEmpty = !column.IsNeverEmpty;
            switch (term.Operator)
            {
                case TermOperator.IsNull:
                    return RenderEmpty(column, true);
                case TermOperator.IsNotNull:
                    return RenderEmpty(column, false);
                case TermOperator.Like:
                    if (kind is not (KintoneQueryKind.Text or KintoneQueryKind.LongText or KintoneQueryKind.RichText)) throw OperatorNotSupported(column, "contains");
                    return $"{name} like {StringLiteral((string)term.Value!)}";
                case TermOperator.NotLike:
                    //空の行では真にならない。リッチエディターは空かどうかを書けない
                    if (kind is not (KintoneQueryKind.Text or KintoneQueryKind.LongText)) throw OperatorNotSupported(column, "does not contain");
                    return $"({name} not like {StringLiteral((string)term.Value!)} and {RenderEmpty(column, false)})";
            }

            var literal = LiteralFor(column, term.Value!) ?? throw new InvalidOperationException();
            switch (term.Operator)
            {
                case TermOperator.Equal:
                    if (kind == KintoneQueryKind.Selection) return $"{name} in ({literal})";
                    if (kind is KintoneQueryKind.Text or KintoneQueryKind.Number or KintoneQueryKind.DateTime) return $"{name} = {literal}";
                    throw OperatorNotSupported(column, "=");
                case TermOperator.NotEqual:
                    //空の行では真にならない
                    if (kind == KintoneQueryKind.Selection) return canBeEmpty ? $"{name} not in ({literal}, \"\")" : $"{name} not in ({literal})";
                    if (kind is KintoneQueryKind.Text or KintoneQueryKind.Number or KintoneQueryKind.DateTime)
                        return canBeEmpty ? $"({name} != {literal} and {RenderEmpty(column, false)})" : $"{name} != {literal}";
                    throw OperatorNotSupported(column, "<>");
                default:
                    {
                        if (kind is not (KintoneQueryKind.Number or KintoneQueryKind.DateTime)) throw OperatorNotSupported(column, "< / <= / > / >=");
                        var op = term.Operator switch
                        {
                            TermOperator.Less => "<",
                            TermOperator.LessOrEqual => "<=",
                            TermOperator.Greater => ">",
                            _ => ">=",
                        };
                        //空の行では真にならない
                        return canBeEmpty ? $"({name} {op} {literal} and {RenderEmpty(column, false)})" : $"{name} {op} {literal}";
                    }
            }
        }

        //集めた値のどれかに一致 (列が空の行は一致しない)
        static string RenderValues(ValuesNode values)
        {
            var column = values.Definition;
            var name = Name(column.Name);
            var literals = values.Values.Select(e => e.Literal).ToList();
            switch (column.QueryKind)
            {
                case KintoneQueryKind.Text:
                case KintoneQueryKind.Number:
                case KintoneQueryKind.Selection:
                    return $"{name} in ({string.Join(", ", literals)})";
                case KintoneQueryKind.DateTime:
                    return literals.Count == 1 ? $"{name} = {literals[0]}" : "(" + string.Join(" or ", literals.Select(e => $"{name} = {e}")) + ")";
                default:
                    throw OperatorNotSupported(column, "in");
            }
        }

        //集めた値のどれにも一致しない (列が空の行も真)
        static string RenderNotValues(ValuesNode values)
        {
            var column = values.Definition;
            var name = Name(column.Name);
            var literals = values.Values.Select(e => e.Literal).ToList();
            string text;
            switch (column.QueryKind)
            {
                case KintoneQueryKind.Text:
                case KintoneQueryKind.Number:
                case KintoneQueryKind.Selection:
                    text = $"{name} not in ({string.Join(", ", literals)})";
                    break;
                case KintoneQueryKind.DateTime:
                    text = literals.Count == 1 ? $"{name} != {literals[0]}" : "(" + string.Join(" and ", literals.Select(e => $"{name} != {e}")) + ")";
                    break;
                default:
                    throw OperatorNotSupported(column, "not in");
            }
            return column.IsNeverEmpty ? text : $"({RenderEmpty(column, true)} or {text})";
        }
    }
}
