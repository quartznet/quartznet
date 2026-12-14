namespace Quartz.Tests.Integration.Impl.AdoJobStore;

[Category("db-sqlserver")]
[NonParallelizable]
public sealed class ClusteredFailedFirstStartSqlServerTest : ClusteredFailedFirstStartTestBase
{
    public ClusteredFailedFirstStartSqlServerTest() : base(TestConstants.DefaultSqlServerProvider)
    {
    }

    protected override void UseDatabase(IPersistentStoreBuilder store) => store.UseSqlServer(Database.ConnectionString);
}
