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

using FakeItEasy;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Util;

namespace Quartz.Tests.Unit;

/// <summary>
/// How a job timeout given as data sits on a job and a trigger: what the builders write, take away and refuse, what
/// a rebuild keeps, what every shape the data travels in keeps, and how a stored value reads back (#4560). What a
/// budget does to a firing is <c>JobTimeoutMiddlewareTest</c>'s.
/// </summary>
[TestFixture]
public class JobTimeoutExtensionsTest
{
    [Test]
    public void NothingCarriesABudgetUnlessItIsGivenOne()
    {
        JobBuilder.Create<NoOpJob>().WithIdentity("j").Build().GetJobTimeout().Should().BeNull();
        TriggerBuilder.Create().WithIdentity("t").ForJob("j").Build().GetJobTimeout().Should().BeNull(
            "a job or trigger nobody gave a budget takes the job type's or the scheduler's, as every one did before");
    }

    [TestCase(300_000L, "00:05:00")]
    [TestCase(0L, "00:00:00")]
    [TestCase(5_184_000_000L, "60.00:00:00")]
    public void ABudgetIsWrittenIntoTheDataInConstantForm(long milliseconds, string written)
    {
        TimeSpan budget = TimeSpan.FromMilliseconds(milliseconds);

        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("j").WithJobTimeout(budget).Build();
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithJobTimeout(budget).Build();

        job.JobDataMap.GetString(SchedulerConstants.JobTimeout).Should().Be(written,
            "a string is what every store, serializer and wire format keeps as it was given");
        trigger.JobDataMap.GetString(SchedulerConstants.JobTimeout).Should().Be(written);
        job.GetJobTimeout().Should().Be(budget, "zero is a budget too: the one that says the firings have no timeout");
        trigger.GetJobTimeout().Should().Be(budget);
    }

    [Test]
    public void ARebuiltTriggerKeepsItsBudgetAndNullTakesItAway()
    {
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("t").ForJob("j").WithCronSchedule("0 0 3 * * ?")
            .WithJobTimeout(TimeSpan.FromMinutes(5))
            .Build();

        trigger.GetTriggerBuilder().Build().GetJobTimeout().Should().Be(TimeSpan.FromMinutes(5),
            "rebuilding a trigger is how a reschedule keeps what the caller did not change, and the budget is in its data");
        trigger.Clone().GetJobTimeout().Should().Be(TimeSpan.FromMinutes(5));

        trigger.GetTriggerBuilder().WithJobTimeout(null).Build().GetJobTimeout().Should().BeNull(
            "null is how a schedule kept as data says a row has no budget, so it takes away one the rebuilt trigger carried");
    }

    [Test]
    public void NullTakesAJobsBudgetAwayToo()
    {
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("j")
            .WithJobTimeout(TimeSpan.FromMinutes(5))
            .WithJobTimeout(null)
            .Build();

        job.GetJobTimeout().Should().BeNull();
        job.JobDataMap.ContainsKey(SchedulerConstants.JobTimeout).Should().BeFalse("no budget is no key, not an empty one");
    }

    [Test]
    public void TheConfiguratorsTheRegistrationsUseCarryIt()
    {
        ITriggerConfigurator<IJob> trigger = TriggerBuilder.Create().WithIdentity("t").ForJob("j");
        trigger.WithJobTimeout(TimeSpan.FromSeconds(90));
        ((TriggerBuilder<IJob>) trigger).Build().GetJobTimeout().Should().Be(TimeSpan.FromSeconds(90));

        IJobConfigurator<NoOpJob> job = JobBuilder.Create<NoOpJob>().WithIdentity("j");
        job.WithJobTimeout(TimeSpan.FromSeconds(30));
        ((JobBuilder<NoOpJob>) job).Build().GetJobTimeout().Should().Be(TimeSpan.FromSeconds(30));

        trigger.WithJobTimeout(null);
        ((TriggerBuilder<IJob>) trigger).Build().GetJobTimeout().Should().BeNull();
    }

