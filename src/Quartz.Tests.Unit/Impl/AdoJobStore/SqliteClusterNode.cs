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

using Quartz.Impl.AdoJobStore;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// Makes a store on a SQLite file a node of a cluster, which a SQLite store refuses to be configured as.
/// </summary>
internal static class SqliteClusterNode
{
    /// <summary>
    /// Has the store check in beside its other work, once it has initialized. A test that only calls
    /// <see cref="AdoJobStoreBase.CheckIn" /> by hand can set <see cref="AdoJobStoreBase.Clustered" /> alone.
    /// </summary>
    public static void JoinCluster(this AdoJobStoreBase store)
    {
        store.LockHandler = new WriteLockOfTheTransaction();
        store.Clustered = true;
    }

    /// <summary>
    /// The lock of a SQLite node: the transaction itself, which holds the file's write lock from its start and so
    /// excludes every other transaction, of this node and of the others.
    /// </summary>
    /// <remarks>
    /// The store's own handler for SQLite is a gate in the process, taken before the transaction starts. A check-in
    /// takes its lock with its transaction open, as row locks are taken. With the gate, it can wait for an operation
    /// that has the gate and waits for the check-in's transaction to end, until SQLite gives up after 30 seconds.
    /// </remarks>
    private sealed class WriteLockOfTheTransaction : ILockHandler
    {
        public bool RequiresConnection => true;

        public ValueTask<bool> AcquireLock(
            Guid requestorId,
            ConnectionAndTransactionHolder? conn,
            SchedulerLock lockKind,
            CancellationToken cancellationToken = default) => new(true);

        public ValueTask ReleaseLock(Guid requestorId, SchedulerLock lockKind, CancellationToken cancellationToken = default) => default;
    }
}
