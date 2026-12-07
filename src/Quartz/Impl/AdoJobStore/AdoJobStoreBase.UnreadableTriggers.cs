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

using System.Data.Common;
using System.Runtime.ExceptionServices;

using Quartz.Extensibility;

namespace Quartz.Impl.AdoJobStore;

/// <summary>
/// The triggers a read of several keys turned back into triggers, and the keys whose rows it could not.
/// </summary>
/// <param name="Triggers">The triggers read, by key. A key with no row is absent, as from any read.</param>
/// <param name="Unreadable">
/// The keys whose stored row could not be turned back into a trigger, each stored <c>ERROR</c> where it was
/// still in the state the reader held it in; <see langword="null" /> when every row read.
/// </param>
internal readonly record struct TriggersRead(Dictionary<TriggerKey, IOperableTrigger> Triggers, HashSet<TriggerKey>? Unreadable)
{
    public static TriggersRead Empty => new(new Dictionary<TriggerKey, IOperableTrigger>(), null);

    /// <summary>Whether <paramref name="triggerKey" /> was left out because its row could not be read.</summary>
    public bool WasUnreadable(TriggerKey triggerKey) => Unreadable is not null && Unreadable.Contains(triggerKey);
}

internal abstract partial class AdoJobStoreBase
{
    /// <summary>
    /// Whether a failure to read stored triggers is a row's own, which reading that row again meets again,
    /// rather than the database's.
    /// </summary>
    /// <remarks>
    /// A row that cannot be turned back into a trigger fails on this side of the connection: a cron
    /// expression the parser refuses, a job data map that does not deserialize, a type with no persistence
    /// delegate. A failure that carries a <see cref="DbException" /> anywhere in its chain, a transient one
    /// and a cancellation are the database's or the caller's, and are left to fail the operation as
    /// before.
    /// </remarks>
    private bool IsUnreadableRow(Exception exception)
    {
        if (exception is OperationCanceledException)
        {
            return false;
        }

        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is DbException)
            {
                return false;
            }
        }

        return !IsTransient(exception);
    }

    /// <summary>
    /// Reads <paramref name="keys" /> one at a time, after a read of them together failed on a row that
    /// cannot be turned back into a trigger, and stores <c>ERROR</c> each one whose own read fails so.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One such row fails the read of every trigger beside it, and a due one is first in fire-time order on
    /// every pass: before this, it stopped acquisition, the misfire pass and a serial job's completion for
    /// every trigger, not for its own. Parked, it costs its own trigger, which
    /// <see cref="IScheduler.ResetTriggerFromErrorState" /> returns once its row is fixed.
    /// </para>
    /// <para>
    /// A batch that reads is one read, as before: this runs only after it failed. A single key's failure
    /// is that key's own read, so it is parked without reading it again.
    /// </para>
    /// </remarks>
    /// <param name="conn">The caller's transaction, which the parks join.</param>
    /// <param name="keys">The keys the failed read asked for.</param>
    /// <param name="readOne">One key's read, or <see langword="null" /> where it has no row.</param>
    /// <param name="heldIn">The state the caller holds the rows in, which a park moves them from.</param>
    /// <param name="batchFailure">How the read of all of them failed.</param>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    private async ValueTask<TriggersRead> ReadEachParkingUnreadable(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        Func<TriggerKey, ValueTask<IOperableTrigger?>> readOne,
        StoredTriggerState heldIn,
        Exception batchFailure,
        CancellationToken cancellationToken)
    {
        Dictionary<TriggerKey, IOperableTrigger> read = new(keys.Count);
        HashSet<TriggerKey>? unreadable = null;

        if (keys.Count == 1)
        {
            await ParkUnreadableTrigger(conn, keys[0], heldIn, batchFailure, cancellationToken).ConfigureAwait(false);
            return new TriggersRead(read, [keys[0]]);
        }

        foreach (TriggerKey key in keys)
        {
            try
            {
                if (await readOne(key).ConfigureAwait(false) is { } trigger)
                {
                    read[key] = trigger;
                }
            }
            catch (Exception e) when (IsUnreadableRow(e))
            {
                await ParkUnreadableTrigger(conn, key, heldIn, e, cancellationToken).ConfigureAwait(false);
                (unreadable ??= []).Add(key);
            }
        }

        return new TriggersRead(read, unreadable);
    }

    /// <summary>
    /// <see cref="ReadEachParkingUnreadable" /> for <c>WAITING</c> rows read through
    /// <see cref="IDriverDelegate.SelectTrigger" />, answering the triggers read in the order of
    /// <paramref name="keys" />: the misfire pass and a serial job's completion read late triggers in
    /// fire-time order.
    /// </summary>
    private async ValueTask<List<IOperableTrigger>> ReadWaitingInOrderParkingUnreadable(
        ConnectionAndTransactionHolder conn,
        List<TriggerKey> keys,
        Exception batchFailure,
        CancellationToken cancellationToken)
    {
        TriggersRead read = await ReadEachParkingUnreadable(
            conn,
            keys,
            key => Delegate.SelectTrigger(conn, key, cancellationToken),
            StoredTriggerState.Waiting,
            batchFailure,
            cancellationToken).ConfigureAwait(false);

        List<IOperableTrigger> triggers = new(read.Triggers.Count);
        foreach (TriggerKey key in keys)
        {
            if (read.Triggers.TryGetValue(key, out IOperableTrigger? trigger))
            {
                triggers.Add(trigger);
            }
        }

        return triggers;
    }

    /// <summary>
    /// Stores <c>ERROR</c> a trigger whose row cannot be turned back into a trigger, from the state its reader
    /// holds it in, and tells the listeners once that has committed.
    /// </summary>
    /// <remarks>
    /// A row that has left <paramref name="heldIn" /> meanwhile is left as it is: another node moved it, and
    /// the next read that meets it decides again. A park that fails leaves <paramref name="reason" /> to fail
    /// the operation, as the read failed it before.
    /// </remarks>
    private async ValueTask ParkUnreadableTrigger(
        ConnectionAndTransactionHolder conn,
        TriggerKey triggerKey,
        StoredTriggerState heldIn,
        Exception reason,
        CancellationToken cancellationToken)
    {
        int updated;
        try
        {
            updated = await Delegate.UpdateTriggerStateFromOtherState(conn, triggerKey, StoredTriggerState.Error, heldIn, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Logger.TriggerErrorStateUpdateFailed(e);
            ExceptionDispatchInfo.Throw(reason);
            throw;
        }

        if (updated == 0)
        {
            return;
        }

        Logger.UnreadableTriggerParkedInError(triggerKey, reason);
        conn.NotifyAfterCommit((notifier, token) => notifier.NotifySchedulerListenersTriggerInError(triggerKey, token));
    }
}
