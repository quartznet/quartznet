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
using System.Linq;
using System.Threading;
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
/// A stored trigger whose row can no longer be read back into a trigger costs that trigger, not the
/// scheduler (#4550 on 4.x).
/// </summary>
/// <remarks>
/// <para>
/// A cron expression the parser refuses — a row edited by hand, one a later version reads differently —
/// failed the read of its trigger, and acquisition did not catch it: once due, the row is first in fire-time
/// order, so every round failed and no trigger fired at all. A serial job's completion that met the row
/// failed too, and was retried for ever. The store now stores such a trigger <c>ERROR</c>, logs it with the
/// stored expression, and goes on with the rest.
/// </para>
/// <para>
/// One <see cref="JobStoreTX" /> on a SQLite file, initialized and never started, with the row spoiled by an
/// <c>UPDATE</c> as a hand edit would.
/// </para>
/// </remarks>
[NonParallelizable]
[Category("db-sqlite")]
public sealed class UnreadableStoredTriggerSqliteTest
{
    private const string Group = "unreadable";

    /// <summary>December, then a month that does not exist.</summary>
    private const string ReadableExpression = "0 0 12 1 12 ?";
    private const string UnreadableExpression = "0 0 12 1 13 ?";

    private string databaseFile;
    private string connectionString;
    private ISchedulerSignaler signaler;
    private JobStoreTX store;
    private DateTimeOffset now;

    [SetUp]
    public async Task CreateStore()
    {
        databaseFile = Path.Combine(Path.GetTempPath(), $"quartz-unreadable-trigger-{Guid.NewGuid():N}.db");
        connectionString = $"Data Source={databaseFile}";
        InstallSchemaFromFreshInstallScript();

        string dataSource = $"unreadable-trigger-{Guid.NewGuid():N}";
        DBConnectionManager.Instance.AddConnectionProvider(dataSource, new DbProvider("SQLite-Microsoft", connectionString));

        SystemTextJsonObjectSerializer serializer = new SystemTextJsonObjectSerializer();
        serializer.Initialize();

        signaler = A.Fake<ISchedulerSignaler>();
        store = new JobStoreTX
        {
            DataSource = dataSource,
            TablePrefix = "QRTZ_",
            InstanceName = "unreadable-trigger",
            InstanceId = "node",
            DriverDelegateType = typeof(SQLiteDelegate).AssemblyQualifiedName,
            ObjectSerializer = serializer,
        };

        // Initialized and never started: nothing here is left to a scheduler thread or a misfire loop.
        await store.Initialize(new SimpleTypeLoadHelper(), signaler);
        now = DateTimeOffset.UtcNow;
    }

    [TearDown]
    public async Task DisposeStore()
    {
        await store.Shutdown();

        SqliteConnection.ClearAllPools();
        if (File.Exists(databaseFile))
        {
            File.Delete(databaseFile);
        }
    }

    [Test]
    public async Task AnAcquisitionRoundStoresTheUnreadableTriggerErrorAndAcquiresTheOthers()
    {
        await ScheduleCron("spoiled", ReadableExpression);
        await ScheduleOneOff("healthy", now.AddSeconds(2));
        await Spoil("spoiled", UnreadableExpression, nextFireTime: now.AddSeconds(1));

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire();

        acquired.Select(x => x.Key.Name).Should().Equal(new[] { "healthy" },
            "the row that cannot be read is left out, and the trigger due beside it is acquired as if it were not there");
        (await StateOf("spoiled")).Should().Be("ERROR", "stored ERROR, so that no later round reads it again");

        await store.ReleaseAcquiredTrigger(acquired.Single());
        (await Acquire()).Select(x => x.Key.Name).Should().Equal(new[] { "healthy" }, "the next round meets no unreadable row at all");
    }

    [Test]
    public async Task ARoundOfOneUnreadableTriggerParksItWithoutFailing()
    {
        await ScheduleCron("spoiled", ReadableExpression);
        await Spoil("spoiled", UnreadableExpression, nextFireTime: now.AddSeconds(1));

        IReadOnlyCollection<IOperableTrigger> acquired = await Acquire();

        acquired.Should().BeEmpty("the only candidate cannot be read");
        (await StateOf("spoiled")).Should().Be("ERROR");
    }