    [Test]
    public void AConfiguratorOfSomebodyElsesIsGivenTheKeyAndAskedForNothingOnNull()
    {
        ITriggerConfigurator<IJob> custom = A.Fake<ITriggerConfigurator<IJob>>();

        custom.WithJobTimeout(TimeSpan.FromSeconds(5));
        custom.WithJobTimeout(null);

        A.CallTo(() => custom.UsingJobData(SchedulerConstants.JobTimeout, "00:00:05")).MustHaveHappenedOnceExactly();
        // A configurator that is not the shipped builder starts with no data, so null has nothing to take away.
        A.CallTo(custom).Where(call => call.Method.Name == nameof(ITriggerConfigurator<IJob>.UsingJobData)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public void ANegativeBudgetIsRefusedWhereverItIsGiven()
    {
        TimeSpan negative = TimeSpan.FromSeconds(-1);

        Action trigger = () => TriggerBuilder.Create().WithJobTimeout(negative);
        Action job = () => JobBuilder.Create<NoOpJob>().WithJobTimeout(negative);

        trigger.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*cannot be negative*TimeSpan.Zero*");
        job.Should().Throw<ArgumentOutOfRangeException>();
    }

    [TestCase("soon")]
    [TestCase("-00:00:05")]
    [TestCase("300")]
    public void AStoredValueThatIsNotABudgetReadsAsNone(string stored)
    {
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("t").ForJob("j")
            .UsingJobData(SchedulerConstants.JobTimeout, stored)
            .Build();

        trigger.GetJobTimeout().Should().BeNull("a value spelled into the key by hand is no budget, and the middleware says so");
        JobTimeoutExtensions.Read(trigger.JobDataMap, out object? unreadable).Should().BeNull();
        unreadable.Should().Be(stored, "what was found is handed back for the middleware's warning");
    }

    [Test]
    public void AValueThatIsNotAStringReadsAsNone()
    {
        JobDataMap map = new() { [SchedulerConstants.JobTimeout] = 30 };

        JobTimeoutExtensions.Read(map, out object? unreadable).Should().BeNull();
        unreadable.Should().Be(30);
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The shapes the data travels in
    //////////////////////////////////////////////////////////////////////////////////////////////

    [TestCase(300_000L)]
    [TestCase(0L)]
    public void TheBudgetSurvivesBothSerializers(long milliseconds)
    {
        TimeSpan budget = TimeSpan.FromMilliseconds(milliseconds);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("t", "g").ForJob("j", "jg").WithJobTimeout(budget).Build();
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("j", "jg").WithJobTimeout(budget).Build();

        IObjectSerializer[] serializers = [new SystemTextJsonObjectSerializer(), new NewtonsoftJsonObjectSerializer { RegisterTriggerConverters = true }];
        foreach (IObjectSerializer serializer in serializers)
        {
            serializer.Deserialize<IOperableTrigger>(serializer.Serialize(trigger))!.GetJobTimeout().Should().Be(budget,
                $"{serializer.GetType().Name} carries the trigger's data, and the budget is in it, zero included");

            // A store writes a job's data as a map of its own.
            JobTimeoutExtensions.Read(serializer.Deserialize<JobDataMap>(serializer.Serialize(job.JobDataMap)), out _).Should().Be(budget);
        }
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // The scheduling files
    //////////////////////////////////////////////////////////////////////////////////////////////

    [TestCase(null, null)]
    [TestCase("00:05:00", 300_000L)]
    [TestCase("00:00:00", 0L)]
    [TestCase(" 00:00:01.250 ", 1_250L)]
    [TestCase("60.00:00:00", 5_184_000_000L)]
    public void AFileStatesABudgetInConstantForm(string? written, long? expectedMilliseconds)
    {
        SchedulingFileValues.ReadJobTimeout(written, "Trigger 't'").Should().Be(
            expectedMilliseconds is { } ms ? TimeSpan.FromMilliseconds(ms) : null);
    }

    [TestCase("5 minutes")]
    [TestCase("-00:01:00")]
    [TestCase("300")]
    public void AFileStatingNoBudgetIsRefused(string written)
    {
        Action read = () => SchedulingFileValues.ReadJobTimeout(written, "Trigger 't'");

        read.Should().Throw<SchedulerConfigException>(
                "a budget that is not one would run the trigger's firings for longer than asked, and a bare number would be days")
            .WithMessage($"Trigger 't': '{written}' is not a job timeout. State a TimeSpan*");
    }

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
