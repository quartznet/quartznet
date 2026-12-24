using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FakeItEasy;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.Calendar;
using Quartz.Spi;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

public class JobStoreSupportTest
{
    private TestJobStoreSupport jobStoreSupport;
    private IDriverDelegate driverDelegate;

    [SetUp]
    public void SetUp()
    {
        jobStoreSupport = new TestJobStoreSupport();
        driverDelegate = A.Fake<IDriverDelegate>();
        jobStoreSupport.DirectDelegate = driverDelegate;
        jobStoreSupport.DirectSignaler = A.Fake<ISchedulerSignaler>();
    }

    [Test]
    public async Task TestRecoverMisfiredJobs_ShouldCheckForMisfiredTriggersInStateWaiting()
    {
        await jobStoreSupport.RecoverMisfiredJobs(null, false);

        A.CallTo(() => driverDelegate.HasMisfiredTriggersInState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.That.IsEqualTo(AdoConstants.StateWaiting),
            A<DateTimeOffset>.Ignored,
            A<int>.Ignored,
            A<IList<TriggerKey>>.Ignored,
            CancellationToken.None)).MustHaveHappened();
    }

    [Test]
    public async Task RecoverMisfiredJobs_ShouldUseOptimizedPath_WhenNextVersionDelegate()
    {
        // Arrange: delegate implements INextVersionDelegate
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        var triggerKey = new TriggerKey("misfired1", "g1");
        IOperableTrigger trigger = CreateTestTrigger("misfired1");
        trigger.SetNextFireTimeUtc(SystemTime.UtcNow() - TimeSpan.FromMinutes(10));

        // HasMisfiredTriggersInState populates the result list via callback
        A.CallTo(() => nvDelegate.HasMisfiredTriggersInState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset>.Ignored,
            A<int>.Ignored,
            A<ICollection<TriggerKey>>.Ignored,
            A<CancellationToken>.Ignored))
            .Invokes((ConnectionAndTransactionHolder _, string _, DateTimeOffset _, int _, ICollection<TriggerKey> list, CancellationToken _) =>
            {
                list.Add(triggerKey);
            })
            .Returns(Task.FromResult(false));

        A.CallTo(() => nvDelegate.SelectTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((IOperableTrigger) trigger));

        // Act
        await jobStoreSupport.RecoverMisfiredJobs(null, false);

        // Assert: optimized delegate method called
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).UpdateMisfiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset?>.Ignored,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        // Assert: StoreTrigger path NOT taken (no TriggerExists check, no UpdateTrigger)
        A.CallTo(() => nvDelegate.TriggerExists(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<TriggerKey>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    /// <summary>
    /// The missed fire time is kept for a policy that fires the trigger now, whose firing is for it, and not
    /// for one that moves the trigger on, however soon the next time of its schedule is.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    [NonParallelizable]
    public async Task RecoverMisfiredJobs_KeepsTheMissedTimeOnlyForAPolicyThatFiresNow(bool firesNow)
    {
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).HasMisfireOriginalFireTimeColumn).Returns(true);
        jobStoreSupport.DirectDelegate = nvDelegate;

        // Fires every ten minutes, and next in 200 ms: near enough to be taken for now.
        DateTimeOffset missed = new DateTimeOffset(2025, 6, 15, 10, 20, 0, TimeSpan.Zero);
        DateTimeOffset now = missed.AddMinutes(10).AddMilliseconds(-200);
        SimpleScheduleBuilder everyTenMinutes = SimpleScheduleBuilder.RepeatMinutelyForever(10);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("misfired1", "g1")
            .ForJob("j1", "jg1")
            .StartAt(missed)
            .WithSchedule(firesNow
                ? everyTenMinutes.WithMisfireHandlingInstructionNowWithRemainingCount()
                : everyTenMinutes.WithMisfireHandlingInstructionNextWithRemainingCount())
            .Build();
        trigger.SetNextFireTimeUtc(missed);

        A.CallTo(() => nvDelegate.HasMisfiredTriggersInState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset>.Ignored,
            A<int>.Ignored,
            A<ICollection<TriggerKey>>.Ignored,
            A<CancellationToken>.Ignored))
            .Invokes((ConnectionAndTransactionHolder _, string _, DateTimeOffset _, int _, ICollection<TriggerKey> list, CancellationToken _) =>
            {
                list.Add(trigger.Key);
            })
            .Returns(Task.FromResult(false));
        A.CallTo(() => nvDelegate.SelectTrigger(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(trigger));

        Func<DateTimeOffset> originalUtcNow = SystemTime.UtcNow;
        try
        {
            SystemTime.UtcNow = () => now;
            await jobStoreSupport.RecoverMisfiredJobs(null, false);
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }

        DateTimeOffset? kept = firesNow ? missed : null;
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).UpdateMisfiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            trigger,
            AdoConstants.StateWaiting,
            kept,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task RecoverMisfiredJobs_ShouldFallBackToLegacyPath_WhenNotNextVersionDelegate()
    {
        // Arrange: plain IDriverDelegate (does NOT implement INextVersionDelegate)
        var triggerKey = new TriggerKey("misfired1", "g1");
        IOperableTrigger trigger = CreateTestTrigger("misfired1");
        trigger.SetNextFireTimeUtc(SystemTime.UtcNow() - TimeSpan.FromMinutes(10));

        A.CallTo(() => driverDelegate.HasMisfiredTriggersInState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset>.Ignored,
            A<int>.Ignored,
            A<ICollection<TriggerKey>>.Ignored,
            A<CancellationToken>.Ignored))
            .Invokes((ConnectionAndTransactionHolder _, string _, DateTimeOffset _, int _, ICollection<TriggerKey> list, CancellationToken _) =>
            {
                list.Add(triggerKey);
            })
            .Returns(Task.FromResult(false));

        A.CallTo(() => driverDelegate.SelectTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((IOperableTrigger) trigger));

        // Act
        await jobStoreSupport.RecoverMisfiredJobs(null, false);

        // Assert: legacy StoreTrigger path taken (TriggerExists called)
        A.CallTo(() => driverDelegate.TriggerExists(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task RecoverMisfiredJobs_ShouldCacheCalendars_AcrossBatch()
    {
        // Arrange: delegate implements INextVersionDelegate
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        // Disable field-level calendarCache so the test validates the batch cache,
        // not the existing RetrieveCalendar lazy-cache (which is active when Clustered=false).
        jobStoreSupport.Clustered = true;

        string calendarName = "shared-cal";

        // Two triggers sharing the same calendar
        var key1 = new TriggerKey("misfired1", "g1");
        var key2 = new TriggerKey("misfired2", "g1");

        IOperableTrigger trigger1 = CreateTestTrigger("misfired1");
        trigger1.SetNextFireTimeUtc(SystemTime.UtcNow() - TimeSpan.FromMinutes(10));
        trigger1.CalendarName = calendarName;

        IOperableTrigger trigger2 = CreateTestTrigger("misfired2");
        trigger2.SetNextFireTimeUtc(SystemTime.UtcNow() - TimeSpan.FromMinutes(5));
        trigger2.CalendarName = calendarName;

        A.CallTo(() => nvDelegate.HasMisfiredTriggersInState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset>.Ignored,
            A<int>.Ignored,
            A<ICollection<TriggerKey>>.Ignored,
            A<CancellationToken>.Ignored))
            .Invokes((ConnectionAndTransactionHolder _, string _, DateTimeOffset _, int _, ICollection<TriggerKey> list, CancellationToken _) =>
            {
                list.Add(key1);
                list.Add(key2);
            })
            .Returns(Task.FromResult(false));

        A.CallTo(() => nvDelegate.SelectTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            key1,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((IOperableTrigger) trigger1));

        A.CallTo(() => nvDelegate.SelectTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            key2,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((IOperableTrigger) trigger2));

        A.CallTo(() => nvDelegate.SelectCalendar(
            A<ConnectionAndTransactionHolder>.Ignored,
            calendarName,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((ICalendar) new BaseCalendar()));

        // Act
        await jobStoreSupport.RecoverMisfiredJobs(null, false);

        // Assert: calendar retrieved only once despite two triggers
        A.CallTo(() => nvDelegate.SelectCalendar(
            A<ConnectionAndTransactionHolder>.Ignored,
            calendarName,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        // Assert: both triggers updated via optimized path
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).UpdateMisfiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.Ignored,
            A<string>.Ignored,
            A<DateTimeOffset?>.Ignored,
            A<CancellationToken>.Ignored)).MustHaveHappenedTwiceExactly();
    }

    [Test]
    public async Task TestRemoveTrigger_ShouldDeleteFiredTriggersForTriggerKey()
    {
        var triggerKey = new TriggerKey("testTrigger", "testGroup");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        var firedRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_123"
        };

        A.CallTo(() => driverDelegate.SelectJobForTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<Spi.ITypeLoadHelper>.Ignored,
            A<bool>.Ignored,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IJobDetail>(null));

        A.CallTo(() => driverDelegate.SelectFiredTriggerRecords(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey.Name,
            triggerKey.Group,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[] { firedRecord }));

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_123",
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        A.CallTo(() => driverDelegate.DeleteTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        await jobStoreSupport.CallRemoveTrigger(conn, triggerKey);

        A.CallTo(() => driverDelegate.SelectFiredTriggerRecords(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey.Name,
            triggerKey.Group,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_123",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// Replacing a trigger leaves the fired-trigger rows of its executions alone. A replaced trigger keeps
    /// its identity and its job, so an execution the row records is still one to finish or to recover —
    /// and re-applying an application's <c>AddTrigger</c> registrations on start replaces every trigger it
    /// declares, before recovery has read a row of the run the kill interrupted (#3759).
    /// </summary>
    [Test]
    public async Task TestReplaceTrigger_ShouldKeepFiredTriggersForTriggerKey()
    {
        var triggerKey = new TriggerKey("t1", "g1");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateConcurrentJob();

        A.CallTo(() => driverDelegate.SelectJobForTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<Spi.ITypeLoadHelper>.Ignored,
            false,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IJobDetail>(job));

        A.CallTo(() => driverDelegate.DeleteTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        // The row of an execution still running: the replace reads the trigger's fired rows to cancel its
        // reservations (#4323), and leaves this one alone.
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecords(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey.Name,
            triggerKey.Group,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[]
        {
            new FiredTriggerRecord
            {
                FireInstanceId = "executing-fire-id",
                FireInstanceState = AdoConstants.StateExecuting,
                TriggerKey = triggerKey,
                SchedulerInstanceId = "TestInstanceId",
            },
        }));

        (await jobStoreSupport.CallReplaceTrigger(conn, triggerKey, CreateTestTrigger())).Should().BeTrue();

        A.CallTo(() => driverDelegate.DeleteTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.InsertTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.That.Matches(t => t.Key.Equals(triggerKey)),
            AdoConstants.StateWaiting,
            job,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        // A replacement is not a removal: the rows record executions of the job, which is still there.
        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    /// <summary>
    /// The same rule on the delegate shape that deletes by key in one statement.
    /// </summary>
    [Test]
    public async Task TestReplaceTrigger_NextVersionDelegate_ShouldKeepFiredTriggersForTriggerKey()
    {
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        var triggerKey = new TriggerKey("t1", "g1");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateConcurrentJob();

        A.CallTo(() => nvDelegate.SelectJobForTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<Spi.ITypeLoadHelper>.Ignored,
            false,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IJobDetail>(job));

        A.CallTo(() => nvDelegate.DeleteTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        (await jobStoreSupport.CallReplaceTrigger(conn, triggerKey, CreateTestTrigger())).Should().BeTrue();

        A.CallTo(() => ((INextVersionDelegate) nvDelegate).DeleteFiredTriggers(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<TriggerKey>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();

        A.CallTo(() => nvDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task TestRemoveJob_ShouldDeleteFiredTriggersForJobKey()
    {
        // Arrange: delegate implements INextVersionDelegate
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        var jobKey = new JobKey("testJob", "testGroup");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        // No triggers exist in QRTZ_TRIGGERS for this job
        A.CallTo(() => nvDelegate.SelectTriggerNamesForJob(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IReadOnlyCollection<TriggerKey>>(Array.Empty<TriggerKey>()));

        A.CallTo(() => nvDelegate.DeleteJobDetail(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        // Act
        await jobStoreSupport.CallRemoveJob(conn, jobKey);

        // Assert: fired triggers for this job key should be cleaned up
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).DeleteFiredTriggers(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task TestRemoveJob_FallbackPath_ShouldDeleteFiredTriggersForJobKey()
    {
        // Arrange: plain IDriverDelegate (does NOT implement INextVersionDelegate)
        var jobKey = new JobKey("testJob", "testGroup");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        // No triggers exist in QRTZ_TRIGGERS for this job
        A.CallTo(() => driverDelegate.SelectTriggerNamesForJob(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IReadOnlyCollection<TriggerKey>>(Array.Empty<TriggerKey>()));

        var firedRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_456"
        };

        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey.Name,
            jobKey.Group,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[] { firedRecord }));

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_456",
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        A.CallTo(() => driverDelegate.DeleteJobDetail(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey,
            A<CancellationToken>.Ignored)).Returns(Task.FromResult(1));

        // Act
        await jobStoreSupport.CallRemoveJob(conn, jobKey);

        // Assert: fallback path should select then delete individual fired triggers
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(
            A<ConnectionAndTransactionHolder>.Ignored,
            jobKey.Name,
            jobKey.Group,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_456",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task TestExecuteInNonManagedTXLock_RetriesOnTransientException()
    {
        int callCount = 0;
        var store = CreateRetryTestStore();

        // Callback fails with transient exception on first call, succeeds on second
        string result = await store.CallExecuteInNonManagedTXLock<string>(conn =>
        {
            callCount++;
            if (callCount == 1)
            {
                throw new JobPersistenceException("transient", new TransientTestException());
            }
            return Task.FromResult("success");
        }, CancellationToken.None);

        result.Should().Be("success");
        callCount.Should().Be(2);
    }

    [Test]
    public async Task TestExecuteInNonManagedTXLock_StopsRetryingAfterMaxRetries()
    {
        int callCount = 0;
        var store = CreateRetryTestStore(maxTransientRetries: 2);

        // Callback always throws transient exception
        Func<Task> act = async () => await store.CallExecuteInNonManagedTXLock<string>(conn =>
        {
            callCount++;
            throw new JobPersistenceException("transient", new TransientTestException());
        }, CancellationToken.None);

        await act.Should().ThrowAsync<JobPersistenceException>();
        // Initial attempt + 2 retries = 3 total
        callCount.Should().Be(3);
    }

    [Test]
    public async Task TestExecuteInNonManagedTXLock_DoesNotRetryNonTransientException()
    {
        int callCount = 0;
        var store = CreateRetryTestStore();

        // Non-transient exception should not be retried
        Func<Task> act = async () => await store.CallExecuteInNonManagedTXLock<string>(conn =>
        {
            callCount++;
            throw new JobPersistenceException("non-transient");
        }, CancellationToken.None);

        await act.Should().ThrowAsync<JobPersistenceException>().WithMessage("non-transient");
        callCount.Should().Be(1);
    }

    [Test]
    public async Task TestExecuteInNonManagedTXLock_NoRetryWhenMaxTransientRetriesIsZero()
    {
        int callCount = 0;
        var store = CreateRetryTestStore(maxTransientRetries: 0);

        // With MaxTransientRetries = 0, transient exceptions should not be retried
        Func<Task> act = async () => await store.CallExecuteInNonManagedTXLock<string>(conn =>
        {
            callCount++;
            throw new JobPersistenceException("transient", new TransientTestException());
        }, CancellationToken.None);

        await act.Should().ThrowAsync<JobPersistenceException>();
        callCount.Should().Be(1);
    }

    /// <summary>
    /// The store repeats a completion it cannot save until it is saved, <c>DbRetryInterval</c> apart. The first
    /// failure is reported before the second attempt; only every fourth was, so on the defaults an error that is
    /// not transient went unreported for 45 seconds.
    /// </summary>
    [TestCase(1, new[] { "failed", "reported", "saved" })]
    [TestCase(5, new[] { "failed", "reported", "failed", "failed", "failed", "failed", "reported", "saved" })]
    public async Task ACompletionThatCannotBeSavedIsReportedFromItsFirstFailure(int failures, string[] expected)
    {
        List<string> happened = new List<string>();
        InvalidOperationException cause = new InvalidOperationException("not transient");
        A.CallTo(() => driverDelegate.DeleteFiredTrigger(A<ConnectionAndTransactionHolder>._, A<string>._, A<CancellationToken>._))
            .Invokes(() => happened.Add(happened.Count(x => x == "failed") < failures ? "failed" : "saved"))
            .ReturnsLazily(() => happened[happened.Count - 1] == "failed" ? throw cause : Task.FromResult(1));
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        A.CallTo(() => signaler.NotifySchedulerListenersError(
                A<string>._, A<SchedulerException>.That.Matches(x => x.GetBaseException() == cause), A<CancellationToken>._))
            .Invokes(() => happened.Add("reported"));
        jobStoreSupport.DirectSignaler = signaler;
        jobStoreSupport.LockHandler = new SimpleSemaphore();
        jobStoreSupport.DbRetryInterval = TimeSpan.Zero;

        await jobStoreSupport.TriggeredJobComplete(CreateTestTrigger(), CreateConcurrentJob(), SchedulerInstruction.NoInstruction);

        happened.Should().Equal(expected);
    }

    /// <summary>
    /// The store's loops divide by the threshold, so zero ended a loop at its first failure instead of
    /// quietening the log: this completion was never saved.
    /// </summary>
    [TestCase(0)]
    [TestCase(-4)]
    public async Task AnErrorLogThresholdBelowOneReportsEveryFailure(int threshold)
    {
        jobStoreSupport.RetryableActionErrorLogThreshold = threshold;

        await ACompletionThatCannotBeSavedIsReportedFromItsFirstFailure(2, new[] { "failed", "reported", "failed", "reported", "saved" });
    }

    [Test]
    public async Task ACompletionTheCallerCancelsIsNotReportedAsAStoreFailure()
    {
        using CancellationTokenSource cancellation = new CancellationTokenSource();
        A.CallTo(() => driverDelegate.DeleteFiredTrigger(A<ConnectionAndTransactionHolder>._, A<string>._, A<CancellationToken>._))
            .Invokes(() => cancellation.Cancel())
            .ThrowsAsync(new OperationCanceledException());
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        jobStoreSupport.DirectSignaler = signaler;
        jobStoreSupport.LockHandler = new SimpleSemaphore();

        Func<Task> complete = () => jobStoreSupport.TriggeredJobComplete(CreateTestTrigger(), CreateConcurrentJob(), SchedulerInstruction.NoInstruction, cancellation.Token);

        await complete.Should().ThrowAsync<OperationCanceledException>();
        A.CallTo(() => signaler.NotifySchedulerListenersError(A<string>._, A<SchedulerException>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public async Task TriggerFired_ReturnsNull_WhenDisallowConcurrentJobAlreadyExecuting()
    {
        // Arrange: delegate implements INextVersionDelegate
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        IJobDetail job = CreateDisallowConcurrentJob();

        A.CallTo(() => nvDelegate.SelectTriggerState(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateAcquired));
        GivenReservation(nvDelegate, trigger);
        A.CallTo(() => nvDelegate.SelectJobDetail(conn, trigger.JobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).IsJobCurrentlyExecuting(conn, trigger.JobKey.Name, trigger.JobKey.Group, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));

        // Act
        TriggerFiredBundle result = await jobStoreSupport.CallTriggerFired(conn, trigger);

        // Assert: should return null and NOT proceed to UpdateFiredTrigger
        result.Should().BeNull();
        A.CallTo(() => nvDelegate.UpdateFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.Ignored,
            A<string>.Ignored,
            A<IJobDetail>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task TriggerFired_Proceeds_WhenDisallowConcurrentJobNotExecuting()
    {
        // Arrange: delegate implements INextVersionDelegate
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        IJobDetail job = CreateDisallowConcurrentJob();

        A.CallTo(() => nvDelegate.SelectTriggerState(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateAcquired));
        GivenReservation(nvDelegate, trigger);
        A.CallTo(() => nvDelegate.SelectJobDetail(conn, trigger.JobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).IsJobCurrentlyExecuting(conn, trigger.JobKey.Name, trigger.JobKey.Group, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(false));

        // Act
        TriggerFiredBundle result = await jobStoreSupport.CallTriggerFired(conn, trigger);

        // Assert: check passed, UpdateFiredTrigger must have been called
        A.CallTo(() => nvDelegate.UpdateFiredTrigger(conn, trigger, AdoConstants.StateExecuting, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task TriggerFired_SkipsConcurrencyCheck_WhenConcurrentExecutionAllowed()
    {
        // Arrange: job allows concurrent execution
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;

        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        IJobDetail job = CreateConcurrentJob();

        A.CallTo(() => nvDelegate.SelectTriggerState(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateAcquired));
        GivenReservation(nvDelegate, trigger);
        A.CallTo(() => nvDelegate.SelectJobDetail(conn, trigger.JobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));

        // Act
        await jobStoreSupport.CallTriggerFired(conn, trigger);

        // Assert: IsJobCurrentlyExecuting should NOT be called
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).IsJobCurrentlyExecuting(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task TriggerFired_FallsBackToSelectFiredTriggers_WhenNotNextVersionDelegate()
    {
        // Arrange: plain IDriverDelegate (does NOT implement INextVersionDelegate)
        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        IJobDetail job = CreateDisallowConcurrentJob();

        A.CallTo(() => driverDelegate.SelectTriggerState(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateAcquired));
        GivenReservation(driverDelegate, trigger);
        A.CallTo(() => driverDelegate.SelectJobDetail(conn, trigger.JobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));

        // Fallback path: SelectFiredTriggerRecordsByJob returns an EXECUTING record
        FiredTriggerRecord executingRecord = new FiredTriggerRecord
        {
            FireInstanceId = "other-fire-id",
            FireInstanceState = AdoConstants.StateExecuting,
            SchedulerInstanceId = "other-instance",
        };
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(conn, trigger.JobKey.Name, trigger.JobKey.Group, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[] { executingRecord }));

        // Act
        TriggerFiredBundle result = await jobStoreSupport.CallTriggerFired(conn, trigger);

        // Assert: should use fallback and still block
        result.Should().BeNull();
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(conn, trigger.JobKey.Name, trigger.JobKey.Group, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.UpdateFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.Ignored,
            A<string>.Ignored,
            A<IJobDetail>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task StoreTrigger_PreservesPreviousFireTimeUtc_WhenReplacingExistingTrigger()
    {
        // Arrange
        var triggerKey = new TriggerKey("t1", "g1");
        var jobKey = new JobKey("j1", "jg1");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        DateTimeOffset previousFireTime = new DateTimeOffset(2024, 6, 15, 10, 0, 0, TimeSpan.Zero);

        IJobDetail job = JobBuilder.Create<ConcurrentTestJob>()
            .WithIdentity(jobKey)
            .Build();

        // The new trigger (as would be constructed during app restart) has null PreviousFireTimeUtc
        IOperableTrigger newTrigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();

        // The existing trigger in the DB has PreviousFireTimeUtc set from a prior execution
        IOperableTrigger existingTrigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();
        existingTrigger.SetPreviousFireTimeUtc(previousFireTime);

        // TriggerExists returns true (trigger already in DB)
        A.CallTo(() => driverDelegate.TriggerExists(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));

        // IsTriggerGroupPaused returns false
        A.CallTo(() => driverDelegate.IsTriggerGroupPaused(conn, A<string>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(false));

        // SelectTrigger returns the existing trigger with PreviousFireTimeUtc set
        A.CallTo(() => driverDelegate.SelectTrigger(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult((IOperableTrigger) existingTrigger));

        // Act
        await jobStoreSupport.CallStoreTrigger(conn, newTrigger, job, replaceExisting: true);

        // Assert: PreviousFireTimeUtc should be preserved from the existing trigger
        newTrigger.GetPreviousFireTimeUtc().Should().Be(previousFireTime,
            "PreviousFireTimeUtc should be preserved from the existing trigger when replacing (#1834)");

        // Verify UpdateTrigger was called (not InsertTrigger)
        A.CallTo(() => driverDelegate.UpdateTrigger(conn, newTrigger, A<string>.Ignored, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task StoreTrigger_DoesNotOverridePreviousFireTimeUtc_WhenNewTriggerAlreadyHasIt()
    {
        // Arrange
        var triggerKey = new TriggerKey("t1", "g1");
        var jobKey = new JobKey("j1", "jg1");
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        DateTimeOffset newPreviousFireTime = new DateTimeOffset(2024, 7, 1, 12, 0, 0, TimeSpan.Zero);

        IJobDetail job = JobBuilder.Create<ConcurrentTestJob>()
            .WithIdentity(jobKey)
            .Build();

        // The new trigger already has PreviousFireTimeUtc set
        IOperableTrigger newTrigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();
        newTrigger.SetPreviousFireTimeUtc(newPreviousFireTime);

        // TriggerExists returns true
        A.CallTo(() => driverDelegate.TriggerExists(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));

        A.CallTo(() => driverDelegate.IsTriggerGroupPaused(conn, A<string>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(false));

        // Act
        await jobStoreSupport.CallStoreTrigger(conn, newTrigger, job, replaceExisting: true);

        // Assert: should keep the new trigger's own PreviousFireTimeUtc, not query the existing one
        newTrigger.GetPreviousFireTimeUtc().Should().Be(newPreviousFireTime);

        // SelectTrigger should NOT have been called since newTrigger already had PreviousFireTimeUtc
        A.CallTo(() => driverDelegate.SelectTrigger(conn, triggerKey, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    [TestCase(AdoConstants.StatePaused)]
    [TestCase(AdoConstants.StateBlocked)]
    [TestCase(AdoConstants.StatePausedBlocked)]
    [TestCase(AdoConstants.StateWaiting)]
    [TestCase(AdoConstants.StateComplete)]
    [TestCase(AdoConstants.StateError)]
    public async Task StoreCalendar_PreservesTriggerState_WhenUpdatingTriggers(string originalState)
    {
        // Arrange
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var calName = "testCal";
        ICalendar calendar = new BaseCalendar();
        var triggerKey = new TriggerKey("t1", "g1");
        var jobKey = new JobKey("j1", "jg1");

        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();

        IJobDetail job = JobBuilder.Create<ConcurrentTestJob>()
            .WithIdentity(jobKey)
            .Build();

        A.CallTo(() => driverDelegate.CalendarExists(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));
        A.CallTo(() => driverDelegate.UpdateCalendar(conn, calName, calendar, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(1));
        A.CallTo(() => driverDelegate.SelectTriggersForCalendar(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(new[] { trigger }));
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(originalState));
        A.CallTo(() => driverDelegate.TriggerExists(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));
        A.CallTo(() => driverDelegate.SelectJobDetail(conn, jobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));

        // Act
        await jobStoreSupport.CallStoreCalendar(conn, calName, calendar, replaceExisting: true, updateTriggers: true);

        // Assert: UpdateTrigger should be called with the original state preserved
        A.CallTo(() => driverDelegate.UpdateTrigger(conn, trigger, originalState, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task StoreCalendar_SkipsDeletedTriggers_WhenUpdatingTriggers()
    {
        // Arrange
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var calName = "testCal";
        ICalendar calendar = new BaseCalendar();
        var triggerKey = new TriggerKey("t1", "g1");
        var jobKey = new JobKey("j1", "jg1");

        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(triggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();

        A.CallTo(() => driverDelegate.CalendarExists(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));
        A.CallTo(() => driverDelegate.UpdateCalendar(conn, calName, calendar, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(1));
        A.CallTo(() => driverDelegate.SelectTriggersForCalendar(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(new[] { trigger }));
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateDeleted));

        // Act
        await jobStoreSupport.CallStoreCalendar(conn, calName, calendar, replaceExisting: true, updateTriggers: true);

        // Assert: trigger in DELETED state should be skipped entirely
        A.CallTo(() => driverDelegate.UpdateTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<IOperableTrigger>.Ignored,
            A<string>.Ignored,
            A<IJobDetail>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
        A.CallTo(() => driverDelegate.TriggerExists(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<TriggerKey>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task StoreCalendar_PreservesMixedTriggerStates_WhenUpdatingTriggers()
    {
        // Arrange: two triggers on same calendar, one paused and one waiting
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var calName = "testCal";
        ICalendar calendar = new BaseCalendar();
        var jobKey = new JobKey("j1", "jg1");

        var pausedTriggerKey = new TriggerKey("paused", "g1");
        IOperableTrigger pausedTrigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(pausedTriggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();

        var waitingTriggerKey = new TriggerKey("waiting", "g1");
        IOperableTrigger waitingTrigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(waitingTriggerKey)
            .ForJob(jobKey)
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();

        IJobDetail job = JobBuilder.Create<ConcurrentTestJob>()
            .WithIdentity(jobKey)
            .Build();

        A.CallTo(() => driverDelegate.CalendarExists(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));
        A.CallTo(() => driverDelegate.UpdateCalendar(conn, calName, calendar, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(1));
        A.CallTo(() => driverDelegate.SelectTriggersForCalendar(conn, calName, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(new[] { pausedTrigger, waitingTrigger }));

        A.CallTo(() => driverDelegate.SelectTriggerState(conn, pausedTriggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StatePaused));
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, waitingTriggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateWaiting));

        A.CallTo(() => driverDelegate.TriggerExists(conn, A<TriggerKey>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));
        A.CallTo(() => driverDelegate.SelectJobDetail(conn, jobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));

        // Act
        await jobStoreSupport.CallStoreCalendar(conn, calName, calendar, replaceExisting: true, updateTriggers: true);

        // Assert: each trigger should be stored with its own original state
        A.CallTo(() => driverDelegate.UpdateTrigger(conn, pausedTrigger, AdoConstants.StatePaused, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.UpdateTrigger(conn, waitingTrigger, AdoConstants.StateWaiting, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The leak #3507 reported, on the store that leaves a row behind. A firing abandoned between the
    /// commit and the job - a job listener that fails, a veto, a scheduler shutting down - comes back
    /// with no instruction, and <c>TriggerFired</c> had already stored the trigger COMPLETE because
    /// firing left it with no fire time. Outside a cluster nothing ever sweeps a COMPLETE row up, so
    /// the trigger was one <c>GetTrigger</c> kept handing back for good.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteWithNoInstructionDeletesATriggerThatCannotFireAgain()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        trigger.SetNextFireTimeUtc(null);
        IJobDetail job = CreateConcurrentJob();

        A.CallTo(() => driverDelegate.SelectTriggerStatus(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(new TriggerStatus(AdoConstants.StateComplete, null, trigger.Key, job.Key)));

        await jobStoreSupport.CallTriggeredJobComplete(conn, trigger, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.DeleteTrigger(conn, trigger.Key, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// No instruction settles nothing, so a trigger with a firing still ahead of it is left alone - and
    /// so is one that was rescheduled while the firing was in flight, which is what the read-back is for.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteWithNoInstructionLeavesATriggerThatCanFireAgain()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        trigger.SetNextFireTimeUtc(SystemTime.UtcNow().AddHours(1));
        IJobDetail job = CreateConcurrentJob();

        await jobStoreSupport.CallTriggeredJobComplete(conn, trigger, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.SelectTriggerStatus(conn, trigger.Key, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
        A.CallTo(() => driverDelegate.DeleteTrigger(conn, trigger.Key, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// The trigger was rescheduled while the firing was in flight, so the row in the database has a fire
    /// time ahead of it and is nobody's leftover. This is why the branch reads the status back rather
    /// than trusting the copy it was handed.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteWithNoInstructionKeepsATriggerRescheduledDuringTheFiring()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IOperableTrigger trigger = CreateTestTrigger();
        trigger.SetNextFireTimeUtc(null);
        IJobDetail job = CreateConcurrentJob();

        A.CallTo(() => driverDelegate.SelectTriggerStatus(conn, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(new TriggerStatus(AdoConstants.StateWaiting, SystemTime.UtcNow().AddHours(1), trigger.Key, job.Key)));

        await jobStoreSupport.CallTriggeredJobComplete(conn, trigger, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.DeleteTrigger(conn, trigger.Key, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// A serial job's completion asks the delegate for the job's misfired WAITING triggers by the misfire
    /// handler's predicate, and loads only those. It used to load every trigger of the job, read each one's
    /// state and load each waiting one again (#4167).
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteOfASerialJobReadsOnlyTheMisfiredTriggersItLetsGoOf()
    {
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        jobStoreSupport.DirectSignaler = signaler;

        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateDisallowConcurrentJob();
        IOperableTrigger completing = CreateTestTrigger("completing");
        completing.SetNextFireTimeUtc(SystemTime.UtcNow().AddHours(1));
        IOperableTrigger late = CreateTestTrigger("late");
        late.SetNextFireTimeUtc(SystemTime.UtcNow().AddMinutes(-10));

        A.CallTo(() => ((INextVersionDelegate) nvDelegate).SelectMisfiredTriggersOfJobInState(conn, job.Key, AdoConstants.StateWaiting, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(new List<TriggerKey> { late.Key }));
        A.CallTo(() => nvDelegate.SelectTrigger(conn, late.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(late));

        DateTimeOffset before = SystemTime.UtcNow();
        await jobStoreSupport.CallTriggeredJobComplete(conn, completing, job, SchedulerInstruction.NoInstruction);
        DateTimeOffset after = SystemTime.UtcNow();

        A.CallTo(() => ((INextVersionDelegate) nvDelegate).SelectMisfiredTriggersOfJobInState(
                conn,
                job.Key,
                AdoConstants.StateWaiting,
                A<DateTimeOffset>.That.Matches(ts => ts >= before - jobStoreSupport.MisfireThreshold && ts <= after - jobStoreSupport.MisfireThreshold),
                A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => ((INextVersionDelegate) nvDelegate).UpdateMisfiredTrigger(conn, late, AdoConstants.StateWaiting, A<DateTimeOffset?>.Ignored, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => signaler.NotifyTriggerListenersMisfired(late, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();

        A.CallTo(() => nvDelegate.SelectTrigger(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => nvDelegate.SelectTriggersForJob(A<ConnectionAndTransactionHolder>.Ignored, A<JobKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
        A.CallTo(() => nvDelegate.SelectTriggerNamesForJob(A<ConnectionAndTransactionHolder>.Ignored, A<JobKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
        A.CallTo(() => nvDelegate.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// A delegate that cannot ask for the misfired triggers has the job's trigger keys and their states read
    /// instead. Each waiting one is loaded once, and held to the misfire handler's rule: late by more than
    /// the threshold, and not ignoring misfires.
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteOfASerialJobWithAnOlderDelegateLoadsEachWaitingTriggerOnce()
    {
        ISchedulerSignaler signaler = A.Fake<ISchedulerSignaler>();
        jobStoreSupport.DirectSignaler = signaler;

        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateDisallowConcurrentJob();
        IOperableTrigger completing = CreateTestTrigger("completing");
        completing.SetNextFireTimeUtc(SystemTime.UtcNow().AddHours(1));

        IOperableTrigger onTime = CreateTestTrigger("on-time");
        onTime.SetNextFireTimeUtc(SystemTime.UtcNow().AddSeconds(-10));
        IOperableTrigger late = CreateTestTrigger("late");
        late.SetNextFireTimeUtc(SystemTime.UtcNow().AddMinutes(-10));
        IOperableTrigger lateIgnoring = CreateTestTrigger("late-ignoring");
        lateIgnoring.SetNextFireTimeUtc(SystemTime.UtcNow().AddMinutes(-10));
        lateIgnoring.MisfireInstruction = MisfireInstruction.IgnoreMisfirePolicy;
        TriggerKey paused = new TriggerKey("paused", "g1");

        A.CallTo(() => driverDelegate.SelectTriggerNamesForJob(conn, job.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<TriggerKey>>(new[] { onTime.Key, late.Key, lateIgnoring.Key, paused }));
        foreach (IOperableTrigger waiting in new[] { onTime, late, lateIgnoring })
        {
            A.CallTo(() => driverDelegate.SelectTriggerState(conn, waiting.Key, A<CancellationToken>.Ignored))
                .Returns(Task.FromResult(AdoConstants.StateWaiting));
            A.CallTo(() => driverDelegate.SelectTrigger(conn, waiting.Key, A<CancellationToken>.Ignored))
                .Returns(Task.FromResult(waiting));
        }

        A.CallTo(() => driverDelegate.SelectTriggerState(conn, paused, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StatePaused));

        await jobStoreSupport.CallTriggeredJobComplete(conn, completing, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.SelectTriggersForJob(A<ConnectionAndTransactionHolder>.Ignored, A<JobKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
        foreach (IOperableTrigger waiting in new[] { onTime, late, lateIgnoring })
        {
            A.CallTo(() => driverDelegate.SelectTrigger(conn, waiting.Key, A<CancellationToken>.Ignored))
                .MustHaveHappenedOnceExactly();
        }

        A.CallTo(() => driverDelegate.SelectTrigger(A<ConnectionAndTransactionHolder>.Ignored, paused, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();

        // The late trigger's policy is applied the way this delegate stores a trigger.
        A.CallTo(() => signaler.NotifyTriggerListenersMisfired(late, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.TriggerExists(conn, late.Key, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();

        foreach (IOperableTrigger untouched in new[] { onTime, lateIgnoring })
        {
            A.CallTo(() => signaler.NotifyTriggerListenersMisfired(untouched, A<CancellationToken>.Ignored))
                .MustNotHaveHappened();
            A.CallTo(() => driverDelegate.TriggerExists(A<ConnectionAndTransactionHolder>.Ignored, untouched.Key, A<CancellationToken>.Ignored))
                .MustNotHaveHappened();
        }
    }

    /// <summary>
    /// The same delegate deletes a late trigger whose policy left it no fire time, as the completion does
    /// with the shipped ones (#1646).
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteOfASerialJobWithAnOlderDelegateDeletesATriggerItsMisfireCompleted()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateDisallowConcurrentJob();
        IOperableTrigger completing = CreateTestTrigger("completing");
        completing.SetNextFireTimeUtc(SystemTime.UtcNow().AddHours(1));

        IOperableTrigger oneShot = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("one-shot", "g1")
            .ForJob(job.Key)
            .StartAt(SystemTime.UtcNow().AddMinutes(-10))
            .WithSimpleSchedule(x => x.WithMisfireHandlingInstructionNextWithRemainingCount())
            .Build();
        oneShot.ComputeFirstFireTimeUtc(null);

        A.CallTo(() => driverDelegate.SelectTriggerNamesForJob(conn, job.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<TriggerKey>>(new[] { oneShot.Key }));
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, oneShot.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateWaiting));
        A.CallTo(() => driverDelegate.SelectTrigger(conn, oneShot.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(oneShot));
        A.CallTo(() => driverDelegate.SelectJobForTrigger(conn, oneShot.Key, A<ITypeLoadHelper>.Ignored, A<bool>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(null));

        await jobStoreSupport.CallTriggeredJobComplete(conn, completing, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.InsertTrigger(conn, oneShot, AdoConstants.StateComplete, A<IJobDetail>.Ignored, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.DeleteTrigger(conn, oneShot.Key, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, oneShot.Key, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The same delegate stores a late trigger it lets go of <c>WAITING</c>, although the completing
    /// firing's own row, deleted only after the misfire pass, is still there for a blocked-state check to
    /// find (#4175).
    /// </summary>
    [Test]
    public async Task TriggeredJobCompleteOfASerialJobWithAnOlderDelegateStoresALateTriggerWaiting()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        IJobDetail job = CreateDisallowConcurrentJob();
        IOperableTrigger completing = CreateTestTrigger("completing");
        completing.SetNextFireTimeUtc(SystemTime.UtcNow().AddHours(1));

        IOperableTrigger late = CreateTestTrigger("late");
        late.SetNextFireTimeUtc(SystemTime.UtcNow().AddMinutes(-10));

        A.CallTo(() => driverDelegate.SelectTriggerNamesForJob(conn, job.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<TriggerKey>>(new[] { late.Key }));
        A.CallTo(() => driverDelegate.SelectTriggerState(conn, late.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateWaiting));
        A.CallTo(() => driverDelegate.SelectTrigger(conn, late.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(late));
        A.CallTo(() => driverDelegate.SelectJobDetail(conn, job.Key, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(job));
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(conn, job.Key.Name, job.Key.Group, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[]
            {
                new FiredTriggerRecord
                {
                    FireInstanceId = completing.FireInstanceId,
                    JobKey = job.Key,
                    TriggerKey = completing.Key,
                    FireInstanceState = AdoConstants.StateExecuting,
                    JobDisallowsConcurrentExecution = true,
                },
            }));

        await jobStoreSupport.CallTriggeredJobComplete(conn, completing, job, SchedulerInstruction.NoInstruction);

        A.CallTo(() => driverDelegate.InsertTrigger(conn, late, AdoConstants.StateWaiting, job, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => driverDelegate.InsertTrigger(A<ConnectionAndTransactionHolder>.Ignored, A<IOperableTrigger>.Ignored, AdoConstants.StateBlocked, A<IJobDetail>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// Arranges the reservation acquisition wrote for the trigger, at the fire time the acquisition holds:
    /// the fire of an acquired trigger through a delegate Quartz does not ship reads the trigger's
    /// fired-trigger rows, fires only while its own is among them, and then only at the fire time the row
    /// still holds (#4323).
    /// </summary>
    private static void GivenReservation(IDriverDelegate del, IOperableTrigger trigger)
    {
        A.CallTo(() => del.SelectTriggerStatus(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(new TriggerStatus(AdoConstants.StateAcquired, trigger.GetNextFireTimeUtc(), trigger.Key, trigger.JobKey)));
        A.CallTo(() => del.SelectFiredTriggerRecords(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key.Name, trigger.Key.Group, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[]
            {
                new FiredTriggerRecord
                {
                    FireInstanceId = trigger.FireInstanceId,
                    FireInstanceState = AdoConstants.StateAcquired,
                    TriggerKey = trigger.Key,
                    SchedulerInstanceId = "TestInstanceId",
                },
            }));
    }

    private static IOperableTrigger CreateTestTrigger(string name = "t1", string fireInstanceId = "test-fire-id")
    {
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, "g1")
            .ForJob("j1", "jg1")
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInHours(1).RepeatForever())
            .Build();
        trigger.FireInstanceId = fireInstanceId;
        return trigger;
    }

    private static IJobDetail CreateDisallowConcurrentJob()
    {
        return JobBuilder.Create<DisallowConcurrentTestJob>()
            .WithIdentity("j1", "jg1")
            .Build();
    }

    private static IJobDetail CreateConcurrentJob()
    {
        return JobBuilder.Create<ConcurrentTestJob>()
            .WithIdentity("j1", "jg1")
            .Build();
    }

    [DisallowConcurrentExecution]
    private class DisallowConcurrentTestJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    private class ConcurrentTestJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }

    [Test]
    public async Task RecoverStaleAcquiredTriggers_ShouldRecoverTriggersStuckInAcquiredState()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var triggerKey = new TriggerKey("staleTrigger", "group");
        var jobKey = new JobKey("staleJob", "group");

        var staleRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_stale_1",
            FireInstanceState = AdoConstants.StateAcquired,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
            TriggerKey = triggerKey,
            SchedulerInstanceId = "TestInstanceId"
        };

        GivenThisNodesFiredTriggerRecords(staleRecord);
        GivenTriggerStatus(triggerKey, jobKey);
        GivenJobsFiredTriggerRecords(jobKey);

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(1);

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            AdoConstants.StateWaiting,
            AdoConstants.StateAcquired,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        // The same release the scheduler thread makes: a BLOCKED row with no execution behind it goes
        // back to WAITING too.
        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            AdoConstants.StateWaiting,
            AdoConstants.StateBlocked,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_stale_1",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A stale reservation of a trigger whose job disallows concurrent execution and is executing on
    /// another node is let go of to BLOCKED, as the scheduler thread's own release would: that
    /// execution's completion is what puts the trigger back to WAITING (#3926).
    /// </summary>
    [Test]
    public async Task RecoverStaleAcquiredTriggers_KeepsATriggerOfAnExecutingSerialJobBlocked()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var triggerKey = new TriggerKey("staleTrigger", "group");
        var jobKey = new JobKey("serialJob", "group");

        var staleRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_stale_1",
            FireInstanceState = AdoConstants.StateAcquired,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
            TriggerKey = triggerKey,
            SchedulerInstanceId = "TestInstanceId"
        };

        var executingElsewhere = new FiredTriggerRecord
        {
            FireInstanceId = "entry_other_node",
            FireInstanceState = AdoConstants.StateExecuting,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(1),
            TriggerKey = new TriggerKey("sibling", "group"),
            JobKey = jobKey,
            JobDisallowsConcurrentExecution = true,
            SchedulerInstanceId = "OtherInstanceId"
        };

        GivenThisNodesFiredTriggerRecords(staleRecord);
        GivenTriggerStatus(triggerKey, jobKey);
        GivenJobsFiredTriggerRecords(jobKey, executingElsewhere);

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(1);

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            AdoConstants.StateBlocked,
            AdoConstants.StateAcquired,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            triggerKey,
            AdoConstants.StateWaiting,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_stale_1",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A stale reservation of a trigger that no longer exists has no row to put anywhere; the
    /// reservation itself is all there is to clean up.
    /// </summary>
    [Test]
    public async Task RecoverStaleAcquiredTriggers_DeletesTheReservationOfADeletedTrigger()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var triggerKey = new TriggerKey("goneTrigger", "group");

        var staleRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_gone",
            FireInstanceState = AdoConstants.StateAcquired,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
            TriggerKey = triggerKey,
            SchedulerInstanceId = "TestInstanceId"
        };

        GivenThisNodesFiredTriggerRecords(staleRecord);
        A.CallTo(() => driverDelegate.SelectTriggerStatus(A<ConnectionAndTransactionHolder>.Ignored, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<TriggerStatus>(null));

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(1);

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_gone",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<TriggerKey>.Ignored,
            A<string>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    /// <summary>Arranges the fired-trigger rows the sweep reads for this node.</summary>
    private void GivenThisNodesFiredTriggerRecords(params FiredTriggerRecord[] records)
    {
        A.CallTo(() => driverDelegate.SelectInstancesFiredTriggerRecords(
                A<ConnectionAndTransactionHolder>.Ignored,
                A<string>.Ignored,
                A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(records));

        // The rows are there, so deleting one deletes one: a release whose row is gone moves nothing (#4323).
        foreach (FiredTriggerRecord record in records)
        {
            A.CallTo(() => driverDelegate.DeleteFiredTrigger(A<ConnectionAndTransactionHolder>.Ignored, record.FireInstanceId, A<CancellationToken>.Ignored))
                .Returns(Task.FromResult(1));
        }
    }

    /// <summary>Arranges the fired-trigger rows the release reads to decide whether a job is executing.</summary>
    private void GivenJobsFiredTriggerRecords(JobKey jobKey, params FiredTriggerRecord[] records)
    {
        A.CallTo(() => driverDelegate.SelectFiredTriggerRecordsByJob(
                A<ConnectionAndTransactionHolder>.Ignored,
                jobKey.Name,
                jobKey.Group,
                A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(records));
    }

    /// <summary>Arranges the trigger's own row, which is where the sweep learns the trigger's job.</summary>
    private void GivenTriggerStatus(TriggerKey triggerKey, JobKey jobKey)
    {
        A.CallTo(() => driverDelegate.SelectTriggerStatus(A<ConnectionAndTransactionHolder>.Ignored, triggerKey, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(new TriggerStatus(AdoConstants.StateAcquired, SystemTime.UtcNow(), triggerKey, jobKey)));
    }

    [Test]
    public async Task RecoverStaleAcquiredTriggers_ShouldMixRecoverableAndNonRecoverableRecords()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        var staleTrigger = new TriggerKey("staleTrigger", "group");
        var executingTrigger = new TriggerKey("executingTrigger", "group");
        var recentTrigger = new TriggerKey("recentTrigger", "group");

        var records = new[]
        {
            new FiredTriggerRecord
            {
                FireInstanceId = "entry_stale",
                FireInstanceState = AdoConstants.StateAcquired,
                FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
                TriggerKey = staleTrigger,
            },
            new FiredTriggerRecord
            {
                FireInstanceId = "entry_executing",
                FireInstanceState = AdoConstants.StateExecuting,
                FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
                TriggerKey = executingTrigger,
            },
            new FiredTriggerRecord
            {
                FireInstanceId = "entry_recent",
                FireInstanceState = AdoConstants.StateAcquired,
                FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromSeconds(10),
                TriggerKey = recentTrigger,
            },
        };

        var staleJob = new JobKey("staleJob", "group");
        GivenThisNodesFiredTriggerRecords(records);
        GivenTriggerStatus(staleTrigger, staleJob);
        GivenJobsFiredTriggerRecords(staleJob);

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(1, "only the stale ACQUIRED trigger should be recovered");

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            staleTrigger,
            AdoConstants.StateWaiting,
            AdoConstants.StateAcquired,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        // The same release the scheduler thread makes: a BLOCKED row with no execution behind it goes
        // back to WAITING too.
        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            staleTrigger,
            AdoConstants.StateWaiting,
            AdoConstants.StateBlocked,
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();

        A.CallTo(() => driverDelegate.DeleteFiredTrigger(
            A<ConnectionAndTransactionHolder>.Ignored,
            "entry_stale",
            A<CancellationToken>.Ignored)).MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task RecoverStaleAcquiredTriggers_ShouldNotRecoverRecentlyAcquiredTriggers()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        var recentRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_recent_1",
            FireInstanceState = AdoConstants.StateAcquired,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromSeconds(10),
            TriggerKey = new TriggerKey("recentTrigger", "group"),
            SchedulerInstanceId = "TestInstanceId"
        };

        A.CallTo(() => driverDelegate.SelectInstancesFiredTriggerRecords(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[] { recentRecord }));

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(0);

        A.CallTo(() => driverDelegate.UpdateTriggerStateFromOtherState(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<TriggerKey>.Ignored,
            A<string>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored)).MustNotHaveHappened();
    }

    [Test]
    public async Task RecoverStaleAcquiredTriggers_ShouldNotRecoverExecutingTriggers()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        var executingRecord = new FiredTriggerRecord
        {
            FireInstanceId = "entry_exec_1",
            FireInstanceState = AdoConstants.StateExecuting,
            FireTimestamp = SystemTime.UtcNow() - TimeSpan.FromMinutes(10),
            TriggerKey = new TriggerKey("executingTrigger", "group"),
            SchedulerInstanceId = "TestInstanceId"
        };

        A.CallTo(() => driverDelegate.SelectInstancesFiredTriggerRecords(
            A<ConnectionAndTransactionHolder>.Ignored,
            A<string>.Ignored,
            A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<FiredTriggerRecord>>(new[] { executingRecord }));

        int recovered = await jobStoreSupport.CallRecoverStaleAcquiredTriggers(conn);

        recovered.Should().Be(0);
    }

    [Test]
    public async Task IsJobGroupPaused_ShouldReturnFalse()
    {
        bool result = await jobStoreSupport.IsJobGroupPaused("anyGroup");
        result.Should().BeFalse();
    }

    [Test]
    public async Task IsTriggerGroupPaused_ShouldDelegateToDriverDelegate()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        A.CallTo(() => driverDelegate.IsTriggerGroupPaused(conn, "pausedGroup", A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(true));

        bool result = await jobStoreSupport.CallIsTriggerGroupPaused(conn, "pausedGroup");

        result.Should().BeTrue();
    }

    [Test]
    public async Task IsTriggerGroupPaused_ShouldReturnFalse_WhenGroupNotPaused()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        A.CallTo(() => driverDelegate.IsTriggerGroupPaused(conn, "activeGroup", A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(false));

        bool result = await jobStoreSupport.CallIsTriggerGroupPaused(conn, "activeGroup");

        result.Should().BeFalse();
    }

    [Test]
    public void IsTriggerGroupPaused_ShouldWrapException_InJobPersistenceException()
    {
        var conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);

        A.CallTo(() => driverDelegate.IsTriggerGroupPaused(conn, "group", A<CancellationToken>.Ignored))
            .Throws(new Exception("db error"));

        Func<Task> act = () => jobStoreSupport.CallIsTriggerGroupPaused(conn, "group");

        act.Should().ThrowAsync<JobPersistenceException>()
            .WithMessage("*group*");
    }

    /// <summary>
    /// A shipped delegate says the group a manual firing counts against in one statement, so the job's
    /// triggers are not loaded to find it out (#4167).
    /// </summary>
    [Test]
    public async Task TheSharedExecutionGroupIsAskedOfAShippedDelegateWithoutLoadingTheTriggers()
    {
        IDriverDelegate nvDelegate = A.Fake<IDriverDelegate>(x => x.Implements<INextVersionDelegate>());
        jobStoreSupport.DirectDelegate = nvDelegate;
        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        JobKey job = new JobKey("render", "jg1");

        A.CallTo(() => ((INextVersionDelegate) nvDelegate).SelectSharedExecutionGroup(conn, job, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<string>("gpu"));

        string group = await jobStoreSupport.GetSharedExecutionGroup(conn, job, CancellationToken.None);

        group.Should().Be("gpu", "the delegate's answer is the store's");
        A.CallTo(() => nvDelegate.SelectTriggersForJob(A<ConnectionAndTransactionHolder>.Ignored, A<JobKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
        A.CallTo(() => nvDelegate.SelectTrigger(A<ConnectionAndTransactionHolder>.Ignored, A<TriggerKey>.Ignored, A<CancellationToken>.Ignored))
            .MustNotHaveHappened();
    }

    /// <summary>
    /// A delegate of another make cannot say the group, so it is read off the job's triggers, loaded as
    /// they were before the shipped delegates could say it.
    /// </summary>
    [Test]
    public async Task TheSharedExecutionGroupIsReadOffTheLoadedTriggersWithADelegateOfAnotherMake()
    {
        ConnectionAndTransactionHolder conn = new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        JobKey agreeing = new JobKey("agreeing", "jg1");
        JobKey mixed = new JobKey("mixed", "jg1");

        A.CallTo(() => driverDelegate.SelectTriggersForJob(conn, agreeing, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(new[] { GroupedTrigger("a-1", agreeing, "gpu"), GroupedTrigger("a-2", agreeing, "gpu") }));
        A.CallTo(() => driverDelegate.SelectTriggersForJob(conn, mixed, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<IOperableTrigger>>(new[] { GroupedTrigger("m-1", mixed, "gpu"), GroupedTrigger("m-2", mixed, "batch") }));

        (await jobStoreSupport.GetSharedExecutionGroup(conn, agreeing, CancellationToken.None)).Should().Be("gpu",
            "every trigger of the job carries gpu");
        (await jobStoreSupport.GetSharedExecutionGroup(conn, mixed, CancellationToken.None)).Should().BeNull(
            "two groups is no one group");
    }

    private static IOperableTrigger GroupedTrigger(string name, JobKey job, string executionGroup)
    {
        return (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, "g1")
            .ForJob(job)
            .WithExecutionGroup(executionGroup)
            .StartNow()
            .Build();
    }

    private static RetryTestJobStoreSupport CreateRetryTestStore(int maxTransientRetries = 3)
    {
        return new RetryTestJobStoreSupport
        {
            MaxTransientRetries = maxTransientRetries,
            TransientRetryInterval = TimeSpan.Zero,
        };
    }

    public class TestJobStoreSupport : JobStoreSupport
    {
        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            return new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        }

        protected override Task<T> ExecuteInLock<T>(
            string lockName,
            Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(default(T));
        }

        /// <summary>
        /// sets delegate directly
        /// </summary>
        internal IDriverDelegate DirectDelegate
        {
            set
            {
                FieldInfo fieldInfo = typeof(JobStoreSupport).GetField("driverDelegate", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(fieldInfo);
                fieldInfo.SetValue(this, value);
            }
        }

        internal ISchedulerSignaler DirectSignaler
        {
            set
            {
                FieldInfo fieldInfo = typeof(JobStoreSupport).GetField("schedSignaler", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(fieldInfo);
                fieldInfo.SetValue(this, value);
            }
        }

        internal bool CallIsTransient(Exception ex)
        {
            return IsTransient(ex);
        }

        internal Task<bool> CallRemoveTrigger(ConnectionAndTransactionHolder conn, TriggerKey triggerKey)
        {
            return RemoveTrigger(conn, triggerKey, CancellationToken.None);
        }

        internal Task<bool> CallReplaceTrigger(ConnectionAndTransactionHolder conn, TriggerKey triggerKey, IOperableTrigger newTrigger)
        {
            return ReplaceTrigger(conn, triggerKey, newTrigger, CancellationToken.None);
        }

        internal Task<TriggerFiredBundle> CallTriggerFired(ConnectionAndTransactionHolder conn, IOperableTrigger trigger)
        {
            return TriggerFired(conn, trigger, CancellationToken.None);
        }

        internal Task<bool> CallRemoveJob(ConnectionAndTransactionHolder conn, JobKey jobKey)
        {
            return RemoveJob(conn, jobKey, true, CancellationToken.None);
        }

        internal Task CallStoreTrigger(
            ConnectionAndTransactionHolder conn,
            IOperableTrigger newTrigger,
            IJobDetail job,
            bool replaceExisting)
        {
            return StoreTrigger(conn, newTrigger, job, replaceExisting, AdoConstants.StateWaiting, false, false, CancellationToken.None);
        }

        internal Task<int> CallRecoverStaleAcquiredTriggers(ConnectionAndTransactionHolder conn)
        {
            return RecoverStaleAcquiredTriggers(conn, CancellationToken.None);
        }

        internal Task CallStoreCalendar(
            ConnectionAndTransactionHolder conn,
            string calName,
            ICalendar calendar,
            bool replaceExisting,
            bool updateTriggers)
        {
            return StoreCalendar(conn, calName, calendar, replaceExisting, updateTriggers, CancellationToken.None);
        }

        internal Task<bool> CallIsTriggerGroupPaused(ConnectionAndTransactionHolder conn, string groupName)
        {
            return IsTriggerGroupPaused(conn, groupName, CancellationToken.None);
        }

        internal Task CallTriggeredJobComplete(
            ConnectionAndTransactionHolder conn,
            IOperableTrigger trigger,
            IJobDetail jobDetail,
            SchedulerInstruction triggerInstCode)
        {
            return TriggeredJobComplete(conn, trigger, jobDetail, triggerInstCode, CancellationToken.None);
        }
    }

    /// <summary>
    /// A <see cref="JobStoreSupport"/> subclass used to test retry logic in
    /// <see cref="JobStoreSupport.ExecuteInNonManagedTXLock{T}"/>.
    /// </summary>
    public sealed class RetryTestJobStoreSupport : JobStoreSupport
    {
        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            // Return a holder with a mock connection and no transaction
            return new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        }

        protected override Task<T> ExecuteInLock<T>(
            string lockName,
            Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
            CancellationToken cancellationToken = default)
        {
            return ExecuteInNonManagedTXLock(lockName, txCallback, cancellationToken);
        }

        protected override bool IsTransient(Exception ex)
        {
            // Mark JobPersistenceException wrapping TransientTestException as transient
            return ex is JobPersistenceException { InnerException: TransientTestException };
        }

        public Task<T> CallExecuteInNonManagedTXLock<T>(
            Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
            CancellationToken cancellationToken)
        {
            return ExecuteInNonManagedTXLock(null, txCallback, cancellationToken);
        }
    }

    /// <summary>
    /// A test exception that will be recognized as transient by <see cref="RetryTestJobStoreSupport"/>.
    /// </summary>
    public sealed class TransientTestException : Exception
    {
        public TransientTestException() : base("Simulated transient database error (e.g. deadlock)")
        {
        }
    }

    #region IsTransient classification tests

    /// <summary>
    /// The stand-ins below carry the shapes <see cref="JobStoreSupport.IsTransient"/> reflects over -
    /// an "IsTransient" property, an "Errors" collection of items with a "Number", a
    /// "SqliteErrorCode". The real driver exceptions cannot be constructed from outside their
    /// assemblies, and a property name and a number is all the classification ever reads of them.
    /// </summary>
    [Test]
    public void IsTransient_TrustsADriverThatSaysTransient()
    {
        jobStoreSupport.CallIsTransient(new TransientProviderException()).Should().BeTrue();
    }

    [Test]
    public void IsTransient_DriverSayingNotTransientIsNotTheEndOfTheEnquiry()
    {
        // Since .NET 6 DbException carries IsTransient, and SqlException does not override it - so
        // returning the driver's verdict unconditionally made the error-number switch below dead
        // code on every modern host, and deadlocks stopped being retried.
        SqlServerLikeException deadlock = new SqlServerLikeException(1205);

        PropertyInfo probe = deadlock.GetType().GetProperty("IsTransient");
        (probe?.GetValue(deadlock) as bool? ?? false).Should().BeFalse(
            "the stand-in reports what SqlException reports, which on .NET 6+ is DbException's false");

        jobStoreSupport.CallIsTransient(deadlock).Should().BeTrue("1205 is a deadlock, which is worth a retry");
    }

    [Test]
    public void IsTransient_SqlServerConstraintViolationIsNotTransient()
    {
        // 2627 is a primary key violation: it will fail again on every retry.
        jobStoreSupport.CallIsTransient(new SqlServerLikeException(2627)).Should().BeFalse();
    }

    /// <summary>
    /// 10 is SQLITE_IOERR, which a commit gets on Windows while another process holds the rollback journal
    /// open. SQLite has rolled the transaction back by the time it reports it.
    /// </summary>
    [TestCase(5, SQLiteErrorCode.Busy)]
    [TestCase(6, SQLiteErrorCode.Locked)]
    [TestCase(10, SQLiteErrorCode.IoErr)]
    public void IsTransient_SqliteErrorThatPassesIsTransient(int code, SQLiteErrorCode resultCode)
    {
        jobStoreSupport.CallIsTransient(new SqliteException(code)).Should().BeTrue("Microsoft.Data.Sqlite reports the number");
        jobStoreSupport.CallIsTransient(new SQLiteException(resultCode)).Should().BeTrue("System.Data.SQLite reports the name");
        jobStoreSupport.CallIsTransient(new JobPersistenceException("Couldn't commit ADO.NET transaction.", new SqliteException(code)))
            .Should().BeTrue("the store wraps what the commit threw, and decides on the wrapper");
    }

    [TestCase(1, SQLiteErrorCode.Error)]
    [TestCase(19, SQLiteErrorCode.Constraint)]
    public void IsTransient_SqliteErrorThatARetryMeetsAgainIsNotTransient(int code, SQLiteErrorCode resultCode)
    {
        jobStoreSupport.CallIsTransient(new SqliteException(code)).Should().BeFalse();
        jobStoreSupport.CallIsTransient(new SQLiteException(resultCode)).Should().BeFalse();
    }

    [Test]
    public void IsTransient_TimeoutIsTransient()
    {
        jobStoreSupport.CallIsTransient(new TimeoutException()).Should().BeTrue();
    }

    [Test]
    public void IsTransient_PlainFailureIsNotTransient()
    {
        jobStoreSupport.CallIsTransient(new InvalidOperationException("no")).Should().BeFalse();
    }

    /// <summary>
    /// SQLSTATE class 40 is the standard's own "transaction rollback": the database abandoned the
    /// transaction for a reason the statements in it did not cause, and the prescribed answer is to run
    /// it again. It is provider-neutral, which is why it is read at all (#3454).
    /// </summary>
    [TestCase("40000", TestName = "IsTransient_RollbackWithNoSubclassIsTransient")]
    [TestCase("40001", TestName = "IsTransient_SerializationFailureIsTransient")]
    [TestCase("40003", TestName = "IsTransient_StatementCompletionUnknownIsTransient")]
    [TestCase("40P01", TestName = "IsTransient_PostgresDeadlockDetectedIsTransient")]
    public void IsTransient_TransactionRollbackSqlStateIsTransient(string sqlState)
    {
        jobStoreSupport.CallIsTransient(new SqlStateException(sqlState)).Should().BeTrue(
            "SQLSTATE {0} is in class 40, transaction rollback, which is the standard saying to run the transaction again",
            sqlState);
    }

    [Test]
    public void IsTransient_DeferredConstraintViolationIsNotTransient()
    {
        jobStoreSupport.CallIsTransient(new SqlStateException("40002")).Should().BeFalse(
            "40002 is the one member of class 40 that is a real error - an integrity constraint the commit found broken, which every retry will find broken too");
    }

    [Test]
    public void IsTransient_UniqueViolationIsNotTransient()
    {
        jobStoreSupport.CallIsTransient(new SqlStateException("23505")).Should().BeFalse(
            "class 23 is an integrity-constraint violation, and only class 40 says anything about retrying");
    }

    [Test]
    public void IsTransient_DriverReportingNoSqlStateIsNotTransient()
    {
        jobStoreSupport.CallIsTransient(new SqlStateException(null)).Should().BeFalse(
            "both SqlClients and every SQLite driver leave the state null, and they have to fall through to the checks written for them rather than being caught here");
    }

    /// <summary>
    /// Firebird is the reason this check exists, and it is also the driver that puts the state
    /// somewhere a <c>SqlState</c> property does not reach.
    /// </summary>
    [Test]
    public void IsTransient_FirebirdWriteConflictIsTransient()
    {
        FbException writeConflict = new FbException("40001");

        PropertyInfo probe = writeConflict.GetType().GetProperty("IsTransient");
        (probe?.GetValue(writeConflict) as bool? ?? false).Should().BeFalse(
            "FbException does not override IsTransient, which is why the driver's own verdict was not enough");

        jobStoreSupport.CallIsTransient(writeConflict).Should().BeTrue(
            "a write conflict between two Firebird transactions is a serialization failure, the textbook case for retrying");
    }

    [Test]
    public void IsTransient_FirebirdConstraintViolationIsNotTransient()
    {
        jobStoreSupport.CallIsTransient(new FbException("23000")).Should().BeFalse(
            "reading Firebird's own spelling of the state must not turn every Firebird failure into a retry");
    }

    /// <summary>
    /// Firebird nests the <c>IscException</c> that carries the same property, and it derives from
    /// <see cref="Exception" /> rather than <see cref="DbException" />. The state is matched on shape,
    /// the way the SQL Server error numbers are, so it is found at either level.
    /// </summary>
    [Test]
    public void IsTransient_SqlStateIsFoundOnAnyExceptionThatCarriesIt()
    {
        jobStoreSupport.CallIsTransient(new IscException("40001")).Should().BeTrue(
            "the property is what is recognised, not the base class");
    }

    [Test]
    public void IsTransient_TransactionRollbackIsFoundThroughAWrapper()
    {
        JobPersistenceException wrapped = new JobPersistenceException("couldn't acquire next trigger", new SqlStateException("40001"));

        jobStoreSupport.CallIsTransient(wrapped).Should().BeTrue(
            "the store wraps what it catches and the retry decision is taken on the wrapper, so a serialization failure has to be visible through it");
    }

    [Test]
    public void IsTransient_DeferredConstraintViolationStaysPermanentThroughAWrapper()
    {
        JobPersistenceException wrapped = new JobPersistenceException("couldn't store trigger", new SqlStateException("40002"));

        jobStoreSupport.CallIsTransient(wrapped).Should().BeFalse(
            "walking the chain must not widen class 40 to include the member that is excluded from it");
    }

    [Test]
    public void IsTransient_DriverSayingTransientWinsOverAnExcludedSqlState()
    {
        jobStoreSupport.CallIsTransient(new SqlStateException("40002") { Transient = true }).Should().BeTrue(
            "the signals are inclusive - the first one saying transient wins - and a driver that has made up its own mind is believed whatever it reports beside it");
    }

    /// <summary>A driver exception that reports its own verdict and nothing else.</summary>
    public sealed class TransientProviderException : Exception
    {
        public bool IsTransient => true;
    }

    /// <summary>
    /// Stands in for <c>Microsoft.Data.SqlClient.SqlException</c>: the numbers sit on an
    /// <c>Errors</c> collection whose items carry a <c>Number</c>. It derives from
    /// <see cref="DbException"/> deliberately, so that on .NET it inherits the <c>IsTransient</c>
    /// that returns false - the property whose answer used to be taken as final.
    /// </summary>
    /// <summary>
    /// Stands in for a driver that reports its SQLSTATE through a <c>SqlState</c> property, which is
    /// what Npgsql's <c>PostgresException</c>, MySqlConnector's and MySql.Data's <c>MySqlException</c>
    /// all declare, and what <see cref="DbException" /> itself carries from .NET 5 on - so the property
    /// is an override there and a declaration of the stand-in's own on .NET Framework.
    /// </summary>
    public sealed class SqlStateException : DbException
    {
        public SqlStateException(string sqlState) => SqlState = sqlState;

        public bool Transient { get; set; }

#if NETCORE
        public override string SqlState { get; }

        public override bool IsTransient => Transient;
#else
        public string SqlState { get; }

        public bool IsTransient => Transient;
#endif
    }

    /// <summary>
    /// Stands in for <c>FirebirdSql.Data.FirebirdClient.FbException</c>, which declares a property
    /// named <c>SQLSTATE</c> and leaves any inherited <c>SqlState</c> alone.
    /// </summary>
    public sealed class FbException : DbException
    {
        public FbException(string sqlState) => SQLSTATE = sqlState;

        public string SQLSTATE { get; }
    }

    /// <summary>
    /// Stands in for <c>FirebirdSql.Data.Common.IscException</c>, the exception Firebird nests inside
    /// an <c>FbException</c> and reads the state off. It is not a <see cref="DbException" />.
    /// </summary>
    public sealed class IscException : Exception
    {
        public IscException(string sqlState) => SQLSTATE = sqlState;

        public string SQLSTATE { get; }
    }

    public sealed class SqlServerLikeException : DbException
    {
        public SqlServerLikeException(params int[] numbers)
        {
            Errors = new SqlServerErrorCollection(numbers);
        }

        public SqlServerErrorCollection Errors { get; }
    }

    public sealed class SqlServerErrorCollection : IEnumerable
    {
        private readonly int[] numbers;

        public SqlServerErrorCollection(int[] numbers) => this.numbers = numbers;

        public IEnumerator GetEnumerator()
        {
            foreach (int number in numbers)
            {
                yield return new SqlServerError(number);
            }
        }
    }

    public sealed class SqlServerError
    {
        public SqlServerError(int number) => Number = number;

        public int Number { get; }
    }

    /// <summary>
    /// Stands in for <c>Microsoft.Data.Sqlite.SqliteException</c>, which is matched by type name and
    /// read through <c>SqliteErrorCode</c>.
    /// </summary>
    public sealed class SqliteException : DbException
    {
        public SqliteException(int sqliteErrorCode) => SqliteErrorCode = sqliteErrorCode;

        public int SqliteErrorCode { get; }
    }

    /// <summary>
    /// Stands in for <c>System.Data.SQLite.SQLiteException</c>, which is matched by type name and read
    /// through the name of its <c>ResultCode</c>.
    /// </summary>
    public sealed class SQLiteException : DbException
    {
        public SQLiteException(SQLiteErrorCode resultCode) => ResultCode = resultCode;

        public SQLiteErrorCode ResultCode { get; }
    }

    /// <summary>The members of <c>System.Data.SQLite.SQLiteErrorCode</c> these tests need, named as it names them.</summary>
    public enum SQLiteErrorCode
    {
        Error = 1,
        Busy = 5,
        Locked = 6,
        IoErr = 10,
        Constraint = 19,
    }

    #endregion

    #region TriggersFired transient retry tests

    [Test]
    public async Task TriggersFired_RetriesOnTransientException()
    {
        int selectStateCallCount = 0;
        TransientTriggersFiredTestStore store = CreateTransientTriggersFiredTestStore();
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        IOperableTrigger trigger = CreateTestTrigger();
        IJobDetail job = CreateConcurrentJob();

        // Throw raw TransientTestException (simulates a raw DB exception like SqlException).
        // TriggerFired wraps it as JobPersistenceException(inner: TransientTestException),
        // which IsTransient recognizes, enabling the retry in ExecuteInNonManagedTXLock.
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .ReturnsLazily(call =>
            {
                selectStateCallCount++;
                if (selectStateCallCount == 1)
                {
                    throw new TransientTestException();
                }
                return Task.FromResult(AdoConstants.StateAcquired);
            });
        A.CallTo(() => del.SelectJobDetail(A<ConnectionAndTransactionHolder>.Ignored, trigger.JobKey, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));
        GivenReservation(del, trigger);

        IReadOnlyCollection<TriggerFiredResult> results = await store.TriggersFired(new[] { trigger });

        results.Should().HaveCount(1);
        results.First().TriggerFiredBundle.Should().NotBeNull();
        results.First().Exception.Should().BeNull();
        selectStateCallCount.Should().Be(2, "first call throws transient, second succeeds after retry");
    }

    [Test]
    public async Task TriggersFired_DoesNotRetryNonTransientException()
    {
        TransientTriggersFiredTestStore store = CreateTransientTriggersFiredTestStore();
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        IOperableTrigger trigger = CreateTestTrigger();

        // A non-transient exception (no TransientTestException in the chain)
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .ThrowsAsync(new InvalidOperationException("permanent error"));

        IReadOnlyCollection<TriggerFiredResult> results = await store.TriggersFired(new[] { trigger });

        // Non-transient exception should be wrapped in result, not retried
        results.Should().HaveCount(1);
        results.First().TriggerFiredBundle.Should().BeNull();
        results.First().Exception.Should().NotBeNull();
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task TriggersFired_TransientExceptionPropagatesAfterMaxRetries()
    {
        TransientTriggersFiredTestStore store = CreateTransientTriggersFiredTestStore(maxTransientRetries: 1);
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        IOperableTrigger trigger = CreateTestTrigger();

        // Always throw transient — after retries are exhausted, the exception must propagate
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .ThrowsAsync(new TransientTestException());

        Func<Task> act = async () => await store.TriggersFired(new[] { trigger });

        await act.Should().ThrowAsync<JobPersistenceException>();
        // Initial attempt + 1 retry = 2 total
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, trigger.Key, A<CancellationToken>.Ignored))
            .MustHaveHappened(2, Times.Exactly);
    }

    [Test]
    public async Task TriggersFired_BatchTransientErrorRollsBackAndRetriesAllTriggers()
    {
        int triggerBCallCount = 0;
        TransientTriggersFiredTestStore store = CreateTransientTriggersFiredTestStore();
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        IOperableTrigger triggerA = CreateTestTrigger("tA", "fire-A");
        IOperableTrigger triggerB = CreateTestTrigger("tB", "fire-B");
        IJobDetail job = CreateConcurrentJob();

        // Capture trigger A's original fire times to verify cloning protects against double-mutation
        DateTimeOffset? originalNextFireTime = triggerA.GetNextFireTimeUtc();
        DateTimeOffset? originalPrevFireTime = triggerA.GetPreviousFireTimeUtc();

        // Trigger A always succeeds — but its work is rolled back when B fails
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, triggerA.Key, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult(AdoConstants.StateAcquired));

        // Trigger B throws transient on first call, succeeds on retry
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, triggerB.Key, A<CancellationToken>.Ignored))
            .ReturnsLazily(call =>
            {
                triggerBCallCount++;
                if (triggerBCallCount == 1)
                {
                    throw new TransientTestException();
                }
                return Task.FromResult(AdoConstants.StateAcquired);
            });

        A.CallTo(() => del.SelectJobDetail(A<ConnectionAndTransactionHolder>.Ignored, A<JobKey>.Ignored, A<ITypeLoadHelper>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IJobDetail>(job));
        GivenReservation(del, triggerA);
        GivenReservation(del, triggerB);

        IReadOnlyCollection<TriggerFiredResult> results = await store.TriggersFired(new[] { triggerA, triggerB });

        // Both triggers should succeed after retry
        results.Should().HaveCount(2);
        results.Should().OnlyContain(r => r.TriggerFiredBundle != null && r.Exception == null);
        // Trigger A was called twice: first attempt (rolled back) + successful retry
        A.CallTo(() => del.SelectTriggerState(A<ConnectionAndTransactionHolder>.Ignored, triggerA.Key, A<CancellationToken>.Ignored))
            .MustHaveHappened(2, Times.Exactly);
        triggerBCallCount.Should().Be(2);

        // Verify original trigger objects were NOT mutated (clone protects against
        // double-mutation from trigger.Triggered() across retry attempts)
        triggerA.GetNextFireTimeUtc().Should().Be(originalNextFireTime,
            "original trigger must not be mutated by TriggersFired — clones should be used");
        triggerA.GetPreviousFireTimeUtc().Should().Be(originalPrevFireTime,
            "original trigger must not be mutated by TriggersFired — clones should be used");
    }

    private static TransientTriggersFiredTestStore CreateTransientTriggersFiredTestStore(int maxTransientRetries = 3)
    {
        return new TransientTriggersFiredTestStore
        {
            MaxTransientRetries = maxTransientRetries,
        };
    }

    /// <summary>
    /// A <see cref="JobStoreSupport"/> subclass used to test transient retry logic
    /// in the <see cref="JobStoreSupport.TriggersFired"/> method.
    /// </summary>
    public sealed class TransientTriggersFiredTestStore : JobStoreSupport
    {
        public TransientTriggersFiredTestStore()
        {
            LockHandler = new SimpleSemaphore();
            TransientRetryInterval = TimeSpan.Zero;
        }

        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            return new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        }

        protected override Task<T> ExecuteInLock<T>(
            string lockName,
            Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
            CancellationToken cancellationToken = default)
        {
            return ExecuteInNonManagedTXLock(lockName, txCallback, cancellationToken);
        }

        protected override bool IsTransient(Exception ex)
        {
            return ex is JobPersistenceException { InnerException: TransientTestException };
        }

        internal IDriverDelegate DirectDelegate
        {
            set
            {
                FieldInfo fieldInfo = typeof(JobStoreSupport).GetField("driverDelegate", BindingFlags.Instance | BindingFlags.NonPublic)!;
                fieldInfo.SetValue(this, value);
            }
        }
    }

    #endregion

    #region DoCheckin transient retry tests

    [Test]
    public async Task DoCheckin_RetriesOnTransientException()
    {
        int updateCallCount = 0;
        TransientDoCheckinTestStore store = CreateTransientDoCheckinTestStore();
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        // Not first check-in: ClusterCheckIn path calls SelectSchedulerStateRecords then UpdateSchedulerState
        store.SetFirstCheckIn(false);

        A.CallTo(() => del.SelectSchedulerStateRecords(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<SchedulerStateRecord>>(new List<SchedulerStateRecord>
            {
                new SchedulerStateRecord { SchedulerInstanceId = store.InstanceId, CheckinTimestamp = SystemTime.UtcNow(), CheckinInterval = TimeSpan.FromSeconds(15) }
            }));

        A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .ReturnsLazily(call =>
            {
                updateCallCount++;
                if (updateCallCount == 1)
                {
                    throw new TransientTestException();
                }
                return Task.FromResult(1);
            });

        bool result = await store.DoCheckin(Guid.NewGuid());

        result.Should().BeFalse("no recovery needed");
        updateCallCount.Should().Be(2, "first call throws transient, second succeeds after retry");
    }

    [Test]
    public async Task DoCheckin_DoesNotRetryNonTransientException()
    {
        TransientDoCheckinTestStore store = CreateTransientDoCheckinTestStore();
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        store.SetFirstCheckIn(false);

        A.CallTo(() => del.SelectSchedulerStateRecords(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<SchedulerStateRecord>>(new List<SchedulerStateRecord>
            {
                new SchedulerStateRecord { SchedulerInstanceId = store.InstanceId, CheckinTimestamp = SystemTime.UtcNow(), CheckinInterval = TimeSpan.FromSeconds(15) }
            }));

        A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .ThrowsAsync(new InvalidOperationException("permanent error"));

        Func<Task> act = async () => await store.DoCheckin(Guid.NewGuid());

        await act.Should().ThrowAsync<JobPersistenceException>();
        A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .MustHaveHappenedOnceExactly();
    }

    [Test]
    public async Task DoCheckin_TransientExceptionPropagatesAfterMaxRetries()
    {
        TransientDoCheckinTestStore store = CreateTransientDoCheckinTestStore(maxTransientRetries: 1);
        IDriverDelegate del = A.Fake<IDriverDelegate>();
        store.DirectDelegate = del;

        store.SetFirstCheckIn(false);

        A.CallTo(() => del.SelectSchedulerStateRecords(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<CancellationToken>.Ignored))
            .Returns(Task.FromResult<IReadOnlyCollection<SchedulerStateRecord>>(new List<SchedulerStateRecord>
            {
                new SchedulerStateRecord { SchedulerInstanceId = store.InstanceId, CheckinTimestamp = SystemTime.UtcNow(), CheckinInterval = TimeSpan.FromSeconds(15) }
            }));

        A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .ThrowsAsync(new TransientTestException());

        Func<Task> act = async () => await store.DoCheckin(Guid.NewGuid());

        await act.Should().ThrowAsync<JobPersistenceException>();
        // Initial attempt + 1 retry = 2 total
        A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
            .MustHaveHappened(2, Times.Exactly);
    }

    [Test]
    [NonParallelizable]
    public async Task DoCheckin_LastCheckinNotAdvancedOnFailure()
    {
        // Freeze time so the store's initial LastCheckin is at a known point
        Func<DateTimeOffset> originalUtcNow = SystemTime.UtcNow;
        DateTimeOffset frozenStart = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset advancedTime = frozenStart.AddSeconds(1);
        int callCount = 0;
        SystemTime.UtcNow = () =>
        {
            // First call: store construction. Subsequent calls: after DoCheckin starts.
            callCount++;
            return callCount <= 1 ? frozenStart : advancedTime;
        };

        try
        {
            TransientDoCheckinTestStore store = CreateTransientDoCheckinTestStore();
            IDriverDelegate del = A.Fake<IDriverDelegate>();
            store.DirectDelegate = del;

            store.SetFirstCheckIn(false);

            DateTimeOffset initialCheckin = store.LastCheckin;
            initialCheckin.Should().Be(frozenStart);

            int updateCallCount = 0;
            A.CallTo(() => del.SelectSchedulerStateRecords(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<CancellationToken>.Ignored))
                .Returns(Task.FromResult<IReadOnlyCollection<SchedulerStateRecord>>(new List<SchedulerStateRecord>
                {
                    new SchedulerStateRecord { SchedulerInstanceId = store.InstanceId, CheckinTimestamp = SystemTime.UtcNow(), CheckinInterval = TimeSpan.FromSeconds(15) }
                }));

            A.CallTo(() => del.UpdateSchedulerState(A<ConnectionAndTransactionHolder>.Ignored, A<string>.Ignored, A<DateTimeOffset>.Ignored, A<CancellationToken>.Ignored))
                .ReturnsLazily(call =>
                {
                    updateCallCount++;
                    if (updateCallCount == 1)
                    {
                        throw new TransientTestException();
                    }
                    return Task.FromResult(1);
                });

            await store.DoCheckin(Guid.NewGuid());

            store.LastCheckin.Should().BeAfter(initialCheckin, "LastCheckin should advance after successful check-in");
        }
        finally
        {
            SystemTime.UtcNow = originalUtcNow;
        }
    }

    private static TransientDoCheckinTestStore CreateTransientDoCheckinTestStore(int maxTransientRetries = 3)
    {
        return new TransientDoCheckinTestStore
        {
            MaxTransientRetries = maxTransientRetries,
        };
    }

    /// <summary>
    /// A <see cref="JobStoreSupport"/> subclass used to test transient retry logic
    /// in the <see cref="JobStoreSupport.DoCheckin"/> method.
    /// </summary>
    public sealed class TransientDoCheckinTestStore : JobStoreSupport
    {
        public TransientDoCheckinTestStore()
        {
            LockHandler = new SimpleSemaphore();
            TransientRetryInterval = TimeSpan.Zero;
            InstanceId = "test-instance";
            InstanceName = "test-scheduler";
        }

        public void SetFirstCheckIn(bool value)
        {
            firstCheckIn = value;
        }

        protected override ConnectionAndTransactionHolder GetNonManagedTXConnection()
        {
            return new ConnectionAndTransactionHolder(A.Fake<DbConnection>(), null);
        }

        protected override Task<T> ExecuteInLock<T>(
            string lockName,
            Func<ConnectionAndTransactionHolder, Task<T>> txCallback,
            CancellationToken cancellationToken = default)
        {
            return ExecuteInNonManagedTXLock(lockName, txCallback, cancellationToken);
        }

        protected override bool IsTransient(Exception ex)
        {
            return ex is JobPersistenceException { InnerException: TransientTestException };
        }

        internal IDriverDelegate DirectDelegate
        {
            set
            {
                FieldInfo fieldInfo = typeof(JobStoreSupport).GetField("driverDelegate", BindingFlags.Instance | BindingFlags.NonPublic)!;
                fieldInfo.SetValue(this, value);
            }
        }
    }

    #endregion
}