    [Test]
    public async Task TheMisfirePassStoresTheUnreadableTriggerErrorAndRecoversTheOthers()
    {
        await ScheduleCron("spoiled", ReadableExpression);
        await ScheduleRepeating("healthy", now.AddMinutes(-5));
        await Spoil("spoiled", UnreadableExpression, nextFireTime: now.AddMinutes(-10));

        RecoverMisfiredJobsResult pass = await store.DoRecoverMisfires(Guid.NewGuid(), CancellationToken.None);

        pass.ProcessedMisfiredTriggerCount.Should().Be(2, "both late rows were looked at");
        A.CallTo(() => signaler.NotifyTriggerListenersMisfired(A<ITrigger>.That.Matches(x => x.Key.Name == "healthy"), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        (await StateOf("spoiled")).Should().Be("ERROR", "stored ERROR, where it was logged on every pass and kept its place among the misfires");
    }

    [Test]
    public async Task ASerialJobsCompletionStoresItsUnreadableLateTriggerErrorAndCompletes()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("serial", Group).DisallowConcurrentExecution().StoreDurably().Build();
        await store.StoreJob(job, replaceExisting: false);
        await ScheduleOneOff("runs", now.AddSeconds(1), job);
        await ScheduleCron("late", ReadableExpression, job);

        IOperableTrigger running = (await Acquire()).Should().ContainSingle().Subject;
        TriggerFiredBundle fired = (await store.TriggersFired(new[] { running })).Should().ContainSingle().Subject.TriggerFiredBundle;
        (await StateOf("late")).Should().Be("BLOCKED", "the premise: the run holds the job's other trigger back");

        // Late while it was held back, and spoiled.
        await Spoil("late", UnreadableExpression, nextFireTime: now.AddMinutes(-10));

        Task completion = store.TriggeredJobComplete(fired.Trigger, fired.JobDetail, SchedulerInstruction.NoInstruction);
        Task first = await Task.WhenAny(completion, Task.Delay(TimeSpan.FromSeconds(30)));

        first.Should().BeSameAs(completion,
            "a completion that read the job's late triggers failed on the unreadable one, and was retried for ever");
        await completion;
        (await StateOf("late")).Should().Be("ERROR");
    }

    private Task<IReadOnlyCollection<IOperableTrigger>> Acquire()
    {
        return store.AcquireNextTriggers(DateTimeOffset.UtcNow.AddMinutes(1), 5, TimeSpan.FromMinutes(1));
    }

    private async Task ScheduleCron(string name, string cronExpression, IJobDetail job = null)
    {
        job = await JobFor(name, job);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(now)
            .WithCronSchedule(cronExpression, x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    private async Task ScheduleOneOff(string name, DateTimeOffset at, IJobDetail job = null)
    {
        job = await JobFor(name, job);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().WithIdentity(name, Group).ForJob(job).StartAt(at).Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    private async Task ScheduleRepeating(string name, DateTimeOffset at)
    {
        IJobDetail job = await JobFor(name, job: null);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, Group)
            .ForJob(job)
            .StartAt(at)
            .WithSimpleSchedule(x => x.WithIntervalInMinutes(1).RepeatForever())
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await store.StoreTrigger(trigger, replaceExisting: false);
    }

    private async Task<IJobDetail> JobFor(string name, IJobDetail job)
    {
        if (job != null)
        {
            return job;
        }

        IJobDetail created = JobBuilder.Create<NoOpJob>().WithIdentity(name, Group).StoreDurably().Build();
        await store.StoreJob(created, replaceExisting: false);
        return created;
    }

    /// <summary>
    /// Rewrites a stored cron row as a hand edit would have left it, and moves its fire time to
    /// <paramref name="nextFireTime" />.
    /// </summary>
    private async Task Spoil(string name, string cronExpression, DateTimeOffset nextFireTime)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE QRTZ_CRON_TRIGGERS SET CRON_EXPRESSION = @expression WHERE TRIGGER_NAME = @name; "
                              + "UPDATE QRTZ_TRIGGERS SET NEXT_FIRE_TIME = @next WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@expression", cronExpression);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@next", nextFireTime.UtcTicks);
        (await command.ExecuteNonQueryAsync()).Should().Be(2, "the premise: both rows of the trigger are rewritten");
    }

    private async Task<string> StateOf(string name)
    {
        using SqliteConnection connection = new SqliteConnection(connectionString);
        await connection.OpenAsync();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", name);
        return (string) await command.ExecuteScalarAsync();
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

    public sealed class NoOpJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
