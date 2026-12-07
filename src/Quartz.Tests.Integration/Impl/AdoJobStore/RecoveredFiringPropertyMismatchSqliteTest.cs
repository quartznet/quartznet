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

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// A recovered firing runs under a <see cref="PropertySettingJobFactory" /> that throws on a key with no
/// property, although its trigger carries the <c>QRTZ_FAILED_JOB_ORIG_TRIGGER_*</c> markers recovery writes
/// (#4502).
/// </summary>
/// <remarks>
/// <para>
/// The factory set every key of the merged data map as a property, Quartz's own included, so with
/// <see cref="PropertySettingJobFactory.ThrowIfPropertyNotFound" /> the job could not be built and the
/// scheduler stored every trigger of the job <c>ERROR</c>: the firing recovery exists to run again never ran.
/// </para>
/// <para>
/// The 3.x form of <c>main</c>'s scheduler-level tests, which fire a manual run and a traced trigger: 3.x
/// writes neither of those keys, and a recovery trigger's markers are the ones it does write. The firing is
/// left behind through a <see cref="JobStoreTX" /> on a SQLite file, as in
/// <see cref="RecoveredExecutionGroupSqliteTest" />, and a scheduler with the same instance id recovers it
/// when it starts.
/// </para>
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class RecoveredFiringPropertyMismatchSqliteTest
{
    private const string SchedulerName = "recovered-firing-property-mismatch";
    private const string InstanceId = "one";
    private static readonly JobKey JobKey = new JobKey("render", "recovery");
    private static readonly TriggerKey TriggerKey = new TriggerKey("t-render", "recovery");

    private static TaskCompletionSource<bool> recoveredRun = NewSource();

    private string databaseFile;
    private string connectionString;
    private IScheduler scheduler;

    [SetUp]
    public void CreateDatabaseFile()
    {
        recoveredRun = NewSource();
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-recovered-firing-property-mismatch-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();
    }

    [TearDown]
    public async Task DisposeScheduler()
    {
        if (scheduler != null)
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    [Test]
    public async Task ARecoveredFiringRunsWhenAMismatchThrows()
    {
        await LeaveAFiringBehind();

        SchedulerBuilder config = SchedulerBuilder.Create(InstanceId, SchedulerName);
        config.UsePersistentStore(store =>
        {
            store.UseMicrosoftSQLite(connectionString);
            store.UseSystemTextJsonSerializer();
        });

        scheduler = await config.BuildScheduler();
        scheduler.JobFactory = new PropertySettingJobFactory { ThrowIfPropertyNotFound = true };
        await scheduler.Start();

        Task first = await Task.WhenAny(recoveredRun.Task, Task.Delay(TimeSpan.FromSeconds(30)));

        first.Should().BeSameAs(recoveredRun.Task,
            "the recovery markers are Quartz's own keys, not properties of the job, so the factory builds the job "
            + $"and the recovered firing runs; the original trigger is {await scheduler.GetTriggerState(TriggerKey)}");
        (await recoveredRun.Task).Should().BeTrue("the run is the recovery of the firing left behind");
    }

    /// <summary>
    /// What a node killed mid-execution leaves in the database: a job that asks to be recovered, and one
    /// fired-trigger row saying its trigger is executing on this instance.
    /// </summary>
    private async Task LeaveAFiringBehind()
    {
        string dataSource = $"recovered-firing-property-mismatch-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

        SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
        serializer.Initialize();

        JobStoreTX killed = new JobStoreTX
        {
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = SchedulerName,
            InstanceId = InstanceId,
            DriverDelegateType = typeof(SQLiteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
        };
        await killed.Initialize(new SimpleTypeLoadHelper(), A.Fake<ISchedulerSignaler>());

        await killed.StoreJob(JobBuilder.Create<RecordingJob>().WithIdentity(JobKey).RequestRecovery().StoreDurably().Build(), replaceExisting: false);

        // Repeating an hour apart, so the recovery trigger is the only one due when the scheduler starts.
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(TriggerKey)
            .ForJob(JobKey)
            .StartNow()
            .WithSimpleSchedule(schedule => schedule.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await killed.StoreTrigger(trigger, replaceExisting: false);

        IReadOnlyCollection<IOperableTrigger> acquired = await killed.AcquireNextTriggers(DateTimeOffset.UtcNow.AddMinutes(1), 1, TimeSpan.Zero);
        acquired.Should().ContainSingle().Which.Key.Should().Be(TriggerKey);
        IReadOnlyCollection<TriggerFiredResult> fired = await killed.TriggersFired(acquired);
        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull();

        // No completion: this is where the node dies.
        await killed.Shutdown();
    }

    private void InstallSchemaFromFreshInstallScript()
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

    private static TaskCompletionSource<bool> NewSource()
    {
        return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// Has no properties at all, so any key the factory tries to set is a mismatch.
    /// </summary>
    public sealed class RecordingJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            recoveredRun.TrySetResult(context.Recovering);
            return Task.CompletedTask;
        }
    }
}
