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

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// What a store reads off <c>QRTZ_SCHEDULER_STATE</c> about the other processes over its tables, and says
/// when their settings and its own cannot work together (#4582).
/// </summary>
/// <remarks>
/// <para>
/// A store that is not clustered writes no check-in row, so a row under its scheduler name is a clustered
/// node's. Beside a live one, its start-up recovery resets that node's acquired triggers and deletes its
/// in-flight firings, the two take <c>TRIGGER_ACCESS</c> in different places, and the clustered node's first
/// check-in recovers this store's firings as orphaned.
/// </para>
/// <para>
/// Only an advancing check-in proves a node live. A recent row is no proof: it is also what a node that
/// crashed seconds ago leaves, and what this store's own previous run left when it was clustered under a
/// generated instance id. So a start that finds one waits for it to advance, or to lapse as the cluster would
/// judge it, and refuses only on an advance. A store that started reads the rows again on each misfire pass,
/// and says so once per node that checks in after all.
/// </para>
/// </remarks>
internal abstract partial class AdoJobStoreBase
{
    /// <summary>How often a start that waits reads the rows again.</summary>
    private static readonly TimeSpan RecentCheckInPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The check-in time of each row under this unclustered store's name when it last read them, which the
    /// next read is compared with; <see langword="null" /> until a read has succeeded.
    /// </summary>
    /// <remarks>
    /// Written by the start, before the misfire handler exists, and then by the misfire handler's one thread.
    /// </remarks>
    private Dictionary<string, DateTimeOffset>? lastReadCheckIns;

    /// <summary>The nodes event 3529 has been logged for, so that it is logged once per node.</summary>
    private readonly HashSet<string> reportedClusteredNodes = [with(StringComparer.Ordinal)];

    /// <summary>When the misfire handler last read the rows, so that it reads them once per its frequency.</summary>
    private DateTimeOffset? lastWatchedAt;

    /// <summary>
    /// What ends a start still waiting for a recent check-in when the store shuts down, rather than leaving it
    /// to wait out a scheduler that is being torn down.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The store's own, created with it. <see cref="Shutdown" /> cancels it first and disposes it last, both
    /// through <see cref="CancelStartWaits" /> and <see cref="DisposeStartWaitCancellation" />, so nothing else
    /// ever cancels or disposes it. A wait reads its token through <see cref="StartWaitShutdownToken" />, under
    /// <see cref="startWaitGate" />, and never the source itself: a start that arrives once the source has been
    /// disposed is told the store has shut down instead.
    /// </para>
    /// <para>
    /// A wait links the token into a source of its own, which it disposes. One still running when the store
    /// shuts down sees that source cancelled, and ends; it disposes its own source afterwards, which leaves
    /// the store's — cancelled by then, and possibly disposed — as it was.
    /// </para>
    /// </remarks>
    private readonly CancellationTokenSource shutdownCancellation = new();

    /// <summary>Guards <see cref="shutdownCancellation" /> against being read after it is disposed.</summary>
    private readonly Lock startWaitGate = new();

    /// <summary>Whether <see cref="Shutdown" /> has disposed <see cref="shutdownCancellation" />.</summary>
    private bool startWaitCancellationDisposed;

    /// <summary>
    /// Refuses the start of a store that is not clustered while a clustered node checks in under its scheduler
    /// name, before its recovery touches that node's rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Rows that have already lapsed cost nothing: a crashed node's, which nothing will recover now that its
    /// peers are gone, or this store's own from when it was clustered. Rows that have not cost a wait until
    /// the last of them lapses, read again each second. A row that advances, or one that appears, is a node
    /// checking in: the start is refused, logged as event 3527, and the scheduler stays startable. None by the
    /// deadline, and the start goes on, logged as event 3528.
    /// </para>
    /// <para>
    /// The wait has no cap of its own. A cap shorter than a row's check-in interval would start, and recover,
    /// beside a node that is live and simply not due to check in yet, which is the damage this exists to
    /// prevent; a slow start in a configuration that is already wrong costs less. Each row bounds its own
    /// wait instead: a live node checks in within its interval and the misfire threshold of the moment the
    /// start first read its row, so a row stamped ahead of this clock is waited on no longer than that.
    /// </para>
    /// <para>
    /// A read that fails is no evidence either way, and is logged at debug. A first read that fails ends the
    /// check, since the recovery that follows needs the same database and says what is wrong with it. A wait
    /// in which every read fails starts without knowing, and says so as event 3533 rather than 3528.
    /// </para>
    /// <para>
    /// One token for the whole of it, from the first read to the last: the caller's, linked to the one
    /// <see cref="Shutdown" /> cancels. A cancellation or a shutdown anywhere in it ends it the same way, as a
    /// <see cref="Core.SchedulerStartCancelledException" />, and a start that comes once the store has shut down
    /// ends before it reads.
    /// </para>
    /// </remarks>
    /// <exception cref="Core.SchedulerStartRefusedException">A clustered node checked in while the start waited.</exception>
    /// <exception cref="Core.SchedulerStartCancelledException">
    /// The start was cancelled, or the store shut down, before the check ended: a cancellation to the caller,
    /// after which the scheduler can be started again.
    /// </exception>
    private async ValueTask RefuseStartBesideClusteredNode(CancellationToken cancellationToken)
    {
        if (StartWaitShutdownToken() is not { } storeShutdown)
        {
            throw StartCancelled(innerException: null, new CancellationToken(canceled: true), cancellationToken);
        }

        using CancellationTokenSource check = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, storeShutdown);
        try
        {
            await CheckForClusteredNode(check.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException e) when (check.IsCancellationRequested)
        {
            throw StartCancelled(e, storeShutdown, cancellationToken);
        }
    }

