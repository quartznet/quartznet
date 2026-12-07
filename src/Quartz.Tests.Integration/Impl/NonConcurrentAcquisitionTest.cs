#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

using FakeItEasy;

using Microsoft.Data.Sqlite;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Simpl;
using Quartz.Spi;
using Quartz.Util;

namespace Quartz.Tests.Integration.Impl;

/// <summary>
/// Acquisition takes one trigger per non-concurrent job into a batch, however the job says it is
/// non-concurrent (#4545).
/// </summary>
/// <remarks>
/// <para>
/// A job disallows concurrent execution through <see cref="DisallowConcurrentExecutionAttribute" /> on its
/// type or through <c>DisallowConcurrentExecution()</c> on its builder. The fire path obeys the stored
/// flag either way. The ADO store's acquisition used to ask the job's <em>type</em>, so a job flagged only
/// by its builder was let into one batch once per trigger. The fire path declined all but the first, so
/// the job never ran twice at once, but each of those triggers took a slot of the batch from other work.
/// </para>
/// <para>
/// Both stores are held to it: the in-memory one reads the job detail, and the ADO one is exercised on a
/// SQLite file. The third fixture is a delegate of someone's own whose acquisition statement names only the
/// columns it had before the flag was projected, which acquisition still answers from the job's type.
/// </para>
/// </remarks>
[TestFixture(Ram)]
[TestFixture(Sqlite, Category = "db-sqlite")]
[TestFixture(SqliteOwnStatement, Category = "db-sqlite")]
[NonParallelizable]
public sealed class NonConcurrentAcquisitionTest
{
    private const string Ram = "ram";
    private const string Sqlite = "sqlite";
    private const string SqliteOwnStatement = "sqlite-own-statement";

    private readonly string storeKind;
    private string databaseFile;
    private IJobStore store;

    public NonConcurrentAcquisitionTest(string storeKind)
    {
        this.storeKind = storeKind;
    }

    [SetUp]
    public async Task SetUp()
    {
        if (storeKind == Ram)
        {
            store = new RAMJobStore();
        }
        else
        {
            databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-non-concurrent-acquisition-{Guid.NewGuid():N}.db");
            string connectionString = $"Data Source={databaseFile}";
            InstallSchemaFromFreshInstallScript(connectionString);

            string dataSource = $"non-concurrent-acquisition-{Guid.NewGuid():N}";
            DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

            SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
            serializer.Initialize();

            store = new JobStoreTX
            {
                DataSource = dataSource,
                TablePrefix = "QRTZ_",
                InstanceName = "non-concurrent-acquisition",
                InstanceId = "node",
                DriverDelegateType = (storeKind == Sqlite ? typeof(SQLiteDelegate) : typeof(OwnStatementSqliteDelegate)).AssemblyQualifiedName,
                ObjectSerializer = serializer,
            };
        }

        // Initialized and never started: the batch is asked for by hand, so nothing else can take the
        // triggers first.
        await store.Initialize(new SimpleTypeLoadHelper(), A.Fake<ISchedulerSignaler>());
    }

