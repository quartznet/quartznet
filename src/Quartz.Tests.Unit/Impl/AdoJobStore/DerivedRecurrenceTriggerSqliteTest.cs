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

using System.Text.Json;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;
using Quartz.Impl.Triggers;
using Quartz.Jobs;
using Quartz.Serialization.SystemTextJson.Triggers;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A trigger deriving from <see cref="RecurrenceTriggerImpl" /> whose <c>HasAdditionalProperties</c> is
/// <see langword="true" /> is left alone by the built-in delegate, so the store keeps what it adds.
/// </summary>
public sealed class DerivedRecurrenceTriggerSqliteTest
{
    private SqliteTestDatabase database = null!;

    [SetUp]
    public void CreateEmptyDatabase()
    {
        database = new SqliteTestDatabase("derived-recurrence");
    }

    [TearDown]
    public void DeleteDatabase()
    {
        database.Dispose();
    }

    [Test]
    public async Task TheAddedPropertyRoundTripsThroughTheStore()
    {
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = nameof(DerivedRecurrenceTriggerSqliteTest));
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.UseSystemTextJsonSerializer(json => json.AddTriggerSerializer<ReportTrigger>(new ReportTriggerSerializer()));
                store.ProvisionSchema();
            });
        });

        await using ServiceProvider container = services.BuildServiceProvider();
        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();

        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("rollup").Build();
        ReportTrigger trigger = new()
        {
            Key = new TriggerKey("nightly"),
            JobKey = job.Key,
            StartTimeUtc = new DateTimeOffset(2100, 1, 1, 9, 0, 0, TimeSpan.Zero),
            RecurrenceRule = "FREQ=DAILY",
            TimeZone = TimeZoneInfo.Utc,
            Report = "daily-revenue",
        };

        await scheduler.ScheduleJob(job, trigger);

        ITrigger? restored = await scheduler.GetTrigger(trigger.Key);

        ReportTrigger report = restored.Should().BeOfType<ReportTrigger>().Which;
        report.Report.Should().Be("daily-revenue");
        report.RecurrenceRule.Should().Be("FREQ=DAILY");

        await scheduler.Shutdown();
    }

    private sealed class ReportTrigger : RecurrenceTriggerImpl
    {
        public override bool HasAdditionalProperties => true;

        public string Report { get; set; } = "";
    }

    private sealed class ReportTriggerSerializer : RecurrenceTriggerSerializer
    {
        public override string TriggerTypeName => "ReportTrigger";

        public override IScheduleBuilder CreateScheduleBuilder(JsonElement jsonElement, JsonSerializerOptions options)
        {
            return new ReportTriggerScheduleBuilder(
                jsonElement.GetProperty("RecurrenceRule").GetString()!,
                TimeZones.FindById(jsonElement.GetProperty("TimeZone").GetString()!));
        }

        protected override void SerializeFields(Utf8JsonWriter writer, RecurrenceTriggerImpl trigger, JsonSerializerOptions options)
        {
            base.SerializeFields(writer, trigger, options);
            writer.WriteString("Report", ((ReportTrigger) trigger).Report);
        }

        protected override void DeserializeFields(RecurrenceTriggerImpl trigger, JsonElement jsonElement, JsonSerializerOptions options)
        {
            base.DeserializeFields(trigger, jsonElement, options);
            ((ReportTrigger) trigger).Report = jsonElement.GetProperty("Report").GetString()!;
        }
    }

    private sealed class ReportTriggerScheduleBuilder(string recurrenceRule, TimeZoneInfo timeZone) : IScheduleBuilder
    {
        public IMutableTrigger Build()
        {
            return new ReportTrigger
            {
                RecurrenceRule = recurrenceRule,
                TimeZone = timeZone,
            };
        }
    }
}
