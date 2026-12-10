using System.Collections.Specialized;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Core;
using Quartz.Diagnostics;
using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Serialization.SystemTextJson;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Configuration;

/// <summary>
/// Registers a scheduler's object graph as ordinary services, so the container — not a reflective
/// factory — is what constructs a scheduler.
/// </summary>
/// <remarks>
/// <para>
/// A scheduler's parts are registered under the scheduler's own name as the service key, which is the
/// container's native way to express "several of these, told apart by name". The default scheduler is
/// registered without a key, so <c>GetRequiredService&lt;IScheduler&gt;()</c> keeps meaning what it
/// always did.
/// </para>
/// <para>
/// This is what makes named schedulers ordinary rather than special. Previously a named scheduler could
/// not register its own job store or thread pool, because a container holds one registration per service
/// type and the name was not known to the container at all; names existed only in
/// <see cref="ISchedulerRepository"/>, after the fact. Everything named therefore had to be deferred and
/// filtered by name at resolution time. With the name as the service key, each scheduler simply has its
/// own registrations, and the repository goes back to being a lookup of live schedulers rather than a
/// registry that construction depends on.
/// </para>
/// <para>
/// Every component is registered with <c>TryAdd</c>, so anything the application registered first wins.
/// That is what makes "bring your own job store / thread pool / serializer" work without type-name strings.
/// The parts of one scheduler's graph are also recorded as its defaults, so a part chosen after them
/// replaces one rather than losing to it — see <see cref="SchedulerParts" />.
/// </para>
/// </remarks>
internal static class QuartzServiceRegistration
{
    /// <summary>
    /// Registers services shared by every scheduler in the container. Safe to call repeatedly.
    /// </summary>
    public static IServiceCollection AddQuartzSharedServices(this IServiceCollection services)
    {
        services.AddQuartzOptionsValidation();

        // The logger a Quartz component is injected, and nothing else from the logging stack. This used
        // to be AddLogging(), which also registers ILoggerFactory -> LoggerFactory and the filter
        // options behind it; Quartz references only Microsoft.Extensions.Logging.Abstractions now, and
        // could not register that factory even if it wanted to (#3730).
        //
        // Nor should it. Every registration here is a TryAdd, so the first one wins, and a factory
        // registered by AddQuartz would beat the services.AddLogging(b => b.AddConsole()) an application
        // writes after it — the providers would be dropped and nothing would say so. Where log lines go
        // is the application's to decide, whichever line it decides it on; QuartzLogger<T> reads the
        // decision when it is constructed rather than requiring it to have been made first.
        services.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(QuartzLogger<>)));

        // Job execution metrics. Built from the container's IMeterFactory when it has one — every
        // application on the generic host calls AddMetrics() for itself — so the measurements belong to
        // this container rather than to the process, and two hosts in one test run can be told apart.
        services.TryAddSingleton(static provider => new Meters(provider.GetService<IMeterFactory>()));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITypeLoader, SimpleTypeLoader>();

        // The type loader is container-wide, and so are its options. An alias naming a type nothing can
        // load is only ever consulted when a name is about to become a type, which on the usual path is
        // the first job read out of the store — so it is validated at startup instead, where it can be
        // reported as the configuration mistake it is.
        services.ValidateOnStart<TypeLoaderOptions>(schedulerName: null);

        // The repository belongs to this container and nothing else. It has no process-wide instance any
        // more, so "which repository am I in" is answered by which container built the scheduler rather
        // than by how it was built.
        services.TryAddSingleton<ISchedulerRepository, SchedulerRepository>();

        // What the container was told to register, which the repository cannot know - it holds
        // schedulers, and a registration nothing has resolved yet has none. Listing tenants must not
        // start them, so the two are read together rather than by building everything registered.
        services.TryAddSingleton<ContainerSchedulerRegistry>();

        // Which of those schedulers are windows onto somebody else's store rather than schedulers this
        // process runs. Empty in every container that attached none, and registered unconditionally
        // because the listing and the health check both ask it on paths that exist either way.
        services.TryAddSingleton<SchedulerWindowRegistry>();

        // And every target a scheduler of another process is reached through - an HTTP target, an
        // attached store, an agent, a detected cluster - which is where a key's history and events are
        // asked for. Written at run time as well as at start-up, so it is a registry rather than a
        // registration, and empty in every container that reaches no other process.
        services.TryAddSingleton<SchedulerTargets>();

        // And the schedulers the container was never told about, added after it was built. One object
        // answers both interfaces because they are one question asked twice: a listing that omitted the
        // runtime tenants would be wrong, and a second registry to be merged with the first at every
        // call site is how it would come to be wrong. Registered whether or not anything ever adds a
        // scheduler - it resolves nothing and opens nothing until it is asked to.
        services.TryAddSingleton<SchedulerRuntime>();
        services.TryAddSingleton<ISchedulerRegistry>(static provider => provider.GetRequiredService<SchedulerRuntime>());
        services.TryAddSingleton<ISchedulerRuntime>(static provider => provider.GetRequiredService<SchedulerRuntime>());

        // "Another scheduler shares this database" is only knowable here, one level above the store.
        services.TryAddSingleton<SharedDatabaseValidator>();

        // Which jobs need attention, judged once per scheduler name for the whole container: the health check and
        // every in-process reader share the instant a never-succeeded job is judged from and the index of the
        // windows jobs declare, so they answer alike (#4502). Holds nothing until it is asked.
        services.TryAddSingleton<JobHealthEvaluators>();

        // The firing a component is serving, for components that are not handed the execution context.
        // Container-wide because a firing is a property of the asynchronous flow rather than of one
        // scheduler: a flow is inside at most one of them, whichever scheduler started it.
        services.TryAddSingleton<IJobExecutionContextAccessor, JobExecutionContextAccessor>();

        // The container-wide set of trigger and calendar serializers, holding the built-in types. This is
        // what the parts of Quartz that are not tied to one scheduler read — the HTTP API, the dashboard
        // and the HTTP client all serialize triggers without knowing which scheduler they came from — so
        // a custom serializer that should be visible there is registered here rather than through one
        // scheduler's UseSystemTextJsonSerializer callback.
        services.TryAddSingleton<SystemTextJsonSerializerRegistry>();

        // The descriptions of the ADO.NET drivers Quartz ships, added last so that a driver described in
        // code or by quartz.dbprovider.* keys — both of which register earlier — wins over a built-in of
        // the same name. Resolution walks the registrations in order.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<DbMetadataFactory, BuiltInDbMetadataFactory>(
                static _ => new BuiltInDbMetadataFactory()));

        // One resolver per container, so its cache of resolved descriptions cannot leak one container's
        // idea of a provider name into another's.
        services.TryAddSingleton<DbMetadataResolver>();

        return services;
    }

    /// <summary>
    /// Registers one scheduler's object graph.
    /// </summary>
    /// <param name="services">The service collection to register into.</param>
    /// <param name="schedulerName">
    /// The scheduler's name, used both as the service key and as the options name, or
    /// <see langword="null"/> for the default scheduler. The default scheduler is registered without a
    /// service key and reads unnamed options.
    /// </param>
    public static IServiceCollection AddQuartzScheduler(this IServiceCollection services, string? schedulerName = null)
    {
        services.AddQuartzSharedServices();

        // Recorded here rather than beside the named registrations because this is the one call every
        // road to a default scheduler passes through - AddQuartz(), the standalone builder, and a caller
        // registering the graph by hand. A named scheduler is added to the registry by AddQuartz(name),
        // which is where a duplicate name is refused.
        if (schedulerName is null)
        {
            SchedulerNameRegistry.For(services).AddDefault();
        }

        // Every scheduler resolves these three, so a bad value in any of them is a mistake the host can
        // report at startup instead of leaving for whichever component reads it first — and in
        // QuartzOptions' case, instead of never reporting it at all, since a key nothing reads produces
        // no symptom. The store, clustering and data-source options are declared where they are chosen,
        // since a scheduler that did not choose them never reads them.
        services.ValidateOnStart<QuartzOptions>(schedulerName);
        services.ValidateOnStart<QuartzSchedulerOptions>(schedulerName);
        services.ValidateOnStart<ThreadPoolOptions>(schedulerName);

        // The default scheduler has no key, so plain resolution finds it. Named schedulers are keyed by
        // name, which is also their options name.
        object? key = schedulerName;

        // Every part below is a default, recorded as one as it goes in: a part chosen after this - by
        // ConfigureAllQuartzSchedulers once this scheduler is registered, or by a second AddQuartz() for
        // the default scheduler - replaces it rather than losing to it. See SchedulerParts.
        JobFactoryDescriptor.TryAddDefault(services, key, typeof(MicrosoftDependencyInjectionJobFactory), static (provider, key) =>
            ActivatorUtilities.CreateInstance<MicrosoftDependencyInjectionJobFactory>(Scoped(provider, key)));

        services.TryAddKeyed<IJobRunShellFactory>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<StdJobRunShellFactory>(Scoped(provider, key)));

        services.TryAddKeyed<IInstanceIdGenerator>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<SimpleInstanceIdGenerator>(Scoped(provider, key)));

        services.TryAddKeyed<ISchedulerSignaler>(key, static (provider, key) =>
            new LazySchedulerSignaler(provider, new SchedulerKey(key)));

        services.TryAddKeyed<IThreadPool>(key, static (provider, key) =>
        {
            var options = provider.GetSchedulerOptions<ThreadPoolOptions>(key);
            var threadPool = ActivatorUtilities.CreateInstance<DefaultThreadPool>(Scoped(provider, key));
            threadPool.MaxConcurrency = options.MaxConcurrency;
            return threadPool;
        });

        services.TryAddKeyed<IJobStore>(key, static (provider, key) =>
        {
            var jobStore = ActivatorUtilities.CreateInstance<RAMJobStore>(Scoped(provider, key));
            jobStore.Apply(provider.GetSchedulerOptions<InMemoryJobStoreOptions>(key));
            return jobStore;
        });

        // The database store's companions. Registered here with the rest of the defaults rather than
        // alongside the store itself, because registration is first-wins and these have to lose to
        // anything the application chose — including a serializer named in a configuration file, which
        // is applied after the configuration callback has run.
        services.TryAddKeyed<IDriverDelegate>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<StdAdoDelegate>(Scoped(provider, key)));

        // What every AdoJobStoreBase is constructed from, as one argument. Built the same way the store
        // itself is, so each dependency is resolved from this scheduler's registrations and a store that
        // was never given a lock handler still gets none.
        services.TryAddKeyed<AdoJobStoreDependencies>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<AdoJobStoreDependencies>(Scoped(provider, key)));

        // A named scheduler that was not given its own set of custom trigger and calendar serializers
        // reads the container's. Registered keyed so an application can hand one scheduler a different
        // set — services.AddKeyedSingleton(schedulerName, registry) — without affecting the others.
        if (schedulerName is not null)
        {
            SchedulerParts.TryAddDefault(services, ServiceDescriptor.KeyedSingleton<SystemTextJsonSerializerRegistry>(
                schedulerName,
                static (provider, _) => provider.GetRequiredService<SystemTextJsonSerializerRegistry>()));
        }

        // This scheduler's SystemTextJsonSerializerRegistry, with what its builder's AddJsonTypeInfoResolver
        // was handed behind the registry's own resolvers. The converter set is built on first use.
        services.TryAddKeyed<IObjectSerializer>(key, static (provider, key) =>
            new SystemTextJsonObjectSerializer(SchedulerSerializerRegistry(provider, key)));

        // What a typed job's input is written and read with. Built from the same registry as the object
        // serializer above, so an application that declared a payload type for one has declared it for
        // both. It is not part of IPersistentStoreBuilder: a typed input is carried by the in-memory store
        // too, which has no serializer of its own.
        services.TryAddKeyed<IJobInputSerializer>(key, static (provider, key) =>
            new SystemTextJsonJobInputSerializer(SchedulerSerializerRegistry(provider, key)));

        services.TryAddKeyed<QuartzSchedulerResources>(key, static (provider, key) =>
        {
            var options = provider.GetSchedulerOptions<QuartzSchedulerOptions>(key);
            var instanceName = key as string ?? options.InstanceName;
            var meters = provider.GetRequiredService<Meters>();
            var timeProvider = provider.GetSchedulerTimeProvider(key);
            var threadPool = provider.GetScheduler<IThreadPool>(key);
            var jobStore = provider.GetScheduler<IJobStore>(key);

            // Resolved once, here, for both places a span records an exception: the run shell's and the
            // store decorator's.
            bool recordExceptionSpanEvents = ExceptionSignal.RecordsSpanEvents(options.RecordExceptionSpanEvents);

            (JobExecutionDelegate? pipeline, bool capturesExecutionLog, bool enforcesJobTimeouts) = ComposeJobExecutionPipeline(provider, key);

            var resources = new QuartzSchedulerResources
            {
                Name = instanceName,
                InstanceId = options.InstanceId,
                IdleWaitTime = options.IdleWaitTime,
                // Zero is automatic, and what it means depends on the store and the pool, which is why
                // it is resolved here rather than in the options: this is the first place both exist.
                MaxBatchSize = options.MaxBatchSize > 0
                    ? options.MaxBatchSize
                    : QuartzSchedulerResources.AutomaticMaxBatchSize(jobStore, threadPool),
                BatchTimeWindow = options.BatchTriggerAcquisitionFireAheadTimeWindow,
                ShutdownJobInterruption = options.ShutdownJobInterruption,
                // Unwrapped, as every question about what the store is: a DelegatingJobStore an
                // application layered over the persistent store forwards the completion to it.
                RecoverFiringsCancelledByShutdown = JobStores.Unwrap(jobStore) is AdoJobStoreBase { RecoverFiringsCancelledByShutdown: true },
                PropagateTraceContext = options.PropagateTraceContext,
                RecordExceptionSpanEvents = recordExceptionSpanEvents,
                DefaultRetryPolicy = provider.GetSchedulerOptions<SchedulerRetryOptions>(key).DefaultPolicy,
                DefaultMisfireHandling = options.DefaultMisfireHandling,
                DefaultTimeZone = options.DefaultTimeZone,
                ExecutionGroupRouting = ExecutionGroupRouting.From(options),
                TimeProvider = timeProvider,
                LoggerFactory = provider.GetSchedulerLoggerFactory(),
                Meters = meters,
                JobInputSerializer = provider.GetScheduler<IJobInputSerializer>(key),
                ThreadPool = threadPool,
                JobStore = Instrument(jobStore, meters, timeProvider, recordExceptionSpanEvents, options.TraceRootStoreOperations),
                JobRunShellFactory = provider.GetScheduler<IJobRunShellFactory>(key),
                SchedulerRepository = provider.GetRequiredService<ISchedulerRepository>(),
                JobExecutionPipeline = pipeline,
                CapturesExecutionLog = capturesExecutionLog,
                EnforcesJobTimeouts = enforcesJobTimeouts,
                DeclaredContent = DeclaredContent.For(provider.GetSchedulerOptions<QuartzOptions>(key).Scheduling, jobStore),
                JobHealth = JobHealthSourceFor(provider, key, instanceName),
            };

            // Plugins are added by the scheduler factory rather than here, because those named by
            // configuration are only knowable once the container exists.
            return resources;
        });

        services.TryAddKeyed<QuartzScheduler>(key, static (provider, key) => new QuartzScheduler(
            provider.GetScheduler<QuartzSchedulerResources>(key),
            provider.GetSchedulerTimeProvider(key)));

        // What shuts the scheduler down when the container is disposed with it still running. Only the
        // factory resolves it, once the scheduler is built: see ShutdownOnContainerDisposal.
        services.TryAddKeyed<ShutdownOnContainerDisposal>(key, static (provider, key) => new ShutdownOnContainerDisposal(
            provider.GetScheduler<QuartzScheduler>(key),
            provider.GetRequiredService<ILogger<ShutdownOnContainerDisposal>>()));

        // The jobs, triggers, listeners and calendars a scheduler should carry are per-scheduler, so these
        // are keyed too, and are handed this scheduler's own key and content rather than resolving them
        // unkeyed — which for a named scheduler would be the default scheduler's.
        services.TryAddKeyed<ContainerConfigurationProcessor>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<ContainerConfigurationProcessor>(
                Scoped(provider, key),
                provider.GetSchedulerOptions<QuartzOptions>(key),
                provider.GetSchedulerServices<ISchedulerContent>(key).ToArray()));

        services.TryAddKeyed<SchedulerContentInitializer>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<SchedulerContentInitializer>(
                Scoped(provider, key),
                new SchedulerKey(key),
                provider.GetScheduler<ContainerConfigurationProcessor>(key)));

        services.TryAddKeyed<ISchedulerFactory>(key, static (provider, key) =>
            ActivatorUtilities.CreateInstance<DefaultSchedulerFactory>(Scoped(provider, key), new SchedulerKey(key)));

        // The scheduler itself, as an ordinary service. Building one is asynchronous and a container
        // constructs synchronously, so what is registered is a handle that builds it on first use — see
        // DeferredScheduler. The default scheduler is unkeyed, so GetRequiredService<IScheduler>() means
        // it; a named scheduler is keyed by its name, which is what makes
        // [FromKeyedServices("reporting")] IScheduler work.
        services.TryAddKeyed<IScheduler>(key, static (provider, key) => new DeferredScheduler(
            provider.GetScheduler<ISchedulerFactory>(key),
            provider.GetRequiredService<IOptionsMonitor<QuartzSchedulerOptions>>(),
            new SchedulerKey(key),
            provider.GetRequiredService<ILogger<DeferredScheduler>>()));

        // Last: this scheduler's job factory is settled only now, and it decides whether the job types the
        // scheduler was given are registered with the container.
        RegisteredJobTypes.Find(services)?.RegisterRequested(schedulerName);

        return services;
    }

    /// <summary>
    /// How a scheduler judges its jobs' health: the container's evaluator for its name, and the requirements its
    /// health check is configured with, read under the scheduler's registration name as the check reads them
    /// (#4502).
    /// </summary>
    private static JobHealthSource JobHealthSourceFor(IServiceProvider provider, object? key, string instanceName)
    {
        JobHealthEvaluators evaluators = provider.GetService<JobHealthEvaluators>() ?? new JobHealthEvaluators();
        IOptionsMonitor<QuartzHealthCheckOptions>? checks = provider.GetService<IOptionsMonitor<QuartzHealthCheckOptions>>();
        string optionsName = key as string ?? Options.DefaultName;

        return new JobHealthSource(
            evaluators.For(instanceName),
            checks is null ? static () => [] : () => checks.Get(optionsName).RequiredJobs);
    }

    /// <summary>
    /// Registers a default either keyed or unkeyed depending on whether a key was given, so callers do
    /// not have to branch on "is this the default scheduler" at every registration.
    /// </summary>
    private static void TryAddKeyed<TService>(
        this IServiceCollection services,
        object? key,
        Func<IServiceProvider, object?, TService> factory) where TService : class
    {
        SchedulerParts.TryAddDefault(services, key is null
            ? ServiceDescriptor.Singleton<TService>(provider => factory(provider, null))
            : ServiceDescriptor.KeyedSingleton<TService>(key, (provider, serviceKey) => factory(provider, serviceKey)));
    }

    /// <summary>
    /// Builds this scheduler's middleware and folds it around the job, once, on the way into the
    /// resources.
    /// </summary>
    /// <remarks>
    /// Here rather than in <see cref="SchedulerContentInitializer" /> because the pipeline is part of
    /// what the scheduler <em>is</em> rather than content applied to it once it exists: the run shell
    /// reads it out of the resources on every firing, so it has to be there before the first one. Each
    /// middleware is built from this scheduler's own view of the container, so a middleware that takes a
    /// scheduler's parts is handed that scheduler's. Whether the chain holds the capture middleware and the
    /// timeout middleware is read here too, where the list it is composed of still exists: the composed
    /// delegate cannot say it (#4437, #4560).
    /// </remarks>
    private static (JobExecutionDelegate? Pipeline, bool CapturesExecutionLog, bool EnforcesJobTimeouts) ComposeJobExecutionPipeline(IServiceProvider provider, object? key)
    {
        List<JobExecutionMiddlewareRegistration> registrations =
            [.. provider.GetSchedulerServices<JobExecutionMiddlewareRegistration>(key)];

        if (registrations.Count == 0)
        {
            return (null, false, false);
        }

        IServiceProvider scoped = Scoped(provider, key);
        List<IJobExecutionMiddleware> middleware = new(registrations.Count);
        foreach (JobExecutionMiddlewareRegistration registration in registrations)
        {
            middleware.Add(registration.CreateMiddleware(scoped));
        }

        bool capturesExecutionLog = middleware.Exists(static m => m is ExecutionLogCaptureMiddleware);
        bool enforcesJobTimeouts = middleware.Exists(static m => m is JobTimeoutMiddleware);
        return (JobExecutionPipeline.Compose(middleware), capturesExecutionLog, enforcesJobTimeouts);
    }

    /// <summary>
    /// Wires a scheduler's store into the container's telemetry on its way into the resources.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two things happen here, and this is the one place both can. The store's own measurements — the
    /// cluster check-in and the recovery of a failed node — belong on the same meter the execution
    /// instruments do, so that an application collecting one collects them all and two containers in one
    /// process keep theirs apart. They cannot arrive through the store's constructor:
    /// <see cref="Meters"/> is internal and the constructor is public, and five different registrations
    /// build the store. The lookup goes through <see cref="JobStores.Unwrap" />, because an application
    /// may have wrapped its store and the measurements belong to the one talking to the database. The same
    /// store is told <see cref="QuartzSchedulerOptions.TraceRootStoreOperations" />, which its misfire and
    /// check-in loops apply to their own passes.
    /// </para>
    /// <para>
    /// And the store is wrapped for tracing — once, outermost, over whatever the application layered
    /// underneath. Deliberately not a second <c>IJobStore</c> registration: keyed resolution and
    /// <c>UseJobStore(instance)</c> go on meaning what they meant, and the decorator exists only for the
    /// scheduler that is about to be built from these resources.
    /// </para>
    /// </remarks>
    private static TracingJobStore Instrument(
        IJobStore jobStore,
        Meters meters,
        TimeProvider timeProvider,
        bool recordExceptionSpanEvents,
        bool traceRootStoreOperations)
    {
        if (JobStores.Unwrap(jobStore) is AdoJobStoreBase persistent)
        {
            persistent.Meters = meters;
            persistent.TraceRootStoreOperations = traceRootStoreOperations;
        }

        return new TracingJobStore(jobStore, meters, timeProvider, recordExceptionSpanEvents, traceRootStoreOperations);
    }

    /// <summary>
    /// Returns a provider that resolves this scheduler's parts rather than the default scheduler's.
    /// </summary>
    private static IServiceProvider Scoped(IServiceProvider provider, object? key)
    {
        return SchedulerScopedServiceProvider.For(provider, key);
    }

    /// <summary>
    /// The registry a scheduler's own System.Text.Json serializers read: the one the container gives
    /// the scheduler, with the resolvers its builder was handed through
    /// <see cref="SystemTextJsonConfigurationExtensions.AddJsonTypeInfoResolver" /> asked after its own.
    /// </summary>
    private static SystemTextJsonSerializerRegistry SchedulerSerializerRegistry(IServiceProvider provider, object? key)
    {
        SystemTextJsonSerializerRegistry registry = Scoped(provider, key).GetRequiredService<SystemTextJsonSerializerRegistry>();
        return JsonTypeInfoResolverOptions.Apply(provider, key as string ?? Options.DefaultName, registry);
    }

    /// <summary>
    /// Resolves a scheduler-scoped service, treating a <see langword="null"/> key as the default
    /// scheduler's unkeyed registration.
    /// </summary>
    internal static T GetScheduler<T>(this IServiceProvider provider, object? key) where T : notnull
    {
        return key is null ? provider.GetRequiredService<T>() : provider.GetRequiredKeyedService<T>(key);
    }

    /// <summary>
    /// Resolves a scheduler-scoped service that a scheduler may not have, treating a
    /// <see langword="null"/> key as the default scheduler's unkeyed registration.
    /// </summary>
    internal static T? GetSchedulerService<T>(this IServiceProvider provider, object? key) where T : class
    {
        return key is null ? provider.GetService<T>() : provider.GetKeyedService<T>(key);
    }

    /// <summary>
    /// Resolves all scheduler-scoped services of a type, treating a <see langword="null"/> key as the
    /// default scheduler's unkeyed registrations.
    /// </summary>
    internal static IEnumerable<T> GetSchedulerServices<T>(this IServiceProvider provider, object? key)
    {
        return key is null ? provider.GetServices<T>() : provider.GetKeyedServices<T>(key);
    }

    /// <summary>
    /// Resolves the factory a scheduler's own parts create their loggers from.
    /// </summary>
    /// <remarks>
    /// The application's, whenever the application has one — a generic host, or any
    /// <c>services.AddLogging(…)</c> before or after <c>AddQuartz</c>. Quartz registers no
    /// <see cref="ILoggerFactory" /> of its own, because a <c>TryAdd</c> of one would beat the
    /// application's later call and drop its providers (#3730), so this is a <c>GetService</c> and not a
    /// <c>GetRequiredService</c>. The fallback is for the container that was told nothing: logging
    /// through <see cref="LogProvider" /> is what those components did before they were injected a
    /// factory at all, so it is what they keep doing rather than falling silent.
    /// </remarks>
    internal static ILoggerFactory GetSchedulerLoggerFactory(this IServiceProvider provider)
    {
        return provider.GetService<ILoggerFactory>() ?? LogProviderLoggerFactory.Instance;
    }

    /// <summary>
    /// Resolves the clock a scheduler runs on.
    /// </summary>
    /// <remarks>
    /// Three answers in order of how specifically they were meant: the one this scheduler was given with
    /// <c>UseTimeProvider</c>, the one the container holds, and the system clock. A named scheduler
    /// therefore inherits an application-wide clock without having to be told about it, while a clock
    /// given to one scheduler stays that scheduler's.
    /// </remarks>
    internal static TimeProvider GetSchedulerTimeProvider(this IServiceProvider provider, object? key)
    {
        return (key is null ? null : provider.GetKeyedService<TimeProvider>(key))
            ?? provider.GetService<TimeProvider>()
            ?? TimeProvider.System;
    }

    /// <summary>
    /// Resolves the options belonging to a scheduler. The service key and the options name are the same
    /// string, so a scheduler's registrations and its configuration always agree.
    /// </summary>
    internal static T GetSchedulerOptions<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] T>(
        this IServiceProvider provider,
        object? key) where T : class
    {
        var name = key as string ?? Options.DefaultName;
        return provider.GetRequiredService<IOptionsMonitor<T>>().Get(name);
    }

    /// <summary>
    /// Returns the flat property bag a scheduler was configured with, or an empty one when the scheduler
    /// was configured entirely in code.
    /// </summary>
    internal static NameValueCollection GetSchedulerProperties(this IServiceProvider provider, string optionsName)
    {
        var options = provider.GetService<IOptionsMonitor<QuartzOptions>>();
        return options is null ? [] : QuartzConfigurationHelper.ToNameValueCollection(options.Get(optionsName).Properties);
    }

}

/// <summary>
/// Identifies which scheduler a service belongs to. Injected into components that need to resolve
/// their siblings, so they ask for the right scheduler's parts rather than the default one's.
/// </summary>
internal sealed record SchedulerKey(object? Key)
{
    /// <summary>
    /// The options name matching this scheduler.
    /// </summary>
    public string OptionsName => Key as string ?? Options.DefaultName;
}
