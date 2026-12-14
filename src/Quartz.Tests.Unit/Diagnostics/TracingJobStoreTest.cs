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
using System.Diagnostics.Metrics;
using System.Text;

using FakeItEasy;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Core;
using Quartz.Diagnostics;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Tests;

namespace Quartz.Tests.Unit.Diagnostics;

/// <summary>
/// The store spans and the store-operation histogram, which used to come from thirty-three call sites
/// inside the ADO store and now come from a decorator over whatever store a scheduler was given.
/// </summary>
/// <remarks>
/// The point of the move is that the spans no longer belong to one store: the in-memory store, the Redis
/// store and any store an application wrote all produce them now, and the ADO store produces exactly the
/// ones it always did. Both halves of that are asserted here.
/// </remarks>
[NonParallelizable]
public sealed class TracingJobStoreTest
{
    private const string OperationDuration = "quartz.jobstore.operation.duration";
    private const string SchedulerNameTag = "quartz.scheduler.name";
    private const string SchedulerIdTag = "quartz.scheduler.id";
    private const string OperationTag = "quartz.jobstore.operation";
    private const string ErrorTypeTag = "error.type";

    private readonly List<Activity> stoppedActivities = [];
    private readonly List<RecordedMeasurement> measurements = [];

    private ActivityListener activityListener;
    private MeterListener meterListener;

    /// <summary>
    /// The scheduler name of the store the current test builds, which no other scheduler in the process
    /// has.
    /// </summary>
    /// <remarks>
    /// The listeners hear every activity on the Quartz source and every measurement on the Quartz meter,
    /// including those of schedulers other tests leave running, and those landed in the lists below and
    /// broke assertions such as "exactly one acquisition span" on macOS (#4087, #4124). The decorator tags
    /// every span and measurement with its store's scheduler name, so the listeners keep only the ones
    /// carrying this name: the lists hold this test's store and nothing else.
    /// </remarks>
    private string schedulerName;

    [SetUp]
    public void SetUp()
    {
        lock (stoppedActivities)
        {
            stoppedActivities.Clear();
        }

        lock (measurements)
        {
            measurements.Clear();
        }

        string ours = schedulerName = $"traced-{Guid.NewGuid():N}";

        activityListener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name == QuartzInstrumentation.ActivitySourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (!Equals(activity.GetTagItem(SchedulerNameTag), ours))
                {
                    return;
                }

                lock (stoppedActivities)
                {
                    stoppedActivities.Add(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(activityListener);

        meterListener = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument.Meter.Name == QuartzInstrumentation.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            if (instrument.Name != OperationDuration)
            {
                return;
            }

            Dictionary<string, object> copy = new(tags.Length, StringComparer.Ordinal);
            foreach (KeyValuePair<string, object> tag in tags)
            {
                copy[tag.Key] = tag.Value;
            }

            if (!copy.TryGetValue(SchedulerNameTag, out object name) || !Equals(name, ours))
            {
                return;
            }

            lock (measurements)
            {
                measurements.Add(new RecordedMeasurement(instrument.Unit, value, copy));
            }
        });
        meterListener.Start();
    }

    [TearDown]
    public void TearDown()
    {
        activityListener?.Dispose();
        meterListener?.Dispose();
    }

    /// <summary>
    /// The regression this whole change is about: the in-memory store produced no store spans at all,
    /// because tracing lived inside the ADO store.
    /// </summary>
    [Test]
    public async Task TheInMemoryStore_NowEmitsStoreSpans()
    {
        IJobStore store = await Decorated(TestJobStores.Ram());

        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job", "jobs").Build();
        await store.AddJob(job);

        Activity span = SpanFor(OperationName.JobStore.AddJob);

        span.Kind.Should().Be(ActivityKind.Client,
            "a store call is an outbound request as far as a trace is concerned, whether the store is a "
            + "database or a dictionary");
        span.Source.Name.Should().Be(QuartzInstrumentation.ActivitySourceName);
        span.GetTagItem(SchedulerNameTag).Should().Be(schedulerName);
        span.GetTagItem(SchedulerIdTag).Should().Be("node-1");
        span.GetTagItem(ActivityTags.JobGroup).Should().Be("jobs");
        span.GetTagItem(ActivityTags.JobName).Should().Be("job");
    }

    /// <summary>
    /// Storing a trigger with a conflict mode is its own span, and the decorator hands the mode and the
    /// store's answer through unchanged — a decorator answering it by its default would read and write
    /// through the inner store without its lock.
    /// </summary>
    [Test]
    public async Task StoringATriggerWithAConflictModeIsTracedAndHandedOn()
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.StoreTrigger(A<IOperableTrigger>.Ignored, A<TriggerConflict>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<ScheduleTriggerResult>(new ScheduleTriggerResult(DateTimeOffset.UnixEpoch, ScheduleOutcome.Kept)));

        IJobStore store = await Decorated(inner);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .ForJob("job", "jobs").WithIdentity("trigger", "triggers").StartNow().Build();

        ScheduleTriggerResult result = await store.StoreTrigger(trigger, TriggerConflict.KeepEarlier);

