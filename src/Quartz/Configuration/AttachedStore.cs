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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Diagnostics;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Util;

namespace Quartz.Configuration;

/// <summary>
/// One database this process has been pointed at, and the windows onto the schedulers found in it.
/// </summary>
/// <remarks>
/// <para>
/// The store is the whole of the reach: nothing is asked of the processes that run these schedulers,
/// no port is opened towards them, and they are not changed in any way. What is read is what they
/// wrote — their jobs, their triggers, their fired-trigger rows, their check-ins, and their execution
/// history when they keep it here.
/// </para>
/// <para>
/// Two things are built from the one recipe the caller gave. A <em>probe</em> — a container holding
/// the connection provider and the driver delegate, and no scheduler at all — which is what discovery
/// runs through and what a window's history is read with, because neither question belongs to any one
/// scheduler name. And one <em>window</em> per discovered name: a real scheduler over the same store,
/// built through <see cref="ISchedulerRuntime.Add" /> and never started — its store refuses to be — whose
/// thread pool creates no threads.
/// </para>
/// <para>
/// A name that this process already has a scheduler under is refused, naming both — the window would
/// be a second scheduler wearing one name, and every page that resolves a scheduler by name would
/// reach whichever was bound first. Refusing one window does not stop the others: an attached store
/// holding one colliding name is still worth every other name in it.
/// </para>
/// </remarks>
internal sealed class AttachedStore : IAsyncDisposable
{
    /// <summary>
    /// The instance id a window's store carries.
    /// </summary>
    /// <remarks>
    /// A window writes no check-in row and no fired-trigger row, so this never reaches the database.
    /// It is set all the same, because the default for a non-clustered store is
    /// <c>NON_CLUSTERED</c> — the id a leader presents — and a window is emphatically not one. The
    /// node listing excludes an observer whatever its id, so this cannot be mistaken for a worker
    /// even if a worker happens to carry the same string.
    /// </remarks>
    internal const string WindowInstanceId = "WINDOW";

    /// <summary>
    /// The scheduler name the probe's own container is registered under.
    /// </summary>
    /// <remarks>
    /// Nothing is ever built under it — the probe holds a connection provider and a driver delegate and
    /// no scheduler — but a container has to name the scheduler whose parts it is registering, and the
    /// name reaches the database in nothing the probe issues: discovery names no scheduler, and the
    /// history statements take theirs from the query.
    /// </remarks>
    private const string ProbeSchedulerName = "quartz-attached-store-probe";

    private readonly IServiceProvider application;
    private readonly Action<IPersistentStoreBuilder> configure;
    private readonly ILogger<AttachedStore> logger;
    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>
    /// The scheduler names this target has already decided about, whether a window was opened or the
    /// name was refused. Read and written under <see cref="gate" />.
    /// </summary>
    private readonly Dictionary<string, byte> windows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The scheduler names in this database that will never become windows here, and why.
    /// </summary>
    /// <remarks>
    /// Only a name that collides with a scheduler of this process is refused for good; any other failure
    /// to open a window is tried again next round and is not here. Nothing in the product reads this —
    /// what an operator reads is the log line, event 4027, which carries the same text. It is kept as data
    /// for the tests that assert a refusal, and for whoever is looking at this object in a debugger.
    /// </remarks>
    private readonly Dictionary<string, string> refusals = new(StringComparer.OrdinalIgnoreCase);

    private ServiceProvider? probe;
    private IDbProvider? dbProvider;
    private IDriverDelegate? driverDelegate;
    private bool disposed;

    /// <param name="target">The name this store was attached under, which names its windows.</param>
    /// <param name="configure">
    /// The store recipe, which is the cluster's own: the dialect, the table prefix, the serializer and
    /// any custom trigger serializers. A window that read the blobs with a different configuration
    /// would fail on the first trigger it did not recognise. Its connections may come from the
    /// application's container — a registered or keyed <c>DbDataSource</c>, or a connection string named
    /// in its configuration — which the probe and every window look through after their own.
    /// </param>
    /// <param name="application">The container the windows are added to and read from.</param>
    public AttachedStore(string target, Action<IPersistentStoreBuilder> configure, IServiceProvider application)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(application);

