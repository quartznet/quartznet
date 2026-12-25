using System.Collections.Concurrent;

using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;
using Quartz.Impl.AdoJobStore;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/lock-handler.md.
/// </summary>
public static class LockHandlerSamples
{
    #region sample_extend_lock_handler_handler

    public sealed class LeaseLockHandler(ILeaseService leases) : ILockHandler
    {
        private readonly ConcurrentDictionary<(Guid, SchedulerLock), ILease> held = new();
        private string schedulerName = "";

        public bool RequiresConnection => false;

        public void Initialize(LockHandlerContext context)
        {
            schedulerName = context.SchedulerName;
        }

        public async ValueTask<bool> AcquireLock(
            Guid requestorId,
            ConnectionAndTransactionHolder? conn,
            SchedulerLock lockKind,
            CancellationToken cancellationToken = default)
        {
            if (held.ContainsKey((requestorId, lockKind)))
            {
                return false; // this requestor has it already
            }

            // waits until the lease is free, and throws when it cannot get it
            held[(requestorId, lockKind)] = await leases.Acquire(
                $"{schedulerName}/{lockKind}", cancellationToken);
            return true;
        }

        public async ValueTask ReleaseLock(
            Guid requestorId,
            SchedulerLock lockKind,
            CancellationToken cancellationToken = default)
        {
            if (held.TryRemove((requestorId, lockKind), out ILease? lease))
            {
                await lease.Release(cancellationToken);
            }
        }
    }

    #endregion

    public static void Register(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_extend_lock_handler_register

        // Program.cs
        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UsePostgres(connectionString);
            store.UseClustering();
            store.UseLockHandler<LeaseLockHandler>();
        }));

        #endregion
    }

    public interface ILeaseService
    {
        ValueTask<ILease> Acquire(string name, CancellationToken cancellationToken);
    }

    public interface ILease
    {
        ValueTask Release(CancellationToken cancellationToken);
    }
}
