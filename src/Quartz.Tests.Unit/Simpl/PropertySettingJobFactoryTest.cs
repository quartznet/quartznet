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

using System.Diagnostics;

using FakeItEasy;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Impl;
using Quartz.Impl.Triggers;
using Quartz.Extensibility;

namespace Quartz.Tests.Unit.Simpl;

/// <summary>
///  Unit test for PropertySettingJobFactory.
/// </summary>
/// <author>Marko Lahma (.NET)</author>
public class PropertySettingJobFactoryTest
{
    private PropertySettingJobFactory factory;

    [SetUp]
    public void SetUp()
    {
        factory = new PropertySettingJobFactory
        {
            PropertyMismatchBehavior = PropertyMismatchBehavior.Throw
        };
    }

    [Test]
    public void BuildJobDataMapMergesTriggerDataOverJobDataAndNothingElse()
    {
        var jobDetail = JobBuilder.Create()
            .OfType(typeof(SampleJob))
            .WithIdentity("job")
            .UsingJobData("fromJob", "job")
            .UsingJobData("shared", "job")
            .Build();

        var trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("trigger")
            .UsingJobData("fromTrigger", "trigger")
            .UsingJobData("shared", "trigger")
            .Build();

        var scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.Context).Returns(new SchedulerContext { ["fromContext"] = "context" });

        var bundle = new TriggerFiredBundle
        {
            JobDetail = jobDetail,
            Trigger = trigger,
            Recovering = false,
            FireTimeUtc = DateTimeOffset.UtcNow,
            ScheduledFireTimeUtc = null,
            PreviousFireTimeUtc = null,
            NextFireTimeUtc = null,
        };

        JobDataMap map = new ExposingJobFactory().BuildFor(bundle, scheduler);