    /// <summary>
    /// The check <see cref="RefuseStartBesideClusteredNode" /> runs under its one token: the first read, the
    /// rows that have not lapsed, the wait, and what the wait found.
    /// </summary>
    private async ValueTask CheckForClusteredNode(CancellationToken cancellationToken)
    {
        List<SchedulerStateRecord>? rows = await ReadCheckIns(cancellationToken).ConfigureAwait(false);
        if (rows is null)
        {
            return;
        }

        Dictionary<string, DateTimeOffset> firstRead = CheckInTimes(rows);
        lastReadCheckIns = firstRead;

        if (FindRecentCheckIns(rows) is not { } recent)
        {
            return;
        }

        Logger.WaitingForRecentCheckIns(InstanceName, recent.InstanceIds, recent.Deadline);
        WaitOutcome outcome = await WaitForCheckIn(firstRead, recent, cancellationToken).ConfigureAwait(false);
        if (outcome.CheckedIn is { } checkedIn)
        {
            Logger.UnclusteredStartRefused(InstanceName, checkedIn.SchedulerInstanceId, checkedIn.CheckinTimestamp);
            throw new Core.SchedulerStartRefusedException(
                $"The scheduler '{InstanceName}' is not clustered, and node '{checkedIn.SchedulerInstanceId}' checked in under that name "
                + $"at {checkedIn.CheckinTimestamp:O} while it was starting: a clustered node runs this schedule. Starting here would "
                + "reset that node's acquired triggers and delete its in-flight firings, and the two would fire one schedule "
                + "without a shared lock. Give every process over this store the same clustering settings, give this scheduler a "
                + "name of its own, or make an admin process a cluster observer with UseClusterObserver().");
        }

        if (outcome.Unread)
        {
            Logger.StartingWithoutReadingCheckIns(InstanceName, recent.InstanceIds, recent.Deadline);
            return;
        }

        Logger.StartingAfterCheckInsLapsed(InstanceName, recent.InstanceIds);
    }

    /// <summary>
    /// The rows of a first read that have not lapsed, and how long a start waits for one of them to check in;
    /// <see langword="null" /> when every row has lapsed.
    /// </summary>
    /// <param name="InstanceIds">The rows' instance ids, as the log events name them.</param>
    /// <param name="Deadline">
    /// When the last of them lapses, each no later than its check-in interval and the misfire threshold from now.
    /// </param>
    private readonly record struct RecentCheckIns(string InstanceIds, DateTimeOffset Deadline);

    /// <summary>What a wait found.</summary>
    /// <param name="CheckedIn">The row that checked in since the first read, or <see langword="null" /> when none did.</param>
    /// <param name="Unread">Whether the wait tried to read the rows and never could.</param>
    private readonly record struct WaitOutcome(SchedulerStateRecord? CheckedIn, bool Unread);

    /// <summary>The rows that have not lapsed, and when the start stops waiting for them.</summary>
    private RecentCheckIns? FindRecentCheckIns(List<SchedulerStateRecord> rows)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset deadline = DateTimeOffset.MinValue;
        List<string> recent = [];
        foreach (SchedulerStateRecord row in rows.Where(row => LapsesAt(row) > now))
        {
            recent.Add(row.SchedulerInstanceId);

            // A row stamped ahead of this clock lapses later than its node needs to check in by.
            DateTimeOffset lapse = LapsesAt(row);
            DateTimeOffset checkedInBy = now + row.CheckinInterval + ClusterCheckinMisfireThreshold;
            DateTimeOffset rowDeadline = lapse < checkedInBy ? lapse : checkedInBy;
            deadline = rowDeadline > deadline ? rowDeadline : deadline;
        }

