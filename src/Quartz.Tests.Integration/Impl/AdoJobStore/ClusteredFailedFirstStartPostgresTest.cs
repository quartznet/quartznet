namespace Quartz.Tests.Integration.Impl.AdoJobStore;

[Category("db-postgres")]
[NonParallelizable]
public sealed class ClusteredFailedFirstStartPostgresTest : ClusteredFailedFirstStartTestBase
{
    public ClusteredFailedFirstStartPostgresTest() : base(TestConstants.PostgresProvider)
    {
    }

    protected override void UseDatabase(IPersistentStoreBuilder store) => store.UsePostgres(Database.ConnectionString);
}
