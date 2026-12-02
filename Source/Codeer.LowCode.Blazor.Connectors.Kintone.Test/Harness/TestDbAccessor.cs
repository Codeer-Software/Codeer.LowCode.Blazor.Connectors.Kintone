using Codeer.LowCode.Blazor.DataIO.Connectors;
using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DbAccess;

namespace Codeer.LowCode.Blazor.Connectors.Kintone.Test.Harness
{
    /// <summary>
    /// ModuleDataIO に渡すアクセサ (SQL のデータソースは無く、kintone のデータソースはコネクター)。
    /// DbAccessor の表の定義のキャッシュは static (プロセスで共有) なので、テストごとに違う定義 (同じデータソース名・表名) が混ざらないようにキャッシュを持たない。
    /// </summary>
    public sealed class TestDbAccessor : DbAccessor
    {
        public TestDbAccessor(params IDataSourceConnector[] connectors) : base([]) => Connectors = connectors;

        public override DbTableDefinitionCache? DbTableDefinitionCache => null;
    }
}