        map.GetString("fromJob").Should().Be("job");
        map.GetString("fromTrigger").Should().Be("trigger");
        map.GetString("shared").Should().Be("trigger", "trigger data merges over job data");
        map.Should().NotContainKey("fromContext",
            "scheduler context entries are no longer injected into job properties; jobs read context.Scheduler.Context");
    }

    private sealed class ExposingJobFactory : PropertySettingJobFactory
    {
        public JobDataMap BuildFor(TriggerFiredBundle bundle, IScheduler scheduler) => BuildJobDataMap(bundle, scheduler);
    }

    private sealed class SampleJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    [Test]
    [TestCase(null)]
    [TestCase(typeof(NewtonsoftJsonObjectSerializer))]
    [TestCase(typeof(SystemTextJsonObjectSerializer))]
    public void TestSetObjectPropsPrimitives(Type serializerType)
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["intValue"] = 1;
        jobDataMap["longValue"] = 2L;
        jobDataMap["floatValue"] = 3.0f;
        jobDataMap["doubleValue"] = 4.0;
        jobDataMap["booleanValue"] = true;
        jobDataMap["shortValue"] = 5;
        jobDataMap["charValue"] = 'a';
        jobDataMap["byteValue"] = 6;
        jobDataMap["stringValue"] = "S1";
        jobDataMap["enumValue1"] = DayOfWeek.Monday;
        jobDataMap["enumValue2"] = 1;
        jobDataMap["enumValue3"] = "Monday";

        var map = new Dictionary<string, string>();
        map.Add("A", "B");
        jobDataMap["mapValue"] = map;

        if (serializerType is not null)
        {
            var serializer = (IObjectSerializer) Activator.CreateInstance(serializerType);
            var serialized = serializer.Serialize(jobDataMap);
            jobDataMap = serializer.Deserialize<JobDataMap>(serialized);
        }

        TestObject myObject = new TestObject();
        factory.SetObjectProperties(myObject, jobDataMap);

        Assert.Multiple(() =>
        {
            Assert.That(myObject.IntValue, Is.EqualTo(1));
            Assert.That(myObject.LongValue, Is.EqualTo(2));
            Assert.That(myObject.FloatValue, Is.EqualTo(3.0f));
            Assert.That(myObject.DoubleValue, Is.EqualTo(4.0));
            Assert.That(myObject.BooleanValue, Is.True);
            Assert.That(myObject.ShortValue, Is.EqualTo(5));
            Assert.That(myObject.CharValue, Is.EqualTo('a'));
            Assert.That(myObject.ByteValue, Is.EqualTo((byte) 6));
            Assert.That(myObject.StringValue, Is.EqualTo("S1"));
            Assert.That(myObject.EnumValue1, Is.EqualTo(DayOfWeek.Monday));
            Assert.That(myObject.EnumValue2, Is.EqualTo(DayOfWeek.Monday));
            Assert.That(myObject.EnumValue3, Is.EqualTo(DayOfWeek.Monday));
            Assert.That(myObject.MapValue.ContainsKey("A"), Is.True);
        });
    }

    /// <summary>
    /// In the Turkish culture 'i' upper-cases to the dotted 'İ', so a key like "intValue" must be
    /// capitalised with the invariant culture to find IntValue.
    /// </summary>
    [Test]
    [SetCulture("tr-TR")]
    public void AKeyStartingWithLowerCaseIFindsItsPropertyInTheTurkishCulture()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["intValue"] = 1;

        TestObject myObject = new TestObject();
        factory.SetObjectProperties(myObject, jobDataMap);

        myObject.IntValue.Should().Be(1,
            "'i' upper-cases to the dotted 'İ' in the Turkish culture, so the key has to be capitalised with "
            + "the invariant culture to find IntValue");
    }

    /// <summary>
    /// A key Quartz writes for itself is no property of the job: with Throw, the job input, a manual run's or a
    /// backfill's mark, a recovered firing's original trigger or the trace context failed every firing that carried one
    /// (#4502).
    /// </summary>
    [Test]
    public void QuartzsOwnKeysAreNotSetAsProperties()
    {
        JobDataMap jobDataMap = new()
        {
            [SchedulerConstants.JobInput] = "{}",
            [SchedulerConstants.ManualTrigger] = "true",
            [SchedulerConstants.BackfillOriginalFireTime] = "2026-12-01T00:00:00.0000000+00:00",
            [SchedulerConstants.FailedJobOriginalTriggerName] = "nightly",
            [SchedulerConstants.TraceParent] = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01",
            [SchedulerConstants.TraceState] = "congo=t61rcWkgMzE",
            ["intValue"] = 7
        };
        TestObject myObject = new();

        Action act = () => factory.SetObjectProperties(myObject, jobDataMap);

        act.Should().NotThrow("PropertyMismatchBehavior.Throw is about the application's own keys");
        myObject.IntValue.Should().Be(7, "the application's own keys are still set");
    }

    /// <summary>
    /// <see cref="IScheduler.TriggerJob" /> marks its trigger <see cref="SchedulerConstants.ManualTrigger" />, so with
    /// Throw every manual run failed before the job was built (#4502).
    /// </summary>
    [Test]
    public async Task AManualRunIsBuiltWhenAMismatchThrows()
    {
        await using ServiceProvider container = ThrowingOnAMismatch();
        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        JobKey job = new("manual", "qrtz-keys");
        await scheduler.AddJob(JobBuilder.Create<SampleJob>().WithIdentity(job).StoreDurably().Build());
        await scheduler.Start();

        try
        {
            FiringResult result = await scheduler.TriggerJobAndWait(job, TimeSpan.FromSeconds(30));

            result.Outcome.Should().Be(ExecutionOutcome.Succeeded, $"the manual mark is Quartz's own, not a property of the job: {result.Message}");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }
    }

    /// <summary>
    /// <see cref="QuartzSchedulerOptions.PropagateTraceContext" />, on by default, leaves
    /// <see cref="SchedulerConstants.TraceParent" /> on a trigger scheduled inside an activity, so with Throw every
    /// firing of such a trigger failed before the job was built (#4502).
    /// </summary>
    [Test]
    public async Task ATriggerScheduledInsideAnActivityFiresWhenAMismatchThrows()
    {
        await using ServiceProvider container = ThrowingOnAMismatch();
        IScheduler scheduler = await container.GetRequiredService<ISchedulerFactory>().GetScheduler();
        JobKey job = new("traced", "qrtz-keys");
        TriggerKey trigger = new("traced", "qrtz-keys");
        await scheduler.AddJob(JobBuilder.Create<SampleJob>().WithIdentity(job).StoreDurably().Build());

        using (Activity scheduling = new Activity("scheduling").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            await scheduler.ScheduleJob(TriggerBuilder.Create().WithIdentity(trigger).ForJob(job).StartNow().Build());
        }

        (await scheduler.GetTrigger(trigger))!.JobDataMap.Should().ContainKey(SchedulerConstants.TraceParent,
            "the trigger was scheduled inside an activity");

        await scheduler.Start();

        try
        {
            FiringResult result = await scheduler.WaitForFiring(trigger, TimeSpan.FromSeconds(30));

            result.Outcome.Should().Be(ExecutionOutcome.Succeeded, $"the trace context is Quartz's own, not a property of the job: {result.Message}");
        }
        finally
        {
            await scheduler.Shutdown(waitForJobsToComplete: true);
        }
    }

    private static ServiceProvider ThrowingOnAMismatch()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartzExecutionHistory();
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "qrtz-keys-" + Guid.NewGuid().ToString("N");
                options.IdleWaitTime = TimeSpan.FromSeconds(1);
            });
            q.UseJobFactory(new PropertySettingJobFactory { PropertyMismatchBehavior = PropertyMismatchBehavior.Throw });
        });

        return services.BuildServiceProvider();
    }

    [Test]
    public void TestSetObjectPropsUnknownProperty()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["bogusValue"] = 1;
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [TestCase(PropertyMismatchBehavior.Ignore)]
    [TestCase(PropertyMismatchBehavior.Warn)]
    public void AnUnknownPropertyIsToleratedUnlessTheBehaviourIsThrow(PropertyMismatchBehavior behavior)
    {
        factory.PropertyMismatchBehavior = behavior;

        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["bogusValue"] = 1;

        Action setting = () => factory.SetObjectProperties(new TestObject(), jobDataMap);

        setting.Should().NotThrow("only PropertyMismatchBehavior.Throw fails the instantiation");
    }

    [Test]
    public void TheDefaultBehaviourIsToIgnoreAnUnknownProperty()
    {
        new PropertySettingJobFactory().PropertyMismatchBehavior.Should().Be(PropertyMismatchBehavior.Ignore);
    }

    [Test]
    public void TestSetObjectPropsNullPrimitive()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["intValue"] = null;
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [Test]
    public void TestSetObjectPropsNullNonPrimitive()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["mapValue"] = null;
        TestObject testObject = new TestObject();
        Dictionary<string, string> map = new Dictionary<string, string>();
        map.Add("A", "B");
        testObject.MapValue = map;
        factory.SetObjectProperties(testObject, jobDataMap);
        Assert.That(testObject.MapValue, Is.Null);
    }

    [Test]
    public void TestSetObjectPropsWrongPrimitiveType()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["intValue"] = "myvalue";
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [Test]
    public void TestSetObjectPropsWrongNonPrimitiveType()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["mapValue"] = 7.2f;
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [Test]
    public void TestSetObjectPropsCharStringTooShort()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["charValue"] = "";
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [Test]
    public void TestSetObjectPropsCharStringTooLong()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["charValue"] = "abba";
        try
        {
            factory.SetObjectProperties(new TestObject(), jobDataMap);
            Assert.Fail();
        }
        catch (SchedulerException)
        {
        }
    }

    [Test]
    public void TestSetObjectPropsFromStrings()
    {
        JobDataMap jobDataMap = new JobDataMap();
        jobDataMap["intValue"] = "1";
        jobDataMap["longValue"] = "2";
        jobDataMap["floatValue"] = "3.0";
        jobDataMap["doubleValue"] = "4.0";
        jobDataMap["booleanValue"] = "true";
        jobDataMap["shortValue"] = "5";
        jobDataMap["charValue"] = "a";
        jobDataMap["byteValue"] = "6";

        TestObject myObject = new TestObject();
        factory.SetObjectProperties(myObject, jobDataMap);

        Assert.Multiple(() =>
        {
            Assert.That(myObject.IntValue, Is.EqualTo(1));
            Assert.That(myObject.LongValue, Is.EqualTo(2L));
            Assert.That(myObject.FloatValue, Is.EqualTo(3.0f));
            Assert.That(myObject.DoubleValue, Is.EqualTo(4.0));
            Assert.That(myObject.BooleanValue, Is.EqualTo(true));
            Assert.That(myObject.ShortValue, Is.EqualTo(5));
            Assert.That(myObject.CharValue, Is.EqualTo('a'));
            Assert.That(myObject.ByteValue, Is.EqualTo((byte) 6));
        });
    }

    /// <summary>
    /// <see cref="PropertySettingJobFactory.ConvertValueIfNecessary" /> is <c>protected virtual</c>, and
    /// a derived factory is allowed to convert a value some other way. This pins that seam: it is the
    /// one thing between the map and the property, so an override sees every value the factory binds,
    /// and moving the shared coercion behind <c>ValueConverter</c> left it where it was.
    /// </summary>
    [Test]
    public void ADerivedFactoryCanConvertAValueItsOwnWay()
    {
        JobDataMap jobDataMap = new JobDataMap
        {
            ["stringValue"] = "plain",
            ["intValue"] = "1",
        };

        RecordingFactory recording = new RecordingFactory { PropertyMismatchBehavior = PropertyMismatchBehavior.Throw };
        TestObject myObject = new TestObject();

        recording.SetObjectProperties(myObject, jobDataMap);

        myObject.StringValue.Should().Be("converted by the override", "the override decides, not the shared converter");
        myObject.IntValue.Should().Be(1, "an override that defers to base for the rest still gets the base behaviour");
        recording.Seen.Should().Contain(typeof(string)).And.Contain(typeof(int),
            "every value the factory binds goes through the one seam, so an override sees all of them");
    }

    private sealed class RecordingFactory : PropertySettingJobFactory
    {
        public List<Type> Seen { get; } = [];

        protected override object ConvertValueIfNecessary(Type requiredType, object newValue)
        {
            Seen.Add(requiredType);

            return requiredType == typeof(string)
                ? "converted by the override"
                : base.ConvertValueIfNecessary(requiredType, newValue);
        }
    }

    internal sealed class TestObject
    {
        public bool BooleanValue { get; set; }

        public double DoubleValue { set; get; }

        public float FloatValue { set; get; }

        public int IntValue { set; get; }

        public long LongValue { set; get; }

        public Dictionary<string, string> MapValue { set; get; }

        public string StringValue { set; get; }

        public byte ByteValue { set; get; }

        public char CharValue { set; get; }

        public short ShortValue { set; get; }

        public DayOfWeek EnumValue1 { get; set; }

        public DayOfWeek EnumValue2 { get; set; }
        public DayOfWeek EnumValue3 { get; set; }
    }
}