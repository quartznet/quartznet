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

#nullable enable

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A stored trigger whose row in its type table is missing: a read of it names the trigger, the type it is
/// stored as and the table its row is missing from, and deleting its job deletes it (#4603).
/// </summary>
/// <remarks>
/// <para>
/// Such a store is already inconsistent, as a damaged SQLite file left one. A read of a <c>SIMPLE</c> or
/// <c>CRON</c> trigger took the joined type columns for granted, and failed with
/// <c>Object cannot be cast from DBNull to other types</c>, naming neither the trigger nor the row; a read of
/// several triggers left one of another type out, as though it had been deleted. Deleting the job read every
/// trigger of it whole to learn their keys, so it failed the same way and left the job stored, and an
/// application that deletes and declares its jobs again at startup could not recover.
/// </para>
/// <para>
/// A scheduler on a SQLite file, not started, so that nothing but the test reads or writes a row.
/// </para>
/// </remarks>
public sealed class MissingTriggerTypeRowSqliteTest
{
    private const string JobGroup = "jobs";
    private const string TriggerGroup = "triggers";

    private SqliteTestDatabase database = null!;
    private ServiceProvider container = null!;
    private IScheduler scheduler = null!;
    private RecordingSchedulerListener listener = null!;

    public enum TriggerKind
    {
        Simple,
        Cron,
        CalendarInterval,
    }

