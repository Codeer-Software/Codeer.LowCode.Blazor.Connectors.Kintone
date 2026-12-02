using Codeer.LowCode.Blazor.DataIO.Connectors;
using System.Globalization;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Server
{
    /// <summary>
    /// 本体が渡す問い合わせ (ConnectorSelectQuery / ConnectorAggregateQuery) を、読み出し・集計の計画 (<see cref="KintoneRead"/> / <see cref="KintoneAggregate"/>) にする。
    /// kintone には結合・exists・集計が無いので、結合は別読みしてメモリで突き合わせ、exists と結合先の列の条件は値を集めて一致の条件にし、集計はメモリで行う
    /// (実行は <see cref="KintoneQueryExecutor"/>)。扱えない形は <see cref="KintoneException"/> (NotSupported) で断る (条件を落として続けない)。
    /// </summary>
    static class KintoneQueryBuilder
    {
        /// <summary>主表の別名 (結合は番号の文字)。</summary>
        internal const string MainAlias = "";

        /// <summary>問い合わせ 1 つ分の表と結合。exists の中では Parent に外側がある。</summary>
        sealed class Scope
        {
            public Scope? Parent;
            public string Table = string.Empty;
            public KintoneTableDefinition Definition = new();
            public Dictionary<string, KintoneTableDefinition> Aliases = new(StringComparer.Ordinal);
            public List<KintoneJoin> Joins = new();

            public KintoneJoin Join(string alias) => Joins.First(e => e.Alias == alias);
        }

        static KintoneException NotSupported(string what)
            => new($"{what} is not supported for a kintone data source.", KintoneErrorKind.NotSupported);

        static string Alias(int? joinId) => joinId is int id ? id.ToString(CultureInfo.InvariantCulture) : MainAlias;

        static async Task<Scope> CreateScopeAsync(ConnectorRowSource source, Scope? parent, Func<string, Task<KintoneTableDefinition>> getDefinition)
        {
            var scope = new Scope { Parent = parent, Table = source.TableName, Definition = await getDefinition(source.TableName) };
            scope.Aliases[MainAlias] = scope.Definition;
            foreach (var join in source.Joins)
            {
                var alias = Alias(join.JoinId);
                var sourceAlias = Alias(join.FromColumn.JoinId);
                //結合の元は主表か、先に並んだ結合
                if (scope.Aliases.ContainsKey(alias) || !scope.Aliases.TryGetValue(sourceAlias, out var sourceDefinition)) throw NotSupported("This form of a join");
                var definition = await getDefinition(join.TableName);
                CheckColumn(sourceDefinition, join.FromColumn.Name);
                CheckColumn(definition, join.ToColumnName);
                scope.Aliases[alias] = definition;
                //数と文字の結合 (CompareAsText) も、値の文字 (KintoneQuery.KeyText) で突き合わせるので同じ読み方になる
                scope.Joins.Add(new KintoneJoin
                {
                    Table = join.TableName,
                    Alias = alias,
                    SourceAlias = sourceAlias,
                    SourceColumn = join.FromColumn.Name,
                    DestinationColumn = join.ToColumnName,
                    Definition = definition,
                });
            }
            return scope;
        }

        //列の参照 (この問い合わせの主表か結合の表)
        static (string Alias, KintoneColumnDefinition Column) Resolve(Scope scope, ConnectorColumnRef column)
        {
            var alias = Alias(column.JoinId);
            if (!scope.Aliases.TryGetValue(alias, out var definition)) throw NotSupported("A column of a join that is not in the query");
            return (alias, CheckColumn(definition, column.Name));
        }

        static KintoneColumnDefinition CheckColumn(KintoneTableDefinition definition, string column)
            => definition.FindColumn(column) ?? throw new KintoneException($"kintone app '{definition.Name}' has no field '{column}' (or the field type cannot be used as a column).");

        //添付 (FILE)・テーブル (SUBTABLE) の列は値が JSON 配列の文字で、並び・集計に使えない (kintone も並べられない。条件と同じく断る)
        static void CheckComparable(KintoneColumnDefinition column, string what)
        {
            if (column.IsAttachments || column.IsSubtable)
                throw new KintoneException($"kintone field '{column.Name}' ({column.FieldType}) cannot be used in {what} (the value is a JSON array).", KintoneErrorKind.NotSupported);
        }

        // ---------------------------------------------------------------- 読み出し

        /// <summary>読み出しの計画。並びには結合先の列を含められる (メモリで並べる)。</summary>
        internal static async Task<KintoneRead> SelectAsync(ConnectorSelectQuery query, Func<string, Task<KintoneTableDefinition>> getDefinition)
        {
            var scope = await CreateScopeAsync(query.Source, null, getDefinition);
            var read = new KintoneRead
            {
                Table = scope.Table,
                Definition = scope.Definition,
                Limit = query.Limit,
                Offset = query.Limit == null ? 0 : query.Offset,
                IncludeTotalCount = query.IncludeTotalCount,
            };
            read.Joins.AddRange(scope.Joins);
            foreach (var column in query.Columns)
            {
                var (alias, definition) = Resolve(scope, column);
                read.Columns.Add(new KintoneResultColumn(alias, definition.Name));
            }

            //主表から読む列: 結果の列と、結合の元にする列
            foreach (var name in read.Columns.Where(e => e.Alias == MainAlias).Select(e => e.Column)
                .Concat(scope.Joins.Where(e => e.SourceAlias == MainAlias).Select(e => e.SourceColumn)))
            {
                if (!read.SelectColumns.Contains(name)) read.SelectColumns.Add(name);
            }
            foreach (var join in scope.Joins)
            {
                foreach (var name in new[] { join.DestinationColumn }.Concat(read.Columns.Where(e => e.Alias == join.Alias).Select(e => e.Column))
                    .Concat(scope.Joins.Where(e => e.SourceAlias == join.Alias).Select(e => e.SourceColumn)))
                {
                    join.AddSelectColumn(name);
                }
            }

            (read.Where, read.IsEmpty) = await CreateWhereAsync(query.Source, scope, getDefinition);

            foreach (var order in query.OrderBy)
            {
                var (alias, column) = Resolve(scope, order.Column);
                CheckComparable(column, "a sort order");
                read.Order.Add(new KintoneOrder(alias, column.Name, order.IsDescending));
                //結合先の列の並びは、主表を読んで結合してからメモリで並べるので、その列も読む
                if (alias == MainAlias) read.OrderBy.Add(KintoneQuery.Name(column.Name) + (order.IsDescending ? " desc" : " asc"));
                else scope.Join(alias).AddSelectColumn(column.Name);
            }
            //ページングつきは順序が決まるよう、並びの最後にキーの列を足す
            if (read.Limit != null)
            {
                foreach (var key in scope.Definition.KeyColumns)
                {
                    var name = KintoneQuery.Name(key);
                    if (!read.OrderBy.Any(e => e == name + " asc" || e == name + " desc")) read.OrderBy.Add(name + " asc");
                }
            }
            return read;
        }

        //条件 (畳んだもの)。条件なし・必ず真は (null, false)、必ず偽は (null, true)
        static async Task<(FilterNode? Where, bool IsEmpty)> CreateWhereAsync(ConnectorRowSource source, Scope scope, Func<string, Task<KintoneTableDefinition>> getDefinition)
        {
            if (source.Where == null) return (null, false);
            var node = KintoneQuery.Fold(await ConvertAsync(source.Where, scope, getDefinition));
            if (node is ConstNode constant) return (null, !constant.Value);
            return (node, false);
        }

        // ---------------------------------------------------------------- 条件

        /// <summary>
        /// 結合先の列の比較を、主表の条件 (真になる行・偽になる行) に持ち上げる。
        /// 結合ごとに「結合先の表を条件で読んで結合先の列の値を集め、結合元の列がそのどれかに一致」に置き換える (多段は主表までくり返す)。
        /// missing は結合先の行が無いとき (結合元が空・相手が無い) の比較の値: true (空である) / false (空でない) / null (不明)。
        /// </summary>
        static FilterNode LiftJoined(Scope scope, string alias, FilterNode trueFilter, FilterNode falseFilter, bool? missing)
        {
            while (alias != MainAlias)
            {
                var join = scope.Join(alias);
                var trueKeys = new InSetNode(join.SourceColumn, new KeySource { Table = join.Table, Definition = join.Definition, Filter = trueFilter, Column = join.DestinationColumn });
                var falseKeys = new InSetNode(join.SourceColumn, new KeySource { Table = join.Table, Definition = join.Definition, Filter = falseFilter, Column = join.DestinationColumn });
                //結合先の行が無い行は missing の値になる (not (一致) は結合元が空の行も真。InSetNode)
                trueFilter = missing == true ? new NotNode(falseKeys) : trueKeys;
                falseFilter = missing == false ? new NotNode(trueKeys) : falseKeys;
                alias = join.SourceAlias;
            }
            return new TriNode(trueFilter, falseFilter);
        }

        static FilterNode And(FilterNode a, FilterNode b) => new AndNode(new List<FilterNode> { a, b });

        //値との比較 1 つ。結合先の列なら主表の条件に持ち上げる (結合先の行が無ければ不明 = 合わない)
        static FilterNode Compare(Scope scope, string alias, KintoneColumnDefinition column, TermOperator op, object value)
        {
            var term = KintoneQuery.CreateTerm(column, op, value);
            if (alias == MainAlias) return term;
            return LiftJoined(scope, alias, term, And(KintoneQuery.CreateTerm(column, TermOperator.IsNotNull, null), new NotNode(term)), null);
        }

        static TermOperator ToTermOperator(ConnectorComparison comparison) => comparison switch
        {
            ConnectorComparison.Equal => TermOperator.Equal,
            ConnectorComparison.NotEqual => TermOperator.NotEqual,
            ConnectorComparison.LessThan => TermOperator.Less,
            ConnectorComparison.LessThanOrEqual => TermOperator.LessOrEqual,
            ConnectorComparison.GreaterThan => TermOperator.Greater,
            ConnectorComparison.GreaterThanOrEqual => TermOperator.GreaterOrEqual,
            _ => throw NotSupported($"The comparison '{comparison}'"),
        };

        /// <summary>
        /// 本体の条件の木 → 条件の構文木。本体は否定を葉まで押し下げて渡すので、ここで作る not は葉の IsNot だけ
        /// (否定しても列が空の行は合わない: <see cref="KintoneQuery.Fold"/> と <see cref="KintoneQuery.Render"/> がそう読む)。
        /// </summary>
        static async Task<FilterNode> ConvertAsync(ConnectorCondition condition, Scope scope, Func<string, Task<KintoneTableDefinition>> getDefinition)
        {
            switch (condition)
            {
                case ConnectorNoRowsCondition:
                    return new ConstNode(false);
                case ConnectorAndCondition and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Conditions) children.Add(await ConvertAsync(child, scope, getDefinition));
                        return new AndNode(children);
                    }
                case ConnectorOrCondition or:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in or.Conditions) children.Add(await ConvertAsync(child, scope, getDefinition));
                        return new OrNode(children);
                    }
                case ConnectorCompareCondition compare:
                    {
                        var (alias, column) = Resolve(scope, compare.Column);
                        return Compare(scope, alias, column, ToTermOperator(compare.Comparison), compare.Value);
                    }
                case ConnectorIsNullCondition isNull:
                    {
                        var (alias, column) = Resolve(scope, isNull.Column);
                        var empty = KintoneQuery.CreateTerm(column, TermOperator.IsNull, null);
                        var notEmpty = KintoneQuery.CreateTerm(column, TermOperator.IsNotNull, null);
                        if (alias == MainAlias) return isNull.IsNot ? notEmpty : empty;
                        //結合先の行が無ければ結合先の列は空
                        return isNull.IsNot ? LiftJoined(scope, alias, notEmpty, empty, false) : LiftJoined(scope, alias, empty, notEmpty, true);
                    }
                case ConnectorInCondition inCondition:
                    {
                        var (alias, column) = Resolve(scope, inCondition.Column);
                        var values = inCondition.Values.Select(e => Compare(scope, alias, column, TermOperator.Equal, e)).ToList();
                        if (values.Count == 0) throw NotSupported("A condition of 'in' without values");
                        FilterNode node = values.Count == 1 ? values[0] : new OrNode(values);
                        return inCondition.IsNot ? new NotNode(node) : node;
                    }
                case ConnectorContainsCondition contains:
                    {
                        var (alias, column) = Resolve(scope, contains.Column);
                        var node = Compare(scope, alias, column, TermOperator.Like, contains.Text);
                        return contains.IsNot ? new NotNode(node) : node;
                    }
                case ConnectorOuterColumnCondition outer:
                    {
                        //子の主表の列 = 1 つ外側の主表の列 だけを結び付きとして受け付ける
                        if (scope.Parent == null) throw NotSupported("A condition that refers to the outer table outside a condition across a list");
                        if (outer.Comparison != ConnectorComparison.Equal) throw NotSupported("A condition across a list other than 'child column = parent column'");
                        if (outer.Column.JoinId != null || outer.OuterColumn.JoinId != null) throw NotSupported("A condition across a list that is linked through a joined table");
                        return new CorrelationNode(CheckColumn(scope.Definition, outer.Column.Name).Name, CheckColumn(scope.Parent.Definition, outer.OuterColumn.Name).Name);
                    }
                case ConnectorExistsCondition exists:
                    {
                        //子の表を条件で読んで子の列の値を集め、親の列がそのどれかに一致
                        var child = await CreateScopeAsync(exists.Source, scope, getDefinition);
                        if (exists.Source.Where == null) throw NotSupported("A condition across a list without a link to the parent");
                        var tree = await ConvertAsync(exists.Source.Where, child, getDefinition);
                        CorrelationNode? correlation = null;
                        tree = ExtractCorrelation(tree, ref correlation);
                        if (correlation == null) throw NotSupported("A condition across a list without a link to the parent");
                        var keys = new InSetNode(correlation.OuterColumn, new KeySource { Table = child.Table, Definition = child.Definition, Filter = tree, Column = correlation.InnerColumn });
                        //exists は真か偽 (不明にならない)。親の列が空なら偽 (否定は真。InSetNode の not)
                        FilterNode node = new TriNode(keys, new NotNode(keys));
                        return exists.IsNot ? new NotNode(node) : node;
                    }
                default:
                    throw NotSupported($"The condition '{condition.GetType().Name}'");
            }
        }

        //結び付きは and でつながる位置に 1 つだけ (or の中・否定の中は断る)。取り除いて「真」にする
        static FilterNode ExtractCorrelation(FilterNode node, ref CorrelationNode? found)
        {
            switch (node)
            {
                case CorrelationNode correlation:
                    if (found != null) throw NotSupported("A condition across a list with more than one link column");
                    found = correlation;
                    return new ConstNode(true);
                case AndNode and:
                    {
                        var children = new List<FilterNode>();
                        foreach (var child in and.Children) children.Add(ExtractCorrelation(child, ref found));
                        return new AndNode(children);
                    }
                default:
                    if (HasCorrelation(node)) throw NotSupported("A condition across a list whose link is inside or / not");
                    return node;
            }
        }

        static bool HasCorrelation(FilterNode node) => node switch
        {
            CorrelationNode => true,
            NotNode not => HasCorrelation(not.Child),
            AndNode and => and.Children.Any(HasCorrelation),
            OrNode or => or.Children.Any(HasCorrelation),
            TriNode tri => HasCorrelation(tri.True) || HasCorrelation(tri.False),
            InSetNode inSet => HasCorrelation(inSet.Source.Filter),
            _ => false,
        };

        // ---------------------------------------------------------------- 集計

        /// <summary>
        /// 集計の計画。集計は条件に合う行を読んでメモリで行う (kintone に集計の API は無い)。
        /// 行を選ぶ集計 (WithinGroupsOf) は同じ表の集計 1 段だけ。
        /// </summary>
        internal static Task<KintoneAggregate> AggregateAsync(ConnectorAggregateQuery query, Func<string, Task<KintoneTableDefinition>> getDefinition)
            => AggregateCoreAsync(query, getDefinition, true);

        static async Task<KintoneAggregate> AggregateCoreAsync(ConnectorAggregateQuery query, Func<string, Task<KintoneTableDefinition>> getDefinition, bool allowWithin)
        {
            var scope = await CreateScopeAsync(query.Source, null, getDefinition);
            var plan = new KintoneAggregate
            {
                Table = scope.Table,
                Definition = scope.Definition,
                Having = query.Having,
                OrderBy = query.OrderBy,
                Limit = query.Limit,
            };
            plan.Joins.AddRange(scope.Joins);

            AggregateColumn Column(ConnectorColumnRef reference, DateBucketSpec? bucket = null)
            {
                var (alias, column) = Resolve(scope, reference);
                CheckComparable(column, "an aggregation");
                return new AggregateColumn(alias, column.Name, bucket);
            }

            foreach (var group in query.Groups)
            {
                plan.Groups.Add(Column(group.Column, CreateBucket(group)));
                plan.Displays.Add(group.DisplayColumn == null ? null : Column(group.DisplayColumn));
            }
            foreach (var measure in query.Measures) plan.Measures.Add(new KintoneMeasure(measure.Function, measure.Column == null ? null : Column(measure.Column)));

            foreach (var having in query.Having)
            {
                if (having.MeasureIndex < 0 || plan.Measures.Count <= having.MeasureIndex) throw NotSupported("This form of aggregation (the measure of a filter is out of range)");
            }
            foreach (var order in query.OrderBy)
            {
                var (index, count) = order switch
                {
                    ConnectorMeasureOrder e => (e.MeasureIndex, plan.Measures.Count),
                    ConnectorGroupValueOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupDisplayOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupEmptyLastOrder e => (e.GroupIndex, plan.Groups.Count),
                    ConnectorGroupListOrder e => (e.GroupIndex, plan.Groups.Count),
                    _ => throw NotSupported($"The sort order '{order.GetType().Name}' of an aggregation"),
                };
                if (index < 0 || count <= index) throw NotSupported("This form of aggregation (the target of a sort order is out of range)");
            }

            if (query.WithinGroupsOf != null)
            {
                if (!allowWithin || query.WithinGroupsOf.WithinGroupsOf != null) throw NotSupported("Nested aggregation within the groups of another aggregation");
                if (query.WithinGroupsOf.Source.TableName != query.Source.TableName) throw NotSupported("Aggregation within the groups of another table");
                plan.Within = await AggregateCoreAsync(query.WithinGroupsOf, getDefinition, false);
                //選ぶ側の軸の列は、集計する側の行 (同じ番号の結合) から読む
                foreach (var group in query.WithinGroupsOf.Groups) Column(group.Column);
            }

            //結合で読む列: 結合先の列・この結合の列を使う項目・この結合を元にする結合の元の列
            var columns = UsedColumns(plan).ToList();
            foreach (var join in plan.Joins)
            {
                join.AddSelectColumn(join.DestinationColumn);
                foreach (var column in columns.Where(e => e.Alias == join.Alias)) join.AddSelectColumn(column.Column);
                foreach (var child in plan.Joins.Where(e => e.SourceAlias == join.Alias)) join.AddSelectColumn(child.SourceColumn);
            }

            (plan.Where, plan.IsEmpty) = await CreateWhereAsync(query.Source, scope, getDefinition);
            return plan;
        }

        /// <summary>集計が値を読む列 (軸・軸の表示名・集計する値・行を選ぶ集計の軸)。</summary>
        internal static IEnumerable<AggregateColumn> UsedColumns(KintoneAggregate plan)
            => plan.Groups.Concat(plan.Displays.Where(e => e != null).Select(e => e!))
                .Concat(plan.Measures.Where(e => e.Column != null).Select(e => e.Column!))
                .Concat(plan.Within?.Groups ?? Enumerable.Empty<AggregateColumn>());

        static DateBucketSpec? CreateBucket(ConnectorAggregateGroup group)
        {
            if (group.Bucket is not { } bucket) return null;
            if (group.FiscalYearStartMonth is < 1 or > 12) throw NotSupported($"The start month of a fiscal year '{group.FiscalYearStartMonth}'");
            return new DateBucketSpec(bucket, group.UtcOffsetMinutes, group.FiscalYearStartMonth - 1);
        }
    }
}