        result.Outcome.Should().Be(ScheduleOutcome.Kept);
        A.CallTo(() => inner.StoreTrigger(trigger, TriggerConflict.KeepEarlier, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.AddTrigger(A<IOperableTrigger>.Ignored, A<AddTriggerOptions>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();

        Activity span = SpanFor(OperationName.JobStore.StoreTrigger);
        span.GetTagItem(ActivityTags.TriggerName).Should().Be("trigger");
        span.GetTagItem(ActivityTags.TriggerGroup).Should().Be("triggers");
    }

    /// <summary>
    /// A replace that keeps a pause is the replace's own span, and the decorator hands the options through
    /// (#4581): a decorator answering it by its default would read the pause, replace and pause again
    /// through the inner store, outside the replace.
    /// </summary>
    [Test]
    public async Task AReplaceThatKeepsAPauseIsTracedAsAReplaceAndHandedOn()
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.ReplaceTriggerWith(A<TriggerKey>.Ignored, A<IOperableTrigger>.Ignored, A<RescheduleJobOptions>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<bool>(true));

        IJobStore store = await Decorated(inner);
        TriggerKey triggerKey = new("trigger", "triggers");
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .ForJob("job", "jobs").WithIdentity(triggerKey).StartNow().Build();

        (await store.ReplaceTriggerWith(triggerKey, trigger, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        A.CallTo(() => inner.ReplaceTriggerWith(triggerKey, trigger, RescheduleJobOptions.KeepingPause, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.ReplaceTrigger(A<TriggerKey>.Ignored, A<IOperableTrigger>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();

        Activity span = SpanFor(OperationName.JobStore.ReplaceTrigger);
        span.GetTagItem(ActivityTags.TriggerName).Should().Be("trigger");
        span.GetTagItem(ActivityTags.TriggerGroup).Should().Be("triggers");
    }

    /// <summary>
    /// A request to interrupt a firing on another node is traced with the firing it names, and the
    /// decorator hands the store's answer back unchanged (#4071).
    /// </summary>
    [Test]
    public async Task AnInterruptRequestIsTracedWithItsFiringAndHandedOn()
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.RequestInterrupt("fired-elsewhere", A<CancellationToken>.Ignored)).Returns(new ValueTask<bool>(true));
        A.CallTo(() => inner.GetInterruptRequests(A<CancellationToken>.Ignored)).Returns(new ValueTask<List<string>>(new List<string> { "fired-here" }));

        IJobStore store = await Decorated(inner);

        (await store.RequestInterrupt("fired-elsewhere")).Should().BeTrue();
        (await store.GetInterruptRequests()).Should().Equal(["fired-here"]);

        SpanFor(OperationName.JobStore.RequestInterrupt).GetTagItem(ActivityTags.FireInstanceId).Should().Be("fired-elsewhere");
        lock (stoppedActivities)
        {
            stoppedActivities.Should().ContainSingle("the read of this node's requests opens no span of its own");
        }
    }

    /// <summary>
    /// And the ADO store still emits exactly the names it did, since a dashboard was written against
    /// them. The snapshot is the whole set the decorator can produce.
    /// </summary>
    [Test]
    public async Task EveryTracedOperation_KeepsTheSpanNameItAlwaysHad()
    {
        IJobStore store = await Decorated(StubStore());

        await ExerciseEveryTracedOperation(store);

        List<string> names;
        lock (stoppedActivities)
        {
            names = stoppedActivities.Select(a => a.OperationName).Distinct().Order(StringComparer.Ordinal).ToList();
        }

        StringBuilder rendered = new();
        foreach (string name in names)
        {
            rendered.AppendLine(name);
        }

        await Verify(rendered.ToString(), extension: "txt")
            .UseDirectory("../Verify")
            .UseFileName("TracingJobStoreTest_SpanNames")
            .DisableRequireUniquePrefix();
    }

    /// <summary>
    /// The enrichment the ADO store used to add by hand, derived here from the arguments instead — so
    /// every store carries it rather than only the database one.
    /// </summary>
    [Test]
    public async Task AcquisitionSpan_CarriesTheBatchAskedForAndTheBatchReturned()
    {
        IJobStore inner = StubStore();
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create().ForJob("job", "jobs").StartNow().Build();

        A.CallTo(() => inner.AcquireNextTriggers(A<TriggerAcquisitionRequest>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<List<IOperableTrigger>>(new List<IOperableTrigger> { trigger }));

        IJobStore store = await Decorated(inner);

        await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UnixEpoch,
            MaxCount = 7,
            TimeWindow = TimeSpan.Zero,
        });

        Activity span = SpanFor(OperationName.JobStore.AcquireNextTriggers);

        span.GetTagItem(ActivityTags.BatchSize).Should().Be(7, "the batch the scheduler asked for");
        span.GetTagItem(ActivityTags.TriggerCount).Should().Be(1,
            "and how much of it the store could fill, which is only knowable once it has answered");
    }

    /// <summary>
    /// The acquisition the scheduler makes, firing what is already due on the way (#3864), is handed to
    /// the store it wraps as that member, and traced under the acquisition's own span name: it is the
    /// acquisition an operator already filters on, and what it fired is an attribute of it rather than a
    /// span of its own.
    /// </summary>
    [Test]
    public async Task AcquisitionThatFiresWhatIsDue_IsTheAcquisitionSpanAndCountsWhatItFired()
    {
        IJobStore inner = StubStore();
        IOperableTrigger due = (IOperableTrigger) TriggerBuilder.Create().WithIdentity("due").ForJob("job", "jobs").StartNow().Build();
        IOperableTrigger pending = (IOperableTrigger) TriggerBuilder.Create().WithIdentity("pending").ForJob("job", "jobs").StartNow().Build();

        TriggerAcquisitionResult answer = new()
        {
            Due = [due],
            Fired = [TriggerFiredResult.NotFired],
            Pending = [pending],
        };
        A.CallTo(() => inner.AcquireNextTriggersAndFireDue(A<TriggerAcquisitionRequest>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<TriggerAcquisitionResult>(answer));

        IJobStore store = await Decorated(inner);

        TriggerAcquisitionResult round = await store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UnixEpoch,
            MaxCount = 7,
            TimeWindow = TimeSpan.Zero,
        });

        round.Should().BeSameAs(answer, "the decorator adds a span and nothing else");

        // Forwarded as the member it is, so the store it wraps fires what is due as it would unwrapped.
        A.CallTo(() => inner.AcquireNextTriggers(A<TriggerAcquisitionRequest>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();

        Activity span = SpanFor(OperationName.JobStore.AcquireNextTriggers);

        span.GetTagItem(ActivityTags.BatchSize).Should().Be(7, "the batch the scheduler asked for");
        span.GetTagItem(ActivityTags.TriggerCount).Should().Be(2, "everything the round acquired, fired or pending");
        span.GetTagItem(ActivityTags.TriggersFiredOnAcquire).Should().Be(1, "of which the store fired one as it acquired it");
        span.GetTagItem(ActivityTags.JobStoreLock).Should().BeNull("a store that says nothing about its lock gets no attribute for it");
        span.GetTagItem(ActivityTags.JobStoreLockReason).Should().BeNull();

        lock (stoppedActivities)
        {
            stoppedActivities.Should().NotContain(a => a.OperationName == OperationName.JobStore.TriggersFired,
                "a trigger fired as it was acquired is fired inside the acquisition's span, not in a span of its own");
        }
    }

    /// <summary>
    /// A store that says which lock its round ran under, and why, has the acquisition span carry both
    /// (#4067): the same two names the acquisition instruments are tagged with, so one query answers "did
    /// this round wait on the lock" in a trace and in a metric alike.
    /// </summary>
    [TestCase("TRIGGER_ACCESS", "serial_job")]
    [TestCase("none", null)]
    public async Task AcquisitionSpan_CarriesTheLockTheRoundRanUnder(string lockName, string lockReason)
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.AcquireNextTriggersAndFireDue(A<TriggerAcquisitionRequest>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<TriggerAcquisitionResult>(new TriggerAcquisitionResult { LockName = lockName, LockReason = lockReason }));

        IJobStore store = await Decorated(inner);

        await store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest { NoLaterThan = DateTimeOffset.UnixEpoch });

        Activity span = SpanFor(OperationName.JobStore.AcquireNextTriggers);
        span.GetTagItem(ActivityTags.JobStoreLock).Should().Be(lockName);
        span.GetTagItem(ActivityTags.JobStoreLockReason).Should().Be(lockReason, "a round that took no lock has no reason to give");
    }

    [Test]
    public async Task EveryOperation_IsTimedOnTheStoreOperationHistogram()
    {
        IJobStore store = await Decorated(TestJobStores.Ram());

        await store.PauseAll();

        RecordedMeasurement measurement = measurements.Should().ContainSingle().Subject;

        measurement.Unit.Should().Be("s", "OpenTelemetry records durations in seconds");
        measurement.Value.Should().BeGreaterThanOrEqualTo(0);
        measurement.Tags.Should().Contain(new KeyValuePair<string, object>(SchedulerNameTag, schedulerName))
            .And.Contain(new KeyValuePair<string, object>(SchedulerIdTag, "node-1"))
            .And.Contain(new KeyValuePair<string, object>(OperationTag, OperationName.JobStore.PauseAll),
                "the measurement is named by the same string the operation's span is called, so one value "
                + "finds a slow operation in a trace and in a metric alike");

        measurement.Tags.Should().NotContainKey(ErrorTypeTag, "nothing failed");
    }

    [Test]
    public async Task AFailedOperation_EndsTheSpanInErrorAndTagsTheMeasurement()
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.PauseAll(A<CancellationToken>.Ignored))
            .Throws(new JobPersistenceException("the database is gone"));

        IJobStore store = await Decorated(inner);

        Func<Task> act = async () => await store.PauseAll();
        await act.Should().ThrowAsync<JobPersistenceException>(
            "the decorator observes the failure and lets it through unchanged");

        Activity span = SpanFor(OperationName.JobStore.PauseAll);
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.StatusDescription.Should().Be("the database is gone");
        span.Events.Should().ContainSingle(e => e.Name == "exception",
            "exceptions are recorded as span events unless the application or the environment opts out");
        span.GetTagItem(ErrorTypeTag).Should().Be(typeof(JobPersistenceException).FullName,
            "the span names the failure the way its measurement does, as OpenTelemetry asks of a failed operation");

        measurements.Should().ContainSingle()
            .Which.Tags.Should().ContainKey(ErrorTypeTag)
            .WhoseValue.Should().Be(typeof(JobPersistenceException).FullName,
                "a store that is failing is the thing an alert on this histogram is for, and it would "
                + "otherwise be indistinguishable from a fast one");
    }

