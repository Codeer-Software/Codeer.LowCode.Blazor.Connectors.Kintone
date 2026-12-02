using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness
{
    /// <summary>本体がコネクターに渡す部品 (問い合わせ・条件・書き込み) をテストで組む道具。</summary>
    public static class Parts
    {
        public static ConnectorColumnRef Col(string name, int? joinId = null) => new() { Name = name, JoinId = joinId };

        public static ConnectorColumnValue Value(string column, object? value) => new() { ColumnName = column, Value = value };

        // ---------------------------------------------------------------- 条件

        public static ConnectorCompareCondition Compare(string column, ConnectorComparison comparison, object value, int? joinId = null)
            => new() { Column = Col(column, joinId), Comparison = comparison, Value = value };

        public static ConnectorCompareCondition Eq(string column, object value, int? joinId = null) => Compare(column, ConnectorComparison.Equal, value, joinId);

        public static ConnectorCompareCondition Ne(string column, object value, int? joinId = null) => Compare(column, ConnectorComparison.NotEqual, value, joinId);

        /// <summary>SQL の演算子の書き方で比較を選ぶ (テストの表を読みやすくするため)。</summary>
        public static ConnectorComparison Comparison(string op) => op switch
        {
            "=" => ConnectorComparison.Equal,
            "<>" => ConnectorComparison.NotEqual,
            "<" => ConnectorComparison.LessThan,
            "<=" => ConnectorComparison.LessThanOrEqual,
            ">" => ConnectorComparison.GreaterThan,
            ">=" => ConnectorComparison.GreaterThanOrEqual,
            _ => throw new ArgumentException(op),
        };

        public static ConnectorIsNullCondition IsNull(string column, bool not = false, int? joinId = null) => new() { Column = Col(column, joinId), IsNot = not };

        public static ConnectorInCondition In(string column, params object[] values) => new() { Column = Col(column), Values = values.ToList() };

        public static ConnectorInCondition NotIn(string column, params object[] values) => new() { Column = Col(column), Values = values.ToList(), IsNot = true };

        public static ConnectorContainsCondition Contains(string column, string text, bool not = false, int? joinId = null)
            => new() { Column = Col(column, joinId), Text = text, IsNot = not };

        public static ConnectorAndCondition And(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };

        public static ConnectorOrCondition Or(params ConnectorCondition[] conditions) => new() { Conditions = conditions.ToList() };

        public static ConnectorNoRowsCondition NoRows() => new();

        /// <summary>子の列 = 外側の列 (exists の中の結び付き)。</summary>
        public static ConnectorOuterColumnCondition Outer(string column, string outerColumn, ConnectorComparison comparison = ConnectorComparison.Equal)
            => new() { Column = Col(column), Comparison = comparison, OuterColumn = Col(outerColumn) };

        public static ConnectorExistsCondition Exists(string table, ConnectorCondition? where, bool not = false)
            => new() { Source = Source(table, where), IsNot = not };

        // ---------------------------------------------------------------- 行の集合・読み出し

        public static ConnectorRowSource Source(string table, ConnectorCondition? where = null, params ConnectorJoin[] joins)
            => new() { TableName = table, Where = where, Joins = joins.ToList() };

        public static ConnectorJoin Join(int id, string table, string fromColumn, string toColumn, int? fromJoinId = null, bool compareAsText = false)
            => new() { JoinId = id, TableName = table, FromColumn = Col(fromColumn, fromJoinId), ToColumnName = toColumn, CompareAsText = compareAsText };

        public static ConnectorColumnOrder Asc(string column, int? joinId = null) => new() { Column = Col(column, joinId) };

        public static ConnectorColumnOrder Desc(string column, int? joinId = null) => new() { Column = Col(column, joinId), IsDescending = true };

        /// <summary>読み出し。columns は主表の列の名前。</summary>
        public static ConnectorSelectQuery Select(string table, IEnumerable<string> columns, ConnectorCondition? where = null,
            IEnumerable<ConnectorColumnOrder>? orderBy = null, int? limit = null, int offset = 0, bool includeTotalCount = false)
            => new()
            {
                Source = Source(table, where),
                Columns = columns.Select(e => Col(e)).ToList(),
                OrderBy = orderBy?.ToList() ?? new(),
                Limit = limit,
                Offset = offset,
                IncludeTotalCount = includeTotalCount,
            };

        // ---------------------------------------------------------------- 集計

        public static ConnectorAggregateGroup Group(string column, int? joinId = null, DateBucket? bucket = null, ConnectorColumnRef? display = null)
            => new() { Column = Col(column, joinId), Bucket = bucket, DisplayColumn = display };

        public static ConnectorAggregateMeasure Measure(AggregateFunction function, string? column = null, int? joinId = null)
            => new() { Function = function, Column = column == null ? null : Col(column, joinId) };

        public static ConnectorAggregateMeasure Count() => Measure(AggregateFunction.Count);

        // ---------------------------------------------------------------- 書き込み

        public static ConnectorInsertCommand Insert(string table, string idColumn, params (string Column, object? Value)[] values)
            => new() { TableName = table, KeyColumnNames = new() { idColumn }, Values = values.Select(e => Value(e.Column, e.Value)).ToList() };

        public static ConnectorUpdateCommand Update(string table, (string Column, object? Value) key, params (string Column, object? Value)[] values)
            => new() { TableName = table, Key = new() { Value(key.Column, key.Value) }, Values = values.Select(e => Value(e.Column, e.Value)).ToList() };

        public static ConnectorDeleteCommand Delete(string table, string keyColumn, object? keyValue)
            => new() { TableName = table, Key = new() { Value(keyColumn, keyValue) } };
    }
}