        return recent.Count == 0 ? null : new RecentCheckIns(string.Join(", ", recent), deadline);
    }

    /// <summary>
    /// Reads the rows each second until one of them has checked in since <paramref name="firstRead" />, or the
    /// deadline passes.
    /// </summary>
    private async ValueTask<WaitOutcome> WaitForCheckIn(
        Dictionary<string, DateTimeOffset> firstRead,
        RecentCheckIns recent,
        CancellationToken cancellationToken)
    {
        bool attempted = false;
        bool read = false;
        for (TimeSpan remaining = recent.Deadline - timeProvider.GetUtcNow(); remaining > TimeSpan.Zero; remaining = recent.Deadline - timeProvider.GetUtcNow())
        {
            await Task.Delay(remaining < RecentCheckInPollInterval ? remaining : RecentCheckInPollInterval, timeProvider, cancellationToken).ConfigureAwait(false);

            attempted = true;
            List<SchedulerStateRecord>? rows = await ReadCheckIns(cancellationToken).ConfigureAwait(false);
            if (rows is null)
            {
                continue;
            }

            read = true;
            lastReadCheckIns = CheckInTimes(rows);
            if (rows.Find(row => CheckedInSince(firstRead, row)) is { } checkedIn)
            {
                return new WaitOutcome(checkedIn, Unread: false);
            }
        }

        return new WaitOutcome(CheckedIn: null, Unread: attempted && !read);
    }

    /// <summary>
    /// A start that did not happen, rather than one that failed half-way: nothing has been set up yet, so it is
    /// still a cancellation to the caller, and the scheduler stays startable, as it does after a refusal.
    /// </summary>
    private Core.SchedulerStartCancelledException StartCancelled(
        Exception? innerException,
        CancellationToken storeShutdown,
        CancellationToken cancellationToken)
    {
        bool cancelled = cancellationToken.IsCancellationRequested;
        return new Core.SchedulerStartCancelledException(
            (cancelled ? $"The start of the scheduler '{InstanceName}' was cancelled" : $"The scheduler '{InstanceName}' was shut down")
            + " while its start checked whether a clustered node checks in under its name.",
            innerException,
            cancelled ? cancellationToken : storeShutdown);
    }

    /// <summary>
    /// The token <see cref="Shutdown" /> cancels, or <see langword="null" /> once it has disposed its source.
    /// </summary>
    private CancellationToken? StartWaitShutdownToken()
    {
        lock (startWaitGate)
        {
            return startWaitCancellationDisposed ? null : shutdownCancellation.Token;
        }
    }

    /// <summary>
    /// Cancels the token every start-up wait links in: the first thing <see cref="Shutdown" /> does. A wait
    /// still running sees its own source cancelled, and ends.
    /// </summary>
    /// <remarks>
    /// The source is read under the lock and cancelled outside it, so that the callbacks the cancellation runs,
    /// a wait's among them, never run under the lock. Only <see cref="Shutdown" /> disposes the source, after
    /// this has returned.
    /// </remarks>
    private async ValueTask CancelStartWaits()
    {
        CancellationTokenSource? source;
        lock (startWaitGate)
        {
            source = startWaitCancellationDisposed ? null : shutdownCancellation;
        }

        if (source is not null)
        {
            await source.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Disposes the source <see cref="CancelStartWaits" /> cancelled: the last thing <see cref="Shutdown" /> does.
    /// A start that comes later finds no token, and is told the store has shut down.
    /// </summary>
    private void DisposeStartWaitCancellation()
    {
        lock (startWaitGate)
        {
            if (!startWaitCancellationDisposed)
            {
                startWaitCancellationDisposed = true;
                shutdownCancellation.Dispose();
            }
        }
    }

    /// <summary>
    /// Reads the check-in rows under this unclustered store's name, and logs event 3529 once for each node
    /// whose row advanced or appeared since the last read.
    /// </summary>
    /// <remarks>
    /// Called on each misfire pass of a store that started, and reads at most once per
    /// <see cref="MisfireHandlerFrequency" />: a backlog of misfires runs passes fifty milliseconds apart. One
    /// read of <c>QRTZ_SCHEDULER_STATE</c> by scheduler name, under no lock except on SQLite. The first read
    /// that succeeds only sets the baseline,
    /// so a row is never judged against nothing. A node whose row is deleted, by its own clean shutdown or by
    /// a peer's recovery, is forgotten, and is reported again if it comes back.
    /// </remarks>
    internal async ValueTask WatchForClusteredNodes(CancellationToken cancellationToken = default)
    {
        if (Clustered || ClusterObserver)
        {
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();
        if (lastWatchedAt is { } watched && now - watched < MisfireHandlerFrequency)
        {
            return;
        }

        lastWatchedAt = now;
        List<SchedulerStateRecord>? rows = await ReadCheckIns(cancellationToken).ConfigureAwait(false);
        if (rows is null)
        {
            return;
        }

        Dictionary<string, DateTimeOffset>? previous = lastReadCheckIns;
        Dictionary<string, DateTimeOffset> current = CheckInTimes(rows);
        lastReadCheckIns = current;

        reportedClusteredNodes.RemoveWhere(instanceId => !current.ContainsKey(instanceId));
        if (previous is not { } before)
        {
            return;
        }

        // Instance ids are the table's key, so no row is reported twice in one read.
        foreach (SchedulerStateRecord row in rows.Where(row => CheckedInSince(before, row) && !reportedClusteredNodes.Contains(row.SchedulerInstanceId)))
        {
            reportedClusteredNodes.Add(row.SchedulerInstanceId);
            Logger.ClusteredNodeBesideUnclusteredScheduler(row.SchedulerInstanceId, InstanceName, row.CheckinTimestamp);
        }
    }

    /// <summary>
    /// Warns when a cluster observer's scheduler name has nothing under it in the database while other names
    /// do: event 3531, naming them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing at all under the name, rather than no check-in row: an observer of nodes that are not
    /// clustered, which is what an admin process under an external leader election is, never finds a check-in
    /// row, and a dashboard opens an observer for each scheduler it discovers, clustered or not. A name with a
    /// trigger or a job is one somebody runs. One that an admin process has already written under is missed,
    /// as is a brand-new scheduler's name, warned about until something is stored under it.
    /// </para>
    /// <para>
    /// The check-in rows first, which is one read by key and enough for an observer of a cluster. The names in
    /// the database, three tables, only when there are none. They are compared without regard to case: on a
    /// database that compares names so, a name that differs only in case reads the nodes' rows, and warning
    /// about it would be wrong. Best effort: a failure is logged at debug and leaves the observer as it was.
    /// </para>
    /// </remarks>
    private async ValueTask WarnIfObservedNameIsAbsent(CancellationToken cancellationToken)
    {
        List<string> names;
        try
        {
            names = await ExecuteWithoutLock<List<string>>(async conn =>
            {
                List<SchedulerStateRecord> checkIns = await Delegate.SelectSchedulerStateRecords(conn, instanceId: null, cancellationToken).ConfigureAwait(false);
                return checkIns.Count > 0 ? [] : await Delegate.SelectSchedulerNames(conn, cancellationToken).ConfigureAwait(false);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.SchedulerNamesUnreadable(InstanceName, e.Message, e);
            return;
        }

        if (names.Count == 0 || names.Exists(name => string.Equals(name, InstanceName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        names.Sort(StringComparer.Ordinal);
        Logger.ObservedSchedulerNameAbsent(InstanceName, "'" + string.Join("', '", names) + "'");
    }

    /// <summary>
    /// The rows under this store's scheduler name, or <see langword="null" /> when they could not be read,
    /// which is logged at debug.
    /// </summary>
    /// <remarks>
    /// A read that fails once <paramref name="cancellationToken" /> is cancelled ended because of it, whatever
    /// the failure says: a shutdown that lands during a read also closes the lock the read holds on SQLite,
    /// and that failure would otherwise pass for an unreadable row. It is the cancellation, then.
    /// </remarks>
    private async ValueTask<List<SchedulerStateRecord>?> ReadCheckIns(CancellationToken cancellationToken)
    {
        try
        {
            return await ExecuteWithoutLock(conn => Delegate.SelectSchedulerStateRecords(conn, instanceId: null, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.CheckInsUnreadable(InstanceName, e.Message, e);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new OperationCanceledException("The read of the check-in rows was cancelled.", e, cancellationToken);
        }
    }

    /// <summary>
    /// When the cluster would judge a row's node failed, by the row alone: its last check-in, the interval it
    /// promised, and this store's misfire threshold, as an observer judges it.
    /// </summary>
    private DateTimeOffset LapsesAt(SchedulerStateRecord row)
    {
        return row.CheckinTimestamp + row.CheckinInterval + ClusterCheckinMisfireThreshold;
    }

    /// <summary>Whether a row's node checked in after <paramref name="before" /> was read: a later time, or a row that was not there.</summary>
    private static bool CheckedInSince(Dictionary<string, DateTimeOffset> before, SchedulerStateRecord row)
    {
        return !before.TryGetValue(row.SchedulerInstanceId, out DateTimeOffset then) || row.CheckinTimestamp > then;
    }

    private static Dictionary<string, DateTimeOffset> CheckInTimes(List<SchedulerStateRecord> rows)
    {
        Dictionary<string, DateTimeOffset> times = new(rows.Count, StringComparer.Ordinal);
        foreach (SchedulerStateRecord row in rows)
        {
            times[row.SchedulerInstanceId] = row.CheckinTimestamp;
        }

        return times;
    }
}