    [SetUp]
    public async Task BuildScheduler()
    {
        database = new SqliteTestDatabase("missing-trigger-type-row");

        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "missing-trigger-type-row-" + Guid.NewGuid().ToString("N"));
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
            });
        });

        container = services.BuildServiceProvider();
        scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        listener = new RecordingSchedulerListener();
        scheduler.ListenerManager.AddSchedulerListener(listener);
    }

    [TearDown]
    public async Task ShutDownScheduler()
    {
        await scheduler.Shutdown(waitForJobsToComplete: false);
        await container.DisposeAsync();
        database.Dispose();
    }

    [Test]
    public async Task DeletingTheJobDeletesItAndTheTriggerWithoutItsTypeRow([Values] TriggerKind kind)
    {
        IJobDetail job = await AddDurableJob();
        await scheduler.ScheduleJob(Trigger(kind, "spoiled", job.Key));
        await scheduler.ScheduleJob(Trigger(TriggerKind.Simple, "healthy", job.Key));
        await DeleteTypeRow(kind, "spoiled");

        (await scheduler.DeleteJob(job.Key)).Should().BeTrue("the job is deleted by its stored keys, whatever its triggers' rows hold");

        (await scheduler.Exists(job.Key)).Should().BeFalse();
        (await CountRows("QRTZ_TRIGGERS")).Should().Be(0, "both triggers are deleted");
        (await CountRows("QRTZ_SIMPLE_TRIGGERS") + await CountRows("QRTZ_CRON_TRIGGERS") + await CountRows("QRTZ_SIMPROP_TRIGGERS"))
            .Should().Be(0, "with every type row left of them");
        listener.UnscheduledTriggers.Should().BeEquivalentTo(
            [new TriggerKey("spoiled", TriggerGroup), new TriggerKey("healthy", TriggerGroup)],
            "each trigger the delete removed is announced, as it is of a job whose rows are whole");
        listener.DeletedJobs.Should().Equal([job.Key], "the job is announced once");
    }

    [Test]
    public async Task ReadingTheJobsTriggersNamesTheTriggerItsTypeAndTheMissingRow(
        [Values] TriggerKind kind,
        [Values] bool besideAnother)
    {
        IJobDetail job = await AddDurableJob();
        await scheduler.ScheduleJob(Trigger(kind, "spoiled", job.Key));
        if (besideAnother)
        {
            // Two keys are read in one statement, one in another: both reads meet the row.
            await scheduler.ScheduleJob(Trigger(TriggerKind.Simple, "healthy", job.Key));
        }

        await DeleteTypeRow(kind, "spoiled");

        Func<Task> read = () => scheduler.GetTriggersOfJob(job.Key).AsTask();

        (await read.Should().ThrowAsync<JobPersistenceException>("a read does not leave out a trigger it cannot read"))
            .Which.Message.Should().Contain("'triggers.spoiled'").And.Contain(StoredType(kind)).And.Contain(TypeTable(kind));
        (await StateOf("spoiled")).Should().Be("WAITING", "a read writes nothing, the trigger's state least of all");
    }

    [Test]
    public async Task ReadingTheTriggerNamesItsTypeAndTheMissingRow([Values] TriggerKind kind)
    {
        IJobDetail job = await AddDurableJob();
        await scheduler.ScheduleJob(Trigger(kind, "spoiled", job.Key));
        await DeleteTypeRow(kind, "spoiled");

        Func<Task> read = () => scheduler.GetTrigger(new TriggerKey("spoiled", TriggerGroup)).AsTask();

        (await read.Should().ThrowAsync<JobPersistenceException>())
            .Which.Message.Should().Contain("'triggers.spoiled'").And.Contain(StoredType(kind)).And.Contain(TypeTable(kind));
    }

    [Test]
    public async Task UnschedulingTheTriggerDeletesIt([Values] TriggerKind kind)
    {
        IJobDetail job = await AddDurableJob();
        await scheduler.ScheduleJob(Trigger(kind, "spoiled", job.Key));
        await DeleteTypeRow(kind, "spoiled");

        (await scheduler.UnscheduleJob(new TriggerKey("spoiled", TriggerGroup))).Should().BeTrue(
            "what the message tells an operator to do: delete the trigger, by its key");

        (await CountRows("QRTZ_TRIGGERS")).Should().Be(0);
        (await scheduler.GetTriggersOfJob(job.Key)).Should().BeEmpty("the job is readable again");
    }

    private async Task<IJobDetail> AddDurableJob()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("check", JobGroup).StoreDurably().Build();
        await scheduler.AddJob(job);
        return job;
    }

    private static ITrigger Trigger(TriggerKind kind, string name, JobKey jobKey)
    {
        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(name, TriggerGroup)
            .ForJob(jobKey)
            .StartAt(DateTimeOffset.UtcNow.AddDays(1));

        return kind switch
        {
            TriggerKind.Simple => builder.WithSimpleSchedule(x => x.WithRepeatCount(0)).Build(),
            TriggerKind.Cron => builder.WithCronSchedule("0 0 12 * * ?").Build(),
            _ => builder.WithCalendarIntervalSchedule(x => x.WithInterval(1, IntervalUnit.Day)).Build(),
        };
    }

    private static string StoredType(TriggerKind kind) => kind switch
    {
        TriggerKind.Simple => "SIMPLE",
        TriggerKind.Cron => "CRON",
        _ => "CAL_INT",
    };

    private static string TypeTable(TriggerKind kind) => kind switch
    {
        TriggerKind.Simple => "QRTZ_SIMPLE_TRIGGERS",
        TriggerKind.Cron => "QRTZ_CRON_TRIGGERS",
        _ => "QRTZ_SIMPROP_TRIGGERS",
    };

    /// <summary>Takes the trigger's row out of its type table, as a damaged file can, and leaves the rest whole.</summary>
    private async Task DeleteTypeRow(TriggerKind kind, string triggerName)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"DELETE FROM {TypeTable(kind)} WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", triggerName);
        (await command.ExecuteNonQueryAsync()).Should().Be(1, "the premise: the trigger had its type row");
    }

    private async Task<long> CountRows(string table)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long) (await command.ExecuteScalarAsync())!;
    }

    private async Task<string?> StateOf(string triggerName)
    {
        await using SqliteConnection connection = new(database.ConnectionString);
        await connection.OpenAsync();
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT TRIGGER_STATE FROM QRTZ_TRIGGERS WHERE TRIGGER_NAME = @name";
        command.Parameters.AddWithValue("@name", triggerName);
        return (string?) await command.ExecuteScalarAsync();
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    private sealed class RecordingSchedulerListener : ISchedulerListener
    {
        public List<TriggerKey> UnscheduledTriggers { get; } = [];
        public List<JobKey> DeletedJobs { get; } = [];

        public ValueTask JobUnscheduled(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken = default)
        {
            UnscheduledTriggers.Add(triggerKey);
            return default;
        }

        public ValueTask JobDeleted(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken = default)
        {
            DeletedJobs.Add(jobKey);
            return default;
        }
    }
}