    /// <summary>
    /// With exception events off, a failed operation's span loses the event and keeps everything else.
    /// </summary>
    [Test]
    public async Task WithExceptionEventsOff_AFailedOperationKeepsItsStatusAndErrorType()
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.PauseAll(A<CancellationToken>.Ignored))
            .Throws(new JobPersistenceException("the database is gone"));

        IJobStore store = await Decorated(inner, recordExceptionEvents: false);

        Func<Task> act = async () => await store.PauseAll();
        await act.Should().ThrowAsync<JobPersistenceException>("turning the event off changes no behaviour");

        Activity span = SpanFor(OperationName.JobStore.PauseAll);
        span.Events.Should().BeEmpty("the exception goes to whoever catches it, not onto the span");
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.StatusDescription.Should().Be("the database is gone");
        span.GetTagItem(ErrorTypeTag).Should().Be(typeof(JobPersistenceException).FullName,
            "error.type is what is left of the exception's type on the span, so it has to stay");
    }

    /// <summary>
    /// The scheduler option reaches the decorator the container wraps around the store.
    /// </summary>
    [Test]
    public async Task TheSchedulerOption_TurnsTheStoreSpansExceptionEventsOff()
    {
        ServiceCollection services = new();
        services.AddQuartz(quartz => quartz.ConfigureScheduler(options =>
        {
            options.InstanceName = schedulerName;
            options.RecordExceptionSpanEvents = false;
        }));

        await using ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity("job", "jobs").StoreDurably().Build();
        await scheduler.AddJob(job);

        Func<Task> act = async () => await scheduler.AddJob(job);
        await act.Should().ThrowAsync<ObjectAlreadyExistsException>(
            "the in-memory store refuses a second job under the same key, which is a failure inside a store span");

        Activity failed;
        lock (stoppedActivities)
        {
            failed = stoppedActivities.Should().ContainSingle(a =>
                    a.OperationName == OperationName.JobStore.AddJob
                    && a.Status == ActivityStatusCode.Error
                    && Equals(a.GetTagItem(SchedulerNameTag), schedulerName))
                .Subject;
        }

        failed.Events.Should().BeEmpty("the scheduler was configured to record no exception events");
        failed.GetTagItem(ErrorTypeTag).Should().Be(typeof(ObjectAlreadyExistsException).FullName);
    }

    /// <summary>
    /// #3797: a store call must leave the caller's ambient activity exactly as it found it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Activity.Current" /> is an <see cref="System.Threading.AsyncLocal{T}" />: starting a
    /// span writes onto the execution context of whoever starts it, and stopping it puts the parent back
    /// onto the context of whoever stops it. Those used to be two different contexts — the span was
    /// started in the synchronous override and stopped in the asynchronous continuation — so as soon as
    /// the store suspended, the stop landed on a context that was then discarded and the caller was left
    /// with the span current for good.
    /// </para>
    /// <para>
    /// A store that suspends is the whole of the reproduction, which is why this one yields. A store that
    /// answers synchronously never left the one context and so never showed the bug, and a test written
    /// against the in-memory store would have passed throughout.
    /// </para>
    /// </remarks>
    [Test]
    public async Task AStoreCall_LeavesTheCallersAmbientActivityAsItFoundIt()
    {
        IJobStore store = await Decorated(SuspendingStore());

        using Activity caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();

        await store.PauseAll();

        Activity.Current.Should().BeSameAs(caller,
            "the store call is over, so the span it opened must no longer be current — left current, it "
            + "becomes the parent of the next one, and a scheduler's loop is one flow that lives as long "
            + "as the process");

        await store.PauseAll();
        await store.ResumeAll();

        lock (stoppedActivities)
        {
            stoppedActivities.Should().HaveCount(3).And.AllSatisfy(a => a.ParentSpanId.Should().Be(caller.SpanId,
                "each call was made by the caller, so each span is a sibling under it — they used to be a "
                + "chain, each one parented onto the one before"));
        }
    }

    /// <summary>
    /// And the parent is still taken, so a store call made inside a request lands in that request's
    /// trace rather than becoming a root of its own.
    /// </summary>
    [Test]
    public async Task AStoreCall_IsStillAChildOfWhateverWasCurrentWhenItWasMade()
    {
        IJobStore store = await Decorated(SuspendingStore());

        using Activity caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();

        await store.PauseAll();

        Activity span = SpanFor(OperationName.JobStore.PauseAll);
        span.ParentSpanId.Should().Be(caller.SpanId, "a store call belongs to whoever made it");
        span.TraceId.Should().Be(caller.TraceId);
    }

    /// <summary>
    /// With nothing current, a store call opens a trace of its own rather than inheriting one.
    /// </summary>
    [Test]
    public async Task AStoreCallOutsideAnyActivity_OpensATraceOfItsOwn()
    {
        IJobStore store = await Decorated(SuspendingStore());

        Activity.Current = null;
        await store.PauseAll();

        Activity.Current.Should().BeNull("there was nothing to put back");
        SpanFor(OperationName.JobStore.PauseAll).ParentSpanId.Should().Be(default(ActivitySpanId));
    }

    /// <summary>
    /// #4343, off: a store call made outside any activity emits no span, and the database span beneath
    /// it is dropped by a parent-based sampler rather than becoming a root of its own.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOff_ACallOutsideAnyActivity_EmitsNoSpanAndItsChildIsDropped()
    {
        using ParentBasedTracing tracing = new();
        IJobStore store = await DecoratedUnder(tracing, traceRootOperations: false);

        Activity.Current = null;
        await store.PauseAll();

        Activity.Current.Should().BeNull("the stand-in made current for the call is gone once it is over");
        tracing.Stopped.Should().BeEmpty(
            "no Quartz.JobStore span is a root, and the driver's span under the call is not sampled — with "
            + "nothing current it would have been a root of its own, one trace per query");
        tracing.ChildrenStarted.Should().Be(1, "the store still made its database call");

        lock (measurements)
        {
            measurements.Should().ContainSingle(m => Equals(m.Tags[OperationTag], OperationName.JobStore.PauseAll),
                "the operation histogram is recorded whether or not the call is traced");
        }
    }

    /// <summary>
    /// #4343, off: what is current during the call is no span. A listener on every source sees it start,
    /// on the default source, and it is not recorded and asks for no data — the two properties
    /// OpenTelemetry's processors skip an activity on.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOff_TheActivityCurrentDuringTheCall_IsNotRecorded()
    {
        using ActivitySource source = new($"Quartz.Tests.Store.{Guid.NewGuid():N}");
        using ActivityListener everything = new()
        {
            ShouldListenTo = static _ => true,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(everything);

        Activity duringCall = null;
        IJobStore inner = StubStore();
        A.CallTo(() => inner.PauseAll(A<CancellationToken>.Ignored)).ReturnsLazily(() =>
        {
            duringCall = Activity.Current;
            return default;
        });

        TracingJobStore store = new(inner, new Meters(meterFactory: null), TimeProvider.System, source, traceRootOperations: false);
        await store.Initialize(new SchedulerIdentity { SchedulerName = schedulerName, InstanceId = "node-1" });

        Activity.Current = null;
        await store.PauseAll();

        duringCall.Should().NotBeNull("the call is made current as something, so the driver's spans have a parent");
        duringCall.Source.Should().NotBeSameAs(source, "no sampler on the store's source is asked about it");
        duringCall.Recorded.Should().BeFalse();
        duringCall.IsAllDataRequested.Should().BeFalse();
        duringCall.IdFormat.Should().Be(ActivityIdFormat.W3C, "a parent-based sampler reads the W3C trace flags");
        duringCall.GetTagItem(SchedulerNameTag).Should().BeNull("nothing reads the tags of an activity no one records");
    }

    /// <summary>
    /// #4343, off, and the call throws: the exception reaches the caller, the stand-in is stopped, and
    /// the histogram still records the failure.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOff_AFailedCallOutsideAnyActivity_IsMeasuredAndLeavesNothingCurrent()
    {
        using ParentBasedTracing tracing = new();
        IJobStore store = await DecoratedUnder(tracing, traceRootOperations: false);
        A.CallTo(() => JobStores.Unwrap(store).ResumeAll(A<CancellationToken>.Ignored))
            .ReturnsLazily(() => Fail());

        Activity.Current = null;
        Func<Task> act = async () => await store.ResumeAll();
        await act.Should().ThrowAsync<JobPersistenceException>();

        Activity.Current.Should().BeNull();
        tracing.Stopped.Should().BeEmpty();

        lock (measurements)
        {
            measurements.Should().ContainSingle(m => Equals(m.Tags[OperationTag], OperationName.JobStore.ResumeAll))
                .Which.Tags.Should().ContainKey(ErrorTypeTag)
                .WhoseValue.Should().Be(typeof(JobPersistenceException).FullName);
        }

        static async ValueTask Fail()
        {
            await Task.Yield();
            throw new JobPersistenceException("the database is gone");
        }
    }

    /// <summary>
    /// #4343, off, and the store throws before it returns its <see cref="ValueTask" />: the call is
    /// deferred into the completer, so the stand-in is still stopped and nothing is left current.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOff_ASynchronousThrowOutsideAnyActivity_LeavesNothingCurrent()
    {
        using ParentBasedTracing tracing = new();
        IJobStore store = await DecoratedUnder(tracing, traceRootOperations: false);
        A.CallTo(() => JobStores.Unwrap(store).ResumeAll(A<CancellationToken>.Ignored))
            .Throws(new JobPersistenceException("the database is gone"));

        Activity.Current = null;
        Func<Task> act = async () => await store.ResumeAll();
        await act.Should().ThrowAsync<JobPersistenceException>();

        Activity.Current.Should().BeNull("the stand-in started for the call is stopped even though the store never returned");
        tracing.Stopped.Should().BeEmpty("no span is recorded for a call made outside any activity");
    }

    /// <summary>
    /// #4343, on: the default, which is today's shape — a store span as the root, the database span
    /// under it.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOn_ACallOutsideAnyActivity_IsTheRootOfItsChild()
    {
        using ParentBasedTracing tracing = new();
        IJobStore store = await DecoratedUnder(tracing, traceRootOperations: true);

        Activity.Current = null;
        await store.PauseAll();

        Activity storeSpan = tracing.Stopped.Should().ContainSingle(a => a.OperationName == OperationName.JobStore.PauseAll).Subject;
        storeSpan.ParentSpanId.Should().Be(default(ActivitySpanId), "nothing was current, so the store span is a root");

        Activity child = tracing.Stopped.Should().ContainSingle(a => a.OperationName == ParentBasedTracing.ChildName).Subject;
        child.ParentSpanId.Should().Be(storeSpan.SpanId);
        child.TraceId.Should().Be(storeSpan.TraceId);
    }

    /// <summary>
    /// #4343, off, inside the caller's activity: the rule is about the ambient activity, so a store call
    /// that has one keeps its span in the caller's trace.
    /// </summary>
    [Test]
    public async Task WithRootOperationsOff_ACallInsideTheCallersActivity_KeepsItsSpanInTheCallersTrace()
    {
        using ParentBasedTracing tracing = new();
        IJobStore store = await DecoratedUnder(tracing, traceRootOperations: false);

        Activity.Current = null;
        using (Activity caller = tracing.StartCaller())
        {
            await store.PauseAll();

            Activity.Current.Should().BeSameAs(caller);

            Activity storeSpan = tracing.Stopped.Should().ContainSingle(a => a.OperationName == OperationName.JobStore.PauseAll).Subject;
            storeSpan.ParentSpanId.Should().Be(caller.SpanId, "a store call belongs to whoever made it");
            storeSpan.TraceId.Should().Be(caller.TraceId);

            tracing.Stopped.Should().ContainSingle(a => a.OperationName == ParentBasedTracing.ChildName)
                .Which.ParentSpanId.Should().Be(storeSpan.SpanId);
        }
    }

    /// <summary>
    /// The scheduler option reaches the decorator the container wraps around the store.
    /// </summary>
    [Test]
    public async Task TheSchedulerOption_TurnsTheRootStoreSpansOff()
    {
        ServiceCollection services = new();
        services.AddQuartz(quartz => quartz.ConfigureScheduler(options =>
        {
            options.InstanceName = schedulerName;
            options.TraceRootStoreOperations = false;
        }));

        await using ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        Activity.Current = null;
        await scheduler.AddJob(JobBuilder.Create<NoOpJob>().WithIdentity("job", "jobs").StoreDurably().Build());

        lock (stoppedActivities)
        {
            stoppedActivities.Should().NotContain(a => a.OperationName == OperationName.JobStore.AddJob,
                "the call was made outside any activity and the scheduler was configured to trace no such call");
        }
    }

    /// <summary>
    /// #4375: the option reaches the ADO.NET store under the decorator, whose misfire and check-in loops
    /// apply it to their own passes.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void TheSchedulerOption_ReachesThePersistentStore(bool traceRootStoreOperations)
    {
        ServiceCollection services = new();
        services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options =>
            {
                options.InstanceName = schedulerName;
                options.TraceRootStoreOperations = traceRootStoreOperations;
            });
            quartz.UsePersistentStore(store => store.UseSqlite(SqliteFactory.Instance, "Data Source=:memory:"));
        });

        using ServiceProvider provider = services.BuildServiceProvider();
        IJobStore jobStore = provider.GetRequiredService<QuartzSchedulerResources>().JobStore;

        JobStores.Unwrap(jobStore).Should().BeAssignableTo<AdoJobStoreBase>()
            .Which.TraceRootStoreOperations.Should().Be(traceRootStoreOperations);
    }

    /// <summary>
    /// A pause that carries a reason is the pause it names: traced under that pause's span, with the
    /// same tags, and handed on with its details rather than as its reasonless twin.
    /// </summary>
    [Test]
    public async Task APauseWithAReasonIsTracedAsThePauseItIsAndHandedOnWithItsDetails()
    {
        IJobStore inner = StubStore();
        TriggerKey triggerKey = new("trigger", "triggers");
        JobKey jobKey = new("job", "jobs");
        PauseDetails details = new() { Reason = "maintenance", RequestedBy = "ops" };
        A.CallTo(() => inner.PauseTriggerWith(triggerKey, details, A<CancellationToken>.Ignored)).Returns(true);
        A.CallTo(() => inner.PauseJobWith(jobKey, details, A<CancellationToken>.Ignored)).Returns(true);
        A.CallTo(() => inner.PauseTriggersWith(A<IReadOnlyCollection<TriggerKey>>.Ignored, details, A<CancellationToken>.Ignored))
            .Returns(new List<TriggerKey> { triggerKey });
        A.CallTo(() => inner.PauseJobsWith(A<IReadOnlyCollection<JobKey>>.Ignored, details, A<CancellationToken>.Ignored))
            .Returns(new List<JobKey> { jobKey });

        IJobStore store = await Decorated(inner);

        (await store.PauseTriggerWith(triggerKey, details)).Should().BeTrue("the decorator answers what the store answered");
        (await store.PauseJobWith(jobKey, details)).Should().BeTrue();
        await store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals("triggers"), details);
        await store.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupEquals("jobs"), details);
        await store.PauseAllWith(details);
        (await store.PauseTriggersWith([triggerKey], details)).Should().Equal([triggerKey]);
        (await store.PauseJobsWith([jobKey], details)).Should().Equal([jobKey]);

        A.CallTo(() => inner.PauseTrigger(A<TriggerKey>.Ignored, A<CancellationToken>.Ignored)).MustNotHaveHappened();
        A.CallTo(() => inner.PauseTriggers(A<IReadOnlyCollection<TriggerKey>>.Ignored, A<CancellationToken>.Ignored)).MustNotHaveHappened();
        A.CallTo(() => inner.PauseJobs(A<IReadOnlyCollection<JobKey>>.Ignored, A<CancellationToken>.Ignored)).MustNotHaveHappened();
        A.CallTo(() => inner.PauseTriggerGroupsWith(A<GroupMatcher<TriggerKey>>.Ignored, details, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseJobGroupsWith(A<GroupMatcher<JobKey>>.Ignored, details, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseAllWith(details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        Activity triggerSpan = SpanFor(OperationName.JobStore.PauseTrigger);
        triggerSpan.GetTagItem(ActivityTags.TriggerName).Should().Be("trigger");
        SpanFor(OperationName.JobStore.PauseJob).GetTagItem(ActivityTags.JobName).Should().Be("job");
        SpanFor(OperationName.JobStore.PauseTriggerGroups);
        SpanFor(OperationName.JobStore.PauseJobGroups);
        SpanFor(OperationName.JobStore.PauseAll);
        SpanFor(OperationName.JobStore.PauseTriggers);
        SpanFor(OperationName.JobStore.PauseJobs);
    }

    /// <summary>
    /// The cost when nobody is watching, which is what makes wrapping every store affordable.
    /// </summary>
    [Test]
    public async Task WithNoListener_NothingIsCreatedAndTheInnerCallIsReturnedDirectly()
    {
        // A source of its own so that this test's own ActivityListener, which listens to "Quartz", is
        // not what it measures.
        using ActivitySource unlistened = new("Quartz.Tests.Unlistened");
        IJobStore inner = StubStore();

        TracingJobStore store = new(inner, new Meters(meterFactory: null), TimeProvider.System, unlistened);
        await store.Initialize(new SchedulerIdentity { SchedulerName = schedulerName, InstanceId = "node-0" });

        await store.PauseAll();

        PauseDetails details = new() { Reason = "quiet" };
        await store.PauseTriggerWith(new TriggerKey("t"), details);
        await store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.AnyGroup(), details);
        await store.PauseJobWith(new JobKey("j"), details);
        await store.PauseJobGroupsWith(GroupMatcher<JobKey>.AnyGroup(), details);
        await store.PauseAllWith(details);
        await store.PauseTriggersWith([new TriggerKey("t")], details);
        await store.PauseJobsWith([new JobKey("j")], details);

        lock (stoppedActivities)
        {
            stoppedActivities.Should().BeEmpty(
                "no listener on the source the store was handed means no activity to create, and the store "
                + "may not fall back to the Quartz source instead");
        }

        A.CallTo(() => inner.PauseTriggersWith(A<IReadOnlyCollection<TriggerKey>>.Ignored, details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseJobsWith(A<IReadOnlyCollection<JobKey>>.Ignored, details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => inner.PauseAll(A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseAllWith(details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseTriggerWith(new TriggerKey("t"), details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseJobWith(new JobKey("j"), details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseTriggerGroupsWith(A<GroupMatcher<TriggerKey>>.Ignored, details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
        A.CallTo(() => inner.PauseJobGroupsWith(A<GroupMatcher<JobKey>>.Ignored, details, A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The identity hazard the decorator introduces, pinned at the level an application sees it.
    /// </summary>
    [Test]
    public async Task ADecoratedStore_StillReportsWhatTheSchedulerIsBuiltOn()
    {
        ServiceCollection services = new();
        services.AddQuartz(quartz => quartz.ConfigureScheduler(options => options.InstanceName = "metadata-check"));

        await using ServiceProvider provider = services.BuildServiceProvider();
        IScheduler scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        SchedulerMetadata metadata = await scheduler.GetMetadata();

        metadata.JobStoreTypeName.Should().Contain(nameof(RAMJobStore),
            "the type a scheduler reports is the store that keeps the data, not the tracing layer over "
            + "it — that name is what the dashboard shows and what the startup log line says");

        metadata.JobStorePersistent.Should().BeFalse(
            "persistence is a question about behaviour, which the decorator forwards");
        metadata.JobStoreClustered.Should().BeFalse();
    }

    /// <summary>
    /// And the enlistment check, which reads the scheduler's store to decide whether an ambient
    /// transaction can be honoured at all. Behind the decorator it must still find the ADO store.
    /// </summary>
    [Test]
    public void ADecoratedPersistentStore_IsStillFoundByTheEnlistmentCheck()
    {
        IJobStore decorated = new TracingJobStore(
            TestJobStores.Tx(),
            new Meters(meterFactory: null),
            TimeProvider.System);

        JobStores.Unwrap(decorated).Should().BeOfType<LocalTransactionJobStore>(
            "SchedulerEnlistmentExtensions refuses an enlistment when the store is not an AdoJobStoreBase, "
            + "and a bare type test on a wrapped store would refuse every enlistment there is");

        decorated.SupportsPersistence.Should().BeTrue();
    }

    /// <summary>
    /// A store whose calls actually suspend, which is what a database-backed one does and what the
    /// execution-context leak needed to show itself.
    /// </summary>
    private static IJobStore SuspendingStore()
    {
        IJobStore store = StubStore();

        A.CallTo(() => store.PauseAll(A<CancellationToken>.Ignored)).ReturnsLazily(() => Suspend());
        A.CallTo(() => store.ResumeAll(A<CancellationToken>.Ignored)).ReturnsLazily(() => Suspend());

        return store;

        static async ValueTask Suspend() => await Task.Yield();
    }

    /// <summary>
    /// A store on <paramref name="tracing" />'s own source, whose <c>PauseAll</c> suspends inside a span
    /// the driver opens, as a database-backed store's command does.
    /// </summary>
    private async Task<IJobStore> DecoratedUnder(ParentBasedTracing tracing, bool traceRootOperations)
    {
        IJobStore inner = StubStore();
        A.CallTo(() => inner.PauseAll(A<CancellationToken>.Ignored)).ReturnsLazily(() => tracing.Query());

        SchedulerIdentity identity = new() { SchedulerName = schedulerName, InstanceId = "node-1" };
        TracingJobStore store = new(
            inner,
            new Meters(meterFactory: null),
            TimeProvider.System,
            tracing.StoreSource,
            traceRootOperations: traceRootOperations);
        await store.Initialize(identity);
        return store;
    }

    private static IJobStore StubStore()
    {
        IJobStore store = A.Fake<IJobStore>();

        // The one member whose result the decorator reads. A fake's default is a null list, which is not
        // something any store returns.
        A.CallTo(() => store.AcquireNextTriggers(A<TriggerAcquisitionRequest>.Ignored, A<CancellationToken>.Ignored))
            .Returns(new ValueTask<List<IOperableTrigger>>(new List<IOperableTrigger>()));

        return store;
    }

    private async Task<IJobStore> Decorated(IJobStore inner, bool recordExceptionEvents = true)
    {
        SchedulerIdentity identity = new() { SchedulerName = schedulerName, InstanceId = "node-1" };
        await inner.Initialize(identity);

        TracingJobStore store = new(inner, new Meters(meterFactory: null), TimeProvider.System, recordExceptionEvents);
        await store.Initialize(identity);
        return store;
    }

    /// <summary>
    /// Calls every member the decorator traces, so the snapshot below is the complete set of names.
    /// </summary>
    private static async Task ExerciseEveryTracedOperation(IJobStore store)
    {
        JobKey jobKey = new("job", "jobs");
        TriggerKey triggerKey = new("trigger", "triggers");
        IJobDetail job = JobBuilder.Create<NoOpJob>().WithIdentity(jobKey).Build();
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .ForJob(jobKey).WithIdentity(triggerKey).StartNow().Build();

        await store.ScheduleJob(job, trigger);
        await store.ScheduleJobs(new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>>());
        await store.AddJob(job, AddJobOptions.Replacing);
        await store.AddTrigger(trigger, AddTriggerOptions.Replacing);
        await store.StoreTrigger(trigger, TriggerConflict.Keep);
        await store.AddCalendar("calendar", new Quartz.Impl.Calendar.BaseCalendar());
        await store.DeleteJob(jobKey);
        await store.DeleteJobs([jobKey]);
        await store.DeleteJobs(GroupMatcher<JobKey>.AnyGroup());
        await store.DeleteTrigger(triggerKey);
        await store.DeleteTriggers([triggerKey]);
        await store.DeleteTriggers(GroupMatcher<TriggerKey>.AnyGroup());
        await store.DeleteCalendar("calendar");
        await store.ReplaceTrigger(triggerKey, trigger);
        // A replace that keeps a pause, which begins the replace's own span: the snapshot has no name for it.
        await store.ReplaceTriggerWith(triggerKey, trigger, RescheduleJobOptions.KeepingPause);
        await store.UpdateTriggerDetails(triggerKey, new TriggerDetailsUpdate());
        await store.ResetTriggerFromErrorState(triggerKey);
        await store.ResetTriggersFromErrorState([triggerKey]);
        await store.PauseTrigger(triggerKey);
        await store.PauseTriggerGroups(GroupMatcher<TriggerKey>.AnyGroup());
        await store.PauseTriggers([triggerKey]);
        await store.PauseJob(jobKey);
        await store.PauseJobGroups(GroupMatcher<JobKey>.AnyGroup());
        await store.PauseJobs([jobKey]);
        await store.ResumeTrigger(triggerKey);
        await store.ResumeTriggerGroups(GroupMatcher<TriggerKey>.AnyGroup());
        await store.ResumeTriggers([triggerKey]);
        await store.ResumeJob(jobKey);
        await store.ResumeJobGroups(GroupMatcher<JobKey>.AnyGroup());
        await store.ResumeJobs([jobKey]);
        await store.PauseAll();
        await store.ResumeAll();
        // The pauses that carry a reason, which begin their reasonless twins' spans rather than names of
        // their own: the snapshot below has none for them.
        await store.PauseTriggerWith(triggerKey, new PauseDetails { Reason = "traced" });
        await store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.AnyGroup(), new PauseDetails());
        await store.PauseJobWith(jobKey, new PauseDetails());
        await store.PauseJobGroupsWith(GroupMatcher<JobKey>.AnyGroup(), new PauseDetails());
        await store.PauseAllWith(new PauseDetails());
        await store.Clear();
        await store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UnixEpoch,
            MaxCount = 1,
            TimeWindow = TimeSpan.Zero,
        });
        await store.ReleaseAcquiredTrigger(trigger);
        await store.TriggersFired([trigger]);
        await store.TriggeredJobComplete(trigger, job, SchedulerInstruction.NoInstruction);
        await store.RequestInterrupt("fired-elsewhere");

        // A read, made after every check-in off any caller's flow, and so given no span: the snapshot below
        // has none for it.
        await store.GetInterruptRequests();
    }

    private Activity SpanFor(string operationName)
    {
        lock (stoppedActivities)
        {
            return stoppedActivities.Should().ContainSingle(a => a.OperationName == operationName).Subject;
        }
    }

    private sealed record RecordedMeasurement(string Unit, double Value, Dictionary<string, object> Tags);

    public sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