    [TearDown]
    public async Task TearDown()
    {
        await store.Shutdown();

        if (databaseFile != null)
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databaseFile))
            {
                File.Delete(databaseFile);
            }
        }
    }

    [Test]
    public async Task AJobFlaggedByItsBuilderIsTakenOncePerBatch()
    {
        IJobDetail job = JobBuilder.Create<UnattributedJob>()
            .WithIdentity("flagged-by-builder")
            .DisallowConcurrentExecution()
            .StoreDurably()
            .Build();

        IReadOnlyCollection<IOperableTrigger> acquired = await AcquireTwoDueTriggersOf(job);

        if (storeKind == SqliteOwnStatement)
        {
            acquired.Should().HaveCount(2,
                "a statement that leaves the stored flag out is answered from the job's type, which carries no "
                + "attribute - what acquisition did before it read the flag, and the reason the shipped statements read it");
            return;
        }

        acquired.Should().ContainSingle(
            "the job says it must not run concurrently, and the store records that whether the type or the "
            + "builder said it - a second trigger of the job in one batch is one the fire path has to decline");
    }

    [Test]
    public async Task AJobFlaggedByItsTypeIsTakenOncePerBatch()
    {
        IJobDetail job = JobBuilder.Create<AttributedJob>()
            .WithIdentity("flagged-by-type")
            .StoreDurably()
            .Build();

        IReadOnlyCollection<IOperableTrigger> acquired = await AcquireTwoDueTriggersOf(job);

        acquired.Should().ContainSingle("the attribute is the other way of saying the same thing");
    }

    [Test]
    public async Task AJobThatAllowsConcurrencyIsTakenAsOftenAsItIsDue()
    {
        IJobDetail job = JobBuilder.Create<UnattributedJob>()
            .WithIdentity("concurrent")
            .StoreDurably()
            .Build();

        IReadOnlyCollection<IOperableTrigger> acquired = await AcquireTwoDueTriggersOf(job);

        acquired.Should().HaveCount(2, "nothing about this job holds its triggers back, which is the control");
    }

    private async Task<IReadOnlyCollection<IOperableTrigger>> AcquireTwoDueTriggersOf(IJobDetail job)
    {
        // Ahead of now, so the misfire cutoff keeps out of the acquisition read.
        DateTimeOffset due = DateTimeOffset.UtcNow.AddSeconds(5);

        await store.StoreJob(job, replaceExisting: false);
        foreach (string name in new[] { "first", "second" })
        {
            IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
                .WithIdentity(name, job.Key.Name)
                .ForJob(job)
                .StartAt(due)
                .Build();
            trigger.ComputeFirstFireTimeUtc(null);
            await store.StoreTrigger(trigger, replaceExisting: false);
        }

        // Wide enough that the batch does not close on the first trigger's fire time, so the only thing that
        // can keep the second trigger out is the job it belongs to.
        return await store.AcquireNextTriggers(due.AddMinutes(1), maxCount: 5, timeWindow: TimeSpan.FromMinutes(1));
    }

    private static void InstallSchemaFromFreshInstallScript(string connectionString)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        connection.Open();

        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = File.ReadAllText(ResolveRepositoryFile("database", "tables", "tables_sqlite.sql"));
        command.ExecuteNonQuery();
    }

    private static string ResolveRepositoryFile(params string[] pathSegments)
    {
        string relativePath = Path.Combine(pathSegments);
        DirectoryInfo current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current != null)
        {
            string candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new FileNotFoundException($"Could not find '{relativePath}' above '{AppContext.BaseDirectory}'.");
    }

    /// <summary>
    /// A delegate of someone's own that writes its acquisition statements itself, naming the columns they
    /// had before <c>IS_NONCONCURRENT</c> was projected.
    /// </summary>
    /// <remarks>
    /// Every builder is overridden, so the store keeps such a delegate on whichever path the schema gives it
    /// and each of them runs a statement without the flag.
    /// </remarks>
    public sealed class OwnStatementSqliteDelegate : SQLiteDelegate
    {
        protected override string GetSelectNextTriggerToAcquireSql(int maxCount)
            => WithoutFlag(base.GetSelectNextTriggerToAcquireSql(maxCount));

        protected override string GetSelectNextTriggerToAcquireWithExecutionGroupSql(int maxCount)
            => WithoutFlag(base.GetSelectNextTriggerToAcquireWithExecutionGroupSql(maxCount));

        protected override string GetSelectNextTriggerToAcquireWithPreferredNodeSql(int maxCount)
            => WithoutFlag(base.GetSelectNextTriggerToAcquireWithPreferredNodeSql(maxCount));

        protected override string GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql(int maxCount)
            => WithoutFlag(base.GetSelectNextTriggerToAcquireWithPreferredNodeOnlySql(maxCount));

        private static string WithoutFlag(string sql)
        {
            string projected = $", jd.{AdoConstants.ColumnIsNonConcurrent}";
            sql.Should().Contain(projected, "the premise: the shipped statement projects the flag");
            return sql.Replace(projected, string.Empty);
        }
    }

    public sealed class UnattributedJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    [DisallowConcurrentExecution]
    public sealed class AttributedJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
