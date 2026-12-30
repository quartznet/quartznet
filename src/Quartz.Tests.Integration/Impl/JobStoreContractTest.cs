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

using AwesomeAssertions.Execution;

using FakeItEasy;

using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.Calendar;
using Quartz.Impl.Triggers;
using Quartz.Tests.Integration.TestHelpers;

namespace Quartz.Tests.Integration.Impl;

/// <summary>
/// The <see cref="IJobStore" /> contract, asserted against every store that implements it.
/// </summary>
/// <remarks>
/// <para>
/// The in-memory store and the ADO.NET store implement one interface twice over, and nothing held the
/// two to the same answers: each had its own tests, written against whatever the store in front of the
/// author happened to do. This fixture is the shared half — one set of assertions, run once per store,
/// so a store that quietly disagrees with the other fails here rather than in an application.
/// </para>
/// <para>
/// Where the two genuinely disagree the difference is a hook, not a missing assertion: each store says
/// which way it behaves and both branches are asserted, so the divergence is written down and can be
/// found by anyone deciding whether to close it. There are none left — the last one, job group pause
/// state, was closed by giving the ADO schema a PAUSED_JOB_GRPS table (#3336).
/// </para>
/// </remarks>
public abstract class JobStoreContractTest
{
    protected const string JobGroupA = "jga";
    protected const string JobGroupB = "jgb";
    protected const string TriggerGroupA = "tga";
    protected const string TriggerGroupB = "tgb";
    protected const string OtherGroup = "other";

    private static readonly JobKey AnchorJobKey = new JobKey("anchor", JobGroupA);
    private static readonly TriggerKey AnchorTriggerKey = new TriggerKey("anchor", TriggerGroupA);
    private static readonly JobKey MissingJobKey = new JobKey("no-such-job", "no-such-group");
    private static readonly TriggerKey MissingTriggerKey = new TriggerKey("no-such-trigger", "no-such-group");

    private const string MissingCalendarName = "no-such-calendar";

    /// <summary>
    /// The store under test, built fresh for each test and shut down after it.
    /// </summary>
    protected IJobStore Store { get; private set; }

    /// <summary>
    /// Stores a case built for itself beside <see cref="Store" />, shut down with it.
    /// </summary>
    private readonly List<IJobStore> extraStores = [];

    /// <summary>
    /// Builds a store that is initialized and ready for work.
    /// </summary>
    /// <remarks>
    /// The scheduler is deliberately never started: <see cref="IJobStore.SchedulerStarted" /> spawns
    /// background loops that would move trigger state underneath the tests that drive it by hand.
    /// </remarks>
    protected abstract ValueTask<IJobStore> CreateStore();

    /// <summary>
    /// Releases whatever <see cref="CreateStore" /> allocated around the store itself, after the store
    /// has been shut down.
    /// </summary>
    protected virtual ValueTask DisposeStore() => default;

    [SetUp]
    public async Task BuildStoreUnderTest()
    {
        Store = await CreateStore();
    }

    [TearDown]
    public async Task ShutDownStoreUnderTest()
    {
        foreach (IJobStore extra in extraStores)
        {
            await extra.Shutdown();
        }

        extraStores.Clear();

        if (Store is not null)
        {
            // Every store this fixture builds is shut down, the ADO one included: its background
            // handlers are foreground threads, so a store left running leaks one per test.
            await Store.Shutdown();
            Store = null;
        }

        await DisposeStore();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Pausing and resuming
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task PausingAndResumingOneTriggerWalksItThroughTheStates()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("one", JobGroupA, TriggerGroupA);

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal,
            "a trigger that has just been scheduled is waiting to fire");

