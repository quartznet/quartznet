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
using Microsoft.Extensions.Diagnostics.HealthChecks;


namespace Quartz.Tests.Unit.HealthChecks;

/// <summary>
/// A success window declared on the job: written under two <c>QRTZ_</c> keys of its data map, and read back off
/// any stored copy of it (#4502).
/// </summary>
public sealed class JobSuccessRequirementTest
{
    private static readonly JobKey Nightly = new("nightly-report", "reports");

    [Test]
    public void TheBuilderWritesTheWindowAndItsStatusAsStrings()
    {
        IJobDetail job = JobBuilder.Create<DeclaringJob>()
            .WithIdentity(Nightly)
            .RequireSuccessWithin(new TimeSpan(1, 2, 0, 0), HealthStatus.Unhealthy)
            .Build();

        job.JobDataMap[SchedulerConstants.SuccessWithin].Should().Be("1.02:00:00", "the constant (\"c\") form, which every reader parses alike");
        job.JobDataMap[SchedulerConstants.SuccessWithinStatus].Should().Be("Unhealthy");
        job.GetSuccessRequirement().Should().Be(new JobSuccessRequirement(new TimeSpan(1, 2, 0, 0), HealthStatus.Unhealthy));
    }

    [Test]
    public void TheLaterDeclarationReplacesTheFirst()
    {
        IJobDetail job = JobBuilder.Create<DeclaringJob>()
            .WithIdentity(Nightly)
            .RequireSuccessWithin(TimeSpan.FromHours(1), HealthStatus.Unhealthy)
            .RequireSuccessWithin(TimeSpan.FromHours(5))
            .Build();

        job.GetSuccessRequirement().Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(5), HealthStatus.Degraded),
            "a later declaration writes both keys, so no status is left over from the first");
    }

    [Test]
    public void TheConfiguratorDeclaresItToo()
    {
        JobBuilder<DeclaringJob> builder = JobBuilder.Create<DeclaringJob>().WithIdentity(Nightly);
        IJobConfigurator<DeclaringJob> configurator = builder;

        configurator.RequireSuccessWithin(TimeSpan.FromMinutes(90)).Should().BeSameAs(configurator);

        builder.Build().GetSuccessRequirement().Should().Be(new JobSuccessRequirement(TimeSpan.FromMinutes(90), HealthStatus.Degraded));
    }

    [Test]
    public void AJobThatDeclaresNoWindowHasNoRequirement()
    {
        JobBuilder.Create<DeclaringJob>().WithIdentity(Nightly).Build().GetSuccessRequirement().Should().BeNull();
    }

    [TestCase(0)]
    [TestCase(-5)]
    public void AWindowThatIsNotPositiveIsRefused(int minutes)
    {
        Action builder = () => JobBuilder.Create<DeclaringJob>().RequireSuccessWithin(TimeSpan.FromMinutes(minutes));
        Action configurator = () => ((IJobConfigurator<DeclaringJob>) JobBuilder.Create<DeclaringJob>()).RequireSuccessWithin(TimeSpan.FromMinutes(minutes));

        builder.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("within");
        configurator.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("within");
    }

    [Test]
    public void AHealthyStatusIsRefused()
    {
        Action act = () => JobBuilder.Create<DeclaringJob>().RequireSuccessWithin(TimeSpan.FromHours(1), HealthStatus.Healthy);

        act.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("status")
            .WithMessage("*Degraded or Unhealthy*");
    }

    [TestCase("not a span")]
    [TestCase("00:00:00")]
    [TestCase("-01:00:00")]
    public void AWindowThatDoesNotParseReadsAsNone(string stored)
    {
        IJobDetail job = JobBuilder.Create<DeclaringJob>().WithIdentity(Nightly).UsingJobData(SchedulerConstants.SuccessWithin, stored).Build();

        job.GetSuccessRequirement().Should().BeNull();
    }

    [Test]
    public void AWindowStoredAsSomethingOtherThanAStringReadsAsNone()
    {
        IJobDetail job = JobBuilder.Create<DeclaringJob>().WithIdentity(Nightly).UsingJobData(SchedulerConstants.SuccessWithin, 60).Build();

        job.GetSuccessRequirement().Should().BeNull();
    }

    [TestCase(null, HealthStatus.Degraded)]
    [TestCase("unhealthy", HealthStatus.Unhealthy)]
    [TestCase("Healthy", HealthStatus.Degraded)]
    [TestCase("nonsense", HealthStatus.Degraded)]
    public void AStatusOtherThanUnhealthyReadsAsDegraded(string? stored, HealthStatus expected)
    {
        JobBuilder<DeclaringJob> builder = JobBuilder.Create<DeclaringJob>().WithIdentity(Nightly).UsingJobData(SchedulerConstants.SuccessWithin, "01:00:00");
        if (stored is not null)
        {
            builder = builder.UsingJobData(SchedulerConstants.SuccessWithinStatus, stored);
        }

        builder.Build().GetSuccessRequirement().Should().Be(new JobSuccessRequirement(TimeSpan.FromHours(1), expected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TheWindowSurvivesADatabaseStore(bool storeJobDataAsStrings)
    {
        using SqliteTestDatabase database = new("success-window");
        ServiceCollection services = new();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "success-window";
                options.InstanceId = "one";
            });
            q.UsePersistentStore(store =>
            {
                store.UseSqlite(SqliteFactory.Instance, database.ConnectionString);
                store.ProvisionSchema();
                store.ConfigureStore(options => options.StoreJobDataAsStrings = storeJobDataAsStrings);
            });
        });

        await using ServiceProvider container = services.BuildServiceProvider();
        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();

        await scheduler.AddJob(JobBuilder.Create<DeclaringJob>()
            .WithIdentity(Nightly)
            .StoreDurably()
            .RequireSuccessWithin(new TimeSpan(1, 2, 0, 0), HealthStatus.Unhealthy)
            .Build());

        IJobDetail? readBack = await scheduler.GetJobDetail(Nightly);

        readBack.Should().NotBeNull();
        readBack!.GetSuccessRequirement().Should().Be(new JobSuccessRequirement(new TimeSpan(1, 2, 0, 0), HealthStatus.Unhealthy),
            "both keys are strings, which every path a job's data takes keeps");
        (await scheduler.GetJobDetails([Nightly])).Should().ContainSingle()
            .Which.GetSuccessRequirement().Should().NotBeNull("the batch read the index makes carries the data map too");
    }

    public sealed class DeclaringJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