        Target = target;
        this.configure = configure;
        this.application = application;
        logger = application.GetService<ILoggerFactory>() is { } factory
            ? factory.CreateLogger<AttachedStore>()
            : LogProvider.CreateLogger<AttachedStore>();
    }

    /// <summary>
    /// The name this store was attached under. Half of a window's identity, and the half that says
    /// which database a scheduler name was found in.
    /// </summary>
    public string Target { get; }

    /// <inheritdoc cref="refusals" />
    public IReadOnlyDictionary<string, string> Refusals => refusals;

    /// <summary>
    /// The history this store keeps, or <see langword="null" /> when the recipe did not ask for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One store for every window of this target rather than one each: the three history tables are keyed
    /// by scheduler name and every query carries one, so a second instance would only be a second
    /// connection doing the same work.
    /// </para>
    /// <para>
    /// It never writes, so it never sweeps: retention is the cluster's own nodes' business, and a
    /// dashboard deleting a cluster's history because its own window was shorter would be a surprise
    /// nobody asked for. Reads still apply the age bound, as they do everywhere.
    /// </para>
    /// </remarks>
    public IExecutionHistoryStore? History { get; private set; }

    /// <summary>
    /// Every scheduler name this database holds anything under.
    /// </summary>
    /// <remarks>
    /// Sorted ordinally, as the paged queries over a job store are, so that two runs of the same
    /// discovery produce the same listing.
    /// </remarks>
    public async ValueTask<List<string>> Discover(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        Probe();

        DbConnection connection = dbProvider!.CreateConnection();
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            // Owning nothing: the connection is disposed above and there is no transaction to commit.
            // Discovery is a read of three tables and must not take the trigger lock — a dashboard
            // looking for scheduler names has no business making a cluster wait.
            ConnectionAndTransactionHolder holder = new(connection, transaction: null, ownsResources: false);
            List<string> names = await driverDelegate!.SelectSchedulerNames(holder, cancellationToken).ConfigureAwait(false);

            names.Sort(static (left, right) => string.CompareOrdinal(left, right));
            return names;
        }
    }

    /// <summary>
    /// Discovers the scheduler names in this database and builds a window for each one this process
    /// does not have yet.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Safe to call again: a name that already has a window is skipped, so the timer costs one query
    /// and nothing else once a database has settled. Nothing is ever removed — a scheduler whose rows
    /// were deleted is a window with an empty schedule, which is a truthful page, and removing it under
    /// an operator who is reading it is not.
    /// </para>
    /// <para>
    /// A name this process already has a scheduler under is refused for good, naming both. Any other
    /// failure to build a window is logged for that name, left for the next round to try again, and
    /// does not stop this round opening the names after it.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">The cancellation instruction.</param>
    /// <returns>The names windows were built for by this call.</returns>
    public async ValueTask<List<string>> Synchronize(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<string> discovered = await Discover(cancellationToken).ConfigureAwait(false);
            List<string> added = [];

            ISchedulerRuntime runtime = application.GetRequiredService<ISchedulerRuntime>();
            SchedulerWindowRegistry registry = application.GetRequiredService<SchedulerWindowRegistry>();

            foreach (string schedulerName in discovered)
            {
                if (windows.ContainsKey(schedulerName))
                {
                    continue;
                }

                // Asked of the runtime before the window is built rather than read off the failure
                // afterwards: Add reports a taken name and a recipe that would not build as the same
                // SchedulerConfigException, and only a taken name stays taken. A name that is taken
                // between this question and Add is a failure like any other this round, and is refused
                // here on the next.
                if ((runtime as SchedulerRuntime)?.NameCollision(schedulerName) is { } collision)
                {
                    Refuse(schedulerName, collision);
                    continue;
                }

                try
                {
                    await runtime.Add(schedulerName, quartz => Recipe(quartz, schedulerName), SchedulerAddOptions.WithoutStarting, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception failure)
                {
                    // Not decided: options that did not validate, a database that refused this name's
                    // store, anything else the build threw. Logged for this name and left out of the
                    // names decided about, so the next round tries again; and the round goes on, because
                    // one name that cannot be a window this time does not cost the operator the rest of
                    // the database.
                    logger.AttachedStoreWindowFailed(Target, schedulerName, failure);
                    continue;
                }

                windows[schedulerName] = 0;
                registry.Add(schedulerName, Target);
                added.Add(schedulerName);
                logger.AttachedStoreWindowOpened(Target, schedulerName);
            }

            return added;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Records that <paramref name="schedulerName" /> will never be a window here, because this process
    /// already has a scheduler under it, and says so.
    /// </summary>
    /// <remarks>
    /// Recorded as decided, so the next round neither tries again nor logs again: the name stays taken
    /// for as long as the scheduler holding it does, which is the life of the process for a container
    /// registration.
    /// </remarks>
    private void Refuse(string schedulerName, string collision)
    {
        string problem =
            $"'{Target}/{schedulerName}' cannot be shown: this process already has a scheduler named "
            + $"'{schedulerName}', and two schedulers under one name is a name that resolves to "
            + $"whichever was bound first. {collision}";

        windows[schedulerName] = 0;
        refusals[schedulerName] = problem;
        logger.AttachedStoreWindowRefused(Target, schedulerName, problem);
    }

    /// <summary>
    /// What a window is: the cluster's store, no threads, an observer's reading of the check-ins, and this
    /// target's history.
    /// </summary>
    private void Recipe(IQuartzBuilder quartz, string schedulerName)
    {
        quartz.ConfigureScheduler(static options => options.InstanceId = WindowInstanceId);

        // No threads at all: a window runs nothing. This is not what stops one being started — a start
        // reaches the job store's start-up, and its recovery of the cluster's rows, before the thread
        // pool is asked for anything. The observer flag below is.
        quartz.UseThreadPool<ZeroSizeThreadPool>();

        // The window's history is this target's, the one object ExecutionHistoryLookup answers for it, so its
        // recorder, GetJobHealth and GetExecutionHistoryStore() read what the dashboard reads, by the ages the
        // application stated, through a store that refuses writes (#4584, #4585). A store of the window's own
        // container would know none of those ages. Registered before the store, so UseExecutionHistory()'s TryAdd
        // keeps it; an instance, so the window's container never disposes it, and this stays its owner. The
        // window's recorder is never told anything to write: its start is refused, and a resume applies no misfire
        // while its scheduler is not running.
        if (History is { } history)
        {
            quartz.Services.AddKeyedSingleton(schedulerName, history);
        }

        quartz.UsePersistentStore(store =>
        {
            configure(store);

            // Last, so it cannot be turned off by the recipe, and through the switch an application's
            // own admin process uses (#4519). It makes the store refuse to start — a start would recover
            // the cluster's in-flight firings as though this process were a node that had crashed — and
            // it keeps the window out of the node listing, where it would report a cluster as running
            // because a dashboard is watching it.
            store.UseClusterObserver();
        });
    }

    /// <summary>
    /// Builds the probe container on first use: the connection provider, the driver delegate, and the
    /// history store when the recipe asked for one.
    /// </summary>
    /// <remarks>
    /// The delegate is initialized here rather than by a job store, because there is no job store: the
    /// two questions the probe answers — which schedulers are in this database, and what did they run —
    /// belong to the database rather than to any one scheduler name.
    /// </remarks>
    private void Probe()
    {
        if (probe is not null)
        {
            return;
        }

        ServiceCollection services = [];

        // Where a log line goes is the application's decision, and discovery's lines should land where
        // the rest of Quartz's do. The clock likewise: a test that moves the application's forward must
        // move the history's retention floor with it.
        if (application.GetService<ILoggerFactory>() is { } loggerFactory)
        {
            services.AddSingleton(loggerFactory);
        }

        if (application.GetService<TimeProvider>() is { } timeProvider)
        {
            services.AddSingleton(timeProvider);
        }

        new QuartzBuilder(services, schedulerKey: null)
            .ConfigureScheduler(static options => options.InstanceName = ProbeSchedulerName)
            .UsePersistentStore(configure);

        services.AddQuartzScheduler();

        // The connections likewise: the recipe is the nodes' own, and theirs very often takes a data source
        // the application registered, its settings, or a connection string named in its configuration. The
        // link is what the store builder looks through after this container, as it does in a window (#4518).
        // Built once the recipe has run, so an options type the recipe configured itself is read here.
        // What it resolves in the application stays the application's, and disposing the probe leaves it.
        services.AddSingleton(ApplicationLink.Beside(application, services));

        ServiceProvider built = services.BuildServiceProvider();
        try
        {
            AdoJobStoreOptions storeOptions = built.GetRequiredService<IOptions<AdoJobStoreOptions>>().Value;
            IDbProvider provider = built.GetRequiredService<IDbProvider>();
            IDriverDelegate driver = built.GetRequiredService<IDriverDelegate>();

            driver.Initialize(new DriverDelegateContext
            {
                UseProperties = storeOptions.StoreJobDataAsStrings,
                TablePrefix = storeOptions.TablePrefix ?? "",
                SchedulerName = ProbeSchedulerName,
                InstanceId = WindowInstanceId,
                DbProvider = provider,
                TypeLoader = built.GetRequiredService<ITypeLoader>(),
                ObjectSerializer = built.GetService<IObjectSerializer>(),
                TriggerPersistenceDelegates = built.GetServices<ITriggerPersistenceDelegate>().ToArray(),
                TimeProvider = built.GetRequiredService<TimeProvider>(),
                CommandTimeout = storeOptions.CommandTimeout,
                LoggerFactory = built.GetRequiredService<ILoggerFactory>(),
            });

            if (storeOptions.ExecutionHistory)
            {
                // Built over the probe's provider and delegate, and over the application's history
                // bounds: what a dashboard shows of a cluster's history is the dashboard's window on it,
                // and a second set of bounds nobody configured would be a page whose age limit nothing
                // explained. A store that only reads, because a window writes and sweeps nothing: of those
                // bounds it applies only the ages the application stated, so an unstated default never
                // hides rows the nodes still keep (#4585), and it refuses writes, so this process never
                // sweeps the nodes' rows by those bounds. The one store a window's history is read through.
                History = new AdoExecutionHistoryStore(
                    provider,
                    driver,
                    application.GetService<IOptions<ExecutionHistoryOptions>>() ?? Options.Create(new ExecutionHistoryOptions()),
                    Options.Create(new QuartzSchedulerOptions { InstanceName = ProbeSchedulerName }),
                    built.GetRequiredService<TimeProvider>(),
                    built.GetRequiredService<ILoggerFactory>())
                {
                    ReadOnlyReason = $"it is a dashboard's window onto the attached store '{Target}', which runs nothing to record",
                };
            }

            dbProvider = provider;
            driverDelegate = driver;
            probe = built;
        }
        catch (OptionsValidationException failure)
        {
            built.Dispose();

            // The same translation everything else that builds a scheduler from a recipe makes: options
            // validation is how configuration is checked, and its exception is an implementation detail
            // of that rather than something an application attaching a store should have to catch.
            throw new SchedulerConfigException(
                $"The store attached as '{Target}' is not configured correctly: {string.Join(" ", failure.Failures)}",
                failure);
        }
        catch
        {
            built.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        // The windows are the runtime's and go down with it or with the host; this owns the probe, and
        // the probe owns a connection provider of its own. Not a data source it took from the application:
        // the probe's container did not create that one, so disposing the probe leaves it open.
        (History as IDisposable)?.Dispose();

        if (probe is not null)
        {
            await probe.DisposeAsync().ConfigureAwait(false);
            probe = null;
        }

        gate.Dispose();
    }
}
