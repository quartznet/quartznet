using System.Data.Common;

using Microsoft.Extensions.Hosting;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/database.md.
/// </summary>
public static class DatabaseSamples
{
    #region sample_extend_database_delegate

    public sealed class AcmeDatabaseDelegate : StdAdoDelegate
    {
        protected override string SchemaResourceName => "MyCompany.Quartz.acme.sql";

        protected override SqlRowLimit GetRowLimit(int count)
        {
            return SqlRowLimit.AtStatementEnd("LIMIT", count);
        }
    }

    #endregion

    public static void Register(
        IHostApplicationBuilder builder,
        DbProviderFactory factory,
        string connectionString,
        DbMetadata metadata)
    {
        #region sample_extend_database_register

        // Program.cs
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseDriverDelegate<AcmeDatabaseDelegate>(); // before the database
            store.UseGenericDatabase(factory, connectionString, metadata);
        }));

        #endregion
    }

    public sealed class LimitOffsetDelegate : StdAdoDelegate
    {
        #region sample_extend_database_paging

        protected override string ApplyPaging(string sql, bool takeLimited)
        {
            string limit = takeLimited ? "@" + AdoConstants.ParameterPageTake : "-1";
            return $"{sql} LIMIT {limit} OFFSET @{AdoConstants.ParameterPageSkip}";
        }

        protected override void AddPagingParameters(
            DbCommand cmd,
            int skip,
            int take,
            bool takeLimited)
        {
            // in the order in which the SQL names them
            if (takeLimited)
            {
                AddCommandParameter(cmd, AdoConstants.ParameterPageTake, take);
            }

            AddCommandParameter(cmd, AdoConstants.ParameterPageSkip, skip);
        }

        #endregion

        #region sample_extend_database_booleans

        public override object GetDbBooleanValue(bool booleanValue)
        {
            return booleanValue ? 1 : 0;
        }

        public override bool GetBooleanFromDbValue(object columnValue)
        {
            return Convert.ToInt32(columnValue) == 1;
        }

        #endregion
    }
}