        (await Store.PauseTrigger(trigger.Key)).Should().BeTrue("pausing a waiting trigger moves it");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused);

        (await Store.PauseTrigger(trigger.Key)).Should().BeFalse(
            "a trigger that is already paused is not moved by pausing it again");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused);

        (await Store.ResumeTrigger(trigger.Key)).Should().BeTrue("resuming a paused trigger moves it");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);

        (await Store.ResumeTrigger(trigger.Key)).Should().BeFalse(
            "a trigger that is not paused is not moved by resuming it");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task PausingAJobPausesEveryTriggerItHas()
    {
        IJobDetail job = CreateJob("job", JobGroupA);
        IOperableTrigger first = CreateTrigger("first", TriggerGroupA, job.Key);
        IOperableTrigger second = CreateTrigger("second", TriggerGroupB, job.Key);

        await Store.ScheduleJob(job, first);
        await Store.AddTrigger(second);

        (await Store.PauseJob(job.Key)).Should().BeTrue();

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused,
            "pausing a job reaches its triggers whatever group they are in");

        (await Store.ResumeJob(job.Key)).Should().BeTrue();

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task PausingAJobThatHasNoTriggersStillReportsTheJobWasFound()
    {
        IJobDetail job = JobBuilder.Create<ContractTestJob>()
            .WithIdentity("durable", JobGroupA)
            .StoreDurably()
            .Build();

        await Store.AddJob(job);

        (await Store.PauseJob(job.Key)).Should().BeTrue(
            "the answer says whether the job was found, not how many triggers it happened to have");
        (await Store.ResumeJob(job.Key)).Should().BeTrue();
    }

    [Test]
    public async Task PausingAndResumingASetOfTriggersReportsOnlyTheKeysItMoved()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupA, TriggerGroupB);
        IOperableTrigger alreadyPaused = await ScheduleJobWithTrigger("already", JobGroupA, TriggerGroupA);

        (await Store.PauseTrigger(alreadyPaused.Key)).Should().BeTrue();

        List<TriggerKey> paused = await Store.PauseTriggers(
            [first.Key, MissingTriggerKey, alreadyPaused.Key, second.Key]);

        paused.Should().Equal([first.Key, second.Key],
            "the answer names the keys the pause moved, in the order they were given — a missing key "
            + "and an already-paused one are absent rather than a throw");

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused);

        List<TriggerKey> resumed = await Store.ResumeTriggers([second.Key, MissingTriggerKey, first.Key]);

        resumed.Should().Equal([second.Key, first.Key], "the resume answers in the order it was asked");
        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(alreadyPaused.Key)).Should().Be(TriggerState.Paused,
            "a key that was not asked for is not touched");
    }

    [Test]
    public async Task PausingAndResumingASetOfJobsReportsOnlyTheKeysItFound()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);

        IJobDetail durable = JobBuilder.Create<ContractTestJob>()
            .WithIdentity("durable", JobGroupA)
            .StoreDurably()
            .Build();
        await Store.AddJob(durable);

        JobKey firstJob = new JobKey("first", JobGroupA);
        JobKey secondJob = new JobKey("second", JobGroupB);

        List<JobKey> paused = await Store.PauseJobs([firstJob, MissingJobKey, durable.Key, secondJob]);

        paused.Should().Equal([firstJob, durable.Key, secondJob],
            "a job with no triggers was still found, and only the key that names no job is absent");

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused);

        List<JobKey> resumed = await Store.ResumeJobs([firstJob, MissingJobKey, secondJob]);

        resumed.Should().Equal([firstJob, secondJob]);
        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public void TheKeySetMembersAreImplementedRatherThanLeftToTheLoopingDefault()
    {
        // The defaults on IJobStore walk the set one key at a time, which is correct but costs a lock
        // or a round trip per key. Every shipped store does the walk in one pass instead, and the
        // answers are identical either way — so this is the only place the difference is visible.
        // It is also what catches an override that has quietly stopped overriding: a member whose
        // signature no longer matches the interface's still compiles, and the per-key default takes
        // over without a word.
        string[] keySetMembers =
        [
            nameof(IJobStore.PauseTriggers),
            nameof(IJobStore.ResumeTriggers),
            nameof(IJobStore.PauseJobs),
            nameof(IJobStore.ResumeJobs),
            nameof(IJobStore.ResetTriggersFromErrorState),
            nameof(IJobStore.DeleteJobs),
            nameof(IJobStore.DeleteTriggers)
        ];

        System.Reflection.InterfaceMapping map = Store.GetType().GetInterfaceMap(typeof(IJobStore));

        for (int i = 0; i < map.InterfaceMethods.Length; i++)
        {
            System.Reflection.MethodInfo declared = map.InterfaceMethods[i];
            if (!keySetMembers.Contains(declared.Name)
                || declared.GetParameters()[0].ParameterType.GetGenericTypeDefinition() != typeof(IReadOnlyCollection<>))
            {
                continue;
            }

            map.TargetMethods[i].DeclaringType.Should().NotBe(typeof(IJobStore),
                $"{Store.GetType().Name}.{declared.Name} must coalesce the key set into one pass "
                + "rather than inherit the per-key default");
        }
    }

    [Test]
    public async Task PausingAnEmptySetOfKeysIsANoOp()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("untouched", JobGroupA, TriggerGroupA);

        (await Store.PauseTriggers([])).Should().BeEmpty();
        (await Store.ResumeTriggers([])).Should().BeEmpty();
        (await Store.PauseJobs([])).Should().BeEmpty();
        (await Store.ResumeJobs([])).Should().BeEmpty();
        (await Store.ResetTriggersFromErrorState([])).Should().BeEmpty();

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task PausingAJobGroupPausesTheTriggersOfEveryJobInIt()
    {
        IOperableTrigger inGroup = await ScheduleJobWithTrigger("in-group", JobGroupA, TriggerGroupA);
        IOperableTrigger elsewhere = await ScheduleJobWithTrigger("elsewhere", JobGroupB, TriggerGroupB);

        List<string> paused = await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        paused.Should().Equal([JobGroupA], "the group that was asked for is the group that paused");
        (await Store.GetTriggerState(inGroup.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(elsewhere.Key)).Should().Be(TriggerState.Normal,
            "a job group pause stops at the group's edge");

        List<string> resumed = await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        resumed.Should().Equal([JobGroupA]);
        (await Store.GetTriggerState(inGroup.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task PausingAJobGroupBindsAJobAddedToItAfterwards()
    {
        // The group holds nothing at all, which is what an equality matcher is for: a caller pauses
        // the group so that what is about to be deployed into it arrives paused.
        List<string> paused = await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        paused.Should().Equal([JobGroupA]);

        IJobDetail late = CreateJob("late", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("late", OtherGroup, late.Key);
        await Store.ScheduleJob(late, trigger);

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "a paused job group binds the jobs added to it afterwards, so the trigger of one of them "
            + "is born paused although its own trigger group was never paused");

        await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal,
            "resuming the group releases what the pause was imposing itself on");
    }

    [Test]
    public async Task PausingJobGroupsByPrefixReachesEveryGroupThatMatches()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);
        IOperableTrigger untouched = await ScheduleJobWithTrigger("untouched", OtherGroup, OtherGroup);

        List<string> paused = await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupStartsWith("jg"));

        paused.Should().BeEquivalentTo([JobGroupA, JobGroupB],
            "a prefix matcher pauses every group whose name starts with it");
        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(untouched.Key)).Should().Be(TriggerState.Normal,
            "a group the prefix does not match is never touched");

        // A job group that would have matched the pattern but held no jobs when the pause ran was
        // never one of the matched groups, so nothing imposes the pause on it afterwards. Pausing a
        // group that does not exist yet is what the equality matcher is for.
        IJobDetail lateJob = CreateJob("late", "jg-late");
        IOperableTrigger late = CreateTrigger("late", OtherGroup, lateJob.Key);
        await Store.ScheduleJob(lateJob, late);

        (await Store.GetTriggerState(late.Key)).Should().Be(TriggerState.Normal,
            "the prefix pause matched groups, not a pattern the store keeps applying");

        // A job joining a group that *was* matched is born paused, because that group is recorded.
        IJobDetail joiningJob = CreateJob("joining", JobGroupA);
        IOperableTrigger joining = CreateTrigger("joining", OtherGroup, joiningJob.Key);
        await Store.ScheduleJob(joiningJob, joining);

        (await Store.GetTriggerState(joining.Key)).Should().Be(TriggerState.Paused,
            "a job group the prefix pause matched is a paused group like any other");

        await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupStartsWith("jg"));

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(joining.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task PausingATriggerGroupPausesEveryTriggerInIt()
    {
        IOperableTrigger inGroup = await ScheduleJobWithTrigger("in-group", JobGroupA, TriggerGroupA);
        IOperableTrigger elsewhere = await ScheduleJobWithTrigger("elsewhere", JobGroupA, OtherGroup);

        List<string> paused = await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        paused.Should().Equal([TriggerGroupA]);
        (await Store.GetTriggerState(inGroup.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(elsewhere.Key)).Should().Be(TriggerState.Normal);

        PagedResult<TriggerGroup> pausedGroups = await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true });
        pausedGroups.Items.Select(x => x.Name).Should().Equal([TriggerGroupA],
            "a store has to remember which trigger groups are paused, or the pause is forgotten");

        await Store.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        (await Store.GetTriggerState(inGroup.Key)).Should().Be(TriggerState.Normal);
        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "resuming the group takes it off the paused list");
    }

    [Test]
    public async Task PausingTriggerGroupsByPrefixReachesEveryGroupThatMatches()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupA, TriggerGroupB);
        IOperableTrigger untouched = await ScheduleJobWithTrigger("untouched", JobGroupA, OtherGroup);

        List<string> paused = await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupStartsWith("tg"));

        paused.Should().BeEquivalentTo([TriggerGroupA, TriggerGroupB],
            "a prefix matcher pauses every group whose name starts with it");
        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused);

        (await Store.GetTriggerState(untouched.Key)).Should().Be(TriggerState.Normal,
            "a group the prefix does not match is never touched");

        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items
            .Select(x => x.Name).Should().BeEquivalentTo([TriggerGroupA, TriggerGroupB],
                "what a prefix pause records is the groups it matched, never the pattern itself");

        // A group that would have matched the pattern but held no triggers when the pause ran was
        // never one of the matched groups, so nothing imposes the pause on it afterwards. Pausing a
        // group that does not exist yet is what the equality matcher is for.
        IJobDetail lateJob = CreateJob("late", JobGroupA);
        IOperableTrigger late = CreateTrigger("late", "tg-late", lateJob.Key);
        await Store.ScheduleJob(lateJob, late);

        (await Store.GetTriggerState(late.Key)).Should().Be(TriggerState.Normal,
            "the prefix pause matched groups, not a pattern the store keeps applying");

        // A trigger joining a group that *was* matched is born paused, because that group is recorded.
        IJobDetail joiningJob = CreateJob("joining", JobGroupA);
        IOperableTrigger joining = CreateTrigger("joining", TriggerGroupA, joiningJob.Key);
        await Store.ScheduleJob(joiningJob, joining);

        (await Store.GetTriggerState(joining.Key)).Should().Be(TriggerState.Paused,
            "a group the prefix pause matched is a paused group like any other");

        await Store.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupStartsWith("tg"));

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "the same prefix that paused the groups takes the pause off them again");
    }

    [Test]
    public async Task PauseAllAndResumeAllReachEveryGroup()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);

        await Store.PauseAll();

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Paused);

        PagedResult<TriggerGroup> pausedGroups = await Store.QueryTriggerGroups(
            new TriggerGroupQuery { Paused = true, IncludeTotalCount = true });

        // Whatever a store records to mean "everything is paused" stays its own business: a listing
        // reports groups, and a caller must never be handed a name no trigger can belong to.
        pausedGroups.Items.Select(x => x.Name).Should().BeEquivalentTo([TriggerGroupA, TriggerGroupB],
            "only real groups are paused");
        pausedGroups.TotalCount.Should().Be(2, "the count matches the listing it counts");

        await Store.ResumeAll();

        (await Store.GetTriggerState(first.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal);
        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "resuming everything leaves nothing paused, marker included");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Pausing with a reason
    //////////////////////////////////////////////////////////////////////////////////////////////

    private static readonly PauseDetails Maintenance = new() { Reason = "database maintenance", RequestedBy = "alice" };

    [Test]
    public async Task APauseWithAReasonIsReadBackUntilTheTriggerIsResumed()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("reasoned", JobGroupA, TriggerGroupA);

        DateTimeOffset before = TruncatedToTheSecond(DateTimeOffset.UtcNow);
        (await Store.PauseTriggerWith(trigger.Key, Maintenance)).Should().BeTrue();
        DateTimeOffset after = DateTimeOffset.UtcNow.AddSeconds(1);

        PauseInfo pause = await Store.GetTriggerPause(trigger.Key);
        pause.Should().NotBeNull("a pause made with a reason is recorded");
        pause.Reason.Should().Be("database maintenance");
        pause.RequestedBy.Should().Be("alice");
        pause.PausedAtUtc.Should().BeOnOrAfter(before).And.BeOnOrBefore(after,
            "the store stamps the pause with its clock when it is made");

        TriggerHeader header = (await Store.QueryTriggers(new TriggerQuery { Group = GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA) }))
            .Items.Single(x => x.Key.Equals(trigger.Key));
        header.Pause.Should().Be(pause, "the listing carries the trigger's own record");

        (await Store.ResumeTrigger(trigger.Key)).Should().BeTrue();
        (await Store.GetTriggerPause(trigger.Key)).Should().BeNull("a resumed trigger has no pause to explain");
    }

    [Test]
    public async Task AReasonlessPauseRecordsNothingAndAnAlreadyPausedTriggerKeepsItsPause()
    {
        IOperableTrigger reasonless = await ScheduleJobWithTrigger("reasonless", JobGroupA, TriggerGroupA);
        IOperableTrigger withReason = await ScheduleJobWithTrigger("with-reason", JobGroupA, TriggerGroupA);

        (await Store.PauseTrigger(reasonless.Key)).Should().BeTrue();
        (await Store.GetTriggerPause(reasonless.Key)).Should().BeNull(
            "a pause without a reason is the pause 4.2 made, and records nothing");

        (await Store.PauseTriggerWith(reasonless.Key, Maintenance)).Should().BeFalse("the trigger was already paused");
        (await Store.GetTriggerPause(reasonless.Key)).Should().BeNull(
            "a pause that moved nothing records nothing over the one the trigger has");

        (await Store.PauseTriggerWith(withReason.Key, Maintenance)).Should().BeTrue();
        PauseInfo first = await Store.GetTriggerPause(withReason.Key);
        (await Store.PauseTriggerWith(withReason.Key, new PauseDetails { Reason = "second thoughts" })).Should().BeFalse();
        (await Store.GetTriggerPause(withReason.Key)).Should().Be(first,
            "the second pause moved nothing, so the first one's reason stands");
    }

    [Test]
    public async Task TextsLongerThanTheirColumnsAreCutWhateverTheirEncoding()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("long", JobGroupA, TriggerGroupA);

        // Two bytes of UTF-8 a character, so a column that counts bytes rather than characters would
        // refuse what one that counts characters takes.
        string reason = new('ü', PauseDetails.MaxReasonLength + 10);
        string requester = new('é', PauseDetails.MaxRequestedByLength + 10);

        (await Store.PauseTriggerWith(trigger.Key, new PauseDetails { Reason = reason, RequestedBy = requester })).Should().BeTrue();

        PauseInfo pause = await Store.GetTriggerPause(trigger.Key);
        pause.Reason.Should().Be(new string('ü', PauseDetails.MaxReasonLength),
            "a reason is cut to what every dialect's column holds, and read back as it was written");
        pause.RequestedBy.Should().Be(new string('é', PauseDetails.MaxRequestedByLength));
    }

    /// <summary>
    /// Where a text the store cuts to fit its column is written, and read back from.
    /// </summary>
    public enum CutTextPlace
    {
        /// <summary><c>PAUSE_REASON</c> and <c>PAUSED_BY</c> on a trigger.</summary>
        TriggerPause,

        /// <summary>The same two on a paused trigger group, and on the triggers the pause moved.</summary>
        TriggerGroupPause,

        /// <summary>The same two on a paused job group, and on the triggers the pause moved.</summary>
        JobGroupPause,

        /// <summary><c>PROGRESS_MESSAGE</c> on a firing.</summary>
        ProgressMessage,
    }

    private static IEnumerable<TestCaseData> MultibyteTextCases()
    {
        foreach (CutTextPlace place in Enum.GetValues<CutTextPlace>())
        {
            foreach (MultibyteText kind in MultibyteTexts.Kinds)
            {
                yield return new TestCaseData(place, kind);
            }
        }
    }

    /// <summary>
    /// How many bytes of UTF-8 <paramref name="column" /> holds in this store's database, where it counts
    /// bytes rather than characters; <see langword="null" /> where it counts characters, as the in-memory
    /// store does.
    /// </summary>
    /// <remarks>
    /// Stated by each fixture from its own schema script rather than asked of the store, so the widths
    /// the store cuts to are checked rather than repeated.
    /// </remarks>
    protected virtual int? BytesHeldBy(string column) => null;

    [TestCaseSource(nameof(MultibyteTextCases))]
    public async Task AMultibyteTextIsKeptToWhatItsColumnHolds(CutTextPlace place, MultibyteText kind)
    {
        if (place == CutTextPlace.ProgressMessage)
        {
            IOperableTrigger firing = await GivenAFiringInFlight("progress");
            string message = MultibyteTexts.Of(kind, FireInstanceProgress.MaxMessageLength);

            await Store.UpdateFireInstanceProgress(firing.FireInstanceId, new FireInstanceProgress { Percent = 50, Message = message });

            FireInstance listed = (await Store.QueryFireInstances(new FireInstanceQuery())).Items.Should().ContainSingle().Subject;
            listed.ProgressMessage.Should().Be(
                MultibyteTexts.Kept(message, FireInstanceProgress.MaxMessageLength, BytesHeldBy("PROGRESS_MESSAGE")),
                "a message is cut to what the column holds, in the unit it counts, and never inside a character");
            return;
        }

        IOperableTrigger trigger = await ScheduleJobWithTrigger("multibyte", JobGroupA, TriggerGroupA);
        string reason = MultibyteTexts.Of(kind, PauseDetails.MaxReasonLength);
        string requester = MultibyteTexts.Of(kind, PauseDetails.MaxRequestedByLength);
        PauseDetails details = new() { Reason = reason, RequestedBy = requester };

        PauseInfo pause;
        switch (place)
        {
            case CutTextPlace.TriggerPause:
                (await Store.PauseTriggerWith(trigger.Key, details)).Should().BeTrue();
                pause = await Store.GetTriggerPause(trigger.Key);
                break;
            case CutTextPlace.TriggerGroupPause:
                await Store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA), details);
                pause = await Store.GetTriggerGroupPause(TriggerGroupA);
                break;
            default:
                await Store.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupEquals(JobGroupA), details);
                pause = await Store.GetJobGroupPause(JobGroupA);
                break;
        }

        string keptReason = MultibyteTexts.Kept(reason, PauseDetails.MaxReasonLength, BytesHeldBy("PAUSE_REASON"));
        string keptRequester = MultibyteTexts.Kept(requester, PauseDetails.MaxRequestedByLength, BytesHeldBy("PAUSED_BY"));

        pause.Should().NotBeNull("a pause made with a reason is recorded");
        pause.Reason.Should().Be(keptReason,
            "a reason is cut to what the column holds, in the unit it counts, and never inside a character");
        pause.RequestedBy.Should().Be(keptRequester);

        PauseInfo onTrigger = await Store.GetTriggerPause(trigger.Key);
        onTrigger.Reason.Should().Be(keptReason, "the trigger the pause moved carries the same record");
        onTrigger.RequestedBy.Should().Be(keptRequester);
    }

    [Test]
    public async Task PausingAJobWithAReasonRecordsItOnEachOfItsTriggers()
    {
        IJobDetail job = CreateJob("reasoned-job", JobGroupA);
        IOperableTrigger first = CreateTrigger("reasoned-first", TriggerGroupA, job.Key);
        IOperableTrigger second = CreateTrigger("reasoned-second", TriggerGroupB, job.Key);
        await Store.ScheduleJob(job, first);
        await Store.AddTrigger(second);

        (await Store.PauseJobWith(job.Key, Maintenance)).Should().BeTrue();

        (await Store.GetTriggerPause(first.Key)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerPause(second.Key)).Reason.Should().Be("database maintenance");

        await Store.ResumeJob(job.Key);
        (await Store.GetTriggerPause(first.Key)).Should().BeNull();
        (await Store.GetTriggerPause(second.Key)).Should().BeNull();
    }

    [Test]
    public async Task PausingATriggerGroupWithAReasonRecordsItOnTheGroupAndItsTriggers()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("grouped", JobGroupA, TriggerGroupA);

        (await Store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA), Maintenance))
            .Should().Equal([TriggerGroupA]);

        (await Store.GetTriggerGroupPause(TriggerGroupA)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerPause(trigger.Key)).RequestedBy.Should().Be("alice");
        (await Store.GetTriggerGroupPause(TriggerGroupB)).Should().BeNull("a group nothing paused has no pause");

        await Store.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        (await Store.GetTriggerGroupPause(TriggerGroupA)).Should().BeNull();
        (await Store.GetTriggerPause(trigger.Key)).Should().BeNull();
    }

    [Test]
    public async Task ATriggerStoredIntoAGroupPausedWithAReasonAnswersTheGroupsReason()
    {
        await Store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA), Maintenance);

        IOperableTrigger trigger = await ScheduleJobWithTrigger("later", JobGroupA, TriggerGroupA);

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerPause(trigger.Key)).Reason.Should().Be("database maintenance",
            "the trigger has no pause of its own, and the group's is why it is paused");
    }

    [Test]
    public async Task PausingAJobGroupWithAReasonRecordsItOnTheGroupAndItsJobsTriggers()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("job-grouped", JobGroupA, TriggerGroupA);

        (await Store.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupEquals(JobGroupA), Maintenance)).Should().Equal([JobGroupA]);

        (await Store.GetJobGroupPause(JobGroupA)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerPause(trigger.Key)).Reason.Should().Be("database maintenance");

        await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        (await Store.GetJobGroupPause(JobGroupA)).Should().BeNull();
        (await Store.GetTriggerPause(trigger.Key)).Should().BeNull();
    }

    [Test]
    public async Task PauseAllWithAReasonRecordsItOnEveryGroupAndTrigger()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("all-first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("all-second", JobGroupB, TriggerGroupB);

        await Store.PauseAllWith(Maintenance);

        (await Store.GetTriggerGroupPause(TriggerGroupA)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerGroupPause(TriggerGroupB)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerPause(first.Key)).Reason.Should().Be("database maintenance");
        (await Store.GetTriggerPause(second.Key)).Reason.Should().Be("database maintenance");

        await Store.ResumeAll();

        (await Store.GetTriggerGroupPause(TriggerGroupA)).Should().BeNull();
        (await Store.GetTriggerPause(first.Key)).Should().BeNull();
        (await Store.GetTriggerPause(second.Key)).Should().BeNull();
    }

    /// <summary>
    /// The instant a pause is stamped with is stored in ticks, so it is compared from the start of the
    /// second it fell in.
    /// </summary>
    private static DateTimeOffset TruncatedToTheSecond(DateTimeOffset value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second, value.Offset);

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Storing paused (#4018)
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ATriggerStoredPausedIsNeverAcquiredAndCarriesItsRecord()
    {
        Store.SupportsStoringPaused.Should().BeTrue("every store Quartz ships honours the option");

        IJobDetail job = CreateJob("held", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("held", TriggerGroupA, job.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));

        DateTimeOffset before = TruncatedToTheSecond(DateTimeOffset.UtcNow);
        await Store.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> { [job] = [trigger] },
            new ScheduleJobOptions { PauseReason = "awaiting approval", PauseRequestedBy = "alice" });

        (await AcquireDue()).Should().BeEmpty("the trigger is due, and was stored paused, so there was never anything to acquire");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused);

        PauseInfo pause = await Store.GetTriggerPause(trigger.Key);
        pause.Should().NotBeNull("the record is written by the call that stored the trigger");
        pause.Reason.Should().Be("awaiting approval");
        pause.RequestedBy.Should().Be("alice");
        pause.PausedAtUtc.Should().BeOnOrAfter(before);

        (await Store.ResumeTrigger(trigger.Key)).Should().BeTrue();
        (await Store.GetTriggerPause(trigger.Key)).Should().BeNull();

        List<IOperableTrigger> acquired = await AcquireDue();
        acquired.Select(x => x.Key).Should().Equal([trigger.Key], "resumed, it is the trigger it would have been");
        await Store.ReleaseAcquiredTrigger(acquired[0]);
    }

    [Test]
    public async Task AddTriggerStoredPausedOverAPausedTriggerReplacesItsRecord()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("replaced", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);

        await Store.AddTrigger(CreateTrigger("replaced", TriggerGroupA, original.JobKey), new AddTriggerOptions { Replace = true, Paused = true });

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerPause(original.Key)).Should().BeNull(
            "the replacement was paused without a reason, so the record of the pause it replaced is not read as its own");

        await Store.AddTrigger(CreateTrigger("replaced", TriggerGroupA, original.JobKey), new AddTriggerOptions { Replace = true, PauseReason = "re-planned" });

        (await Store.GetTriggerPause(original.Key)).Reason.Should().Be("re-planned");
    }

    [Test]
    public async Task ATriggerStoredPausedIntoAPausedGroupAnswersItsOwnReason()
    {
        await Store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA), Maintenance);

        IJobDetail job = CreateJob("own-reason", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("own-reason", TriggerGroupA, job.Key);
        await Store.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> { [job] = [trigger] },
            new ScheduleJobOptions { PauseReason = "awaiting approval" });

        (await Store.GetTriggerPause(trigger.Key)).Reason.Should().Be("awaiting approval",
            "the explicit reason is the trigger's own, and a trigger's own record is answered before its group's");
        (await Store.GetTriggerGroupPause(TriggerGroupA)).Reason.Should().Be("database maintenance");
    }

    [Test]
    public async Task AReplaceThatUnpausesATriggerForgetsItsPause()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("unpaused-by-replace", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);

        await Store.AddTrigger(CreateTrigger("unpaused-by-replace", TriggerGroupA, original.JobKey), AddTriggerOptions.Replacing);
        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Normal, "a replace decides the state afresh");

        await Store.PauseTrigger(original.Key);

        (await Store.GetTriggerPause(original.Key)).Should().BeNull(
            "the replace ended the pause, so a later pause that says nothing must not bring its reason back");
    }

    [Test]
    public async Task AReplaceThatStaysPausedKeepsThePauseItHad()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("kept-by-replace", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);
        await Store.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA), new PauseDetails { Reason = "group closed" });

        await Store.AddTrigger(CreateTrigger("kept-by-replace", TriggerGroupA, original.JobKey), AddTriggerOptions.Replacing);

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Paused);
        (await Store.GetTriggerPause(original.Key)).Reason.Should().Be("database maintenance",
            "the replacement stays paused, so the pause the trigger had stands");
    }

    /// <summary>
    /// <see cref="IJobStore.ReplaceTrigger" /> decides the replacement's state afresh, as a replace through
    /// <c>AddTrigger</c> does, so a trigger paused on its own is resumed by it: Java's contract, and what an
    /// application's <c>RescheduleJob</c> has always meant.
    /// </summary>
    [Test]
    public async Task ReplaceTriggerEndsAnIndividualPause()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("replaced-explicitly", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);

        (await Store.ReplaceTrigger(original.Key, CreateTrigger("replaced-explicitly", TriggerGroupA, original.JobKey))).Should().BeTrue();

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Normal, "a replace decides the state afresh");
        (await Store.GetTriggerPause(original.Key)).Should().BeNull("the replace ended the pause, and its record with it");
    }

    /// <summary>
    /// <see cref="IJobStore.ReplaceTriggerWith" /> asked to keep the pause keeps it, with its record, in the
    /// replace's own operation (#4581): what a start's re-apply of a declared trigger asks for, so a redeploy
    /// does not resume a trigger an operator paused (#4128), and what an application's reschedule can ask for.
    /// </summary>
    [Test]
    public async Task ReplaceTriggerKeepingThePauseKeepsAnIndividualPause()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("reapplied", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);
        PauseInfo pause = await Store.GetTriggerPause(original.Key);

        IOperableTrigger reapplied = CreateTrigger("reapplied", TriggerGroupA, original.JobKey, startAt: DateTimeOffset.UtcNow);
        (await Store.ReplaceTriggerWith(original.Key, reapplied, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Paused, "a replace that keeps the pause is not somebody resuming the trigger");
        (await Store.GetTriggerPause(original.Key)).Should().Be(pause, "the pause is the one the operator made, not a new one");
        (await AcquireDue()).Should().BeEmpty("the replacement is due, and was stored paused, so there was never anything to acquire");
    }

    [Test]
    public async Task ReplaceTriggerKeepingThePauseOfATriggerThatIsNotPausedStoresItWaiting()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("not-paused", JobGroupA, TriggerGroupA);

        IOperableTrigger replacement = CreateTrigger("not-paused", TriggerGroupA, original.JobKey, startAt: DateTimeOffset.UtcNow);
        (await Store.ReplaceTriggerWith(original.Key, replacement, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Normal, "there was no pause to keep");
        (await Store.GetTriggerPause(original.Key)).Should().BeNull();
    }

    [Test]
    public async Task ReplaceTriggerWithAPauseOfItsOwnWinsOverTheKeptOne()
    {
        IOperableTrigger original = await ScheduleJobWithTrigger("own-pause", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerWith(original.Key, Maintenance);

        IOperableTrigger replacement = CreateTrigger("own-pause", TriggerGroupA, original.JobKey, startAt: DateTimeOffset.UtcNow);
        RescheduleJobOptions options = new() { KeepPause = true, PauseReason = "under review", PauseRequestedBy = "bob" };
        (await Store.ReplaceTriggerWith(original.Key, replacement, options)).Should().BeTrue();

        (await Store.GetTriggerState(original.Key)).Should().Be(TriggerState.Paused);
        PauseInfo pause = await Store.GetTriggerPause(original.Key);
        pause.Reason.Should().Be("under review", "the call's own pause wins over the one it would keep");
        pause.RequestedBy.Should().Be("bob");
        (await AcquireDue()).Should().BeEmpty("the replacement was stored paused");
    }

    /// <summary>
    /// A trigger paused while its <c>[DisallowConcurrentExecution]</c> job runs is paused-blocked, and keeping its
    /// pause stores the replacement paused-blocked behind the same execution, released to paused when it completes.
    /// Lost, the replacement would be blocked, and waiting after the completion.
    /// </summary>
    [Test]
    public async Task ReplaceTriggerKeepingThePauseOfAPausedBlockedTriggerKeepsItPausedBlocked()
    {
        IJobDetail job = JobBuilder.Create<NonConcurrentContractTestJob>()
            .WithIdentity("serial-kept", JobGroupA)
            .Build();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        IOperableTrigger running = CreateTrigger("serial-kept-running", TriggerGroupA, job.Key, startAt: now.AddSeconds(-2));
        IOperableTrigger blocked = CreateTrigger("serial-kept-blocked", TriggerGroupA, job.Key, startAt: now.AddHours(1));
        await Store.ScheduleJob(job, running);
        await Store.AddTrigger(blocked);

        TriggerAcquisitionResult round = await Store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = now.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });
        TriggerFiredBundle bundle = round.Fired.Should().ContainSingle().Which.TriggerFiredBundle;
        bundle.Should().NotBeNull();
        (await Store.GetTriggerState(blocked.Key)).Should().Be(TriggerState.Blocked, "the premise: the job runs");
        await Store.PauseTriggerWith(blocked.Key, Maintenance);
        PauseInfo pause = await Store.GetTriggerPause(blocked.Key);

        IOperableTrigger replacement = CreateTrigger("serial-kept-blocked", TriggerGroupA, job.Key, startAt: now.AddHours(2));
        (await Store.ReplaceTriggerWith(blocked.Key, replacement, RescheduleJobOptions.KeepingPause)).Should().BeTrue();

        (await Store.GetTriggerState(blocked.Key)).Should().Be(TriggerState.Paused, "the pause is kept while the job still runs");
        (await Store.GetTriggerPause(blocked.Key)).Should().Be(pause);

        await Store.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await Store.GetTriggerState(blocked.Key)).Should().Be(TriggerState.Paused,
            "the completion releases a paused-blocked trigger to paused, where a blocked one would go back to waiting");
        (await Store.GetTriggerPause(blocked.Key)).Should().Be(pause);
    }

    private ValueTask<List<IOperableTrigger>> AcquireDue()
    {
        return Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });
    }

    [Test]
    public async Task ATriggerAddedToAPausedGroupIsBornPaused()
    {
        IOperableTrigger existing = await ScheduleJobWithTrigger("existing", JobGroupA, TriggerGroupA);

        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        IJobDetail job = CreateJob("late", JobGroupA);
        IOperableTrigger late = CreateTrigger("late", TriggerGroupA, job.Key);
        await Store.ScheduleJob(job, late);

        (await Store.GetTriggerState(late.Key)).Should().Be(TriggerState.Paused,
            "a paused group imposes the pause on what is added to it, or the pause leaks");
        (await Store.GetTriggerState(existing.Key)).Should().Be(TriggerState.Paused);
    }

    [Test]
    public async Task PausingAGroupThatHasNoTriggersStillRemembersThePause()
    {
        List<string> paused = await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("empty-group"));

        paused.Should().Equal(["empty-group"],
            "pausing a group that holds nothing yet is how a caller pauses what is about to be added to it");

        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items
            .Select(x => x.Name).Should().Equal(["empty-group"],
                "a paused group with no triggers is still a paused group");

        IJobDetail job = CreateJob("late", JobGroupA);
        IOperableTrigger late = CreateTrigger("late", "empty-group", job.Key);
        await Store.ScheduleJob(job, late);

        (await Store.GetTriggerState(late.Key)).Should().Be(TriggerState.Paused);
    }

    [Test]
    public async Task ResumeAllAndAGroupThatIsPausedButEmpty()
    {
        await ScheduleJobWithTrigger("elsewhere", JobGroupA, TriggerGroupA);
        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("empty-group"));

        await Store.ResumeAll();

        IJobDetail job = CreateJob("late", JobGroupA);
        IOperableTrigger late = CreateTrigger("late", "empty-group", job.Key);
        await Store.ScheduleJob(job, late);

        // A resume-all reaches a group that is paused but holds no triggers, which the group listing
        // could otherwise never show a caller a way to resume.
        (await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true })).Items.Should().BeEmpty();
        (await Store.GetTriggerState(late.Key)).Should().Be(TriggerState.Normal,
            "resume-all resumed everything, so there is no pause left to impose");
    }

    [Test]
    public async Task PausingAJobGroupIsRememberedAndReported()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("job", JobGroupA, TriggerGroupA);
        IOperableTrigger elsewhere = await ScheduleJobWithTrigger("elsewhere", JobGroupB, TriggerGroupB);

        await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "pausing the group has to stop the triggers of the jobs in it");

        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items
            .Select(x => x.Name).Should().Equal([JobGroupA],
                "a store has to remember which job groups are paused, or the pause is forgotten");

        (await Store.QueryJobGroups(new JobGroupQuery { Name = NameMatcher.NameEquals(JobGroupA) })).Items
            .Should().ContainSingle().Which.Paused.Should().BeTrue();

        (await Store.QueryJobGroups(new JobGroupQuery { Paused = false })).Items
            .Select(x => x.Name).Should().Equal([JobGroupB],
                "the unpaused listing is the complement of the paused one");

        await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(elsewhere.Key)).Should().Be(TriggerState.Normal);
        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "resuming the group takes it off the paused list");
    }

    [Test]
    public async Task PausingJobGroupsByPrefixRecordsTheGroupsItMatchedRatherThanThePattern()
    {
        await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);
        await ScheduleJobWithTrigger("untouched", OtherGroup, OtherGroup);

        await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupStartsWith("jg"));

        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items
            .Select(x => x.Name).Should().BeEquivalentTo([JobGroupA, JobGroupB],
                "what a prefix pause records is the groups it matched, never the pattern itself");

        await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupStartsWith("jg"));

        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "the same prefix that paused the groups takes the pause off them again");
    }

    [Test]
    public async Task PausingAJobGroupThatHasNoJobsStillRemembersThePause()
    {
        List<string> paused = await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("empty-group"));

        paused.Should().Equal(["empty-group"],
            "an equality matcher names the group to pause, so it pauses whether or not that group "
            + "holds anything yet");

        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items
            .Select(x => x.Name).Should().Equal(["empty-group"],
                "a paused group with no jobs is still a paused group, and a caller who cannot see it "
                + "has no way to resume it");

        (await Store.QueryJobGroups(new JobGroupQuery())).Items.Should().BeEmpty(
            "the unfiltered listing enumerates the groups jobs are in, and this one has none");
    }

    [Test]
    public async Task ResumeAllReachesAJobGroupThatIsPausedButEmpty()
    {
        await ScheduleJobWithTrigger("elsewhere", JobGroupA, TriggerGroupA);
        await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals("empty-group"));

        await Store.ResumeAll();

        // A resume-all reaches a group that is paused but holds no jobs, which the group listing could
        // otherwise never show a caller a way to resume.
        (await Store.QueryJobGroups(new JobGroupQuery { Paused = true })).Items.Should().BeEmpty(
            "resume-all resumed everything, job groups included");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Deleting a set of keys
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task DeletingASetOfJobsReportsOnlyTheKeysItRemoved()
    {
        await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);
        await ScheduleJobWithTrigger("survivor", JobGroupA, TriggerGroupA);

        JobKey firstJob = new JobKey("first", JobGroupA);
        JobKey secondJob = new JobKey("second", JobGroupB);
        JobKey survivor = new JobKey("survivor", JobGroupA);

        List<JobKey> deleted = await Store.DeleteJobs([firstJob, MissingJobKey, secondJob]);

        deleted.Should().Equal([firstJob, secondJob],
            "the answer names the jobs the call actually deleted, in the order they were given — the "
            + "key that names no job is absent rather than turning the whole answer into a failure");

        (await Store.Exists(firstJob)).Should().BeFalse();
        (await Store.Exists(secondJob)).Should().BeFalse();
        (await Store.Exists(survivor)).Should().BeTrue("a key that was not asked for is not touched");
    }

    [Test]
    public async Task DeletingASetOfTriggersReportsOnlyTheKeysItRemoved()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupB, TriggerGroupB);
        IOperableTrigger survivor = await ScheduleJobWithTrigger("survivor", JobGroupA, TriggerGroupA);

        List<TriggerKey> deleted = await Store.DeleteTriggers([first.Key, MissingTriggerKey, second.Key]);

        deleted.Should().Equal([first.Key, second.Key],
            "the answer names the triggers the call actually removed, in the order they were given");

        (await Store.Exists(first.Key)).Should().BeFalse();
        (await Store.Exists(second.Key)).Should().BeFalse();
        (await Store.Exists(survivor.Key)).Should().BeTrue();

        (await Store.Exists(new JobKey("first", JobGroupA))).Should().BeFalse(
            "removing the last trigger of a non-durable job takes the job with it, exactly as the "
            + "single-key form does");
    }

    /// <summary>
    /// A key given twice is deleted once and named once.
    /// </summary>
    /// <remarks>
    /// The old <see cref="bool" /> hid this: a repeated key made the second pass answer "not found"
    /// and dragged the whole call's answer to <see langword="false" />, which read as a failure. With
    /// the applied keys it is simply one entry, and the two stores have to agree that it is one.
    /// </remarks>
    [Test]
    public async Task ADuplicateKeyInTheSetIsDeletedOnceAndNamedOnce()
    {
        await ScheduleJobWithTrigger("twice", JobGroupA, TriggerGroupA);
        JobKey job = new JobKey("twice", JobGroupA);

        List<JobKey> deleted = await Store.DeleteJobs([job, job]);

        deleted.Should().Equal([job], "the second pass over the same key found nothing left to delete");
        (await Store.Exists(job)).Should().BeFalse();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Deleting a whole group
    //
    // The group form exists so that a caller can call off a correlation - a saga, a tenant, a
    // conversation - without first listing its keys, because between the listing and the deletion
    // another node can add one more. Whether the store honours that is invisible from outside; what
    // is visible, and asserted here, is that both stores select the same groups and answer with the
    // same keys. The in-memory store resolves the matcher against its own dictionaries and the ADO
    // store turns it into a LIKE predicate, so "the same groups" is a real claim about two different
    // implementations - a dialect that mangles an operator shows up here and nowhere else.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task DeletingAGroupOfJobsRemovesEveryJobInItAndNamesThem()
    {
        await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        await ScheduleJobWithTrigger("second", JobGroupA, TriggerGroupA);
        await ScheduleJobWithTrigger("elsewhere", JobGroupB, TriggerGroupB);

        JobKey firstJob = new JobKey("first", JobGroupA);
        JobKey secondJob = new JobKey("second", JobGroupA);
        JobKey survivor = new JobKey("elsewhere", JobGroupB);

        List<JobKey> deleted = await Store.DeleteJobs(GroupMatcher<JobKey>.GroupEquals(JobGroupA));

        deleted.Should().BeEquivalentTo([firstJob, secondJob],
            "the answer names the jobs the call deleted — a group is not worth naming back, since a "
            + "deleted group has nothing left to remember about it");

        (await Store.Exists(firstJob)).Should().BeFalse();
        (await Store.Exists(secondJob)).Should().BeFalse();
        (await Store.Exists(survivor)).Should().BeTrue("a job in another group is not touched");

        (await Store.QueryTriggers(new TriggerQuery { Group = GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA) }))
            .Items.Should().BeEmpty("deleting a job takes the triggers that reference it, as the single-key form does");
    }

    [Test]
    public async Task DeletingAGroupOfTriggersRemovesThemAndTheJobsTheyOrphan()
    {
        IOperableTrigger first = await ScheduleJobWithTrigger("first", JobGroupA, TriggerGroupA);
        IOperableTrigger second = await ScheduleJobWithTrigger("second", JobGroupA, TriggerGroupA);
        IOperableTrigger survivor = await ScheduleJobWithTrigger("elsewhere", JobGroupB, TriggerGroupB);

        IJobDetail durable = JobBuilder.Create<ContractTestJob>()
            .WithIdentity("durable", JobGroupA)
            .StoreDurably()
            .Build();
        await Store.AddJob(durable);
        await Store.AddTrigger(CreateTrigger("durable", TriggerGroupA, durable.Key));

        List<TriggerKey> deleted = await Store.DeleteTriggers(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        deleted.Should().BeEquivalentTo([first.Key, second.Key, new TriggerKey("durable", TriggerGroupA)],
            "the answer names triggers only — a job the removal orphaned went with it, but it is not "
            + "a trigger and this call was about triggers");

        (await Store.Exists(new JobKey("first", JobGroupA))).Should().BeFalse(
            "the last trigger of a non-durable job takes the job with it, exactly as the single-key form does");
        (await Store.Exists(durable.Key)).Should().BeTrue("a durable job survives losing its last trigger");
        (await Store.Exists(survivor.Key)).Should().BeTrue("a trigger in another group is not touched");
    }

    [Test]
    public async Task DeletingByGroupHonoursEveryMatcherOperator()
    {
        await ScheduleJobWithTrigger("one", "prefix-alpha", TriggerGroupA);
        await ScheduleJobWithTrigger("two", "prefix-beta", TriggerGroupA);
        await ScheduleJobWithTrigger("three", OtherGroup, TriggerGroupB);

        List<JobKey> deleted = await Store.DeleteJobs(GroupMatcher<JobKey>.GroupStartsWith("prefix-"));

        deleted.Should().BeEquivalentTo([new JobKey("one", "prefix-alpha"), new JobKey("two", "prefix-beta")],
            "a starts-with matcher selects the same groups here as it does for a listing or a pause");
        (await Store.Exists(new JobKey("three", OtherGroup))).Should().BeTrue();

        List<TriggerKey> unscheduled = await Store.DeleteTriggers(GroupMatcher<TriggerKey>.AnyGroup());

        unscheduled.Should().BeEquivalentTo([new TriggerKey("three", TriggerGroupB)],
            "every group is a matcher like any other, and only the one trigger was left");
    }

    [Test]
    public async Task AGroupThatMatchesNothingDeletesNothing()
    {
        await ScheduleJobWithTrigger("untouched", JobGroupA, TriggerGroupA);

        (await Store.DeleteJobs(GroupMatcher<JobKey>.GroupEquals("no-such-group"))).Should().BeEmpty(
            "an empty answer is the plural of the single-key false, not a failure");
        (await Store.DeleteTriggers(GroupMatcher<TriggerKey>.GroupEquals("no-such-group"))).Should().BeEmpty();

        (await Store.Exists(new JobKey("untouched", JobGroupA))).Should().BeTrue();
    }

    [Test]
    public void TheGroupDeleteMembersAreImplementedRatherThanLeftToTheListThenDeleteDefault()
    {
        // The defaults on IJobStore list the matching keys and then delete them, which is correct but
        // is two operations: a job stored in between survives a call the caller believes emptied the
        // group. Both shipped stores resolve the keys inside the same lock or transaction that
        // removes them, and that difference is invisible from the outside - which is why it is
        // asserted structurally, here, rather than by trying to lose the race on purpose.
        System.Reflection.InterfaceMapping map = Store.GetType().GetInterfaceMap(typeof(IJobStore));

        for (int i = 0; i < map.InterfaceMethods.Length; i++)
        {
            System.Reflection.MethodInfo declared = map.InterfaceMethods[i];
            if (declared.Name is not (nameof(IJobStore.DeleteJobs) or nameof(IJobStore.DeleteTriggers))
                || declared.GetParameters()[0].ParameterType.GetGenericTypeDefinition() != typeof(GroupMatcher<>))
            {
                continue;
            }

            map.TargetMethods[i].DeclaringType.Should().NotBe(typeof(IJobStore),
                $"{Store.GetType().Name}.{declared.Name} must resolve the group and delete it in one "
                + "pass rather than inherit the list-then-delete default");
        }
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Error state
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ResetTriggerFromErrorStateBringsAnErroredTriggerBackToWaiting()
    {
        IOperableTrigger trigger = await GivenATriggerInErrorState();

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Error);

        (await Store.ResetTriggerFromErrorState(trigger.Key)).Should().BeTrue(
            "the trigger was in error, so the reset had something to do");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal,
            "a trigger out of error waits to fire again");

        (await Store.ResetTriggerFromErrorState(trigger.Key)).Should().BeFalse(
            "the second reset found nothing left to reset");
    }

    [Test]
    public async Task ResettingASetOfTriggersFromErrorStateReportsOnlyTheKeysItReset()
    {
        IOperableTrigger errored = await GivenATriggerInErrorState("errored");
        IOperableTrigger fine = await ScheduleJobWithTrigger("fine", JobGroupA, TriggerGroupA);

        List<TriggerKey> reset = await Store.ResetTriggersFromErrorState(
            [errored.Key, fine.Key, MissingTriggerKey]);

        reset.Should().Equal([errored.Key],
            "only the trigger that was in error had anything to reset; the healthy one and the "
            + "missing one are absent rather than a throw");

        (await Store.GetTriggerState(errored.Key)).Should().Be(TriggerState.Normal);
        (await Store.GetTriggerState(fine.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task ResetTriggerFromErrorStateIsANoOpForATriggerThatIsNotInError()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("fine", JobGroupA, TriggerGroupA);

        (await Store.ResetTriggerFromErrorState(trigger.Key)).Should().BeFalse(
            "there was no error to reset");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal);

        await Store.PauseTrigger(trigger.Key);

        (await Store.ResetTriggerFromErrorState(trigger.Key)).Should().BeFalse();
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "a reset that found no error must not resume a trigger somebody paused on purpose");
    }

    [Test]
    public async Task PausingTheGroupOfAnErroredTrigger()
    {
        IOperableTrigger trigger = await GivenATriggerInErrorState();

        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(trigger.Key.Group));

        // Only WAITING, ACQUIRED and BLOCKED are pausable, so the error survives the pause and can
        // still be reset — into the pause, rather than past it.
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Error,
            "a trigger in error is not a trigger a group pause may quietly clear");

        (await Store.PauseTrigger(trigger.Key)).Should().BeFalse(
            "there was no pausable trigger to move, so the pause reports it moved nothing");

        (await Store.ResetTriggerFromErrorState(trigger.Key)).Should().BeTrue();
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "the group is paused, so the trigger comes out of error into the pause");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Storing over something that is already there
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task StoringOverAJobOrTriggerWithoutReplacingRaisesTheSpecificException()
    {
        IJobDetail job = CreateJob("taken", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("taken", TriggerGroupA, job.Key);
        await Store.ScheduleJob(job, trigger);

        // ObjectAlreadyExistsException derives from JobPersistenceException, so a store that wraps it
        // still satisfies a catch of the base type — and silently costs the caller the only thing that
        // told "already there" apart from "the store broke".
        Func<Task> addingTheJobAgain = async () => await Store.AddJob(CreateJob("taken", JobGroupA));
        await addingTheJobAgain.Should().ThrowAsync<ObjectAlreadyExistsException>(
            "storing over a job without asking to replace it names the mistake");

        Func<Task> addingTheTriggerAgain = async () => await Store.AddTrigger(
            CreateTrigger("taken", TriggerGroupA, job.Key));
        await addingTheTriggerAgain.Should().ThrowAsync<ObjectAlreadyExistsException>();

        Func<Task> replacing = async () =>
        {
            await Store.AddJob(CreateJob("taken", JobGroupA), AddJobOptions.Replacing);
            await Store.AddTrigger(CreateTrigger("taken", TriggerGroupA, job.Key), AddTriggerOptions.Replacing);
        };

        await replacing.Should().NotThrowAsync("replacing is what the flag asks for");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Storing a batch of jobs with their triggers
    //
    // ScheduleJobs is the member behind IScheduler.ScheduleJobs, and it is the only store member
    // that takes a whole graph in one call. The in-memory store checks every key for a collision
    // before writing anything; the ADO store walks the batch a job at a time inside one lock and
    // one transaction. Two implementations, and the answers a caller sees have to be the same ones.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ABatchStoresEveryJobWithEveryTriggerItWasGiven()
    {
        IJobDetail first = CreateJob("batch-first", JobGroupA);
        IJobDetail second = CreateJob("batch-second", JobGroupB);

        IOperableTrigger firstMorning = CreateTrigger("first-morning", TriggerGroupA, first.Key);
        IOperableTrigger firstEvening = CreateTrigger("first-evening", TriggerGroupB, first.Key);
        IOperableTrigger secondMorning = CreateTrigger("second-morning", TriggerGroupA, second.Key);
        IOperableTrigger secondEvening = CreateTrigger("second-evening", TriggerGroupB, second.Key);

        await Store.ScheduleJobs(new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>>
        {
            [first] = [firstMorning, firstEvening],
            [second] = [secondMorning, secondEvening],
        });

        using (new AssertionScope())
        {
            (await Store.Exists(first.Key)).Should().BeTrue();
            (await Store.Exists(second.Key)).Should().BeTrue();

            foreach (IOperableTrigger trigger in new[] { firstMorning, firstEvening, secondMorning, secondEvening })
            {
                (await Store.GetTrigger(trigger.Key)).Should().NotBeNull(
                    "every trigger of every job in the batch is stored, not only the first of each");
                (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal,
                    "a trigger arriving through the batch is waiting to fire, exactly as one arriving "
                    + "through ScheduleJob is");
            }

            (await Store.GetTriggersForJob(first.Key)).Should().HaveCount(2);
            (await Store.GetTriggersForJob(second.Key)).Should().HaveCount(2);
        }
    }

    [Test]
    public async Task ABatchThatReplacesOverwritesTheJobAndItsTriggers()
    {
        IJobDetail original = CreateJob("batch-replaced", JobGroupA);
        IOperableTrigger originalTrigger = CreateTrigger("batch-replaced", TriggerGroupA, original.Key);
        await Store.ScheduleJob(original, originalTrigger);

        IJobDetail replacement = JobBuilder.Create<OtherContractTestJob>()
            .WithIdentity(original.Key)
            .WithDescription("the replacement")
            .Build();
        IOperableTrigger replacementTrigger = CreateTrigger("batch-replaced", TriggerGroupA, original.Key,
            startAt: DateTimeOffset.UtcNow.AddYears(2));

        await Store.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>>
            {
                [replacement] = [replacementTrigger],
            },
            ScheduleJobOptions.Replacing);

        (await Store.GetJob(original.Key)).JobType.Should().Be(new JobType(typeof(OtherContractTestJob)),
            "the batch replaced the job that was stored under the key rather than being refused");
        (await Store.GetTrigger(replacementTrigger.Key)).StartTimeUtc.Should()
            .BeCloseTo(replacementTrigger.StartTimeUtc, TimeSpan.FromSeconds(1),
                "and the trigger with it — a replacement that only reached the job would leave the "
                + "schedule saying one thing and the job another");
        (await Store.GetTriggersForJob(original.Key)).Should().ContainSingle(
            "replacing does not accumulate triggers");
    }

    /// <summary>
    /// Without <see cref="ScheduleJobOptions.Replace" /> a key that is taken is refused, and the
    /// triggers that came with it are not stored.
    /// </summary>
    /// <remarks>
    /// One job in the batch, and the collision is on the job rather than on one of its triggers. That
    /// is the form every store answers the same way: the refusal happens before the batch has written
    /// anything at all. A collision on a trigger of a *later* job is a different question — whether
    /// the earlier job survives — and its answer is whose transaction the call is running in, which is
    /// what separates <c>LocalTransactionJobStore</c> from <c>ExternalTransactionJobStore</c>. That
    /// belongs to the transaction fixtures rather than here.
    /// </remarks>
    [Test]
    public async Task ABatchThatDoesNotReplaceIsRefusedAndStoresNothing()
    {
        IJobDetail existing = CreateJob("batch-taken", JobGroupA);
        IOperableTrigger existingTrigger = CreateTrigger("batch-taken", TriggerGroupA, existing.Key);
        await Store.ScheduleJob(existing, existingTrigger);

        IOperableTrigger wouldBeFirst = CreateTrigger("batch-refused-first", TriggerGroupB, existing.Key);
        IOperableTrigger wouldBeSecond = CreateTrigger("batch-refused-second", TriggerGroupB, existing.Key);

        Func<Task> act = async () => await Store.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>>
            {
                [CreateJob("batch-taken", JobGroupA)] = [wouldBeFirst, wouldBeSecond],
            });

        await act.Should().ThrowAsync<ObjectAlreadyExistsException>(
            "a batch that would store over a key it was not told to replace names the mistake, exactly "
            + "as the single-key form does");

        using (new AssertionScope())
        {
            (await Store.GetTrigger(wouldBeFirst.Key)).Should().BeNull(
                "a refused batch stores nothing — an application that retries the call after fixing the "
                + "key must not find half of it already there");
            (await Store.GetTrigger(wouldBeSecond.Key)).Should().BeNull();
            (await Store.GetTriggersForJob(existing.Key)).Should().ContainSingle(
                "the job that was already there kept the one trigger it had");
        }
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Round tripping every trigger type
    //
    // A store keeps a trigger, not a schedule it recognizes: whatever the caller set has to come
    // back. The in-memory store passes this by construction, because it keeps the object. The
    // ADO.NET store takes each trigger apart into columns and rebuilds it from them, and every
    // dialect writes those columns itself — so a property no delegate persists, or one a dialect
    // silently truncates, is invisible until somebody restarts a scheduler and finds the schedule
    // changed underneath them.
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// A trigger type, a trigger of that type with a non-default value in every property it has, and
    /// the comparison that says the two are the same trigger.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The comparison travels with the case because it has to be written against the trigger's own
    /// type, and because two defaults would otherwise make it assert nothing at all:
    /// </para>
    /// <list type="bullet">
    /// <item>
    /// <c>BeEquivalentTo</c> selects the members it compares from the expectation's *declared* type.
    /// An expectation typed as <see cref="IOperableTrigger" /> compares the members that interface
    /// declares and ignores <c>RepeatCount</c>, <c>CronExpressionString</c>, <c>DaysOfWeek</c> and
    /// every other property this case exists to check. <c>PreferringRuntimeMemberTypes</c> does not
    /// help — it governs nested members, not the root.
    /// </item>
    /// <item>
    /// A type that overrides <see cref="object.Equals(object)" /> is compared *with* it rather than
    /// member by member, and <see cref="TriggerBase" /> overrides it to mean "same key". Left alone,
    /// the whole assertion reduces to comparing the key it just looked the trigger up by, so
    /// <c>ComparingByMembers</c> is what makes this a round-trip test rather than a tautology.
    /// </item>
    /// </list>
    /// </remarks>
    public sealed record TriggerRoundTripCase(
        string TriggerType,
        Func<JobKey, IOperableTrigger> Build,
        Action<IOperableTrigger, IOperableTrigger> AssertSameTrigger)
    {
        public override string ToString() => TriggerType;
    }

    /// <summary>
    /// Builds a case whose comparison is written against <typeparamref name="T" />, which is what
    /// makes <typeparamref name="T" />'s own properties part of the comparison.
    /// </summary>
    private static TriggerRoundTripCase RoundTripCase<T>(Func<JobKey, T> build) where T : TriggerBase
    {
        return new TriggerRoundTripCase(
            typeof(T).Name,
            jobKey => build(jobKey),
            // Nothing is excluded, and that is the assertion: every property of these triggers was
            // either set by the caller or computed from properties that were, so all of it has to
            // survive storage. The computed ones (FinalFireTimeUtc, MayFireAgain) are functions of
            // the persisted ones and so agree whenever those do.
            (retrieved, expected) => retrieved.Should().BeEquivalentTo(
                (T) expected,
                options => options.ComparingByMembers<TriggerBase>()));
    }

    private const string RoundTripCalendarName = "round-trip";

    /// <summary>
    /// A zone that is neither UTC nor (on any plausible build machine) the local one, so that a
    /// trigger carrying it is carrying something other than the default.
    /// </summary>
    private static TimeZoneInfo RoundTripTimeZone => TimeZones.FindById("Eastern Standard Time");

    /// <summary>
    /// Whole seconds and well into the future: a trigger whose fire times are meaningful only to the
    /// second rounds a start time off, and one that is due while the test runs would be moved by
    /// misfire handling rather than by the store.
    /// </summary>
    private static readonly DateTimeOffset RoundTripStart = new DateTimeOffset(2035, 3, 17, 4, 5, 6, TimeSpan.Zero);

    private static readonly DateTimeOffset RoundTripEnd = new DateTimeOffset(2040, 11, 2, 7, 8, 9, TimeSpan.Zero);

    /// <summary>
    /// The properties every trigger has, all set away from their defaults.
    /// </summary>
    private static TriggerBuilder<IJob> RoundTripBuilder(JobKey jobKey)
    {
        return TriggerBuilder.Create()
            .WithIdentity("round-trip", TriggerGroupA)
            .ForJob(jobKey)
            .WithDescription("every property set")
            .WithPriority(TriggerConstants.DefaultPriority + 2)
            .WithCalendarName(RoundTripCalendarName)
            .WithExecutionGroup("reports")
            .WithPreferredNode(PreferredNode.For("node-b"))
            .WithRetryPolicy(RetryPolicy.Exponential(4, TimeSpan.FromSeconds(10), 2, TimeSpan.FromMinutes(5)))
            .StartAt(RoundTripStart)
            .EndAt(RoundTripEnd)
            // Strings only, deliberately: what a job data map does to a value of some other type is
            // the serializer's contract, and asserting it here would make this a serializer test that
            // happens to fail per dialect.
            .UsingJobData("alpha", "one")
            .UsingJobData("beta", "two");
    }

    public static IEnumerable<TriggerRoundTripCase> TriggerRoundTripCases()
    {
        yield return RoundTripCase(jobKey =>
        {
            SimpleTriggerImpl trigger = (SimpleTriggerImpl) RoundTripBuilder(jobKey)
                .WithSimpleSchedule(x => x
                    .WithInterval(TimeSpan.FromMinutes(17))
                    .WithRepeatCount(9)
                    .WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithRemainingCount))
                .Build();

            trigger.TimesTriggered = 3;
            return trigger;
        });

        yield return RoundTripCase(jobKey => (CronTriggerImpl) RoundTripBuilder(jobKey)
            .WithCronSchedule("13 7 5 ? * MON-FRI", x => x
                .InTimeZone(RoundTripTimeZone)
                .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))
            .Build());

        yield return RoundTripCase(jobKey =>
        {
            DailyTimeIntervalTriggerImpl trigger = (DailyTimeIntervalTriggerImpl) RoundTripBuilder(jobKey)
                .WithDailyTimeIntervalSchedule(x => x
                    .WithInterval(23, IntervalUnit.Minute)
                    .WithRepeatCount(11)
                    .OnDaysOfTheWeek(DayOfWeek.Tuesday, DayOfWeek.Thursday, DayOfWeek.Saturday)
                    .StartingDailyAt(new TimeOnly(3, 4, 5))
                    .EndingDailyAt(new TimeOnly(21, 22, 23))
                    .InTimeZone(RoundTripTimeZone)
                    .WithMisfireInstruction(DailyTimeIntervalTriggerMisfireInstruction.DoNothing))
                .Build();

            trigger.TimesTriggered = 4;
            return trigger;
        });

        yield return RoundTripCase(jobKey =>
        {
            CalendarIntervalTriggerImpl trigger = (CalendarIntervalTriggerImpl) RoundTripBuilder(jobKey)
                .WithCalendarIntervalSchedule(x => x
                    .WithInterval(3, IntervalUnit.Week)
                    .InTimeZone(RoundTripTimeZone)
                    .PreserveHourOfDayAcrossDaylightSavings(true)
                    .SkipDayIfHourDoesNotExist(true)
                    .WithMisfireInstruction(CalendarIntervalTriggerMisfireInstruction.DoNothing))
                .Build();

            trigger.TimesTriggered = 5;
            return trigger;
        });

        yield return RoundTripCase(jobKey =>
        {
            RecurrenceTriggerImpl trigger = (RecurrenceTriggerImpl) RoundTripBuilder(jobKey)
                .WithRecurrenceSchedule("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE,FR", x => x
                    .InTimeZone(RoundTripTimeZone)
                    .WithMisfireInstruction(RecurrenceTriggerMisfireInstruction.DoNothing))
                .Build();

            trigger.TimesTriggered = 6;
            return trigger;
        });
    }

    /// <summary>
    /// Guards the table: a trigger type that ships without a row here would round trip untested.
    /// </summary>
    [Test]
    public void EveryShippedTriggerTypeHasARoundTripCase()
    {
        List<string> shipped = typeof(TriggerBase).Assembly.GetTypes()
            .Where(x => x is { IsAbstract: false, IsPublic: true } && typeof(TriggerBase).IsAssignableFrom(x))
            .Select(x => x.Name)
            .ToList();

        TriggerRoundTripCases().Select(x => x.TriggerType).Should().BeEquivalentTo(shipped,
            "a trigger type whose properties nothing round trips is one a restart can silently reschedule");
    }

    [TestCaseSource(nameof(TriggerRoundTripCases))]
    public async Task ATriggerComesBackOutOfTheStoreWithEveryPropertyItWentInWith(TriggerRoundTripCase testCase)
    {
        // A calendar that excludes nothing. The trigger names one, because the calendar name is one of
        // the properties under test, and an empty calendar means the first fire time is the one the
        // trigger would have computed without a calendar — so the expectation is the store's
        // persistence rather than the store's arithmetic.
        AnnualCalendar calendar = new AnnualCalendar();
        await Store.AddCalendar(RoundTripCalendarName, calendar);

        IJobDetail job = CreateJob("round-trip", JobGroupA);
        IOperableTrigger expected = testCase.Build(job.Key);

        expected.ComputeFirstFireTimeUtc(calendar).Should().NotBeNull(
            "a trigger with no firing left ahead of it would round trip a null next fire time and prove nothing");

        await Store.ScheduleJob(job, expected);

        IOperableTrigger retrieved = await Store.GetTrigger(expected.Key);

        retrieved.Should().BeOfType(expected.GetType(),
            "the store hands back the trigger type it was given, not a schedule it approximated");

        testCase.AssertSameTrigger(retrieved, expected);
    }

    /// <summary>
    /// The two halves of a trigger's retry state, on every store. The round-trip case above carries
    /// the policy through <c>BeEquivalentTo</c>, which compares it member by member; this asserts the
    /// policy's own equality — so the <i>shape</i> survives too, not only the numbers — and covers the
    /// attempt, which no builder can set because it belongs to the occurrence in flight.
    /// </summary>
    [Test]
    public async Task ATriggerKeepsBothHalvesOfItsRetryStateAcrossAStoreRoundTrip()
    {
        RetryPolicy policy = RetryPolicy.Explicit(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5));

        IJobDetail job = CreateJob("retrying", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("retrying", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .StartAt(RoundTripStart)
            .WithRetryPolicy(policy)
            .Build();
        trigger.RetryAttempt = 2;
        trigger.ComputeFirstFireTimeUtc(null);

        await Store.ScheduleJob(job, trigger);

        IOperableTrigger retrieved = await Store.GetTrigger(trigger.Key);

        retrieved.RetryPolicy.Should().Be(policy,
            "a policy that came back as a different shape would hand out different waits from the ones the trigger was given");
        retrieved.RetryAttempt.Should().Be(2,
            "a node that picks up this trigger has to know how far through its policy the occurrence already is, "
            + "or a failover restarts the retries from the beginning");
    }

    /// <summary>
    /// A trigger's own misfire threshold, set when it is stored and changed and cleared by an update, comes
    /// back out of every store as it went in (#4070).
    /// </summary>
    [Test]
    public async Task ATriggerKeepsItsOwnMisfireThresholdAcrossAStoreRoundTrip()
    {
        IJobDetail job = CreateJob("tolerant", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("tolerant", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .StartAt(RoundTripStart)
            .WithMisfireThreshold(TimeSpan.FromMilliseconds(90_250))
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, trigger);

        (await Store.GetTrigger(trigger.Key)).MisfireThreshold.Should().Be(TimeSpan.FromMilliseconds(90_250),
            "the threshold is stored in whole milliseconds, and a millisecond lost would be another threshold");

        (await Store.UpdateTriggerDetails(trigger.Key, new TriggerDetailsUpdate().WithMisfireThreshold(TimeSpan.FromSeconds(5)))).Should().BeTrue();
        (await Store.GetTrigger(trigger.Key)).MisfireThreshold.Should().Be(TimeSpan.FromSeconds(5));

        (await Store.UpdateTriggerDetails(trigger.Key, new TriggerDetailsUpdate().WithMisfireThreshold(null))).Should().BeTrue();
        (await Store.GetTrigger(trigger.Key)).MisfireThreshold.Should().BeNull("an update's null puts the trigger back on the store's threshold");
    }

    /// <summary>
    /// A job timeout given as data comes back out of every store as it went in, on the job and on the trigger, and
    /// zero — no timeout at all — as zero rather than as no budget of its own (#4560).
    /// </summary>
    /// <remarks>
    /// It is a string in the data map, so what this holds every store to is that the map keeps it: written, read
    /// back, replaced with the rest of an update's map, and taken away by a rebuilt trigger's definition.
    /// </remarks>
    [Test]
    public async Task AJobTimeoutGivenAsDataComesBackOutOfTheStore()
    {
        IJobDetail job = JobBuilder.Create<ContractTestJob>().WithIdentity("bounded", JobGroupA).WithJobTimeout(TimeSpan.Zero).Build();
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("bounded", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .StartAt(RoundTripStart)
            .WithJobTimeout(TimeSpan.FromMilliseconds(90_250))
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, trigger);

        (await Store.GetJob(job.Key))!.GetJobTimeout().Should().Be(TimeSpan.Zero,
            "zero says the job's firings have no timeout, and read back as nothing it would hand them the scheduler's");
        (await Store.GetTrigger(trigger.Key))!.GetJobTimeout().Should().Be(TimeSpan.FromMilliseconds(90_250));

        JobDataMap changed = new() { [SchedulerConstants.JobTimeout] = "00:00:05" };
        (await Store.UpdateTriggerDetails(trigger.Key, new TriggerDetailsUpdate().WithJobDataMap(changed))).Should().BeTrue();
        (await Store.GetTrigger(trigger.Key))!.GetJobTimeout().Should().Be(TimeSpan.FromSeconds(5),
            "the dashboard's Edit details sends the budget in the map it replaces");

        IOperableTrigger replacement = (IOperableTrigger) (await Store.GetTrigger(trigger.Key))!.GetTriggerBuilder().WithJobTimeout(null).Build();
        replacement.ComputeFirstFireTimeUtc(null);
        (await Store.ReplaceTrigger(trigger.Key, replacement)).Should().BeTrue();
        (await Store.GetTrigger(trigger.Key))!.GetJobTimeout().Should().BeNull("a definition that names no budget takes the stored one away");
    }

    /// <summary>
    /// Acquisition and the misfire decision read each trigger's own threshold, shorter or longer than the
    /// store's, on every dialect the statements run on (#4070).
    /// </summary>
    /// <remarks>
    /// On the real clock, with the store's threshold set to a minute and every overdue time a fraction or a
    /// multiple of it, so the margins are tens of seconds. The database store leaves a misfired trigger to
    /// its misfire handler, which the test runs; the in-memory store applies it in the acquisition itself.
    /// </remarks>
    [Test]
    public async Task AcquisitionAndTheMisfireDecisionFollowEachTriggersOwnThreshold()
    {
        TimeSpan storeThreshold = TimeSpan.FromMinutes(1);
        switch (JobStores.Unwrap(Store))
        {
            case RAMJobStore ram:
                ram.MisfireThreshold = storeThreshold;
                break;
            case Quartz.Impl.AdoJobStore.AdoJobStoreBase ado:
                ado.MisfireThreshold = storeThreshold;
                break;
            default:
                throw new InvalidOperationException("the contract covers the two shipped stores");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset longOverdue = now - storeThreshold * 2;
        DateTimeOffset shortOverdue = now - storeThreshold / 2;
        TimeSpan tight = TimeSpan.FromMilliseconds(Math.Max(1, (long) (storeThreshold.TotalMilliseconds / 5)));

        IOperableTrigger tolerant = await ScheduleOverdue("tolerant", longOverdue, storeThreshold * 10);
        IOperableTrigger lateControl = await ScheduleOverdue("late-control", longOverdue, threshold: null);
        IOperableTrigger tightOne = await ScheduleOverdue("tight", shortOverdue, tight);
        IOperableTrigger onTimeControl = await ScheduleOverdue("on-time-control", shortOverdue, threshold: null);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddSeconds(1),
            MaxCount = 10
        });
        foreach (IOperableTrigger trigger in acquired)
        {
            await Store.ReleaseAcquiredTrigger(trigger);
        }

        acquired.Select(x => x.Key).Should().BeEquivalentTo([tolerant.Key, onTimeControl.Key],
            "twice the store's threshold late is inside the tolerant trigger's own, and half of it is past the tight trigger's own");

        if (JobStores.Unwrap(Store) is Quartz.Impl.AdoJobStore.AdoJobStoreBase adoStore)
        {
            (await adoStore.RecoverMisfires(Guid.NewGuid())).ProcessedMisfiredTriggerCount.Should().Be(2,
                "the misfire handler takes exactly what acquisition left: the late control and the tight trigger");
        }

        (await Store.GetTrigger(lateControl.Key)).NextFireTimeUtc.Should().BeAfter(longOverdue, "the store's threshold misfired it, and its policy moved it on");
        (await Store.GetTrigger(tightOne.Key)).NextFireTimeUtc.Should().BeAfter(shortOverdue, "its own threshold misfired it, and its policy moved it on");
        (await Store.GetTrigger(tolerant.Key)).NextFireTimeUtc.Should().Be(longOverdue, "inside its own threshold it is still owed, not misfired");
    }

    /// <summary>
    /// A simple trigger measured from completion keeps the setting through a store round trip and an update,
    /// on every dialect the contract runs on (#4140).
    /// </summary>
    [Test]
    public async Task ATriggerMeasuredFromCompletionKeepsTheSettingAcrossAStoreRoundTrip()
    {
        IJobDetail job = CreateJob("fixed-delay", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("fixed-delay", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever().MeasureIntervalFromCompletion())
            .StartAt(RoundTripStart)
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, trigger);

        ((ISimpleTrigger) await Store.GetTrigger(trigger.Key)).MeasureIntervalFromCompletion.Should().BeTrue();

        (await Store.UpdateTriggerDetails(trigger.Key, new TriggerDetailsUpdate().WithMeasureIntervalFromCompletion(false))).Should().BeTrue();
        ((ISimpleTrigger) await Store.GetTrigger(trigger.Key)).MeasureIntervalFromCompletion.Should().BeFalse("an update turns it off");

        (await Store.UpdateTriggerDetails(trigger.Key, new TriggerDetailsUpdate().WithMeasureIntervalFromCompletion(true))).Should().BeTrue();
        ((ISimpleTrigger) await Store.GetTrigger(trigger.Key)).MeasureIntervalFromCompletion.Should().BeTrue("and back on");
    }

    /// <summary>
    /// A firing of a trigger measured from completion holds it, so no acquisition takes its next run while it
    /// runs, and its completion measures that run from the moment it completed (#4140).
    /// </summary>
    [Test]
    public async Task AFiringMeasuredFromCompletionHoldsItsTriggerAndTheCompletionMeasuresTheNextRun()
    {
        IJobDetail job = CreateJob("measured", JobGroupA);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddSeconds(-10);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("measured", TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(start)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever().MeasureIntervalFromCompletion())
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, trigger);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddSeconds(1),
            MaxCount = 1
        });
        IOperableTrigger firing = acquired.Should().ContainSingle(x => x.Key.Equals(trigger.Key)).Subject;
        (await Store.TriggersFired([firing])).Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull();

        List<IOperableTrigger> ahead = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddHours(2),
            MaxCount = 1
        });
        ahead.Should().BeEmpty("the trigger is held while its firing runs, however far ahead an acquisition reaches");

        DateTimeOffset completed = DateTimeOffset.UtcNow;
        await Store.FiringComplete(new TriggeredJobCompleteContext
        {
            Trigger = firing,
            JobDetail = job,
            Instruction = SchedulerInstruction.NoInstruction,
            Outcome = ExecutionOutcome.Succeeded
        });

        (await Store.GetTrigger(trigger.Key)).NextFireTimeUtc.Should().BeOnOrAfter(completed.AddHours(1),
            "the next run is an hour after the completion, not an hour after the run's scheduled time ten seconds earlier");
        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Normal, "the completion lets go of the trigger");
    }

    private async Task<IOperableTrigger> ScheduleOverdue(string name, DateTimeOffset overdue, TimeSpan? threshold)
    {
        IJobDetail job = CreateJob(name, JobGroupA);
        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(name, TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(overdue.AddHours(-2))
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever());

        if (threshold is { } value)
        {
            builder.WithMisfireThreshold(value);
        }

        IOperableTrigger trigger = (IOperableTrigger) builder.Build();
        trigger.ComputeFirstFireTimeUtc(null);

        // Written back by hand: a past-due schedule computes its next future slot, and an overdue trigger
        // is what a trigger nobody got around to firing looks like.
        trigger.NextFireTimeUtc = overdue;
        await Store.ScheduleJob(job, trigger);
        return trigger;
    }

    [Test]
    public async Task ATriggerWithNoRetryPolicyComesBackWithoutOne()
    {
        IJobDetail job = CreateJob("not-retrying", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("not-retrying", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .StartAt(RoundTripStart)
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);

        await Store.ScheduleJob(job, trigger);

        IOperableTrigger retrieved = await Store.GetTrigger(trigger.Key);

        retrieved.RetryPolicy.Should().BeNull("a null column is no policy, not an empty one");
        retrieved.RetryAttempt.Should().Be(0);
    }

    [Test]
    public async Task ATriggerThatRefusesRetriesComesBackRefusingThem()
    {
        IJobDetail job = CreateJob("never-retried", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("never-retried", TriggerGroupA)
            .ForJob(job.Key)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .StartAt(RoundTripStart)
            .WithRetryPolicy(RetryPolicy.None)
            .Build();
        trigger.ComputeFirstFireTimeUtc(null);

        await Store.ScheduleJob(job, trigger);

        IOperableTrigger retrieved = await Store.GetTrigger(trigger.Key);

        retrieved.RetryPolicy.Should().BeSameAs(RetryPolicy.None,
            "a trigger that refuses an inherited policy and one with no policy of its own are different rows");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Calendars
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task CalendarsAreStoredRetrievedReplacedAndDeleted()
    {
        MonthDay christmasEve = new MonthDay(12, 24);
        MonthDay christmas = new MonthDay(12, 25);

        AnnualCalendar calendar = new AnnualCalendar();
        calendar.AddExcludedDay(christmasEve);

        await Store.AddCalendar("holidays", calendar);

        ICalendar stored = await Store.GetCalendar("holidays");
        stored.Should().BeOfType<AnnualCalendar>()
            .Which.IsDayExcluded(christmasEve).Should().BeTrue(
                "a calendar has to come back out the way it went in");

        AnnualCalendar replacement = new AnnualCalendar();
        replacement.AddExcludedDay(christmas);

        Func<Task> addingAgain = async () => await Store.AddCalendar("holidays", replacement);

        // The specific type, on every store: "there is already one of those" is an answer a caller
        // catches by type, and a store that re-wrapped it would make that catch store-dependent.
        await addingAgain.Should().ThrowAsync<ObjectAlreadyExistsException>(
            "adding over a calendar without asking to replace it is a mistake, not an update");

        await Store.AddCalendar("holidays", replacement, new AddCalendarOptions { Replace = true });

        AnnualCalendar updated = (AnnualCalendar) await Store.GetCalendar("holidays");
        updated.IsDayExcluded(christmas).Should().BeTrue();
        updated.IsDayExcluded(christmasEve).Should().BeFalse("the replacement replaced");

        (await Store.DeleteCalendar("holidays")).Should().BeTrue();
        (await Store.GetCalendar("holidays")).Should().BeNull();
    }

    /// <summary>
    /// Whether a calendar is there is a question every store answers the same way, and answers without
    /// materializing the calendar — the ADO store selects a constant instead of the blob, and
    /// <c>RAMJobStore</c> looks the name up instead of cloning what it finds. Only the answer is
    /// observable through the contract, so what this pins is that the cheap path is also the correct
    /// one on every dialect.
    /// </summary>
    [Test]
    public async Task CalendarExistenceIsAnsweredByName()
    {
        AnnualCalendar calendar = new AnnualCalendar();
        calendar.AddExcludedDay(new MonthDay(12, 25));

        (await Store.Exists("holidays")).Should().BeFalse("nothing has been stored under that name yet");

        await Store.AddCalendar("holidays", calendar);

        (await Store.Exists("holidays")).Should().BeTrue();
        (await Store.Exists(MissingCalendarName)).Should().BeFalse();

        (await Store.DeleteCalendar("holidays")).Should().BeTrue();

        (await Store.Exists("holidays")).Should().BeFalse("a deleted calendar stops existing for this member too");
    }

    /// <summary>
    /// Replacing a calendar and asking for its triggers to be updated moves the next fire time of a
    /// trigger the new calendar has just excluded, and leaves the trigger's state alone.
    /// </summary>
    /// <remarks>
    /// The state half is asserted against a fake elsewhere; what only a real store can show is the
    /// other half — that the recomputed fire time was written back and comes out of a fresh read.
    /// The two go together on purpose: a store that recomputed and forgot to persist, and one that
    /// persisted and resumed a paused trigger while doing it, are both wrong in ways the other
    /// assertion would miss.
    /// </remarks>
    [Test]
    public async Task ReplacingACalendarRecomputesWhenTheTriggersThatObserveItFireNext()
    {
        // Midday next June, so nothing here is anywhere near "now" and no misfire logic is in play.
        DateTimeOffset excludedDay = new DateTimeOffset(DateTimeOffset.UtcNow.Year + 1, 6, 15, 12, 0, 0, TimeSpan.Zero);

        // UTC, so that which day the calendar thinks the fire time falls on does not depend on where
        // the test runs. The zone survives storage as the calendar's own time zone id.
        AnnualCalendar open = new AnnualCalendar { TimeZone = TimeZoneInfo.Utc };
        await Store.AddCalendar("business-days", open);

        IJobDetail job = CreateJob("recomputed", JobGroupA);
        IOperableTrigger trigger = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("recomputed", TriggerGroupA)
            .ForJob(job.Key)
            .WithCalendarName("business-days")
            .StartAt(excludedDay)
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromDays(1)).RepeatForever())
            .Build();
        trigger.ComputeFirstFireTimeUtc(open);

        await Store.ScheduleJob(job, trigger);

        // Paused, so that "the state is unchanged" is a claim with something to prove: a resumed
        // trigger and an untouched one are indistinguishable when the trigger was waiting to begin with.
        (await Store.PauseTrigger(trigger.Key)).Should().BeTrue();

        (await Store.GetTrigger(trigger.Key)).NextFireTimeUtc.Should().Be(excludedDay,
            "the calendar excludes nothing yet, so the trigger fires when it was told to");

        AnnualCalendar closed = new AnnualCalendar { TimeZone = TimeZoneInfo.Utc };
        closed.AddExcludedDay(new MonthDay(excludedDay.Month, excludedDay.Day));

        await Store.AddCalendar("business-days", closed, new AddCalendarOptions { Replace = true, UpdateTriggers = true });

        (await Store.GetTrigger(trigger.Key)).NextFireTimeUtc.Should().Be(excludedDay.AddDays(1),
            "the replacement excludes the day the trigger was going to fire on, and asking for the "
            + "triggers to be updated is what moves it on to the next day it may fire");

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "recomputing when a trigger fires next is not a reason to start firing it");
    }

    [Test]
    public async Task ACalendarATriggerReferencesCannotBeDeleted()
    {
        await Store.AddCalendar("in-use", new AnnualCalendar());

        IJobDetail job = CreateJob("job", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("trigger", TriggerGroupA, job.Key, calendarName: "in-use");
        await Store.ScheduleJob(job, trigger);

        Func<Task> deleting = async () => await Store.DeleteCalendar("in-use");
        await deleting.Should().ThrowAsync<JobPersistenceException>(
            "deleting a calendar out from under a trigger would leave the trigger pointing at nothing");

        (await Store.GetCalendar("in-use")).Should().NotBeNull("the refused delete changed nothing");

        (await Store.DeleteTrigger(trigger.Key)).Should().BeTrue();
        (await Store.DeleteCalendar("in-use")).Should().BeTrue("nothing references the calendar any more");
    }

    [Test]
    public async Task CalendarNamesArePagedInNameOrder()
    {
        for (int i = 0; i < 5; i++)
        {
            await Store.AddCalendar($"cal-{i}", new AnnualCalendar());
        }

        PagedResult<string> all = await Store.QueryCalendarNames(new CalendarQuery { IncludeTotalCount = true });
        all.Items.Should().Equal(["cal-0", "cal-1", "cal-2", "cal-3", "cal-4"]);
        all.HasMore.Should().BeFalse();
        all.TotalCount.Should().Be(5);

        PagedResult<string> page = await Store.QueryCalendarNames(new CalendarQuery
        {
            Skip = 1,
            Take = 2,
            IncludeTotalCount = true
        });

        page.Items.Should().Equal(["cal-1", "cal-2"], "a page is a window on the same ordering");
        page.HasMore.Should().BeTrue();
        page.TotalCount.Should().Be(5, "the total ignores paging");

        PagedResult<string> pastEnd = await Store.QueryCalendarNames(new CalendarQuery { Skip = 5, Take = 5 });
        pastEnd.Items.Should().BeEmpty();
        pastEnd.HasMore.Should().BeFalse();
    }

    [Test]
    public async Task CalendarNamesAreFilteredByNameAndStillPaged()
    {
        foreach (string name in new[] { "holiday-easter", "holiday-xmas", "workday", "50%off" })
        {
            await Store.AddCalendar(name, new AnnualCalendar());
        }

        PagedResult<string> exact = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameEquals("workday")
        });
        exact.Items.Should().Equal(["workday"]);

        PagedResult<string> prefixed = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameStartsWith("holiday-"),
            IncludeTotalCount = true
        });
        prefixed.Items.Should().Equal(["holiday-easter", "holiday-xmas"]);
        prefixed.TotalCount.Should().Be(2, "the total counts what the filter selects, not every calendar");

        PagedResult<string> suffixed = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameEndsWith("xmas")
        });
        suffixed.Items.Should().Equal(["holiday-xmas"]);

        PagedResult<string> contained = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameContains("day")
        });
        contained.Items.Should().Equal(["holiday-easter", "holiday-xmas", "workday"],
            "a filtered listing keeps the ordering of an unfiltered one");

        PagedResult<string> filteredPage = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameContains("day"),
            Skip = 1,
            Take = 1,
            IncludeTotalCount = true
        });
        filteredPage.Items.Should().Equal(["holiday-xmas"], "paging windows the filtered set");
        filteredPage.HasMore.Should().BeTrue();
        filteredPage.TotalCount.Should().Be(3);

        PagedResult<string> counted = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameStartsWith("holiday-"),
            Take = 0,
            IncludeTotalCount = true
        });
        counted.Items.Should().BeEmpty("Take = 0 is the count idiom");
        counted.TotalCount.Should().Be(2);

        // The matcher's own text is a literal: '%' is not a wildcard, and the ADO store has to escape
        // it out of the LIKE it builds.
        PagedResult<string> literalWildcard = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameStartsWith("50%")
        });
        literalWildcard.Items.Should().Equal(["50%off"]);

        PagedResult<string> notAPattern = await Store.QueryCalendarNames(new CalendarQuery
        {
            Name = NameMatcher.NameStartsWith("50%o_f")
        });
        notAPattern.Items.Should().BeEmpty("'_' is a literal too, so it does not match the 'f' in '50%off'");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Paged listings
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task JobsArePagedInGroupThenNameOrder()
    {
        List<JobKey> seeded = await SeedForPaging();

        PagedResult<JobHeader> everything = await Store.QueryJobs(new JobQuery { Take = int.MaxValue });
        everything.Items.Select(x => x.Key).Should().Equal(seeded,
            "a listing is ordered by group and then name on every store");
        everything.HasMore.Should().BeFalse();
        everything.TotalCount.Should().BeNull("a total is only computed when it is asked for");
        everything.Items.Should().OnlyContain(x => x.JobTypeName.Contains(nameof(ContractTestJob)),
            "the listing carries the recorded job type name");
        everything.Items.Should().OnlyContain(x => x.Description.StartsWith("job ", StringComparison.Ordinal));

        PagedResult<JobHeader> first = await Store.QueryJobs(new JobQuery { Take = 5, IncludeTotalCount = true });
        first.Items.Select(x => x.Key).Should().Equal(seeded.Take(5));
        first.HasMore.Should().BeTrue();
        first.TotalCount.Should().Be(seeded.Count);

        PagedResult<JobHeader> second = await Store.QueryJobs(new JobQuery { Skip = 5, Take = 5, IncludeTotalCount = true });
        second.Items.Select(x => x.Key).Should().Equal(seeded.Skip(5).Take(5));
        second.HasMore.Should().BeTrue();

        PagedResult<JobHeader> last = await Store.QueryJobs(new JobQuery { Skip = 10, Take = 5 });
        last.Items.Select(x => x.Key).Should().Equal(seeded.Skip(10));
        last.HasMore.Should().BeFalse("nothing follows the last page");

        PagedResult<JobHeader> pastEnd = await Store.QueryJobs(new JobQuery { Skip = seeded.Count, Take = 5, IncludeTotalCount = true });
        pastEnd.Items.Should().BeEmpty();
        pastEnd.HasMore.Should().BeFalse();
        pastEnd.TotalCount.Should().Be(seeded.Count);

        PagedResult<JobHeader> countOnly = await Store.QueryJobs(new JobQuery { Take = 0, IncludeTotalCount = true });
        countOnly.Items.Should().BeEmpty("Take = 0 turns the query into a count");
        countOnly.TotalCount.Should().Be(seeded.Count);

        PagedResult<JobHeader> byGroup = await Store.QueryJobs(new JobQuery
        {
            Group = GroupMatcher<JobKey>.GroupEquals("pg-b"),
            IncludeTotalCount = true
        });
        byGroup.Items.Select(x => x.Key.Group).Should().AllBe("pg-b");
        byGroup.TotalCount.Should().Be(4);

        PagedResult<JobHeader> byPrefix = await Store.QueryJobs(new JobQuery
        {
            Group = GroupMatcher<JobKey>.GroupStartsWith("pg-"),
            IncludeTotalCount = true
        });
        byPrefix.TotalCount.Should().Be(seeded.Count, "every seeded group starts with the prefix");
    }

    [Test]
    public async Task TriggersArePagedInGroupThenNameOrder()
    {
        List<JobKey> seeded = await SeedForPaging();
        List<TriggerKey> expected = seeded.Select(x => new TriggerKey(x.Name, x.Group)).ToList();

        PagedResult<TriggerHeader> everything = await Store.QueryTriggers(new TriggerQuery { Take = int.MaxValue });
        everything.Items.Select(x => x.Key).Should().Equal(expected);
        everything.Items.Should().OnlyContain(x => x.NextFireTimeUtc != null,
            "a scheduled trigger knows when it fires next");

        PagedResult<TriggerHeader> page = await Store.QueryTriggers(new TriggerQuery
        {
            Skip = 4,
            Take = 4,
            IncludeTotalCount = true
        });

        page.Items.Select(x => x.Key).Should().Equal(expected.Skip(4).Take(4));
        page.HasMore.Should().BeTrue();
        page.TotalCount.Should().Be(expected.Count);

        PagedResult<TriggerHeader> countOnly = await Store.QueryTriggers(new TriggerQuery { Take = 0, IncludeTotalCount = true });
        countOnly.Items.Should().BeEmpty();
        countOnly.TotalCount.Should().Be(expected.Count);

        PagedResult<TriggerHeader> forOneJob = await Store.QueryTriggers(new TriggerQuery
        {
            Job = seeded[0],
            IncludeTotalCount = true
        });
        forOneJob.TotalCount.Should().Be(1);
        forOneJob.Items.Should().ContainSingle().Which.JobKey.Should().Be(seeded[0]);

        PagedResult<TriggerHeader> byState = await Store.QueryTriggers(new TriggerQuery
        {
            State = TriggerState.Normal,
            IncludeTotalCount = true
        });
        byState.TotalCount.Should().Be(expected.Count, "nothing has been paused yet");

        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("pg-b"));

        PagedResult<TriggerHeader> pausedOnly = await Store.QueryTriggers(new TriggerQuery
        {
            State = TriggerState.Paused,
            IncludeTotalCount = true
        });
        pausedOnly.TotalCount.Should().Be(4);
        pausedOnly.Items.Select(x => x.Key.Group).Should().AllBe("pg-b");
    }

    /// <summary>
    /// A query that ignores case does so on every store, whatever the collation of its database, and a wildcard of SQL
    /// is still the character it is. What a query that does not ask for it finds is the collation's to say.
    /// </summary>
    [Test]
    public async Task AQueryThatIgnoresCaseFindsAGroupOrANameHoweverItIsWritten()
    {
        IOperableTrigger report = await ScheduleJobWithTrigger("NightlyReport", "Case_Jobs", "Case_Triggers");
        IOperableTrigger export = await ScheduleJobWithTrigger("nightlyexport", "case-jobs", "case-triggers");

        using AssertionScope scope = new();
        await JobsShouldBe(GroupMatcher<JobKey>.GroupContains("CASE"), null, report, export);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupStartsWith("cASE"), null, report, export);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupEndsWith("JOBS"), null, report, export);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupEquals("CASE_JOBS"), null, report);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupContains("E_J"), null, report);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupContains("CASE%"), null);
        await JobsShouldBe(null, NameMatcher<JobKey>.NameContains("LYREP"), report);
        await JobsShouldBe(GroupMatcher<JobKey>.GroupContains("CASE"), NameMatcher<JobKey>.NameEquals("NIGHTLYEXPORT"), export);

        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupContains("CASE"), null, report, export);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupStartsWith("cASE"), null, report, export);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupEndsWith("TRIGGERS"), null, report, export);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupEquals("CASE_TRIGGERS"), null, report);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupContains("E_T"), null, report);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupContains("CASE%"), null);
        await TriggersShouldBe(null, NameMatcher<TriggerKey>.NameContains("LYREP"), report);
        await TriggersShouldBe(GroupMatcher<TriggerKey>.GroupContains("CASE"), NameMatcher<TriggerKey>.NameEquals("NIGHTLYEXPORT"), export);

        async Task JobsShouldBe(GroupMatcher<JobKey> group, NameMatcher<JobKey> name, params IOperableTrigger[] expected)
        {
            PagedResult<JobHeader> found = await Store.QueryJobs(new JobQuery { Group = group, Name = name, IgnoreCase = true, IncludeTotalCount = true });
            found.Items.Select(x => x.Key).Should().BeEquivalentTo(expected.Select(x => x.JobKey), $"jobs of {group} named {name}");
            found.TotalCount.Should().Be(expected.Length);
        }

        async Task TriggersShouldBe(GroupMatcher<TriggerKey> group, NameMatcher<TriggerKey> name, params IOperableTrigger[] expected)
        {
            PagedResult<TriggerHeader> found = await Store.QueryTriggers(new TriggerQuery { Group = group, Name = name, IgnoreCase = true, IncludeTotalCount = true });
            found.Items.Select(x => x.Key).Should().BeEquivalentTo(expected.Select(x => x.Key), $"triggers of {group} named {name}");
            found.TotalCount.Should().Be(expected.Length);
        }
    }

    [Test]
    public async Task JobGroupsArePagedInNameOrder()
    {
        await SeedForPaging();

        PagedResult<JobGroup> all = await Store.QueryJobGroups(new JobGroupQuery { IncludeTotalCount = true });
        all.Items.Select(x => x.Name).Should().Equal(["pg-a", "pg-b", "pg-c"]);
        all.HasMore.Should().BeFalse();
        all.TotalCount.Should().Be(3);

        PagedResult<JobGroup> page = await Store.QueryJobGroups(new JobGroupQuery { Skip = 1, Take = 1, IncludeTotalCount = true });
        page.Items.Select(x => x.Name).Should().Equal(["pg-b"]);
        page.HasMore.Should().BeTrue();
        page.TotalCount.Should().Be(3);

        PagedResult<JobGroup> named = await Store.QueryJobGroups(new JobGroupQuery { Name = NameMatcher.NameEquals("pg-c") });
        named.Items.Select(x => x.Name).Should().Equal(["pg-c"],
            "an equality matcher selects the one group it names");

        PagedResult<JobGroup> prefixed = await Store.QueryJobGroups(new JobGroupQuery { Name = NameMatcher.NameStartsWith("pg-") });
        prefixed.Items.Select(x => x.Name).Should().Equal(["pg-a", "pg-b", "pg-c"],
            "a group listing filters by pattern like every other name filter, not by exact name alone");

        PagedResult<JobGroup> unknown = await Store.QueryJobGroups(new JobGroupQuery { Name = NameMatcher.NameEquals("nope") });
        unknown.Items.Should().BeEmpty();
    }

    [Test]
    public async Task TriggerGroupsArePagedInNameOrder()
    {
        await SeedForPaging();

        PagedResult<TriggerGroup> all = await Store.QueryTriggerGroups(new TriggerGroupQuery { IncludeTotalCount = true });
        all.Items.Select(x => x.Name).Should().Equal(["pg-a", "pg-b", "pg-c"]);
        all.Items.Should().OnlyContain(x => !x.Paused);
        all.TotalCount.Should().Be(3);

        PagedResult<TriggerGroup> page = await Store.QueryTriggerGroups(new TriggerGroupQuery { Skip = 2, Take = 5, IncludeTotalCount = true });
        page.Items.Select(x => x.Name).Should().Equal(["pg-c"]);
        page.HasMore.Should().BeFalse();
        page.TotalCount.Should().Be(3);

        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("pg-b"));

        PagedResult<TriggerGroup> paused = await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = true, IncludeTotalCount = true });
        paused.Items.Select(x => x.Name).Should().Equal(["pg-b"]);
        paused.TotalCount.Should().Be(1);

        PagedResult<TriggerGroup> unpaused = await Store.QueryTriggerGroups(new TriggerGroupQuery { Paused = false, IncludeTotalCount = true });
        unpaused.Items.Select(x => x.Name).Should().Equal(["pg-a", "pg-c"]);
        unpaused.TotalCount.Should().Be(2);

        PagedResult<TriggerGroup> named = await Store.QueryTriggerGroups(new TriggerGroupQuery { Name = NameMatcher.NameEquals("pg-b") });
        named.Items.Should().ContainSingle().Which.Paused.Should().BeTrue(
            "a group listing carries the group's paused state");

        PagedResult<TriggerGroup> suffixed = await Store.QueryTriggerGroups(new TriggerGroupQuery { Name = NameMatcher.NameEndsWith("-c") });
        suffixed.Items.Select(x => x.Name).Should().Equal(["pg-c"],
            "a trigger group listing filters by pattern too, and the paused listing is not the only one that does");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Entities that are not there
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// One store member that answers <see cref="bool" />, and the call that asks it about an entity
    /// the store does not have.
    /// </summary>
    public sealed record MissingEntityCase(string Member, Func<IJobStore, ValueTask<bool>> Invoke)
    {
        public override string ToString() => Member;
    }

    public static IEnumerable<MissingEntityCase> MissingEntityCases()
    {
        yield return new MissingEntityCase(nameof(IJobStore.DeleteJob), store => store.DeleteJob(MissingJobKey));
        yield return new MissingEntityCase(nameof(IJobStore.DeleteTrigger), store => store.DeleteTrigger(MissingTriggerKey));
        yield return new MissingEntityCase(nameof(IJobStore.ReplaceTrigger), store => store.ReplaceTrigger(
            MissingTriggerKey,
            CreateTrigger("replacement", TriggerGroupA, AnchorJobKey)));
        yield return new MissingEntityCase(nameof(IJobStore.ReplaceTriggerWith), store => store.ReplaceTriggerWith(
            MissingTriggerKey,
            CreateTrigger("replacement", TriggerGroupA, AnchorJobKey),
            new RescheduleJobOptions { KeepPause = true, PauseReason = "does not matter" }));
        yield return new MissingEntityCase(nameof(IJobStore.UpdateTriggerDetails), store => store.UpdateTriggerDetails(
            MissingTriggerKey,
            new TriggerDetailsUpdate().WithDescription("does not matter")));
        yield return new MissingEntityCase($"{nameof(IJobStore.Exists)}(JobKey)", store => store.Exists(MissingJobKey));
        yield return new MissingEntityCase($"{nameof(IJobStore.Exists)}(TriggerKey)", store => store.Exists(MissingTriggerKey));
        yield return new MissingEntityCase(nameof(IJobStore.DeleteCalendar), store => store.DeleteCalendar(MissingCalendarName));
        yield return new MissingEntityCase(nameof(IJobStore.ResetTriggerFromErrorState), store => store.ResetTriggerFromErrorState(MissingTriggerKey));
        yield return new MissingEntityCase(nameof(IJobStore.PauseTrigger), store => store.PauseTrigger(MissingTriggerKey));
        yield return new MissingEntityCase(nameof(IJobStore.PauseJob), store => store.PauseJob(MissingJobKey));
        yield return new MissingEntityCase(nameof(IJobStore.ResumeTrigger), store => store.ResumeTrigger(MissingTriggerKey));
        yield return new MissingEntityCase(nameof(IJobStore.ResumeJob), store => store.ResumeJob(MissingJobKey));
        yield return new MissingEntityCase(nameof(IJobStore.PauseTriggerWith), store => store.PauseTriggerWith(MissingTriggerKey, Maintenance));
        yield return new MissingEntityCase(nameof(IJobStore.PauseJobWith), store => store.PauseJobWith(MissingJobKey, Maintenance));

        // A firing that is not executing anywhere has no row to carry the request (#4071).
        yield return new MissingEntityCase(nameof(IJobStore.RequestInterrupt), store => store.RequestInterrupt("missing-fire-instance"));
    }

    /// <summary>
    /// Guards the table itself: a member that starts answering <see cref="bool" /> without a row here
    /// would otherwise go untested on both stores.
    /// </summary>
    [Test]
    public void EveryBooleanMemberHasAMissingEntityCase()
    {
        List<string> members = typeof(IJobStore).GetMethods()
            .Where(x => x.ReturnType == typeof(ValueTask<bool>))
            .Select(x => x.Name)
            .Distinct()
            .ToList();

        List<string> covered = MissingEntityCases()
            .Select(x => x.Member.Split('(')[0])
            .Distinct()
            .ToList();

        covered.Should().BeEquivalentTo(members,
            "the matrix is only a matrix while it covers every store member that answers true or false");
    }

    [TestCaseSource(nameof(MissingEntityCases))]
    public async Task MutatingMembersAnswerFalseForAnEntityThatIsNotThere(MissingEntityCase testCase)
    {
        await SeedAnchor();

        bool result = await testCase.Invoke(Store);

        result.Should().BeFalse(
            "{0} was asked about an entity the store does not have, which is an answer rather than an error",
            testCase.Member);
    }

    [Test]
    public async Task ReadsAnswerNothingForAnEntityThatIsNotThere()
    {
        await SeedAnchor();

        (await Store.GetJob(MissingJobKey)).Should().BeNull();
        (await Store.GetTrigger(MissingTriggerKey)).Should().BeNull();
        (await Store.GetCalendar(MissingCalendarName)).Should().BeNull();
        (await Store.GetTriggerState(MissingTriggerKey)).Should().Be(TriggerState.None,
            "a trigger the store does not have is in no state at all");
        (await Store.GetTriggersForJob(MissingJobKey)).Should().BeEmpty();
        (await Store.GetJobs([MissingJobKey])).Should().BeEmpty();
        (await Store.GetTriggers([MissingTriggerKey])).Should().BeEmpty();
    }

    [Test]
    public async Task DeletingNothingIsVacuouslySuccessful()
    {
        await SeedAnchor();

        (await Store.DeleteJobs([])).Should().BeEmpty("nothing was asked for, so nothing was deleted");
        (await Store.DeleteTriggers([])).Should().BeEmpty();

        (await Store.Exists(AnchorJobKey)).Should().BeTrue("an empty batch deletes nothing");
    }

    [Test]
    public async Task GroupMembersAnswerNothingForAMatcherThatMatchesNothing()
    {
        await SeedAnchor();

        (await Store.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("no-such-group"))).Should().BeEmpty(
            "nothing matched, so nothing was resumed");
        (await Store.ResumeJobGroups(GroupMatcher<JobKey>.GroupEquals("no-such-group"))).Should().BeEmpty();

        // A prefix matcher rather than an equality one: pausing a group by exact name is how a caller
        // pauses a group before it exists, so that call deliberately does report a group.
        (await Store.PauseJobGroups(GroupMatcher<JobKey>.GroupStartsWith("no-such-prefix"))).Should().BeEmpty();
        (await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupStartsWith("no-such-prefix"))).Should().BeEmpty();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Fire instances
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AFiringIsListedWithEverythingTheStoreKnowsAboutIt()
    {
        IOperableTrigger trigger = await GivenAFiringInFlight("listed", executionGroup: "reports");

        PagedResult<FireInstance> page = await Store.QueryFireInstances(new FireInstanceQuery());

        FireInstance firing = page.Items.Should().ContainSingle().Subject;
        using (new AssertionScope())
        {
            firing.FireInstanceId.Should().Be(trigger.FireInstanceId);
            firing.TriggerKey.Should().Be(trigger.Key);
            firing.JobKey.Should().Be(trigger.JobKey, "an execution that has started knows its job");
            firing.State.Should().Be(FireInstanceState.Executing);
            firing.SchedulerInstanceId.Should().Be(StoreInstanceId,
                "the firing is owned by the node whose identity the store was initialized with");
            firing.ExecutionGroup.Should().Be("reports",
                "the execution group is recorded with the firing, not looked up from the trigger afterwards");
            firing.FireTimeUtc.Should().NotBe(default(DateTimeOffset));
            page.HasMore.Should().BeFalse();
        }
    }

    [Test]
    public async Task ConcurrentFiringsOfOneTriggerAreListedSeparately()
    {
        // The point of a fire instance: a trigger whose job allows concurrent execution can have several
        // executions in flight, and a listing that keyed on the trigger would collapse them into one.
        IOperableTrigger first = await GivenAFiringInFlight("multiple");
        IOperableTrigger second = await FireAgain(first);

        PagedResult<FireInstance> page = await Store.QueryFireInstances(new FireInstanceQuery());

        using (new AssertionScope())
        {
            first.FireInstanceId.Should().NotBe(second.FireInstanceId, "each firing is its own");
            page.Items.Should().HaveCount(2, "two executions of the same trigger are two firings");
            page.Items.Select(x => x.FireInstanceId).Should().BeEquivalentTo([first.FireInstanceId, second.FireInstanceId]);
            page.Items.Select(x => x.TriggerKey).Should().AllBeEquivalentTo(first.Key);
        }

        // ...and completing one of them leaves the other running.
        await Store.TriggeredJobComplete(first, await Store.GetJob(first.JobKey), SchedulerInstruction.NoInstruction);

        (await Store.QueryFireInstances(new FireInstanceQuery())).Items
            .Should().ContainSingle().Which.FireInstanceId.Should().Be(second.FireInstanceId);
    }

    [Test]
    public async Task AReservedFiringIsListedOnlyWhenItIsAskedFor()
    {
        IOperableTrigger acquired = await GivenAnAcquiredTrigger("reserved");

        using (new AssertionScope())
        {
            (await Store.QueryFireInstances(new FireInstanceQuery())).Items.Should().BeEmpty(
                "the default listing is what is running, and nothing has started");

            FireInstance reserved = (await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Acquired }))
                .Items.Should().ContainSingle().Subject;
            reserved.FireInstanceId.Should().Be(acquired.FireInstanceId);
            reserved.TriggerKey.Should().Be(acquired.Key);
            reserved.State.Should().Be(FireInstanceState.Acquired);
            reserved.JobKey.Should().BeNull("a reservation is written before the job is loaded");
            reserved.SchedulerInstanceId.Should().Be(StoreInstanceId);

            (await Store.QueryFireInstances(new FireInstanceQuery { State = null })).Items
                .Should().ContainSingle("a null state filter is every state");
        }

        // Once it fires the same firing moves state rather than becoming a second one.
        await Store.TriggersFired([acquired]);

        using (new AssertionScope())
        {
            (await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Acquired })).Items
                .Should().BeEmpty("a firing that started is no longer merely reserved");
            (await Store.QueryFireInstances(new FireInstanceQuery())).Items
                .Should().ContainSingle().Which.FireInstanceId.Should().Be(acquired.FireInstanceId);
        }
    }

    /// <summary>
    /// The mirror of the case above: giving a reservation back leaves the trigger where it was found
    /// and the reservation gone.
    /// </summary>
    /// <remarks>
    /// <see cref="IJobStore.ReleaseAcquiredTrigger" /> is what the scheduler calls when it acquired a
    /// trigger and then decided not to fire it — a batch it could not staff, a shutdown between
    /// acquisition and firing. It is not <see cref="IJobStore.TriggeredJobComplete" />, and the
    /// difference is an architecture invariant: this one undoes a reservation, and after
    /// <c>TriggersFired</c> it is the wrong call because it does not unblock the siblings a
    /// non-concurrent job's firing blocked. The ADO store spells the undo out as three statements
    /// (<c>ACQUIRED</c> → <c>WAITING</c>, <c>BLOCKED</c> → <c>WAITING</c>, and the fired-trigger row
    /// deleted); the in-memory store drops it from a set. Both have to arrive here.
    /// </remarks>
    [Test]
    public async Task ReleasingAnAcquiredTriggerPutsItBackAndDropsTheReservation()
    {
        IOperableTrigger acquired = await GivenAnAcquiredTrigger("released");

        await Store.ReleaseAcquiredTrigger(acquired);

        using (new AssertionScope())
        {
            (await Store.GetTriggerState(acquired.Key)).Should().Be(TriggerState.Normal,
                "a reservation that was given back leaves the trigger waiting to fire, or the trigger is "
                + "stranded in a state no later acquisition looks at");

            (await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Acquired })).Items
                .Should().BeEmpty(
                    "and the reservation itself is gone — a fired-trigger row left behind is what cluster "
                    + "recovery later reads as a firing that a node died in the middle of");
            (await Store.QueryFireInstances(new FireInstanceQuery { State = null })).Items.Should().BeEmpty(
                "in no state at all, not merely out of the acquired listing");
        }

        // And the trigger is offered again, which is the whole point of putting it back.
        List<IOperableTrigger> reacquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        reacquired.Select(x => x.Key).Should().Equal([acquired.Key],
            "a released trigger is available to the next acquisition, on this node or another");
    }

    [Test]
    public async Task FiringsPageInAStableOrderWithTheFireInstanceIdAsTheTiebreaker()
    {
        // Two firings of one trigger and one of another: group and name alone cannot order the first
        // two, so a page boundary between them is exactly where an unstable order shows up.
        IOperableTrigger first = await GivenAFiringInFlight("paged-a");
        await FireAgain(first);
        await GivenAFiringInFlight("paged-b");

        PagedResult<FireInstance> all = await Store.QueryFireInstances(new FireInstanceQuery { IncludeTotalCount = true });
        all.Items.Should().HaveCount(3);
        all.TotalCount.Should().Be(3);

        List<string> paged = [];
        for (int skip = 0; skip < 3; skip++)
        {
            PagedResult<FireInstance> page = await Store.QueryFireInstances(new FireInstanceQuery { Skip = skip, Take = 1 });
            page.Items.Should().ContainSingle();
            page.HasMore.Should().Be(skip < 2, "the last page is the one with nothing after it");
            paged.Add(page.Items[0].FireInstanceId);
        }

        paged.Should().Equal(all.Items.Select(x => x.FireInstanceId),
            "paging one at a time has to walk the same order, with no firing seen twice and none missed");

        PagedResult<FireInstance> counted = await Store.QueryFireInstances(new FireInstanceQuery { Take = 0, IncludeTotalCount = true });
        counted.Items.Should().BeEmpty("the count idiom reads no page");
        counted.TotalCount.Should().Be(3);
    }

    [Test]
    public async Task FiringsFilterByTriggerJobAndOwningNode()
    {
        IOperableTrigger wanted = await GivenAFiringInFlight("wanted");
        await GivenAFiringInFlight("other");

        using (new AssertionScope())
        {
            (await Store.QueryFireInstances(new FireInstanceQuery { TriggerName = NameMatcher<TriggerKey>.NameEquals(wanted.Key.Name) }))
                .Items.Should().ContainSingle().Which.TriggerKey.Should().Be(wanted.Key);

            (await Store.QueryFireInstances(new FireInstanceQuery { TriggerGroup = GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA) }))
                .Items.Should().HaveCount(2, "both firings are in that trigger group");

            (await Store.QueryFireInstances(new FireInstanceQuery { TriggerGroup = GroupMatcher<TriggerKey>.GroupEquals(OtherGroup) }))
                .Items.Should().BeEmpty();

            (await Store.QueryFireInstances(new FireInstanceQuery { Job = wanted.JobKey }))
                .Items.Should().ContainSingle().Which.JobKey.Should().Be(wanted.JobKey);

            (await Store.QueryFireInstances(new FireInstanceQuery { SchedulerInstanceId = StoreInstanceId }))
                .Items.Should().HaveCount(2, "both firings are owned by this node");

            (await Store.QueryFireInstances(new FireInstanceQuery { SchedulerInstanceId = "some-other-node" }))
                .Items.Should().BeEmpty("a firing owned by this node must not answer for another one");
        }
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Cluster nodes
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Neither store under this fixture is clustered — the in-memory store cannot be and SQLite is
    /// refused as a clustered store — so both have to answer the same way: with the one node they are.
    /// </summary>
    [Test]
    public async Task AStoreThatKeepsNoClusterStateListsItselfAsTheOnlyNode()
    {
        List<ClusterNode> nodes = await Store.QueryClusterNodes();

        using (new AssertionScope())
        {
            ClusterNode node = nodes.Should().ContainSingle(
                "a store with no cluster state has exactly one node to report, and it is the one answering").Subject;

            node.InstanceId.Should().Be(StoreInstanceId,
                "the node is named by the instance id the store was initialized with, the same value a "
                + "firing it owns is stamped with");
            node.IsCurrentNode.Should().BeTrue();
            node.State.Should().Be(ClusterNodeState.Alive,
                "the node answering the question is by definition running");
            node.LastCheckInUtc.Should().BeNull(
                "a store that keeps no check-in history reports its absence rather than inventing a time");
            node.CheckInInterval.Should().BeNull(
                "there is no check-in interval where there are no check-ins");
        }
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Execution limits
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ATriggerGroupIsNotAnExecutionGroupUnlessTheLimitsSayItIs()
    {
        await GivenTwoDueTriggersInOneGroup();

        ExecutionLimits plain = ExecutionLimitsBuilder.Create().ForGroup(TriggerGroupA, 1).Build();

        (await AcquireWith(plain)).Should().HaveCount(2,
            "neither trigger carries an execution group, so a limit on a group of that name catches nothing");
    }

    [Test]
    public async Task WithTheOptionOnAGroupPartitionedScheduleIsCappedByItsTriggerGroup()
    {
        await GivenTwoDueTriggersInOneGroup();

        ExecutionLimits derived = ExecutionLimitsBuilder.Create()
            .ForGroup(TriggerGroupA, 1)
            .UseTriggerGroupWhenUnset()
            .Build();

        List<IOperableTrigger> acquired = await AcquireWith(derived);

        acquired.Should().ContainSingle("the trigger group stands in for the execution group the triggers do not carry");
        acquired[0].ExecutionGroup.Should().BeNull(
            "the derivation is evaluated, never stored: what the trigger carries is unchanged");
    }

    [Test]
    public async Task AnExplicitExecutionGroupStillWinsOverTheDerivedOne()
    {
        IJobDetail job = CreateJob("explicit", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("explicit", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5), executionGroup: "cpu");
        await Store.ScheduleJob(job, trigger);

        ExecutionLimits limits = ExecutionLimitsBuilder.Create()
            .ForGroup(TriggerGroupA, 0)
            .ForGroup("cpu", 1)
            .UseTriggerGroupWhenUnset()
            .Build();

        (await AcquireWith(limits)).Should().ContainSingle(
            "the trigger names its execution group, so the group it is in does not decide for it")
            .Which.Key.Should().Be(trigger.Key);
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Cluster-scoped execution limits
    //
    // A cluster-scoped limit is counted against what the store itself holds in flight, not against
    // anything the caller remembers, so these assertions are about the store's own ledger: the
    // reservations and executions it is already holding when acquisition asks it for more. Both stores
    // answer them - the in-memory store's cluster is one process, which makes a cluster-scoped limit
    // and a node-scoped one the same number there, not a feature it declines.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AClusterScopedLimitCountsTheReservationsTheStoreAlreadyHolds()
    {
        await GivenAnAcquiredTrigger("held", executionGroup: "tenant");
        await GivenDueTriggers("tenant", "candidate-one");

        ExecutionLimits limits = ExecutionLimitsBuilder.Create()
            .ForGroup("tenant", 1, ExecutionLimitScope.Cluster)
            .Build();

        (await AcquireWith(limits)).Should().BeEmpty(
            "the reservation the store is already holding is the group's one cluster-wide slot, whoever took it");
    }

    [Test]
    public async Task AClusterScopedLimitCountsAFiringThatHasAlreadyStarted()
    {
        await GivenAFiringInFlight("running", executionGroup: "tenant");
        await GivenDueTriggers("tenant", "candidate-one");

        ExecutionLimits limits = ExecutionLimitsBuilder.Create()
            .ForGroup("tenant", 1, ExecutionLimitScope.Cluster)
            .Build();

        (await AcquireWith(limits)).Should().BeEmpty(
            "a reservation that has turned into a running execution holds the same slot it always did");
    }

    [Test]
    public async Task ANodeScopedLimitDoesNotCountWhatTheStoreHoldsInFlight()
    {
        await GivenAnAcquiredTrigger("held", executionGroup: "tenant");
        await GivenDueTriggers("tenant", "candidate-one");

        ExecutionLimits limits = ExecutionLimitsBuilder.Create().ForGroup("tenant", 1).Build();

        (await AcquireWith(limits)).Should().ContainSingle(
            "a node-scoped limit is what the caller has left to spend, and the caller said one - subtracting this node's own in-flight work from it is the scheduler thread's job, not the store's, and doing it in both places would halve the limit");
    }

    [Test]
    public async Task AClusterScopedLimitGoesOnCountingDownWithinOneBatch()
    {
        await GivenAnAcquiredTrigger("held", executionGroup: "tenant");
        await GivenDueTriggers("tenant", "candidate-one", "candidate-two");

        ExecutionLimits limits = ExecutionLimitsBuilder.Create()
            .ForGroup("tenant", 2, ExecutionLimitScope.Cluster)
            .Build();

        (await AcquireWith(limits)).Should().ContainSingle(
            "one of the two cluster slots is spoken for, so the batch may take exactly one more - a cluster baseline that did not also count down would let the batch take both");
    }

    [Test]
    public async Task AClusterScopedLimitLeavesAnotherGroupAlone()
    {
        await GivenAnAcquiredTrigger("held", executionGroup: "tenant");
        await GivenDueTriggers("other-tenant", "candidate-one");

        ExecutionLimits limits = ExecutionLimitsBuilder.Create()
            .ForGroup("tenant", 1, ExecutionLimitScope.Cluster)
            .Build();

        (await AcquireWith(limits)).Should().ContainSingle(
            "the ceiling is per execution group, so work in one group is not charged to another");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Non-concurrent jobs
    //
    // A job disallows concurrent execution through the attribute on its type or through its
    // builder, and the store records the answer either way. Acquisition has to read that record:
    // asking the type let a job flagged by its builder into one batch twice on the ADO.NET store.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AJobFlaggedNonConcurrentByItsBuilderIsAcquiredOncePerBatch()
    {
        IJobDetail job = JobBuilder.Create<ContractTestJob>()
            .WithIdentity("flagged-by-builder", JobGroupA)
            .DisallowConcurrentExecution()
            .StoreDurably()
            .Build();
        await Store.AddJob(job);

        foreach (string name in (string[]) ["first", "second"])
        {
            await Store.AddTrigger(CreateTrigger(name, TriggerGroupA, job.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5)));
        }

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            // Wide enough that the batch does not close on the first trigger's fire time.
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().ContainSingle(
            "the job must not run twice at once, and ContractTestJob carries no attribute to say so - the stored "
            + "flag is the only place that answer lives");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Job type exclusions
    //
    // The ADO.NET store keeps these out of the acquisition result set with a NOT IN clause and the
    // in-memory store compares the name it holds, so the two arrive at the same answer by different
    // routes. That is exactly why the assertion belongs here: a store that grew the property and
    // ignored it would look identical from the outside until a node ran work it was told to leave
    // alone.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AcquisitionSkipsATriggerWhoseJobTypeIsExcluded()
    {
        await GivenTwoDueTriggersOfDifferentJobTypes();

        List<IOperableTrigger> acquired = await AcquireExcluding(typeof(OtherContractTestJob));

        acquired.Should().ContainSingle(x => x.Key.Name == "included",
            "the excluded job type's trigger is due and would otherwise be acquired, so only the exclusion can account for its absence");
    }

    [Test]
    public async Task AnExcludedTriggerIsAcquirableAgainOnceTheExclusionIsLifted()
    {
        await GivenTwoDueTriggersOfDifferentJobTypes();

        await AcquireExcluding(typeof(OtherContractTestJob));

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().Contain(x => x.Key.Name == "excluded",
            "an exclusion declines a trigger for one attempt, it does not retire it - the next request may carry a different set");
    }

    /// <summary>
    /// Schedules two due triggers whose jobs are of different types, named for what the exclusion
    /// tests do to each.
    /// </summary>
    private async Task GivenTwoDueTriggersOfDifferentJobTypes()
    {
        IJobDetail included = CreateJob("included", JobGroupA);
        await Store.ScheduleJob(included, CreateTrigger("included", TriggerGroupA, included.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5)));

        IJobDetail excluded = JobBuilder.Create<OtherContractTestJob>()
            .WithIdentity("excluded", JobGroupA)
            .Build();
        await Store.ScheduleJob(excluded, CreateTrigger("excluded", TriggerGroupA, excluded.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5)));
    }

    /// <summary>
    /// Acquires with the given job types excluded, naming them the way the store persists them.
    /// </summary>
    private ValueTask<List<IOperableTrigger>> AcquireExcluding(params Type[] jobTypes)
    {
        return Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1),
            ExcludedJobTypeNames = jobTypes.Select(x => new JobType(x).FullName).ToArray()
        });
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Execution group routing (#4069)
    //
    // The ADO.NET store keeps the rows out of the acquisition result with a clause on EXECUTION_GROUP
    // and the in-memory store compares the group it holds, so the two arrive at the same answer by
    // different routes - and a store that grew the two properties and ignored them would run a group the
    // deployment gave to other nodes.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AcquisitionWithAServeListTakesOnlyTheGroupsItNames()
    {
        await GivenDueTriggers("reports", "routed-reports");
        await GivenDueTriggers("gpu", "routed-gpu");
        await GivenDueTriggers(null, "routed-plain");

        List<IOperableTrigger> acquired = await AcquireRouted(served: [ExecutionGroupScope.Named("reports")]);

        acquired.Select(x => x.Key.Name).Should().Equal(["routed-reports"],
            "a serve-list that names neither gpu nor the ungrouped bucket serves neither");
    }

    [Test]
    public async Task AcquisitionWithAServeListNamingTheBucketTakesUngroupedTriggersToo()
    {
        await GivenDueTriggers("gpu", "routed-gpu");
        await GivenDueTriggers(null, "routed-plain");

        List<IOperableTrigger> acquired = await AcquireRouted(served: [ExecutionGroupScope.Default]);

        acquired.Select(x => x.Key.Name).Should().Equal(["routed-plain"],
            "ExecutionGroupScope.Default is the bucket for triggers that carry no group, which on the database is EXECUTION_GROUP IS NULL");
    }

    [Test]
    public async Task AcquisitionWithARefuseListServesUngroupedTriggersUnlessItNamesTheBucket()
    {
        await GivenDueTriggers("gpu", "routed-gpu");
        await GivenDueTriggers("reports", "routed-reports");
        await GivenDueTriggers(null, "routed-plain");

        List<IOperableTrigger> withoutBucket = await AcquireRouted(refused: [ExecutionGroupScope.Named("gpu")]);

        withoutBucket.Select(x => x.Key.Name).Should().BeEquivalentTo(["routed-reports", "routed-plain"],
            "NULL NOT IN (...) is unknown, so the refuse clause has to say IS NULL OR ... or every ungrouped row would be dropped");

        foreach (IOperableTrigger trigger in withoutBucket)
        {
            await Store.ReleaseAcquiredTrigger(trigger);
        }

        List<IOperableTrigger> withBucket = await AcquireRouted(refused: [ExecutionGroupScope.Named("gpu"), ExecutionGroupScope.Default]);

        withBucket.Select(x => x.Key.Name).Should().Equal(["routed-reports"],
            "a refuse-list that names the bucket refuses the ungrouped triggers as well");
    }

    [Test]
    public async Task ADeclinedTriggerIsAcquiredByALaterRequestThatServesIt()
    {
        await GivenDueTriggers("gpu", "routed-gpu");

        (await AcquireRouted(served: [ExecutionGroupScope.Named("reports")])).Should().BeEmpty("declined for this request");

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().ContainSingle(x => x.Key.Name == "routed-gpu",
            "routing declines a trigger for one attempt, it does not retire it - a node that serves the group takes it");
    }

    /// <summary>
    /// Acquires with a routing filter, naming the groups the way the scheduler thread would.
    /// </summary>
    private ValueTask<List<IOperableTrigger>> AcquireRouted(
        IReadOnlyCollection<ExecutionGroupScope> served = null,
        IReadOnlyCollection<ExecutionGroupScope> refused = null)
    {
        return Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1),
            ServedExecutionGroups = served,
            RefusedExecutionGroups = refused
        });
    }

    /// <summary>
    /// Schedules one due trigger per name, all in the same execution group.
    /// </summary>
    private async Task GivenDueTriggers(string executionGroup, params string[] names)
    {
        foreach (string name in names)
        {
            IJobDetail job = CreateJob(name, JobGroupA);
            await Store.ScheduleJob(job, CreateTrigger(name, TriggerGroupA, job.Key,
                startAt: DateTimeOffset.UtcNow.AddSeconds(5), executionGroup: executionGroup));
        }
    }

    private async Task GivenTwoDueTriggersInOneGroup()
    {
        // Two jobs rather than one, so that DisallowConcurrentExecution is not what limits the batch.
        foreach (string name in (string[]) ["partitioned-one", "partitioned-two"])
        {
            IJobDetail job = CreateJob(name, JobGroupA);
            await Store.ScheduleJob(job, CreateTrigger(name, TriggerGroupA, job.Key,
                startAt: DateTimeOffset.UtcNow.AddSeconds(5)));
        }
    }

    private ValueTask<List<IOperableTrigger>> AcquireWith(ExecutionLimits limits)
    {
        return Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            // Wide enough that the batch does not close on the first trigger's fire time: two triggers
            // scheduled milliseconds apart have to be in the same batch for a limit to be what excludes
            // one of them.
            TimeWindow = TimeSpan.FromMinutes(1),
            ExecutionLimits = limits
        });
    }

    /// <summary>
    /// Acquires a trigger due right away and hands the acquired copy back, without firing it.
    /// </summary>
    private async Task<IOperableTrigger> GivenAnAcquiredTrigger(string name, string executionGroup = null)
    {
        IJobDetail job = CreateJob(name, JobGroupA);
        IOperableTrigger trigger = CreateTrigger(name, TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5), executionGroup: executionGroup);
        await Store.ScheduleJob(job, trigger);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        return acquired.Should().ContainSingle(x => x.Key.Equals(trigger.Key),
            "the trigger due next is the one under test").Subject;
    }

    /// <summary>
    /// Acquires and fires a trigger, leaving the execution in flight for the test to observe.
    /// </summary>
    private async Task<IOperableTrigger> GivenAFiringInFlight(string name, string executionGroup = null)
    {
        IOperableTrigger acquired = await GivenAnAcquiredTrigger(name, executionGroup);

        List<TriggerFiredResult> fired = await Store.TriggersFired([acquired]);
        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull(
            "the firing has to be committed before it can be listed");

        return acquired;
    }

    /// <summary>
    /// Fires the same trigger a second time while the first execution is still in flight, by reaching
    /// far enough ahead to acquire its next scheduled fire.
    /// </summary>
    private async Task<IOperableTrigger> FireAgain(IOperableTrigger trigger)
    {
        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddHours(2),
            MaxCount = 1
        });

        IOperableTrigger again = acquired.Should().ContainSingle(x => x.Key.Equals(trigger.Key)).Subject;
        await Store.TriggersFired([again]);
        return again;
    }

    /// <summary>
    /// The instance id this fixture's store was initialized with, which is what every
    /// <see cref="FireInstance.SchedulerInstanceId" /> it reports has to say.
    /// </summary>
    protected abstract string StoreInstanceId { get; }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Firing what is due as it is acquired (#3864)
    //
    // The scheduler acquires with AcquireNextTriggersAndFireDue. A store with its own answer fires the
    // triggers already due in the same operation; one without answers through the interface's default,
    // which fires nothing and leaves everything to the scheduler. A trigger fired either way looks the
    // same afterwards, and so does one left pending.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AcquiringAndFiringFiresWhatIsDueAndReservesWhatIsNot()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (string name in (string[]) ["due-one", "due-two"])
        {
            IJobDetail job = CreateJob(name, JobGroupA);
            await Store.ScheduleJob(job, CreateTrigger(name, TriggerGroupA, job.Key, startAt: now));
        }

        IJobDetail laterJob = CreateJob("later", JobGroupA);
        await Store.ScheduleJob(laterJob, CreateTrigger("later", TriggerGroupA, laterJob.Key, startAt: now.AddSeconds(30)));

        TriggerAcquisitionResult round = await Store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = now.AddMinutes(1),
            MaxCount = 5,
            // Wide enough that the trigger due in thirty seconds is in the batch.
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        round.Due.Select(x => x.Key.Name).Should().BeEquivalentTo(["due-one", "due-two"], "both are due, and every store Quartz ships fires what is due as it acquires it");
        round.Fired.Should().HaveCount(2).And.OnlyContain(x => x.TriggerFiredBundle != null);
        round.Fired.Select(x => x.TriggerFiredBundle!.Trigger.Key).Should().Equal(round.Due.Select(x => x.Key), "each result belongs to the due trigger at its index");
        round.Pending.Select(x => x.Key.Name).Should().Equal(["later"], "due in thirty seconds, it is in the batch but not due");

        PagedResult<FireInstance> executing = await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Executing, Take = PagedQuery.All });
        executing.Items.Select(x => x.TriggerKey.Name).Should().BeEquivalentTo(["due-one", "due-two"],
            "a trigger fired as it was acquired is executing, as one fired by TriggersFired is");
        PagedResult<FireInstance> reserved = await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Acquired, Take = PagedQuery.All });
        reserved.Items.Select(x => x.TriggerKey.Name).Should().Equal(["later"], "and a pending one is reserved as an acquired one always was");

        List<TriggerFiredResult> later = await Store.TriggersFired(round.Pending);
        later.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull("the scheduler fires a pending trigger with TriggersFired");
    }

    [Test]
    public async Task ARoundNeverFiresATriggerStoredPaused()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IJobDetail held = CreateJob("held-in-round", JobGroupA);
        IOperableTrigger heldTrigger = CreateTrigger("held-in-round", TriggerGroupA, held.Key, startAt: now);
        await Store.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>> { [held] = [heldTrigger] },
            new ScheduleJobOptions { PauseReason = "awaiting approval" });

        IJobDetail free = CreateJob("free-in-round", JobGroupA);
        await Store.ScheduleJob(free, CreateTrigger("free-in-round", TriggerGroupA, free.Key, startAt: now));

        TriggerAcquisitionResult round = await Store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = now.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        round.Due.Select(x => x.Key.Name).Should().Equal(["free-in-round"],
            "both are due, and the one stored paused was never in a state a round claims");
        round.Pending.Should().BeEmpty();
        (await Store.GetTriggerState(heldTrigger.Key)).Should().Be(TriggerState.Paused);
    }

    [Test]
    public async Task AStoreWithoutItsOwnAnswerLeavesEveryTriggerToTheScheduler()
    {
        IJobDetail job = CreateJob("due", JobGroupA);
        await Store.ScheduleJob(job, CreateTrigger("due", TriggerGroupA, job.Key, startAt: DateTimeOffset.UtcNow));

        // This store, answering through the interface's default body as a store written against 4.3 does.
        IJobStore withoutItsOwn = A.Fake<IJobStore>(options => options.Wrapping(Store));
        A.CallTo(() => withoutItsOwn.AcquireNextTriggersAndFireDue(A<TriggerAcquisitionRequest>._, A<CancellationToken>._)).CallsBaseMethod();

        TriggerAcquisitionResult round = await withoutItsOwn.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5
        });

        round.Due.Should().BeEmpty("the default fires nothing");
        round.Pending.Select(x => x.Key.Name).Should().Equal(["due"], "everything it acquired is the scheduler's to fire");

        List<TriggerFiredResult> fired = await Store.TriggersFired(round.Pending);
        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull();
    }

    [Test]
    public async Task TwoDueTriggersOfASerialJobFireOnceInARoundAndTheOtherIsBlocked()
    {
        IJobDetail job = JobBuilder.Create<NonConcurrentContractTestJob>()
            .WithIdentity("serial", JobGroupA)
            .Build();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        IOperableTrigger first = CreateTrigger("serial-first", TriggerGroupA, job.Key, startAt: now.AddSeconds(-2));
        IOperableTrigger second = CreateTrigger("serial-second", TriggerGroupA, job.Key, startAt: now.AddSeconds(-1));
        await Store.ScheduleJob(job, first);
        await Store.AddTrigger(second);

        TriggerAcquisitionResult round = await Store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = now.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        round.Due.Select(x => x.Key).Should().Equal([first.Key], "a round takes one trigger of a job that disallows concurrent execution");
        TriggerFiredBundle bundle = round.Fired.Should().ContainSingle().Which.TriggerFiredBundle;
        bundle.Should().NotBeNull();
        round.Pending.Should().BeEmpty("the job's other trigger is not acquired at all while the first one is in the round");

        PagedResult<FireInstance> executing = await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Executing, Take = PagedQuery.All });
        executing.Items.Select(x => x.TriggerKey).Should().Equal([first.Key], "the job runs once at a time");
        PagedResult<FireInstance> reserved = await Store.QueryFireInstances(new FireInstanceQuery { State = FireInstanceState.Acquired, Take = PagedQuery.All });
        reserved.Items.Should().BeEmpty("nothing else was acquired");
        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Blocked, "the fire blocks the rest of its job's triggers");

        await Store.TriggeredJobComplete(bundle.Trigger, bundle.JobDetail, SchedulerInstruction.NoInstruction);

        (await Store.GetTriggerState(second.Key)).Should().Be(TriggerState.Normal, "the completion lets the job's other trigger go");
        TriggerAcquisitionResult next = await Store.AcquireNextTriggersAndFireDue(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 5,
            TimeWindow = TimeSpan.Zero
        });
        next.Due.Select(x => x.Key).Should().Equal([second.Key], "and the next round fires it");
        next.Fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull();
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Persisting a job's data map across firings
    //
    // PersistJobDataAfterExecution exists for one thing: what the job wrote into its data map is
    // there the next time it runs. On the in-memory store that is a reference and would pass by
    // accident; on an ADO store it is a round trip through the serializer and a JOB_DATA update. So
    // the assertion is not "the store kept it" but "the next firing was handed it".
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task APersistentJobsDataMapIsWrittenBackAndHandedToTheNextFiring()
    {
        IJobDetail job = CreateJob<PersistentContractTestJob>("persistent", JobGroupA, new JobDataMap
        {
            ["count"] = 1,
            ["watermark"] = "before",
        });

        IOperableTrigger trigger = CreateTrigger("persistent", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, trigger);

        (IOperableTrigger firing, IJobDetail fired) = await FireOnce(trigger);

        fired.PersistJobDataAfterExecution.Should().BeTrue(
            "the store has to hand the firing a job detail that knows its data map is persistent, "
            + "since that is what it reads when the firing ends");

        // What a job does in Execute: it mutates the data map on the detail its context carries.
        fired.JobDataMap["count"] = 2;
        fired.JobDataMap["watermark"] = "after";

        await Store.TriggeredJobComplete(firing, fired, SchedulerInstruction.NoInstruction);

        IJobDetail stored = await Store.GetJob(job.Key);
        stored.JobDataMap["count"].Should().Be(2,
            "the point of the attribute is that the value the job wrote is the value the store now holds");
        stored.JobDataMap["watermark"].Should().Be("after");

        (_, IJobDetail refired) = await FireOnce(trigger);
        refired.JobDataMap["count"].Should().Be(2,
            "the next firing has to be handed what the previous one wrote, which is the whole reason for the attribute");
        refired.JobDataMap["watermark"].Should().Be("after");
    }

    [Test]
    public async Task AJobThatDoesNotPersistItsDataMapIsHandedTheStoredOneEveryTime()
    {
        IJobDetail job = CreateJob<ContractTestJob>("volatile-data", JobGroupA, new JobDataMap
        {
            ["count"] = 1,
        });

        IOperableTrigger trigger = CreateTrigger("volatile-data", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, trigger);

        (IOperableTrigger firing, IJobDetail fired) = await FireOnce(trigger);

        fired.PersistJobDataAfterExecution.Should().BeFalse("this job type carries no such attribute");

        fired.JobDataMap["count"] = 99;

        await Store.TriggeredJobComplete(firing, fired, SchedulerInstruction.NoInstruction);

        IJobDetail stored = await Store.GetJob(job.Key);
        stored.JobDataMap["count"].Should().Be(1,
            "without the attribute a firing's data map is scratch space, and what it scribbled must not "
            + "become the schedule's idea of the job");

        (_, IJobDetail refired) = await FireOnce(trigger);
        refired.JobDataMap["count"].Should().Be(1,
            "every firing of such a job starts from the same stored map");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Replacing a trigger
    //
    // Replacing is what makes scheduling over an existing trigger one call instead of an unschedule
    // followed by a schedule, so what survives the replacement is part of the contract rather than an
    // implementation detail of whichever store the author had in front of them. The previous fire time
    // is the one that used to differ: the ADO store carried it over (#1834) and the in-memory store
    // cloned the incoming trigger and lost it, so the same code reported "never fired" on one store and
    // a real time on the other.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ReplacingATriggerKeepsThePreviousFireTimeItHad()
    {
        IJobDetail job = CreateJob("replaced", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("replaced", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, trigger);

        (IOperableTrigger firing, IJobDetail fired) = await FireOnce(trigger);
        await Store.TriggeredJobComplete(firing, fired, SchedulerInstruction.NoInstruction);

        DateTimeOffset? previous = (await Store.GetTrigger(trigger.Key)).PreviousFireTimeUtc;
        previous.Should().NotBeNull("a trigger that has fired knows when it last fired");

        // What a caller rewriting a schedule hands the store: a freshly built trigger, which has never
        // fired and says so.
        IOperableTrigger replacement = CreateTrigger("replaced", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddHours(1));
        replacement.PreviousFireTimeUtc.Should().BeNull("the replacement is a new object with no history of its own");

        await Store.AddTrigger(replacement, AddTriggerOptions.Replacing);

        (await Store.GetTrigger(trigger.Key)).PreviousFireTimeUtc.Should().Be(previous,
            "a job reading context.PreviousFireTimeUtc must not be told the schedule has never fired merely "
            + "because its trigger was rewritten");
    }

    [Test]
    public async Task ReplacingATriggerHonoursAPreviousFireTimeTheCallerSupplied()
    {
        IJobDetail job = CreateJob("replaced", JobGroupA);
        IOperableTrigger trigger = CreateTrigger("replaced", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, trigger);

        (IOperableTrigger firing, IJobDetail fired) = await FireOnce(trigger);
        await Store.TriggeredJobComplete(firing, fired, SchedulerInstruction.NoInstruction);

        DateTimeOffset chosen = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        IOperableTrigger replacement = CreateTrigger("replaced", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddHours(1));
        replacement.PreviousFireTimeUtc = chosen;

        await Store.AddTrigger(replacement, AddTriggerOptions.Replacing);

        (await Store.GetTrigger(trigger.Key)).PreviousFireTimeUtc.Should().Be(chosen,
            "carrying the old value over is a default for a caller who said nothing, not an override of one who did");
    }

    [Test]
    public async Task ATriggerReplacedIntoAPausedGroupIsBornPaused()
    {
        IOperableTrigger trigger = await ScheduleJobWithTrigger("replaced", JobGroupA, TriggerGroupA);

        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupA));

        IOperableTrigger replacement = CreateTrigger("replaced", TriggerGroupA, trigger.JobKey,
            startAt: DateTimeOffset.UtcNow.AddHours(1));
        await Store.AddTrigger(replacement, AddTriggerOptions.Replacing);

        (await Store.GetTriggerState(trigger.Key)).Should().Be(TriggerState.Paused,
            "a paused group imposes the pause on what is written into it, whether that is an insert or a replace — "
            + "otherwise an upsert is a way to escape a pause");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // A typed job's input
    //
    // The input is a string under a reserved key, chosen precisely so that no store has to know
    // anything about it. That is a claim about every store, so it is asserted against every store:
    // both maps come back holding what was put in them, and the firing hands the job the trigger's
    // value rather than the job's.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task ATypedJobsInputSurvivesTheStoreAndTheTriggersWins()
    {
        IJobDetail job = CreateJob<ContractTestJob>("typed-input", JobGroupA, new JobDataMap
        {
            [SchedulerConstants.JobInput] = JobInputPayload,
        });

        IOperableTrigger trigger = CreateTrigger("typed-input", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        trigger.JobDataMap[SchedulerConstants.JobInput] = TriggerInputPayload;

        await Store.ScheduleJob(job, trigger);

        (await Store.GetJob(job.Key)).JobDataMap[SchedulerConstants.JobInput].Should().Be(JobInputPayload,
            "the input is a string exactly so that every store carries it unchanged, whatever its data map format");
        (await Store.GetTrigger(trigger.Key)).JobDataMap[SchedulerConstants.JobInput].Should().Be(TriggerInputPayload);

        (IOperableTrigger firing, IJobDetail fired) = await FireOnce(trigger);

        IJobExecutionContext context = new JobExecutionContextImpl(
            scheduler: null,
            new TriggerFiredBundle
            {
                JobDetail = fired,
                Trigger = firing,
                Recovering = false,
                FireTimeUtc = DateTimeOffset.UtcNow,
                ScheduledFireTimeUtc = null,
                PreviousFireTimeUtc = null,
                NextFireTimeUtc = null,
            },
            new ContractTestJob(),
            new SystemTextJsonJobInputSerializer());

        context.GetInput<ContractInput>().Should().Be(new ContractInput("trigger"),
            "a firing reads the input out of the merged map, so the trigger's value overrides the job's on every store");
    }

    private const string JobInputPayload = """{"Source":"job"}""";
    private const string TriggerInputPayload = """{"Source":"trigger"}""";

    /// <summary>
    /// A payload a typed job would declare, small enough that its JSON can be written out above.
    /// </summary>
    public sealed record ContractInput(string Source);

    /// <summary>
    /// Takes the given trigger through one acquisition and firing, handing back the trigger carrying
    /// the fire instance and the job detail the store built for it.
    /// </summary>
    private async Task<(IOperableTrigger Firing, IJobDetail JobDetail)> FireOnce(IOperableTrigger trigger)
    {
        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddHours(2),
            MaxCount = 1
        });

        IOperableTrigger firing = acquired.Should().ContainSingle(x => x.Key.Equals(trigger.Key),
            "the trigger under test is the only one due").Subject;

        List<TriggerFiredResult> fired = await Store.TriggersFired([firing]);
        TriggerFiredBundle bundle = fired.Should().ContainSingle().Which.TriggerFiredBundle;

        bundle.Should().NotBeNull("the firing has to be committed for its job detail to mean anything");

        return (firing, bundle.JobDetail);
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Unblocking the triggers of a job that forbids concurrent execution
    //
    // A trigger blocked behind a running execution is out of the acquisition set and out of the
    // misfire sweep's, so however late it gets while it waits, the completion that unblocks it is the
    // first thing that can settle the debt - and it is where both stores settle it. A store that
    // instead left the policy to the next acquisition would hand a caller a past-due fire time in the
    // window between, which is the divergence #3463 reported.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task UnblockingAnOverdueTriggerAppliesItsMisfirePolicy()
    {
        // FireOnceNow: the missed firing is owed and is fired as soon as the scheduler gets to it, so
        // the unblocked trigger comes back due now rather than due in the past.
        BlockedTrigger blocked = await GivenAnOverdueTriggerBlockedBehindAFiring(
            CronTriggerMisfireInstruction.FireAndProceed, endAt: null);

        DateTimeOffset completionStarted = DateTimeOffset.UtcNow;
        await Store.TriggeredJobComplete(blocked.Firing, blocked.Job, SchedulerInstruction.NoInstruction);
        DateTimeOffset completionFinished = DateTimeOffset.UtcNow;

        (await Store.GetTriggerState(blocked.Key)).Should().Be(TriggerState.Normal,
            "the trigger has a firing left to do, so completing the execution that blocked it leaves it waiting");

        IOperableTrigger readBack = await Store.GetTrigger(blocked.Key);

        readBack.NextFireTimeUtc.Should().NotBeNull("a trigger that owes a firing has a fire time");
        readBack.NextFireTimeUtc.Value.Should().BeOnOrAfter(completionStarted).And.BeOnOrBefore(completionFinished,
            "FireOnceNow reschedules to the moment its policy is applied, and the policy is applied while "
            + "TriggeredJobComplete is unblocking the trigger - a store that left it to the next acquisition "
            + "would still be reporting the fire time the trigger missed");
    }

    [Test]
    public async Task UnblockingATriggerWithNothingLeftToFireRemovesIt()
    {
        // DoNothing past the trigger's end time: the policy writes the missed firing off and looks for
        // the next scheduled one, and the schedule has ended.
        BlockedTrigger blocked = await GivenAnOverdueTriggerBlockedBehindAFiring(
            CronTriggerMisfireInstruction.DoNothing, endAt: DateTimeOffset.UtcNow.AddMinutes(-30));

        await Store.TriggeredJobComplete(blocked.Firing, blocked.Job, SchedulerInstruction.NoInstruction);

        (await Store.GetTrigger(blocked.Key)).Should().BeNull(
            "a trigger whose policy left it with nothing to fire is finished, and a store that kept it "
            + "would go on handing callers a trigger that can never fire again");
        (await Store.GetTriggerState(blocked.Key)).Should().Be(TriggerState.None,
            "a trigger that is gone has no state");
        (await Store.GetJob(blocked.Job.Key)).Should().NotBeNull(
            "the job still has the trigger that was running, so removing the finished one must not take it");
    }

    /// <summary>
    /// Fires one trigger of a job that forbids concurrent execution and leaves a second trigger of the
    /// same job blocked behind it, long past its own fire time.
    /// </summary>
    /// <remarks>
    /// The blocked trigger is stored after the first one has been acquired, so that it is the fan-out in
    /// <see cref="IJobStore.TriggersFired" /> that blocks it rather than the store finding the job
    /// already blocked as the trigger was added. Its fire time is written back by hand, because
    /// <see cref="IOperableTrigger.ComputeFirstFireTimeUtc" /> advances a past-due schedule to its next
    /// future slot: a trigger nobody got around to firing is what an hour in the past looks like.
    /// </remarks>
    private async Task<BlockedTrigger> GivenAnOverdueTriggerBlockedBehindAFiring(
        CronTriggerMisfireInstruction instruction,
        DateTimeOffset? endAt)
    {
        IJobDetail job = JobBuilder.Create<NonConcurrentContractTestJob>()
            .WithIdentity("blocking", JobGroupA)
            .Build();

        IOperableTrigger running = CreateTrigger("running", TriggerGroupA, job.Key,
            startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, running);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        IOperableTrigger firing = acquired.Should().ContainSingle(x => x.Key.Equals(running.Key),
            "the trigger that does the blocking has to be handed over before it can fire").Subject;

        TriggerKey blockedKey = new TriggerKey("blocked", TriggerGroupA);
        DateTimeOffset overdue = DateTimeOffset.UtcNow.AddHours(-1);

        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(blockedKey)
            .ForJob(job.Key)
            .StartAt(DateTimeOffset.UtcNow.AddHours(-2))
            // Every second, so that "the next slot after now" exists whatever second the test runs in,
            // and the end time is the only thing that can take it away.
            .WithCronSchedule("* * * * * ?", x => x
                .InTimeZone(TimeZoneInfo.Utc)
                .WithMisfireInstruction(instruction));

        if (endAt is not null)
        {
            builder = builder.EndAt(endAt);
        }

        IOperableTrigger blocked = (IOperableTrigger) builder.Build();
        blocked.ComputeFirstFireTimeUtc(null);
        blocked.NextFireTimeUtc = overdue;

        await Store.AddTrigger(blocked);

        List<TriggerFiredResult> fired = await Store.TriggersFired([firing]);
        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull(
            "the blocking execution has to actually start, or nothing is blocked");

        (await Store.GetTriggerState(blockedKey)).Should().Be(TriggerState.Blocked,
            "firing one trigger of a job that forbids concurrent execution blocks the rest of them");
        (await Store.GetTrigger(blockedKey)).NextFireTimeUtc.Should().Be(overdue,
            "the missed firing is still owed while the trigger is blocked: nothing sweeps a blocked trigger");

        return new BlockedTrigger(blockedKey, job, firing);
    }

    /// <summary>The blocked trigger, the job blocking it, and the firing that has to complete to let it go.</summary>
    private sealed record BlockedTrigger(TriggerKey Key, IJobDetail Job, IOperableTrigger Firing);

    //////////////////////////////////////////////////////////////////////////////////////////////
    // A firing that was abandoned between committing it and running the job
    //
    // A job listener that fails, a veto, a scheduler shutting down: each of them loses a firing the
    // store has already committed, and the run shell hands such a firing back with no instruction.
    // For a trigger that can fire again that has to settle nothing at all, which is what #3501 pins.
    // It settles something for a trigger that cannot: TriggersFired advanced it before anything went
    // wrong, so the trigger is spent whether the job ran or not, and a store that took "no
    // instruction" literally kept it for good - waiting, with no fire time, offered to an operator as
    // a trigger that will fire and to the scheduler as one it will never be able to fire (#3507).
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AnAbandonedFiringOfATriggersLastRunLeavesNoTriggerBehind()
    {
        AbandonedFiring abandoned = await GivenAFiringToAbandon("abandoned-last", repeating: false);

        await Store.TriggeredJobComplete(abandoned.Firing, abandoned.Job, SchedulerInstruction.NoInstruction);

        (await Store.GetTrigger(abandoned.Key)).Should().BeNull(
            "the trigger had one firing in it and that firing is over, so a store still handing it back "
            + "is handing back a trigger that can never fire");
        (await Store.GetTriggerState(abandoned.Key)).Should().Be(TriggerState.None,
            "a trigger that is gone has no state");
        (await Store.QueryTriggers(new TriggerQuery { Take = int.MaxValue })).Items
            .Should().NotContain(x => x.Key.Equals(abandoned.Key),
                "a listing is what an operator reads, and it must not show a trigger the scheduler has finished with");
        (await Store.GetJob(abandoned.Job.Key)).Should().BeNull(
            "the job is not durable and the trigger just removed was its last, so it goes with it - "
            + "exactly as it would have had the firing ended in the ordinary way");
    }

    /// <summary>
    /// The histogram on the dashboard's overview is one count per state, and this is the state a
    /// stranded trigger would have been counted in.
    /// </summary>
    [Test]
    public async Task AnAbandonedFiringOfATriggersLastRunLeavesNothingInTheWaitingCount()
    {
        AbandonedFiring abandoned = await GivenAFiringToAbandon("abandoned-counted", repeating: false);

        await Store.TriggeredJobComplete(abandoned.Firing, abandoned.Job, SchedulerInstruction.NoInstruction);

        PagedResult<TriggerHeader> waiting = await Store.QueryTriggers(new TriggerQuery
        {
            State = TriggerState.Normal,
            Take = 0,
            IncludeTotalCount = true
        });

        waiting.TotalCount.Should().Be(0,
            "the dashboard counts waiting triggers by asking for this very query, and a trigger with no "
            + "fire time left in it must not be counted among the ones that are going to fire");
    }

    [Test]
    public async Task AnAbandonedFiringOfATriggerWithFiringsLeftSettlesNothing()
    {
        AbandonedFiring abandoned = await GivenAFiringToAbandon("abandoned-repeating", repeating: true);

        await Store.TriggeredJobComplete(abandoned.Firing, abandoned.Job, SchedulerInstruction.NoInstruction);

        IOperableTrigger readBack = await Store.GetTrigger(abandoned.Key);

        readBack.Should().NotBeNull("a firing that never happened settles nothing about the schedule");
        readBack.NextFireTimeUtc.Should().Be(abandoned.NextFireTimeUtc,
            "the firing advanced the trigger, and losing the firing neither takes that back nor takes "
            + "away the firing after it");
        (await Store.GetTriggerState(abandoned.Key)).Should().Be(TriggerState.Normal,
            "the trigger is waiting for its next turn");

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddHours(2),
            MaxCount = 1
        });

        acquired.Select(x => x.Key).Should().Equal([abandoned.Key],
            "the trigger's next firing is due and it is the store's to hand out, which is the whole of "
            + "what 'settles nothing' means");
    }

    /// <summary>
    /// Commits a firing of a trigger with either one firing in it or many, and hands back everything
    /// needed to abandon that firing the way the run shell does.
    /// </summary>
    private async Task<AbandonedFiring> GivenAFiringToAbandon(string name, bool repeating)
    {
        IJobDetail job = CreateJob(name, JobGroupA);

        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(name, TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(DateTimeOffset.UtcNow.AddSeconds(5));

        if (repeating)
        {
            builder = builder.WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever());
        }

        IOperableTrigger trigger = (IOperableTrigger) builder.Build();
        trigger.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, trigger);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        IOperableTrigger firing = acquired.Should().ContainSingle(x => x.Key.Equals(trigger.Key),
            "the trigger under test is the only one due").Subject;

        TriggerFiredBundle bundle = (await Store.TriggersFired([firing]))
            .Should().ContainSingle().Which.TriggerFiredBundle;

        bundle.Should().NotBeNull("the firing has to be committed before abandoning it says anything");
        bundle.NextFireTimeUtc.HasValue.Should().Be(repeating,
            "a trigger that repeats has a firing after this one and a trigger that does not is spent, "
            + "which is the difference these tests are about");

        // The bundle's trigger rather than the acquired one: it is the copy the firing advanced, and it
        // is what the scheduler completes the firing with. The in-memory store advances the caller's
        // instance and the ADO store advances a clone of it, so a test holding the acquired copy would
        // be asking the two stores different questions.
        return new AbandonedFiring(trigger.Key, job, bundle.Trigger, bundle.NextFireTimeUtc);
    }

    /// <summary>
    /// A committed firing, and what the store said the trigger's next fire time was when it committed
    /// it — which for a trigger on its last run is nothing at all.
    /// </summary>
    private sealed record AbandonedFiring(
        TriggerKey Key,
        IJobDetail Job,
        IOperableTrigger Firing,
        DateTimeOffset? NextFireTimeUtc);

    //////////////////////////////////////////////////////////////////////////////////////////////
    // What the store tells the scheduler thread about waiting
    //
    // Two numbers the scheduler thread uses directly: how long to sleep after acquisition has failed
    // repeatedly, and how long a hand-over is expected to take. how-tos/custom-job-store.md states a
    // band for the first one, and a store that answered outside it would either spin the thread at
    // 100% against a database that is down or park it for longer than an operator would wait for a
    // trigger. Neither is visible from any other test: nothing else in either suite reads them.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    [TestCase(1)]
    [TestCase(10)]
    public void TheAcquireRetryDelayStaysInsideTheDocumentedBand(int failureCount)
    {
        TimeSpan delay = Store.GetAcquireRetryDelay(failureCount);

        delay.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(20),
            "a shorter delay is the scheduler thread spinning against a database that is down, which is "
            + "the log flood and the 100% CPU the delay exists to prevent")
            .And.BeLessThanOrEqualTo(TimeSpan.FromMinutes(10),
                "a longer one is a scheduler that stays asleep long after the database came back");
    }

    [Test]
    public void TheEstimatedHandOverTimeIsPositive()
    {
        Store.EstimatedTimeToReleaseAndAcquireTrigger.Should().BePositive(
            "the scheduler thread adds this to the time it is willing to look ahead, so zero or less "
            + "says a hand-over is free and nothing is ever acquired early enough to fire on time");
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Job data written as name-value pairs
    //
    // StoreJobDataAsStrings is what tutorial/job-stores.md calls "the recommended configuration",
    // and it changes how a persistent store writes a job's data map. What it must not change is
    // anything a caller can see, which is what this asserts — on the in-memory store, where the
    // setting does not exist, and on every dialect, where it does.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AStringOnlyJobDataMapRoundTripsThroughAStoreThatWritesItAsStrings()
    {
        IJobStore store = await GivenAStoreWritingJobDataAsStrings();

        JobDataMap data = new()
        {
            ["where"] = "home",
            ["count"] = "5",
        };

        IJobDetail job = CreateJob<ContractTestJob>("as-strings", JobGroupA, data);
        IOperableTrigger trigger = CreateTrigger("as-strings", TriggerGroupA, job.Key);

        await store.ScheduleJob(job, trigger);

        JobDataMap readBack = (await store.GetJob(job.Key)).JobDataMap;

        using (new AssertionScope())
        {
            readBack["where"].Should().Be("home");
            readBack["count"].Should().Be("5",
                "a value written as a string comes back a string: the whole promise of the setting is "
                + "that no type information is needed to read the map back");
            readBack.Should().HaveCount(2, "and nothing was added or lost on the way");
        }
    }

    /// <summary>
    /// A store over the same data, told to write job data as name-value pairs rather than as a
    /// serialized object. A store with no such mode answers with itself.
    /// </summary>
    /// <remarks>
    /// A second store rather than a second fixture axis: the setting changes one column's format, and
    /// running all of this suite's cases twice per dialect would buy nothing for the container time it
    /// costs.
    /// </remarks>
    protected virtual ValueTask<IJobStore> CreateStoreWritingJobDataAsStrings() => new(Store);

    private async ValueTask<IJobStore> GivenAStoreWritingJobDataAsStrings()
    {
        IJobStore store = await CreateStoreWritingJobDataAsStrings();

        if (!ReferenceEquals(store, Store))
        {
            extraStores.Add(store);
        }

        return store;
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Helpers
    //////////////////////////////////////////////////////////////////////////////////////////////

    /// <summary>
    /// Stores a job, a trigger and a calendar, so that a test asking about something missing asks a
    /// store with content in it rather than an empty one.
    /// </summary>
    private async Task SeedAnchor()
    {
        IJobDetail job = CreateJob(AnchorJobKey.Name, AnchorJobKey.Group);
        IOperableTrigger trigger = CreateTrigger(AnchorTriggerKey.Name, AnchorTriggerKey.Group, job.Key);

        await Store.ScheduleJob(job, trigger);
        await Store.AddCalendar("anchor", new AnnualCalendar());
    }

    /// <summary>
    /// Seeds twelve jobs, each with one trigger of the same name and group, spread over three groups.
    /// Names are zero padded and lower case ASCII, so ordinal ordering and database collation agree.
    /// </summary>
    private async Task<List<JobKey>> SeedForPaging()
    {
        string[] groups = ["pg-a", "pg-b", "pg-c"];
        List<JobKey> keys = [];

        for (int i = 0; i < 12; i++)
        {
            string group = groups[i % groups.Length];
            string name = $"item-{i:00}";

            IJobDetail job = CreateJob(name, group);
            IOperableTrigger trigger = CreateTrigger(name, group, job.Key);
            await Store.ScheduleJob(job, trigger);

            keys.Add(job.Key);
        }

        keys.Sort((left, right) =>
        {
            int byGroup = string.CompareOrdinal(left.Group, right.Group);
            return byGroup != 0 ? byGroup : string.CompareOrdinal(left.Name, right.Name);
        });

        return keys;
    }

    //////////////////////////////////////////////////////////////////////////////////////////////
    // Continuations
    //
    // A trigger carrying a Continuation waits, in the store, for another trigger's firing to end.
    // The claims below are the whole of what a store has to do about one, and they are asserted
    // against both stores because a continuation that settled differently in memory and in a
    // database would be a workflow that ran differently on a developer's machine.
    //////////////////////////////////////////////////////////////////////////////////////////////

    [Test]
    public async Task AContinuationIsStoredAwaitingAndIsNeverAcquired()
    {
        IOperableTrigger parent = await GivenAScheduledParent("never-acquired-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "never-acquired", ContinuationCondition.OnSuccess);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Awaiting,
            "a trigger waiting for another one's firing is in a state of its own, so an operator can see why it is not running");

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().NotContain(x => x.Key.Equals(continuation.Key),
            "the continuation is due by its own schedule, and only its state is keeping it from being fired — "
            + "an acquisition that took it would run the job before the one it waits for");
    }

    [Test]
    public async Task AContinuationKeepsItsParentAndConditionAcrossAStoreRoundTrip()
    {
        IOperableTrigger parent = await GivenAScheduledParent("round-trip-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(
            parent.Key,
            "round-trip-continuation",
            ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation);

        IOperableTrigger retrieved = await Store.GetTrigger(continuation.Key);

        retrieved.Continuation.Should().Be(continuation.Continuation,
            "the parent and the condition are what decides whether this trigger ever fires, so a store that "
            + "lost either would settle it on the wrong outcome or not at all");
    }

    [Test]
    public async Task AParentCompletingWithAMatchingOutcomeReleasesItsContinuationsInTheSameCompletion()
    {
        IOperableTrigger parent = await GivenAFiredParent("releasing-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "released", ContinuationCondition.OnSuccess);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Normal,
            "the outcome matched the condition, so the wait is over and the trigger is on the ordinary schedule");

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().Contain(x => x.Key.Equals(continuation.Key),
            "a released continuation fires at the later of now and its own start time, and its start time has passed");
    }

    [Test]
    public async Task AParentCompletingWithANonMatchingOutcomeDiscardsAndFinalizesTheContinuation()
    {
        IOperableTrigger parent = await GivenAFiredParent("discarding-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "discarded", ContinuationCondition.OnFailure);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.None,
            "settlement is one-shot: the firing this trigger was waiting for has been and gone, and it did not "
            + "end the way the trigger asked for, so there is nothing left for it to wait for");

        (await Store.GetTrigger(continuation.Key)).Should().BeNull(
            "a discarded continuation is deleted rather than parked, which is what keeps a chain from accumulating "
            + "triggers nobody will ever fire");
    }

    [Test]
    public async Task ARetryingParentLeavesItsContinuationsAwaiting()
    {
        IOperableTrigger parent = await GivenAFiredParent("retrying-parent");
        IOperableTrigger onFailure = await GivenAContinuationOf(parent.Key, "still-waiting", ContinuationCondition.OnFailure);
        IOperableTrigger onSuccess = await GivenAContinuationOf(parent.Key, "still-hoping", ContinuationCondition.OnSuccess);

        // The outcome a retrying firing carries is Failed — the job ran and it threw, which is what the
        // run shell reports and what FiringOutcomeTest pins. What says the occurrence is not finished is
        // the instruction, so this completion is the pair a store has to read together.
        parent.NextFireTimeUtc = DateTimeOffset.UtcNow.AddSeconds(30);
        await CompleteParent(parent, ExecutionOutcome.Failed, SchedulerInstruction.RetryTrigger);

        (await Store.GetTriggerState(onFailure.Key)).Should().Be(TriggerState.Awaiting,
            "a retry settles nothing — the occurrence still has attempts left, and releasing now would act "
            + "on a failure the trigger has not accepted as final");

        (await Store.GetTriggerState(onSuccess.Key)).Should().Be(TriggerState.Awaiting,
            "and nothing is discarded either: a store gating on the outcome alone would see Failed and "
            + "delete this one at the first hiccup, leaving the parent to succeed on its next attempt with "
            + "nothing left to run afterwards");
    }

    [Test]
    public async Task AVetoedParentReleasesOnlyOnVetoAndOnAnyOutcome()
    {
        IOperableTrigger parent = await GivenAFiredParent("vetoed-parent");
        IOperableTrigger onVeto = await GivenAContinuationOf(parent.Key, "on-veto", ContinuationCondition.OnVeto);
        IOperableTrigger onAny = await GivenAContinuationOf(parent.Key, "on-any", ContinuationCondition.OnAnyOutcome);
        IOperableTrigger onSuccess = await GivenAContinuationOf(parent.Key, "on-success", ContinuationCondition.OnSuccess);

        await CompleteParent(parent, ExecutionOutcome.Vetoed);

        (await Store.GetTriggerState(onVeto.Key)).Should().Be(TriggerState.Normal,
            "a veto is an outcome like any other, and this trigger asked for exactly it");
        (await Store.GetTriggerState(onAny.Key)).Should().Be(TriggerState.Normal,
            "'however it ends' includes a firing a listener refused");
        (await Store.GetTriggerState(onSuccess.Key)).Should().Be(TriggerState.None,
            "the job never ran, so it certainly did not succeed");
    }

    [Test]
    public async Task AContinuationReleasedIntoAPausedGroupIsPaused()
    {
        await Store.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals(TriggerGroupB));

        IOperableTrigger parent = await GivenAFiredParent("paused-group-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(
            parent.Key, "released-into-pause", ContinuationCondition.OnSuccess, group: TriggerGroupB);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Paused,
            "the wait ending is not somebody resuming the group — a release into a paused group leaves the "
            + "trigger held by the pause, the way a retry and a newly stored trigger are");
    }

    [Test]
    public async Task AContinuationReleasedWhileItsJobRunsIsBlockedUntilTheJobFinishes()
    {
        IJobDetail busy = JobBuilder.Create<NonConcurrentContractTestJob>().WithIdentity("busy", JobGroupA).StoreDurably().Build();
        IOperableTrigger running = CreateTrigger("running", TriggerGroupA, busy.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(busy, running);

        IJobDetail parentJob = CreateJob("blocking-parent", JobGroupA);
        IOperableTrigger parent = CreateTrigger("blocking-parent", TriggerGroupA, parentJob.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(parentJob, parent);

        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "blocked", ContinuationCondition.OnSuccess, job: busy.Key);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Select(x => x.Key).Should().BeEquivalentTo([running.Key, parent.Key], "those two are due, and a continuation is never acquired");
        (await Store.TriggersFired(acquired)).Should().OnlyContain(x => x.TriggerFiredBundle != null);

        await CompleteParent(acquired.Single(x => x.Key.Equals(parent.Key)), ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Blocked,
            "the job disallows concurrent execution and is running under another trigger, so the release puts the "
            + "continuation where any trigger of that job stored now would go — behind the execution");

        await CompleteParent(acquired.Single(x => x.Key.Equals(running.Key)), ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Normal,
            "the execution it was blocked behind has finished, which unblocks it like every other trigger of the job");
    }

    [Test]
    public async Task AReleasedContinuationWaitsForNothingAnyMore()
    {
        IOperableTrigger parent = await GivenAFiredParent("forgotten-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "released-for-good", ContinuationCondition.OnSuccess);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        IOperableTrigger released = await Store.GetTrigger(continuation.Key);
        released.Continuation.Should().Be(Continuation.None,
            "the wait is over, so the trigger is an ordinary one and says it waits for nothing");
        released.GetTriggerBuilder().Build().Continuation.Should().Be(Continuation.None,
            "a reschedule rebuilds the trigger, and must not re-arm a wait for a firing that has been");

        PagedResult<TriggerHeader> listing = await Store.QueryTriggers(new TriggerQuery { State = TriggerState.Normal });
        TriggerHeader header = listing.Items.Should().ContainSingle(x => x.Key.Equals(continuation.Key)).Subject;
        header.ContinuesAfter.Should().BeNull("a released trigger waits for nothing, and the listing says so");
        header.ContinuationCondition.Should().BeNull();
    }

    [Test]
    public async Task AReleasedCronContinuationResetFromErrorKeepsItsSchedule()
    {
        IOperableTrigger parent = await GivenAFiredParent("cron-parent");

        IJobDetail job = CreateJob("nightly-continuation", JobGroupA);
        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("nightly-continuation", TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(DateTimeOffset.UtcNow.AddSeconds(-5))
            .StartAfter(parent.Key)
            .WithCronSchedule("0 0 2 * * ?", x => x.InTimeZone(TimeZoneInfo.Utc))
            .Build();
        continuation.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, continuation);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });
        IOperableTrigger firing = acquired.Should().ContainSingle(x => x.Key.Equals(continuation.Key),
            "the release made it due at once").Subject;
        (await Store.TriggersFired([firing])).Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull();

        DateTimeOffset? nextNightly = (await Store.GetTrigger(continuation.Key)).NextFireTimeUtc;
        nextNightly.Should().NotBeNull().And.BeAfter(DateTimeOffset.UtcNow, "the firing moved it on to its own schedule");

        await Store.FiringComplete(new TriggeredJobCompleteContext
        {
            Trigger = firing,
            JobDetail = job,
            Instruction = SchedulerInstruction.SetTriggerError,
            Outcome = ExecutionOutcome.Failed
        });

        (await Store.ResetTriggerFromErrorState(continuation.Key)).Should().BeTrue();

        (await Store.GetTrigger(continuation.Key)).NextFireTimeUtc.Should().Be(nextNightly,
            "an ordinary cron trigger reset from an ordinary error keeps its next 02:00 — 'fire now' is for a "
            + "continuation parked because its parent was deleted, which a released one is not");
    }

    [Test]
    public async Task AContinuationWhoseEndTimeHasPassedByTheReleaseIsDiscarded()
    {
        IOperableTrigger parent = await GivenAFiredParent("late-parent");

        IJobDetail job = CreateJob("expired-continuation", JobGroupA);
        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("expired-continuation", TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(DateTimeOffset.UtcNow.AddHours(-1))
            .EndAt(DateTimeOffset.UtcNow.AddMinutes(-1))
            .StartAfter(parent.Key)
            .Build();
        continuation.ComputeFirstFireTimeUtc(null);
        await Store.ScheduleJob(job, continuation);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        (await Store.GetTrigger(continuation.Key)).Should().BeNull(
            "a release fires the trigger now, and now is after its end time — so it has no firing left, and is "
            + "discarded the way a continuation whose condition the outcome did not name is");
    }

    [Test]
    public async Task AReleaseTheCalendarExcludesFiresAtTheCalendarsNextIncludedInstant()
    {
        // Three whole hours from the current one are excluded, so a test that crosses an hour boundary
        // still releases into the excluded window, and the first included instant is the same.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset hourStart = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        string excludedHours = string.Join(",", Enumerable.Range(0, 3).Select(x => (now.Hour + x) % 24));
        ICalendar excluding = new CronCalendar(null, $"* * {excludedHours} ? * *", TimeZoneInfo.Utc);
        await Store.AddCalendar("excluding-now", excluding, new AddCalendarOptions());

        IOperableTrigger parent = await GivenAFiredParent("calendar-parent");

        IJobDetail job = CreateJob("calendar-continuation", JobGroupA);
        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("calendar-continuation", TriggerGroupA)
            .ForJob(job.Key)
            .StartAt(now.AddSeconds(-5))
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever())
            .WithCalendarName("excluding-now")
            .StartAfter(parent.Key)
            .Build();
        continuation.ComputeFirstFireTimeUtc(excluding);
        await Store.ScheduleJob(job, continuation);

        await CompleteParent(parent, ExecutionOutcome.Succeeded);

        (await Store.GetTrigger(continuation.Key)).NextFireTimeUtc.Should().Be(hourStart.AddHours(3),
            "the release would fire it now, the calendar excludes now, and so it fires at the first instant the "
            + "calendar includes");
    }

    [TestCase(SchedulerInstruction.SetAllJobTriggersError)]
    [TestCase(SchedulerInstruction.SetAllJobTriggersComplete)]
    public async Task AJobWideStateChangeLeavesItsAwaitingTriggerToTheParent(SchedulerInstruction instruction)
    {
        IJobDetail shared = JobBuilder.Create<ContractTestJob>().WithIdentity("shared", JobGroupA).StoreDurably().Build();
        IOperableTrigger sibling = CreateTrigger("sibling", TriggerGroupA, shared.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(shared, sibling);

        IJobDetail parentJob = CreateJob("sweep-parent", JobGroupA);
        IOperableTrigger parent = CreateTrigger("sweep-parent", TriggerGroupA, parentJob.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(parentJob, parent);

        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "left-alone", ContinuationCondition.OnSuccess, job: shared.Key);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });
        acquired.Select(x => x.Key).Should().BeEquivalentTo([sibling.Key, parent.Key]);
        (await Store.TriggersFired(acquired)).Should().OnlyContain(x => x.TriggerFiredBundle != null);

        await CompleteParent(acquired.Single(x => x.Key.Equals(sibling.Key)), ExecutionOutcome.NotExecuted, instruction);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Awaiting,
            "an awaiting trigger belongs to its parent's settlement, not to a sibling's firing");

        await CompleteParent(acquired.Single(x => x.Key.Equals(parent.Key)), ExecutionOutcome.Succeeded);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Normal);
    }

    [Test]
    public async Task DiscardingAContinuationDiscardsEverythingWaitingOnIt()
    {
        IOperableTrigger a = await GivenAFiredParent("chain-head");
        IOperableTrigger b = await GivenAContinuationOf(a.Key, "chain-b", ContinuationCondition.OnSuccess);
        IOperableTrigger c = await GivenAContinuationOf(b.Key, "chain-c", ContinuationCondition.OnAnyOutcome);
        IOperableTrigger d = await GivenAContinuationOf(c.Key, "chain-d", ContinuationCondition.OnSuccess);

        await CompleteParent(a, ExecutionOutcome.Failed);

        foreach (IOperableTrigger discarded in new[] { b, c, d })
        {
            (await Store.GetTriggerState(discarded.Key)).Should().Be(TriggerState.None,
                "{0} waited, directly or through others, on a trigger that never runs, so nothing it could wait for "
                + "will happen — it is discarded, not released for a firing that did not take place nor parked in error",
                discarded.Key);
        }
    }

    [Test]
    public async Task AContinuationOfATriggerThatDoesNotExistIsRefusedWithItsJob()
    {
        TriggerKey missing = new("no-such-parent", TriggerGroupA);
        IJobDetail job = CreateJob("refused-continuation", JobGroupA);
        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("refused-continuation", TriggerGroupA)
            .ForJob(job.Key)
            .StartAfter(missing)
            .Build();
        continuation.ComputeFirstFireTimeUtc(null);

        Func<Task> schedule = async () => await Store.ScheduleJob(job, continuation);

        ObjectDoesNotExistException refused = (await schedule.Should().ThrowAsync<ObjectDoesNotExistException>(
            "a continuation of a trigger the store does not hold would wait for a firing that can never happen")).Which;
        refused.TriggerKey.Should().Be(continuation.Key);
        refused.MissingTriggerKey.Should().Be(missing);

        (await Store.Exists(continuation.Key)).Should().BeFalse();
        (await Store.Exists(job.Key)).Should().BeFalse("the refusal is atomic with the insert, job included");
    }

    [Test]
    public async Task ReplacingAParkedContinuationWithOneWhoseParentIsGoneIsRefused()
    {
        IOperableTrigger parent = await GivenAScheduledParent("gone-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "still-parked", ContinuationCondition.OnSuccess);

        await Store.DeleteTrigger(parent.Key);

        IOperableTrigger rebuilt = (IOperableTrigger) (await Store.GetTrigger(continuation.Key)).GetTriggerBuilder().Build();
        rebuilt.ComputeFirstFireTimeUtc(null);

        Func<Task> replace = async () => await Store.ReplaceTrigger(continuation.Key, rebuilt);

        await replace.Should().ThrowAsync<ObjectDoesNotExistException>(
            "stored again it would wait, silently and for ever, for a parent that is gone");
        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Error,
            "a refused replacement leaves the trigger as it was");
    }

    [Test]
    public async Task ABatchMayCarryAContinuationBeforeItsParent()
    {
        IJobDetail parentJob = CreateJob("batch-parent", JobGroupA);
        IOperableTrigger parent = CreateTrigger("batch-parent", TriggerGroupA, parentJob.Key);

        IJobDetail continuationJob = CreateJob("batch-continuation", JobGroupA);
        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity("batch-continuation", TriggerGroupA)
            .ForJob(continuationJob.Key)
            .StartAfter(parent.Key)
            .Build();
        continuation.ComputeFirstFireTimeUtc(null);

        await Store.ScheduleJobs(new Dictionary<IJobDetail, IReadOnlyCollection<IOperableTrigger>>
        {
            [continuationJob] = [continuation],
            [parentJob] = [parent],
        });

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Awaiting,
            "a batch is one operation, and the parent the continuation waits for is part of it");
    }

    [Test]
    public async Task DeletingAParentParksItsContinuationsInErrorExceptOnAnyOutcome()
    {
        IOperableTrigger parent = await GivenAScheduledParent("deleted-parent");
        IOperableTrigger onSuccess = await GivenAContinuationOf(parent.Key, "orphaned", ContinuationCondition.OnSuccess);
        IOperableTrigger onAny = await GivenAContinuationOf(parent.Key, "indifferent", ContinuationCondition.OnAnyOutcome);

        await Store.DeleteTrigger(parent.Key);

        (await Store.GetTriggerState(onSuccess.Key)).Should().Be(TriggerState.Error,
            "the firing it was waiting for is never going to happen, so the question it asked has no answer — "
            + "which is an operator's to see and reset, not the store's to decide by deleting the trigger");
        (await Store.GetTriggerState(onAny.Key)).Should().Be(TriggerState.Normal,
            "'however it ends' did not care how it ended, and it has ended");
    }

    [Test]
    public async Task ResettingAParkedContinuationMakesItFireNow()
    {
        IOperableTrigger parent = await GivenAScheduledParent("reset-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "parked", ContinuationCondition.OnSuccess);

        await Store.DeleteTrigger(parent.Key);
        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Error, "the parent is gone");

        (await Store.ResetTriggerFromErrorState(continuation.Key)).Should().BeTrue();

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Normal);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 10,
            TimeWindow = TimeSpan.FromMinutes(1)
        });

        acquired.Should().Contain(x => x.Key.Equals(continuation.Key),
            "resetting a continuation means running it, and the fire time it had while it was waiting was never "
            + "one the schedule chose — so the reset gives it the one a release would have");

        (await Store.GetTrigger(continuation.Key)).Continuation.Should().Be(Continuation.None,
            "the reset is its release, so from here it is an ordinary trigger that waits for nothing");
    }

    [Test]
    public async Task PausingAnAwaitingTriggerIsRefused()
    {
        IOperableTrigger parent = await GivenAScheduledParent("pause-refused-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "unpausable", ContinuationCondition.OnSuccess);

        (await Store.PauseTrigger(continuation.Key)).Should().BeFalse(
            "there is nothing to hold back that is not already held back, and a pause would have to be undone "
            + "before the parent could release it");

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Awaiting,
            "a refused pause changes nothing");
    }

    [Test]
    public async Task QueryTriggersAndGetTriggerStateReportAwaiting()
    {
        IOperableTrigger parent = await GivenAScheduledParent("listed-parent");
        IOperableTrigger continuation = await GivenAContinuationOf(parent.Key, "listed", ContinuationCondition.OnFailure);

        (await Store.GetTriggerState(continuation.Key)).Should().Be(TriggerState.Awaiting);

        PagedResult<TriggerHeader> awaiting = await Store.QueryTriggers(new TriggerQuery { State = TriggerState.Awaiting });

        TriggerHeader header = awaiting.Items.Should().ContainSingle(x => x.Key.Equals(continuation.Key),
            "a listing filtered by the new state is how an operator finds what is waiting on what").Subject;

        header.State.Should().Be(TriggerState.Awaiting);
        header.ContinuesAfter.Should().Be(parent.Key,
            "the listing says which firing the trigger is waiting for, so 'why is this not running' is answerable "
            + "without materializing the trigger");
        header.ContinuationCondition.Should().Be(ContinuationCondition.OnFailure);

        PagedResult<TriggerHeader> normal = await Store.QueryTriggers(new TriggerQuery { State = TriggerState.Normal });
        normal.Items.Should().NotContain(x => x.Key.Equals(continuation.Key),
            "an awaiting trigger is not a normal one, and a listing that said it was would report it as due to fire");
    }

    /// <summary>
    /// A parent trigger that is scheduled and far from due, for the tests about a continuation that is
    /// still waiting.
    /// </summary>
    private async Task<IOperableTrigger> GivenAScheduledParent(string name)
    {
        IJobDetail job = CreateJob(name, JobGroupA);
        IOperableTrigger parent = CreateTrigger(name, TriggerGroupA, job.Key);
        await Store.ScheduleJob(job, parent);
        return parent;
    }

    /// <summary>
    /// A parent trigger acquired and fired, so that the test can complete it with an outcome.
    /// </summary>
    private async Task<IOperableTrigger> GivenAFiredParent(string name)
    {
        IJobDetail job = CreateJob(name, JobGroupA);
        IOperableTrigger parent = CreateTrigger(name, TriggerGroupA, job.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, parent);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        IOperableTrigger fired = acquired.Should().ContainSingle(x => x.Key.Equals(parent.Key),
            "the parent is the only trigger due, since a continuation is never acquired").Subject;

        (await Store.TriggersFired([fired])).Should().ContainSingle()
            .Which.TriggerFiredBundle.Should().NotBeNull("the firing has to be committed before completing it says anything");

        return fired;
    }

    /// <summary>
    /// A continuation of <paramref name="parent" />, due by its own schedule so that only its state can
    /// keep it from being acquired. It fires <paramref name="job" /> when one is given — that job has to
    /// be stored already — and a job of its own otherwise.
    /// </summary>
    private async Task<IOperableTrigger> GivenAContinuationOf(
        TriggerKey parent,
        string name,
        ContinuationCondition condition,
        string group = TriggerGroupA,
        JobKey job = null)
    {
        IJobDetail ownJob = job is null ? CreateJob(name, JobGroupA) : null;

        IOperableTrigger continuation = (IOperableTrigger) TriggerBuilder.Create()
            .WithIdentity(name, group)
            .ForJob(job ?? ownJob.Key)
            .StartAt(DateTimeOffset.UtcNow.AddSeconds(-5))
            .StartAfter(parent, condition)
            .Build();

        continuation.ComputeFirstFireTimeUtc(null);

        if (ownJob is null)
        {
            await Store.AddTrigger(continuation);
        }
        else
        {
            await Store.ScheduleJob(ownJob, continuation);
        }

        return continuation;
    }

    /// <summary>
    /// Completes the parent's firing with the given outcome, which is what settles the continuations
    /// waiting on it.
    /// </summary>
    private async Task CompleteParent(
        IOperableTrigger parent,
        ExecutionOutcome outcome,
        SchedulerInstruction instruction = SchedulerInstruction.NoInstruction)
    {
        await Store.FiringComplete(new TriggeredJobCompleteContext
        {
            Trigger = parent,
            JobDetail = await Store.GetJob(parent.JobKey),
            Instruction = instruction,
            Outcome = outcome
        });
    }

    private async Task<IOperableTrigger> ScheduleJobWithTrigger(string name, string jobGroup, string triggerGroup)
    {
        IJobDetail job = CreateJob(name, jobGroup);
        IOperableTrigger trigger = CreateTrigger(name, triggerGroup, job.Key);
        await Store.ScheduleJob(job, trigger);
        return trigger;
    }

    /// <summary>
    /// Drives a trigger through a firing that ends in failure, which is how a trigger legitimately
    /// reaches <see cref="TriggerState.Error" />.
    /// </summary>
    private async Task<IOperableTrigger> GivenATriggerInErrorState(string name = "failing")
    {
        IJobDetail job = CreateJob(name, JobGroupA);
        IOperableTrigger trigger = CreateTrigger(name, TriggerGroupA, job.Key, startAt: DateTimeOffset.UtcNow.AddSeconds(5));
        await Store.ScheduleJob(job, trigger);

        List<IOperableTrigger> acquired = await Store.AcquireNextTriggers(new TriggerAcquisitionRequest
        {
            NoLaterThan = DateTimeOffset.UtcNow.AddMinutes(1),
            MaxCount = 1
        });

        acquired.Select(x => x.Key).Should().Equal([trigger.Key], "the trigger due next is the one under test");

        List<TriggerFiredResult> fired = await Store.TriggersFired(acquired);
        fired.Should().ContainSingle().Which.TriggerFiredBundle.Should().NotBeNull(
            "the firing has to be committed before completing it says anything");

        await Store.TriggeredJobComplete(acquired[0], job, SchedulerInstruction.SetTriggerError);

        return trigger;
    }

    private static IJobDetail CreateJob(string name, string group)
    {
        return JobBuilder.Create<ContractTestJob>()
            .WithIdentity(name, group)
            .WithDescription("job " + name)
            .Build();
    }

    private static IJobDetail CreateJob<TJob>(string name, string group, JobDataMap jobDataMap) where TJob : IJob
    {
        return JobBuilder.Create<TJob>()
            .WithIdentity(name, group)
            .WithDescription("job " + name)
            .UsingJobData(jobDataMap)
            .Build();
    }

    private static IOperableTrigger CreateTrigger(
        string name,
        string group,
        JobKey jobKey,
        DateTimeOffset? startAt = null,
        string calendarName = null,
        string executionGroup = null)
    {
        TriggerBuilder<IJob> builder = TriggerBuilder.Create()
            .WithIdentity(name, group)
            .ForJob(jobKey)
            // Far enough out that nothing fires and nothing misfires while a test runs.
            .StartAt(startAt ?? DateTimeOffset.UtcNow.AddYears(1))
            .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(1)).RepeatForever());

        if (calendarName is not null)
        {
            builder = builder.WithCalendarName(calendarName);
        }

        if (executionGroup is not null)
        {
            builder = builder.WithExecutionGroup(executionGroup);
        }

        IOperableTrigger trigger = (IOperableTrigger) builder.Build();
        trigger.ComputeFirstFireTimeUtc(null);
        return trigger;
    }

    public sealed class ContractTestJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    /// <summary>
    /// A second job type, so that a test can tell two jobs apart by their type rather than their key.
    /// </summary>
    public sealed class OtherContractTestJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    /// <summary>
    /// A job that forbids concurrent execution, which is what makes a store block the rest of its
    /// triggers while one of them is firing.
    /// </summary>
    [DisallowConcurrentExecution]
    public sealed class NonConcurrentContractTestJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }

    /// <summary>
    /// A job whose data map survives a firing, which is what makes a store write the map back when the
    /// firing ends.
    /// </summary>
    [PersistJobDataAfterExecution]
    public sealed class PersistentContractTestJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
