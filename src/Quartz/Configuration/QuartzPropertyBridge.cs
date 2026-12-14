using System.Collections.Specialized;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

using Microsoft.Extensions.Configuration;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using Quartz.Impl;
using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.Configuration;

/// <summary>
/// Translates the flat <c>quartz.*</c> property keys into typed options and service registrations.
/// </summary>
/// <remarks>
/// <para>
/// This is the only place that understands the legacy string keys. Everything downstream sees typed
/// options and ordinary registrations, which is what lets the rest of the codebase stop caring that the
/// string format exists at all.
/// </para>
/// <para>
/// Two kinds of key are handled differently. A <c>&lt;prefix&gt;.type</c> key selects an implementation
/// and therefore has to become a <em>registration</em>, which can only happen while the service
/// collection is still open. Every other key is configuration and becomes an options value.
/// </para>
/// <para>
/// Note the unit mismatch this has to absorb: legacy time values are bare integer milliseconds
/// (<c>idleWaitTime = 30000</c>), whereas typed options are <see cref="TimeSpan"/> and bind from the
/// usual <c>00:00:30</c> form. Conversion happens here so both spellings land on the same option.
/// </para>
/// <para>
/// The registrations are the reflective half — a type resolved from a name and constructed, and
/// leftover keys written onto it by name — and every one of them is behind
/// <see cref="FeatureSwitches.IsLegacyComponentKeysSupported" />: a trimmed or native publish turns the
/// switch off, and a component key then fails <c>AddQuartz</c> with a message naming the code form.
/// Quartz's own spellings of a store, a thread pool, a serializer and <c>SYS_PROP</c> are the exception:
/// each maps to a <c>typeof</c> and is built the way the code-first registration builds it, so a file
/// that names nothing but Quartz's own components keeps working trimmed. The value keys never reflect
/// and are not touched by the switch.
/// </para>
/// </remarks>
internal static class QuartzPropertyBridge
{
    private static readonly SimpleTypeLoader typeLoader = new();

    /// <summary>
    /// The job store a <c>quartz.jobStore.type</c> may name without the switch: Quartz's in-memory store,
    /// built as <c>UseInMemoryStore</c> builds it. The 3.x spelling (<c>Quartz.Simpl.RAMJobStore</c>)
    /// arrives through the same renames the type loader applies.
    /// </summary>
    /// <remarks>
    /// Only the store every scheduler is rooted with anyway. The two persistent stores are deliberately not
    /// here: a <c>typeof</c> of either roots the whole ADO.NET store - <c>AdoJobStoreBase</c> and all its
    /// SQL - in every trimmed application that calls <c>AddQuartz</c>, which cost the wire canary, an
    /// in-memory application, 2.3 MB of native image. And a persistent store named only by keys cannot run
    /// trimmed anyway, since its driver is named by type and the type-name switch refuses that; the one
    /// way it runs is <c>UsePersistentStore(s =&gt; s.UseSqlite(factory, …))</c> in code, which is where
    /// <see cref="shippedPersistentStores" /> comes in.
    /// </remarks>
    private static readonly (string Name, Func<IServiceProvider, object?, IJobStore> Value)[] builtInJobStores =
    [
        ("Quartz.Impl.RAMJobStore, Quartz", static (provider, key) =>
        {
            RAMJobStore store = ActivatorUtilities.CreateInstance<RAMJobStore>(SchedulerScopedServiceProvider.For(provider, key));
            store.Apply(provider.GetSchedulerOptions<InMemoryJobStoreOptions>(key));
            return store;
        }),
    ];

    /// <summary>
    /// The two persistent stores Quartz ships, by the names a configuration file spells them (the 3.x
    /// <c>JobStoreTX</c> and <c>JobStoreCMT</c> arrive through the type loader's renames). With the
    /// switch off, such a key is accepted when code has already registered the scheduler's store - the key
    /// then loses to the code, which is the documented outcome of naming a store twice - and refused
    /// otherwise, naming the code form.
    /// </summary>
    private static readonly (string Name, string Value)[] shippedPersistentStores =
    [
        ("Quartz.Impl.AdoJobStore.LocalTransactionJobStore, Quartz", "LocalTransactionJobStore"),
        ("Quartz.Impl.AdoJobStore.ExternalTransactionJobStore, Quartz", "ExternalTransactionJobStore"),
    ];

    /// <summary>
    /// The thread pools a <c>quartz.threadPool.type</c> may name without the switch. SimpleThreadPool was
    /// renamed to DefaultThreadPool, and the old name is still in plenty of config files; both spellings
    /// are accepted, in the <c>Quartz.Simpl</c> namespace existing files say and the <c>Quartz.Impl</c>
    /// one the migration guide tells readers to rewrite it to, which turns the setting into a name no
    /// release ever had. Following the documentation must not break startup.
    /// </summary>
    private static readonly (string Name, Func<IServiceProvider, object?, IThreadPool> Value)[] builtInThreadPools =
    [
        ("Quartz.Impl.DefaultThreadPool, Quartz", BuildDefaultThreadPool),
        ("Quartz.Impl.SimpleThreadPool, Quartz", BuildDefaultThreadPool),
    ];

    private static DefaultThreadPool BuildDefaultThreadPool(IServiceProvider provider, object? key)
    {
        DefaultThreadPool threadPool = ActivatorUtilities.CreateInstance<DefaultThreadPool>(SchedulerScopedServiceProvider.For(provider, key));
        threadPool.MaxConcurrency = provider.GetSchedulerOptions<ThreadPoolOptions>(key).MaxConcurrency;
        return threadPool;
    }

    /// <summary>
    /// Applies a flat property collection as both typed options and service registrations.
    /// </summary>
    /// <remarks>
    /// Only for callers with no configuration callback of their own. Anything that lets the application
    /// configure a scheduler in code calls <see cref="ApplyOptions"/> before that callback and
    /// <see cref="ApplyRegistrations"/> after it, so that code beats strings.
    /// </remarks>
    /// <param name="services">The service collection being configured.</param>
    /// <param name="properties">The flat <c>quartz.*</c> properties.</param>
    /// <param name="schedulerName">
    /// The scheduler these properties belong to, or <see langword="null"/> for the default scheduler.
    /// </param>
    public static void Apply(IServiceCollection services, NameValueCollection properties, string? schedulerName = null)
    {
        ApplyOptions(services, properties, schedulerName);
        ApplyRegistrations(services, properties, schedulerName);
    }

    /// <summary>
    /// Maps the configuration-valued properties onto the typed options.
    /// </summary>
    /// <remarks>
    /// Applied before the caller's configuration callback, so a value set in code is applied last and
    /// therefore wins.
    /// </remarks>
    public static void ApplyOptions(IServiceCollection services, NameValueCollection properties, string? schedulerName = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(properties);

        var parser = new PropertyReader(properties);
        var name = schedulerName ?? Microsoft.Extensions.Options.Options.DefaultName;

        services.Configure<QuartzSchedulerOptions>(name, options => MapScheduler(options, parser, schedulerName));
        services.Configure<ThreadPoolOptions>(name, options => MapThreadPool(options, parser));

        // Both store option types are configured because which one is in play depends on the job store
        // that ends up registered, which is not decided yet. The one that turns out to be unused is
        // never resolved, so filling it in costs nothing.
        services.Configure<InMemoryJobStoreOptions>(name, options => MapInMemoryJobStore(options, parser));
        services.Configure<AdoJobStoreOptions>(name, options => MapAdoJobStore(options, parser));
        services.Configure<ClusteringOptions>(name, options => MapClustering(options, parser));
        services.Configure<QuartzOptions>(name, options => MapScheduling(options.Scheduling, parser));

        ApplyDataSourceOptions(services, parser);
        RegisterExecutionHistory(services, parser, schedulerName);
    }

    /// <summary>
    /// Turns <c>quartz.jobStore.executionHistory = true</c> into the registration
    /// <c>UsePersistentStore(store =&gt; store.UseExecutionHistory())</c> produces.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Here rather than in <see cref="ApplyRegistrations" />, where every other registration this
    /// bridge makes lives, so that it is recorded before anything is carried to the scheduler.
    /// <c>AddQuartzExecutionHistory()</c> installs the recorder through
    /// <c>ConfigureAllQuartzSchedulers</c>, and a scheduler mid-registration is carried those delegates
    /// by one pass, once it has said everything about itself; a delegate recorded after that pass would
    /// reach every scheduler but this one.
    /// </para>
    /// <para>
    /// The typed option is still set in <see cref="MapAdoJobStore" /> with the rest of them: this says
    /// which store reads the history, that says whether the schema check covers its three tables and
    /// their columns.
    /// </para>
    /// </remarks>
    private static void RegisterExecutionHistory(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        if (parser.String("quartz.jobStore.executionHistory") is { } value
            && bool.TryParse(value, out bool enabled)
            && enabled)
        {
            ExecutionHistoryRegistration.Apply(services, schedulerName);
        }
    }

    /// <summary>
    /// Registers the implementations the properties select.
    /// </summary>
    /// <remarks>
    /// Ordering matters. Applied after the caller's configuration callback and before the built-in
    /// defaults, so that an implementation chosen in code beats one named by a string, and both beat the
    /// fallback they were meant to replace. Every registration here is a <c>TryAdd</c>, so anything the
    /// application registered earlier still wins.
    /// </remarks>
    public static void ApplyRegistrations(IServiceCollection services, NameValueCollection properties, string? schedulerName = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(properties);

        // The type loader is resolved first and then used to load every other configured type, so
        // an application that keeps its job types in an assembly only its own helper can find gets that
        // helper consulted rather than the built-in one failing on the very next key.
        var parser = new PropertyReader(properties, ConfiguredTypeLoader(services, properties));

        // The serializer goes in before the job store, because the store's persistent branch registers
        // the built-in serializer as a fallback and registration is first-wins.
        ApplySerializer(services, parser, schedulerName);
        RegisterSchedulerParts(services, parser, schedulerName);
        RegisterThreadPool(services, parser, schedulerName);
        RegisterDbProviderMetadata(services, properties);
        RegisterJobStore(services, parser, schedulerName);
        RegisterExecutionLimits(services, properties, schedulerName);
    }

    /// <summary>
    /// Turns <c>quartz.executionLimit.*</c> keys into the same registration <c>UseExecutionLimits</c>
    /// produces, so the scheduler has one place to read limits from rather than two.
    /// </summary>
    private static void RegisterExecutionLimits(IServiceCollection services, NameValueCollection properties, string? schedulerName)
    {
        var limits = ExecutionLimitsParser.Parse(properties);
        if (limits is null)
        {
            return;
        }

        RegisterConfigured<SchedulerExecutionLimits>(services, schedulerName, (_, _) => new SchedulerExecutionLimits(limits));
    }

    /// <summary>
    /// Registers the ADO.NET driver descriptions declared by <c>quartz.dbprovider.*</c> keys.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the one thing the flat format could say that had no code-first equivalent, which is why a
    /// <c>quartz.config</c> file was still being read for it. The keys are unchanged; they now arrive
    /// through the container like everything else, so declaring them in <c>appsettings.json</c> works.
    /// </para>
    /// <para>
    /// A driver description belongs to an ADO.NET provider name rather than to a scheduler, so this is
    /// registered container-wide. Registration order is resolution order: this runs after the
    /// configuration callback and before the built-in descriptions, so a description written in code beats
    /// one written as keys, and both beat the built-in of the same name.
    /// </para>
    /// </remarks>
    private static void RegisterDbProviderMetadata(IServiceCollection services, NameValueCollection properties)
    {
        var prefix = LegacyPropertyKeys.DbProvider + ".";
        var declared = properties.AllKeys.FirstOrDefault(key => key is not null && key.StartsWith(prefix, StringComparison.Ordinal));
        if (declared is null)
        {
            // Registering an empty factory would cost a wasted lookup on every provider name resolved.
            return;
        }

        // The keys are written onto a DbMetadata by name, which is the factory's to do and the switch's
        // to refuse; refused here, at AddQuartz, rather than on the first connection that asks for them.
        if (!FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(declared));
            return;
        }

        // Copied, so a caller reusing its property collection for another scheduler cannot change what
        // this registration describes after the fact.
        services.AddSingleton<DbMetadataFactory>(
            new ConfigurationBasedDbMetadataFactory(new NameValueCollection(properties), LegacyPropertyKeys.DbProvider));
    }

    /// <summary>
    /// Maps the properties again once the container is built, from the final <see cref="QuartzOptions"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Configuration that is deferred until an <see cref="IServiceProvider"/> exists cannot have
    /// contributed anything by the time <see cref="Apply"/> runs, so a scheduler name or thread pool
    /// size set from a deferred callback would otherwise be silently dropped. Reading the property bag
    /// again at options-resolution time picks those up.
    /// </para>
    /// <para>
    /// Only configuration can be recovered this way, not registrations: choosing an implementation type
    /// requires an open service collection, and by this point the container is built. Deferred callbacks
    /// that select implementations register them directly instead.
    /// </para>
    /// </remarks>
    public static void ApplyFromQuartzOptions(IServiceCollection services, string? schedulerName = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var name = schedulerName ?? Microsoft.Extensions.Options.Options.DefaultName;

        Reconfigure<QuartzSchedulerOptions>(services, name, (options, parser) => MapScheduler(options, parser, schedulerName));
        Reconfigure<ThreadPoolOptions>(services, name, MapThreadPool);
        Reconfigure<InMemoryJobStoreOptions>(services, name, MapInMemoryJobStore);
        Reconfigure<AdoJobStoreOptions>(services, name, MapAdoJobStore);
        Reconfigure<ClusteringOptions>(services, name, MapClustering);

        // QuartzOptions is where the deferred keys are, so it reads them off itself, once every callback
        // has written to it, rather than resolving itself from inside its own configuration.
        services.PostConfigure<QuartzOptions>(name, options =>
            MapScheduling(options.Scheduling, new PropertyReader(QuartzConfigurationHelper.ToNameValueCollection(options.Properties))));

        // What UseClustering() does for a scheduler clustered in code, for one clustered by a key. A
        // post-configure step, as there, so an InstanceId set in the configuration callback counts as
        // chosen; and read here, at resolution time, so a key that arrived through QuartzOptions does too.
        services.AddSingleton<IPostConfigureOptions<QuartzSchedulerOptions>>(provider =>
            new PostConfigureFromProperties<QuartzSchedulerOptions>(provider, name, GenerateInstanceIdWhenClustered));
    }

    private static void Reconfigure<TOptions>(
        IServiceCollection services,
        string name,
        Action<TOptions, PropertyReader> map) where TOptions : class
    {
        services.AddSingleton<IConfigureOptions<TOptions>>(provider =>
            new ConfigureFromProperties<TOptions>(provider, name, map));
    }

    /// <summary>
    /// Generates the instance id of a scheduler the keys cluster, unless one was chosen.
    /// </summary>
    /// <remarks>
    /// Reads the two spellings <see cref="MapClustering" /> reads, the later deciding, as there. A value
    /// that is not a boolean is passed over rather than refused: it is <see cref="MapClustering" />'s to
    /// report when the store reads its clustering options, and a scheduler on the in-memory store, which
    /// never does, must not start failing over a key it ignores.
    /// </remarks>
    private static void GenerateInstanceIdWhenClustered(QuartzSchedulerOptions options, PropertyReader parser)
    {
        bool clustered = false;

        if (bool.TryParse(parser.String(ClusteredKey), out bool legacy))
        {
            clustered = legacy;
        }

        if (bool.TryParse(parser.String(ClusteringEnabledKey), out bool hierarchical))
        {
            clustered = hierarchical;
        }

        if (clustered)
        {
            ClusteredInstanceId.GenerateUnlessChosen(options);
        }
    }

    /// <summary>
    /// <see cref="ConfigureFromProperties{TOptions}" />, applied after every <c>Configure</c> rather than
    /// in among them.
    /// </summary>
    private sealed class PostConfigureFromProperties<TOptions> : IPostConfigureOptions<TOptions> where TOptions : class
    {
        private readonly ConfigureFromProperties<TOptions> configure;

        public PostConfigureFromProperties(IServiceProvider provider, string name, Action<TOptions, PropertyReader> map)
        {
            configure = new ConfigureFromProperties<TOptions>(provider, name, map);
        }

        public void PostConfigure(string? name, TOptions options) => configure.Configure(name, options);
    }

    /// <summary>
    /// Applies the flat properties held in <see cref="QuartzOptions"/> onto a typed options instance,
    /// at the point the typed options are resolved.
    /// </summary>
    private sealed class ConfigureFromProperties<TOptions> : IConfigureNamedOptions<TOptions> where TOptions : class
    {
        private readonly IServiceProvider provider;
        private readonly string name;
        private readonly Action<TOptions, PropertyReader> map;

        public ConfigureFromProperties(IServiceProvider provider, string name, Action<TOptions, PropertyReader> map)
        {
            this.provider = provider;
            this.name = name;
            this.map = map;
        }

        public void Configure(TOptions options) => Configure(Microsoft.Extensions.Options.Options.DefaultName, options);

        public void Configure(string? name, TOptions options)
        {
            if (!string.Equals(name ?? Microsoft.Extensions.Options.Options.DefaultName, this.name, StringComparison.Ordinal))
            {
                return;
            }

            var properties = QuartzConfigurationHelper.ToNameValueCollection(
                provider.GetRequiredService<IOptionsMonitor<QuartzOptions>>().Get(this.name).Properties);
            map(options, new PropertyReader(properties));
        }
    }

    /// <summary>
    /// Builds the type loader the configuration names, if it names one.
    /// </summary>
    /// <remarks>
    /// This runs while the service collection is still open, so the helper cannot be resolved from a
    /// container that does not exist yet — it is constructed directly. A helper that needs services of
    /// its own is therefore not supported here, which is the same limit the properties format always had.
    /// </remarks>
    private static ITypeLoader? ConfiguredTypeLoader(IServiceCollection services, NameValueCollection properties)
    {
        if (new PropertyReader(properties).String(LegacyPropertyKeys.SchedulerTypeLoaderType) is null)
        {
            return null;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            return ConfiguredTypeLoaderByName(services, properties);
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.SchedulerTypeLoaderType));
        return null;
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static ITypeLoader ConfiguredTypeLoaderByName(IServiceCollection services, NameValueCollection properties)
    {
        var configured = new PropertyReader(properties).Type(LegacyPropertyKeys.SchedulerTypeLoaderType)!;
        var helper = (ITypeLoader) Activator.CreateInstance(configured)!;

        // Container-wide rather than per-scheduler, and replaced rather than tried, because the built-in
        // default may already have been registered by an earlier scheduler in the same container — and a
        // helper named explicitly must not lose to it.
        services.Replace(ServiceDescriptor.Singleton(helper));
        return helper;
    }

    private static void RegisterSchedulerParts(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName)
    {
        RegisterInstanceIdGenerator(services, parser, schedulerName);
        RegisterJobFactory(services, parser, schedulerName);
        RegisterTimeProvider(services, parser, schedulerName);
    }

    /// <summary>
    /// Registers the generator a <c>quartz.scheduler.instanceIdGenerator.type</c> key names, or the one
    /// <c>quartz.scheduler.instanceId = SYS_PROP</c> selects.
    /// </summary>
    /// <remarks>
    /// <c>SYS_PROP</c> is a value that selects Quartz's own generator, so it keeps working with the
    /// switch off, built from its <c>typeof</c>. A generator named by type, and the
    /// <c>quartz.scheduler.instanceIdGenerator.*</c> settings — the system property to read, the prefix
    /// and suffix — are written onto it by name, which is what the switch refuses.
    /// </remarks>
    private static void RegisterInstanceIdGenerator(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        bool named = parser.String(LegacyPropertyKeys.SchedulerInstanceIdGeneratorType) is not null;
        bool systemProperty = parser.String(LegacyPropertyKeys.SchedulerInstanceId) == LegacyPropertyKeys.SystemPropertyAsInstanceId;

        if (!named && !systemProperty)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterInstanceIdGeneratorByName(services, parser, schedulerName);
            return;
        }

        if (named)
        {
            Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.SchedulerInstanceIdGeneratorType));
        }

        LegacyPropertyKeys.RefuseComponentKeysUnder(parser.Properties, LegacyPropertyKeys.SchedulerInstanceIdGeneratorPrefix);

        RegisterConfigured<IInstanceIdGenerator>(services, schedulerName, static (provider, key) =>
        {
            // Checked again against the bag the container holds, which deferred configuration may have
            // added a setting to since the one above was read.
            LegacyPropertyKeys.RefuseComponentKeysUnder(
                provider.GetSchedulerProperties(key as string ?? Options.DefaultName),
                LegacyPropertyKeys.SchedulerInstanceIdGeneratorPrefix);

            return ActivatorUtilities.CreateInstance<SystemPropertyInstanceIdGenerator>(SchedulerScopedServiceProvider.For(provider, key));
        });
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterInstanceIdGeneratorByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var instanceIdGeneratorType = parser.Type(LegacyPropertyKeys.SchedulerInstanceIdGeneratorType)
            ?? typeof(SystemPropertyInstanceIdGenerator);

        // A generator has no typed options, so its settings — the system property to read, the
        // prefix and suffix that keep one datacentre's ids from colliding with another's — arrive as
        // strings and have to be applied after construction.
        RegisterConfigured<IInstanceIdGenerator>(services, schedulerName, (provider, key) =>
        {
            var generator = (IInstanceIdGenerator) ActivatorUtilities.CreateInstance(
                SchedulerScopedServiceProvider.For(provider, key), instanceIdGeneratorType);

            ApplyStringProperties(generator, provider, key, LegacyPropertyKeys.SchedulerInstanceIdGeneratorPrefix);
            return generator;
        });
    }

    private static void RegisterJobFactory(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        if (parser.String(LegacyPropertyKeys.SchedulerJobFactoryType) is null)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterJobFactoryByName(services, parser, schedulerName);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.SchedulerJobFactoryType));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterJobFactoryByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        // Registered carrying its type, as UseJobFactory<T>() registers it, because the type decides whether
        // this scheduler's job types are registered with the container.
        var jobFactoryType = parser.Type(LegacyPropertyKeys.SchedulerJobFactoryType)!;
        JobFactoryDescriptor.TryAdd(services, schedulerName, jobFactoryType, (provider, key) =>
            (IJobFactory) ActivatorUtilities.CreateInstance(SchedulerScopedServiceProvider.For(provider, key), jobFactoryType));
    }

    /// <summary>
    /// Registers the clock a <c>quartz.timeProvider.type</c> key names, at this scheduler's slot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Tried rather than replaced, which is what makes <c>UseTimeProvider</c> win: the callback that
    /// calls it runs before this does, and replacing here would have meant a leftover key in a
    /// configuration file silently overriding the clock the application chose in code. Code beats
    /// strings here as it does everywhere else, opposite orders notwithstanding.
    /// </para>
    /// <para>
    /// The one registration it does displace is Quartz's own <see cref="TimeProvider.System"/> fallback,
    /// which an earlier <c>AddQuartz</c> call in the same container may already have made. Losing to that
    /// would mean the key was read and then quietly ignored, which is the one outcome no configuration
    /// key is allowed to have.
    /// </para>
    /// </remarks>
    private static void RegisterTimeProvider(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        if (parser.String(LegacyPropertyKeys.TimeProviderType) is null)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterTimeProviderByName(services, parser, schedulerName);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.TimeProviderType));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterTimeProviderByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var timeProviderType = parser.Type(LegacyPropertyKeys.TimeProviderType)!;

        for (var i = services.Count - 1; i >= 0; i--)
        {
            ServiceDescriptor descriptor = services[i];
            if (descriptor.ServiceType != typeof(TimeProvider))
            {
                continue;
            }

            var isDefaultFallback = descriptor.IsKeyedService
                ? schedulerName is not null
                  && Equals(descriptor.ServiceKey, schedulerName)
                  && ReferenceEquals(descriptor.KeyedImplementationInstance, TimeProvider.System)
                : schedulerName is null && ReferenceEquals(descriptor.ImplementationInstance, TimeProvider.System);

            if (isDefaultFallback)
            {
                services.RemoveAt(i);
            }
        }

        Register<TimeProvider>(services, schedulerName, timeProviderType);
    }

    private static void MapScheduler(QuartzSchedulerOptions options, PropertyReader parser, string? schedulerName)
    {
        // A named scheduler's name is fixed by its registration and must not drift.
        if (schedulerName is not null)
        {
            options.InstanceName = schedulerName;
        }
        else
        {
            parser.String(LegacyPropertyKeys.SchedulerInstanceName, value => options.InstanceName = value);
        }

        parser.String(LegacyPropertyKeys.SchedulerInstanceId, value =>
        {
            switch (value)
            {
                case LegacyPropertyKeys.AutoGenerateInstanceId:
                case LegacyPropertyKeys.SystemPropertyAsInstanceId:
                    options.GenerateInstanceId = true;
                    break;
                default:
                    options.InstanceId = value;
                    break;
            }
        });

        parser.Milliseconds(LegacyPropertyKeys.SchedulerIdleWaitTime, value => options.IdleWaitTime = value);
        parser.Int(LegacyPropertyKeys.SchedulerMaxBatchSize, value => options.MaxBatchSize = value);
        parser.Milliseconds(LegacyPropertyKeys.SchedulerBatchTimeWindow, value => options.BatchTriggerAcquisitionFireAheadTimeWindow = value);
        MapShutdownJobInterruption(options, parser);
        parser.Names(LegacyPropertyKeys.SchedulerServedExecutionGroups, name => AddIfAbsent(options.ServedExecutionGroups, name));
        parser.Names(LegacyPropertyKeys.SchedulerRefusedExecutionGroups, name => AddIfAbsent(options.RefusedExecutionGroups, name));
        parser.Enum<DefaultMisfireHandling>(LegacyPropertyKeys.SchedulerDefaultMisfireHandling, value => options.DefaultMisfireHandling = value);
        parser.String(LegacyPropertyKeys.SchedulerDefaultTimeZone, id => options.DefaultTimeZone = DefaultTimeZoneSetting.Resolve(id, LegacyPropertyKeys.SchedulerDefaultTimeZone));

        var context = parser.Group(LegacyPropertyKeys.SchedulerContextPrefix);
        foreach (var key in context.AllKeys)
        {
            if (key is not null && context[key] is { } value)
            {
                options.Context[key] = value;
            }
        }
    }

    /// <summary>
    /// The flat keys of <see cref="QuartzOptions.Scheduling" />.
    /// </summary>
    /// <remarks>
    /// Run once with the properties <c>AddQuartz</c> was given and again with the bag the options were
    /// resolved with, so a group is added only when it is not listed yet.
    /// </remarks>
    private static void MapScheduling(SchedulingOptions options, PropertyReader parser)
    {
        parser.Names(LegacyPropertyKeys.SchedulerPruneUndeclaredInGroups, name => AddIfAbsent(options.PruneUndeclaredInGroups, name));
        parser.Enum<ExistingTriggerHandling>(LegacyPropertyKeys.SchedulerExistingTriggers, value => options.ExistingTriggers = value);
    }

    /// <summary>
    /// Adds <paramref name="name" /> to <paramref name="list" /> unless it is already there.
    /// </summary>
    /// <remarks>
    /// <see cref="MapScheduler" /> runs once when the properties are applied and again when the options
    /// are resolved, so an unconditional add would list every group twice and trip the validator's
    /// duplicate rule. Ordinal, as the validator compares.
    /// </remarks>
    private static void AddIfAbsent(List<string> list, string name)
    {
        if (!list.Contains(name, StringComparer.Ordinal))
        {
            list.Add(name);
        }
    }

    /// <summary>
    /// Folds the two legacy interrupt-on-shutdown booleans onto the one setting that replaced them.
    /// </summary>
    /// <remarks>
    /// The current value is taken apart into the pair of answers it stands for, whichever keys are
    /// present are applied to that pair, and the result is put back together. Reading the option first
    /// is what keeps a bag that names only one of the two keys from silently clearing the other half —
    /// which is exactly what setting one boolean used to leave alone.
    /// </remarks>
    private static void MapShutdownJobInterruption(QuartzSchedulerOptions options, PropertyReader parser)
    {
        bool whenNotWaiting = options.ShutdownJobInterruption is ShutdownJobInterruption.Always or ShutdownJobInterruption.WhenNotWaitingForJobs;
        bool whenWaiting = options.ShutdownJobInterruption is ShutdownJobInterruption.Always or ShutdownJobInterruption.WhenWaitingForJobs;

        parser.Bool(LegacyPropertyKeys.SchedulerInterruptJobsOnShutdown, value => whenNotWaiting = value);
        parser.Bool(LegacyPropertyKeys.SchedulerInterruptJobsOnShutdownWithWait, value => whenWaiting = value);

        options.ShutdownJobInterruption = (whenNotWaiting, whenWaiting) switch
        {
            (true, true) => ShutdownJobInterruption.Always,
            (true, false) => ShutdownJobInterruption.WhenNotWaitingForJobs,
            (false, true) => ShutdownJobInterruption.WhenWaitingForJobs,
            (false, false) => ShutdownJobInterruption.Never
        };
    }

    private static void RegisterThreadPool(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName)
    {
        var configured = parser.String(LegacyPropertyKeys.ThreadPoolType);
        if (configured is null)
        {
            return;
        }

        // Registering the type alone would win the TryAdd race against the default registration and so
        // skip the configuration it applies, leaving a thread pool silently built with defaults. A
        // configured component still has to be configured.
        if (TryMatchBuiltIn(configured, builtInThreadPools, out Func<IServiceProvider, object?, IThreadPool>? build))
        {
            RegisterConfigured(services, schedulerName, build);
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterThreadPoolByName(services, parser, schedulerName);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.ThreadPoolType));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterThreadPoolByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var threadPoolType = parser.Type(LegacyPropertyKeys.ThreadPoolType)!;

        RegisterConfigured<IThreadPool>(services, schedulerName, (provider, key) =>
        {
            var threadPool = (IThreadPool) ActivatorUtilities.CreateInstance(SchedulerScopedServiceProvider.For(provider, key), threadPoolType);
            if (threadPool is TaskSchedulingThreadPool schedulingThreadPool)
            {
                schedulingThreadPool.MaxConcurrency = provider.GetSchedulerOptions<ThreadPoolOptions>(key).MaxConcurrency;
            }
            else
            {
                // A third-party pool has no typed options, so its knobs still arrive as strings.
                ApplyStringProperties(threadPool, provider, key, LegacyPropertyKeys.ThreadPoolPrefix);
            }

            return threadPool;
        });
    }

    /// <summary>
    /// Whether a configured name is one of Quartz's own spellings of a built-in component, in any of
    /// the forms a file may carry: with or without the assembly, with or without its version, and in
    /// the 3.x namespace the type loader knows the rename for.
    /// </summary>
    private static bool TryMatchBuiltIn<T>(string configured, (string Name, T Value)[] builtIn, [NotNullWhen(true)] out T? value)
        where T : class
    {
        List<string> candidates = [configured];
        candidates.AddRange(SimpleTypeLoader.LegacyNameCandidates(configured));

        foreach (string candidate in candidates)
        {
            string spelling = ObjectExtensions.WithoutAssemblyVersion(candidate).Trim();
            if (!spelling.Contains(','))
            {
                // Bare, as Type.GetType would have read it against the calling assembly - this one.
                spelling += ", Quartz";
            }

            foreach ((string name, T builtInValue) in builtIn)
            {
                if (string.Equals(name, spelling, StringComparison.OrdinalIgnoreCase))
                {
                    value = builtInValue;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static void MapThreadPool(ThreadPoolOptions options, PropertyReader parser)
    {
        // threadCount is the older spelling of the same knob and is still in use in the wild.
        parser.Int("quartz.threadPool.threadCount", value => options.MaxConcurrency = value);
        parser.Int("quartz.threadPool.maxConcurrency", value => options.MaxConcurrency = value);
    }

    /// <summary>
    /// Resolves <c>quartz.jobStore.driverDelegateType</c>, reporting a name that does not resolve as the
    /// exception the ADO.NET store keeps for exactly this.
    /// </summary>
    /// <remarks>
    /// The type loader raises a <see cref="TypeLoadException" /> naming the type it could not find, which
    /// says nothing about which setting asked for it — and a driver delegate is the one component whose
    /// type name a persistent configuration nearly always spells out by hand, dialect and assembly and
    /// all. <see cref="NoSuchDelegateException" /> is what the store's own failure to find a delegate has
    /// always been called, and it carries the loader's exception as its cause.
    /// </remarks>
    private static Type? DriverDelegateType(PropertyReader parser)
    {
        const string Key = "quartz.jobStore.driverDelegateType";

        if (parser.String(Key) is not { } configured)
        {
            return null;
        }

        try
        {
            return parser.Type(Key);
        }
        catch (Exception exception) when (exception is not NoSuchDelegateException)
        {
            Throw.NoSuchDelegateException(
                $"Driver delegate type '{configured}', configured by '{Key}', could not be loaded.",
                exception);
            return null;
        }
    }

    private static void RegisterJobStore(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName)
    {
        // The delegate and lock handler stand on their own: an application that has moved store
        // selection into code can still be naming its driver delegate in a configuration file, and
        // returning early on a missing quartz.jobStore.type would drop it.
        RegisterDriverDelegate(services, parser, schedulerName);

        RegisterConnectionProvider(services, parser, schedulerName);

        RegisterInitStringTriggerPersistenceDelegates(services, parser, schedulerName);

        RegisterLockHandler(services, parser, schedulerName);

        var configured = parser.String(LegacyPropertyKeys.JobStoreType);
        if (configured is null)
        {
            return;
        }

        if (TryMatchBuiltIn(configured, builtInJobStores, out Func<IServiceProvider, object?, IJobStore>? build))
        {
            RegisterJobStore(services, parser, schedulerName, persistent: false, build);
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterJobStoreByName(services, parser, schedulerName);
            return;
        }

        // A persistent store the application already chose in code, rather than a default an earlier
        // registration filled in: the key would have lost the TryAdd to that registration, so it names what
        // code named and is left at that. Nothing chosen in code means the key alone was to build the store,
        // which this publish cannot do.
        if (TryMatchBuiltIn(configured, shippedPersistentStores, out string? _)
            && SchedulerParts.IsChosen(services, typeof(IJobStore), schedulerName))
        {
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.JobStoreType));
    }

    private static void RegisterDriverDelegate(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        const string Key = "quartz.jobStore.driverDelegateType";

        if (parser.String(Key) is null)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            Register<IDriverDelegate>(services, schedulerName, DriverDelegateType(parser));
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(Key));
    }

    private static void RegisterLockHandler(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        if (parser.String(LegacyPropertyKeys.JobStoreLockHandlerType) is null)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterLockHandlerByName(services, parser, schedulerName);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(LegacyPropertyKeys.JobStoreLockHandlerType));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterLockHandlerByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var lockHandlerType = parser.Type(LegacyPropertyKeys.JobStoreLockHandlerType)!;

        // A lock handler has no typed options, so its settings — the Redis handler's key prefix and
        // lock TTL, say — arrive as strings under its own prefix and are applied after construction.
        RegisterConfigured<ILockHandler>(services, schedulerName, (provider, key) =>
        {
            var lockHandler = (ILockHandler) ActivatorUtilities.CreateInstance(
                SchedulerScopedServiceProvider.For(provider, key), lockHandlerType);

            ApplyStringProperties(lockHandler, provider, key, LegacyPropertyKeys.JobStoreLockHandlerPrefix);
            return lockHandler;
        });
    }

    /// <summary>
    /// A store named by a type that is not one of Quartz's own: resolved through the loader,
    /// constructed through the container, and - unless it is one of Quartz's underneath a decorator -
    /// configured from the leftover keys by name.
    /// </summary>
    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterJobStoreByName(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var jobStoreType = parser.Type(LegacyPropertyKeys.JobStoreType)!;
        var persistent = typeof(AdoJobStoreBase).IsAssignableFrom(jobStoreType);

        RegisterJobStore(services, parser, schedulerName, persistent, (provider, key) =>
        {
            var jobStore = (IJobStore) ActivatorUtilities.CreateInstance(SchedulerScopedServiceProvider.For(provider, key), jobStoreType);

            // Through the decorators: quartz.jobStore.type can name one, and the settings below belong to
            // the store that keeps the data rather than to whatever is wrapped around it.
            IJobStore inner = JobStores.Unwrap(jobStore);
            if (inner is RAMJobStore ramJobStore)
            {
                ramJobStore.Apply(provider.GetSchedulerOptions<InMemoryJobStoreOptions>(key));
            }
            else if (inner is not AdoJobStoreBase)
            {
                // A third-party store has no typed options, so its knobs still arrive as strings. The
                // ADO store reads AdoJobStoreOptions in its constructor and needs none of this.
                ApplyStringProperties(
                    inner, provider, key,
                    LegacyPropertyKeys.JobStorePrefix,
                    LegacyPropertyKeys.JobStoreLockHandlerPrefix);
            }

            return jobStore;
        });
    }

    /// <summary>
    /// Registers a job store however its type was arrived at, with the companions a persistent one needs.
    /// </summary>
    private static void RegisterJobStore(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName,
        bool persistent,
        Func<IServiceProvider, object?, IJobStore> build)
    {
        if (persistent)
        {
            // A persistent store needs the same companions the code-first path registers; configuring it
            // by properties must not leave it half-built.
            var dataSourceName = parser.String("quartz.jobStore.dataSource") ?? "quartz";
            RegisterConfigured<IDbProvider>(services, schedulerName, (provider, _) =>
            {
                var dataSource = provider.GetRequiredService<IOptionsMonitor<DataSourceOptions>>().Get(dataSourceName);
                var connectionString = dataSource.ConnectionString;

                if (string.IsNullOrWhiteSpace(connectionString) && !string.IsNullOrWhiteSpace(dataSource.ConnectionStringName))
                {
                    // The application's configuration, after this container's own when it was built beside
                    // the application, as the code-first store builder reads it (#4518): a runtime tenant
                    // configured by these keys, or by a section flattened to them, names its connection
                    // string there.
                    connectionString = ApplicationFallbackServiceProvider.For(provider).GetService<IConfiguration>()
                        ?.GetConnectionString(dataSource.ConnectionStringName);
                }

                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    Throw.SchedulerConfigException($"No connection string configured for data source '{dataSourceName}'.");
                }

                var metadata = provider.GetRequiredService<DbMetadataResolver>().Resolve(dataSource.Provider);
                return new DbProvider(metadata, connectionString!);
            });

            // The driver delegate and serializer fallbacks are registered with the rest of the defaults,
            // after everything explicit, so a configured one is never beaten to the registration by the
            // fallback it was meant to replace. There is deliberately no lock handler fallback either:
            // left unregistered, the store chooses between database row locks and an in-process monitor
            // itself, once it knows how it is clustered and which database it is talking to.
        }

        RegisterConfigured(services, schedulerName, build);
    }

    /// <summary>
    /// Translates <c>quartz.dataSource.&lt;name&gt;.connectionProvider.type</c> into the registration
    /// <c>UsePersistentStore(s =&gt; s.UseConnectionProvider&lt;T&gt;())</c> produces.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the data source this scheduler reads through is consulted. The key is declared under a data
    /// source rather than under the job store, but a provider is a scheduler's, and a configuration can
    /// declare data sources this scheduler never touches.
    /// </para>
    /// <para>
    /// Registered here rather than inside the persistent branch below, and before it, for the same two
    /// reasons the driver delegate is: a store chosen in code still has its provider named in a
    /// configuration file, and the branch's own provider registration is the connection-string fallback
    /// this key exists to replace.
    /// </para>
    /// </remarks>
    private static void RegisterConnectionProvider(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName)
    {
        var dataSourceName = parser.String("quartz.jobStore.dataSource") ?? PersistentStoreBuilder.DefaultDataSourceName;
        var key = $"{LegacyPropertyKeys.DataSourcePrefix}.{dataSourceName}.connectionProvider.type";
        if (parser.String(key) is null)
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterConnectionProviderByName(services, parser, schedulerName, key);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(key));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterConnectionProviderByName(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName,
        string key)
    {
        var providerType = parser.Type(key)!;

        if (!typeof(IDbProvider).IsAssignableFrom(providerType))
        {
            Throw.SchedulerConfigException(
                $"Connection provider type '{providerType.FullName}' does not implement IDbProvider.");
        }

        Register<IDbProvider>(services, schedulerName, providerType);
    }

    private static void MapInMemoryJobStore(InMemoryJobStoreOptions options, PropertyReader parser)
    {
        parser.Milliseconds("quartz.jobStore.misfireThreshold", value => options.MisfireThreshold = value);
        parser.Int("quartz.jobStore.maxConsecutiveFireFailures", value => options.MaxConsecutiveFireFailures = value);
    }

    private static void MapAdoJobStore(AdoJobStoreOptions options, PropertyReader parser)
    {
        parser.String("quartz.jobStore.dataSource", value => options.DataSource = value);
        parser.String("quartz.jobStore.tablePrefix", value => options.TablePrefix = value);
        parser.Bool("quartz.jobStore.useProperties", value => options.StoreJobDataAsStrings = value);
        parser.Milliseconds("quartz.jobStore.misfireThreshold", value => options.MisfireThreshold = value);
        parser.Milliseconds("quartz.jobStore.misfireHandlerFrequency", value => options.MisfireHandlerFrequency = value);
        parser.Int("quartz.jobStore.maxMisfiresToHandleAtATime", value => options.MaxMisfiresToHandleAtATime = value);
        parser.Int("quartz.jobStore.maxTransientRetries", value => options.MaxTransientRetries = value);
        parser.Milliseconds("quartz.jobStore.transientRetryInterval", value => options.TransientRetryInterval = value);
        parser.Int("quartz.jobStore.retryableActionErrorLogThreshold", value => options.RetryableActionErrorLogThreshold = value);
        parser.Int("quartz.jobStore.maxConsecutiveFireFailures", value => options.MaxConsecutiveFireFailures = value);
        parser.Bool("quartz.jobStore.recoverFiringsCancelledByShutdown", value => options.RecoverFiringsCancelledByShutdown = value);
        parser.Bool("quartz.jobStore.makeThreadsDaemons", value => options.UseBackgroundThreads = value);
        // Clustering has always implied database locking; the legacy format never made it a separate
        // decision, so keep it implied. Whether the scheduler is clustered at all is ClusteringOptions'
        // to say — see MapClustering — but the implication belongs to the store's own options, and it
        // has to hold for both spellings of the key.
        void ImplyDbLocks(bool clustered)
        {
            if (clustered)
            {
                options.UseDbLocks = true;
            }
        }

        parser.Bool(ClusteredKey, ImplyDbLocks);
        parser.Bool(ClusteringEnabledKey, ImplyDbLocks);
        parser.Milliseconds(LegacyPropertyKeys.JobStoreDbRetryInterval, value => options.DbRetryInterval = value);
        // Zero is 3.22's way of saying "leave the provider's own default alone", which here is an unset
        // option: the validator refuses a non-positive timeout, so bridging the zero literally would
        // turn a working 3.x configuration into a startup failure.
        parser.Milliseconds(
            LegacyPropertyKeys.JobStoreCommandTimeout,
            value => options.CommandTimeout = value == TimeSpan.Zero ? null : value);
        parser.Bool("quartz.jobStore.useDBLocks", value => options.UseDbLocks = value);
        parser.Bool("quartz.jobStore.lockOnInsert", value => options.LockOnInsert = value);
        parser.Bool("quartz.jobStore.acquireTriggersWithinLock", value => options.AcquireTriggersWithinLock = value);
        parser.Bool("quartz.jobStore.lockFreeFiringRounds", value => options.LockFreeFiringRounds = value);
        parser.Bool("quartz.jobStore.acceptEnlistedTransactions", value => options.AcceptEnlistedTransactions = value);
        // Read by the ambient-transaction store alone, and settable on 3.x because the store was
        // constructed and had its properties written by name. A file carrying it configured nothing
        // here until this line, silently: the key is under a supported prefix, so it was accepted
        // and dropped.
        parser.Bool("quartz.jobStore.openConnection", value => options.OpenConnection = value);
        // The legacy key is a flag with two meanings: serializable, or say nothing. "Say nothing" has to
        // stay null rather than becoming ReadCommitted, because the SQLite defaulting reads it.
        parser.Bool(
            "quartz.jobStore.txIsolationLevelSerializable",
            value => options.TransactionIsolationLevel = value ? IsolationLevel.Serializable : null);
        parser.Bool("quartz.jobStore.doubleCheckLockMisfireHandler", value => options.DoubleCheckLockMisfireHandler = value);
        // The 3.x key said only whether the store checked, which is two of the three things it can now
        // do. Read first, so a file carrying both keys is decided by the one that can say all three.
        parser.Bool(
            "quartz.jobStore.performSchemaValidation",
            value => options.SchemaProvisioning = value ? SchemaProvisioning.Validate : SchemaProvisioning.None);
        parser.Enum<SchemaProvisioning>("quartz.jobStore.schemaProvisioning", value => options.SchemaProvisioning = value);
        // Says the schema has to carry the three execution-history tables and their 4.3 and 4.4 columns.
        // What reads and writes them is registered by RegisterExecutionHistory, from the same key.
        parser.Bool("quartz.jobStore.executionHistory", value => options.ExecutionHistory = value);
        // An admin process sharing a cluster's store and scheduler name: Start() is refused, and the node
        // listing is the cluster's rows without this process (#4519). UseClusterObserver() in code.
        parser.Bool("quartz.jobStore.clusterObserver", value => options.ClusterObserver = value);
        parser.String("quartz.jobStore.selectWithLockSQL", value => options.SelectWithLockSql = value);

        // Everything under the prefix has now been read, so anything left is a key nothing reads: refused
        // by name here rather than starting the store with the default in force and saying nothing. This
        // runs when the store's options are resolved — the startup validation a persistent store declares,
        // or the build that constructs the store — and never for a store that reads none of them.
        LegacyPropertyKeys.ValidateJobStoreKeys(parser.Properties);
    }

    /// <summary>
    /// Translates the legacy <c>quartz.jobStore.driverDelegateInitString</c> key into trigger
    /// persistence delegate registrations, which is what
    /// <c>UsePersistentStore(s =&gt; s.UseTriggerPersistenceDelegate&lt;T&gt;())</c> produces in code.
    /// </summary>
    /// <remarks>
    /// The accepted format is exactly the 3.x one: settings separated by <c>|</c> or <c>\</c>, one
    /// supported setting in two spellings (<c>triggerPersistenceDelegateClasses</c> splits its list on
    /// <c>,</c> unless a <c>;</c> is present; <c>triggerPersistenceDelegateTypes</c> always splits on
    /// <c>;</c> so assembly-qualified names survive), and anything else rejected by name.
    /// </remarks>
    private static void RegisterInitStringTriggerPersistenceDelegates(
        IServiceCollection services,
        PropertyReader parser,
        string? schedulerName)
    {
        const string Key = "quartz.jobStore.driverDelegateInitString";

        var initString = parser.String(Key);
        if (string.IsNullOrEmpty(initString))
        {
            return;
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            RegisterInitStringTriggerPersistenceDelegates(services, schedulerName, initString);
            return;
        }

        Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(Key));
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void RegisterInitStringTriggerPersistenceDelegates(
        IServiceCollection services,
        string? schedulerName,
        string initString)
    {
        foreach (string setting in initString.Split('\\', '|'))
        {
            var index = setting.IndexOf('=');
            if (index == -1 || index == setting.Length - 1)
            {
                continue;
            }

            string name = setting.Substring(0, index).Trim();
            string value = setting.Substring(index + 1).Trim();

            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (name is not ("triggerPersistenceDelegateClasses" or "triggerPersistenceDelegateTypes"))
            {
                Throw.SchedulerConfigException(
                    $"Unknown quartz.jobStore.driverDelegateInitString setting: '{name}'. The only supported "
                    + "setting is triggerPersistenceDelegateTypes; in code, use "
                    + "UsePersistentStore(s => s.UseTriggerPersistenceDelegate<T>()).");
            }

            var separator = value.Contains(';') || name == "triggerPersistenceDelegateTypes" ? ';' : ',';

            foreach (string typeName in value.Split(separator))
            {
                var trimmed = typeName.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }

                Type? delegateType;
                try
                {
                    delegateType = typeLoader.LoadType(trimmed);
                }
                catch (TypeLoadException e)
                {
                    Throw.SchedulerConfigException($"Trigger persistence delegate type '{trimmed}' could not be loaded.", e);
                    return;
                }

                if (delegateType is null || !typeof(ITriggerPersistenceDelegate).IsAssignableFrom(delegateType))
                {
                    Throw.SchedulerConfigException($"Type '{trimmed}' does not implement ITriggerPersistenceDelegate.");
                }

                // Added rather than TryAdded: the legacy format tolerated a type listed twice, and a
                // factory descriptor cannot participate in TryAddEnumerable's dedup anyway.
                if (schedulerName is null)
                {
                    services.AddSingleton(provider =>
                        (ITriggerPersistenceDelegate) ActivatorUtilities.CreateInstance(provider, delegateType));
                }
                else
                {
                    services.AddKeyedSingleton<ITriggerPersistenceDelegate>(schedulerName, (provider, key) =>
                        (ITriggerPersistenceDelegate) ActivatorUtilities.CreateInstance(
                            SchedulerScopedServiceProvider.For(provider, key), delegateType));
                }
            }
        }
    }

    /// <summary>
    /// Whether the scheduler is clustered, in the legacy spelling.
    /// </summary>
    private const string ClusteredKey = "quartz.jobStore.clustered";

    /// <summary>
    /// Whether the scheduler is clustered, in the spelling <c>JobStore:Clustering:Enabled</c> flattens to.
    /// </summary>
    private const string ClusteringEnabledKey = "quartz.jobStore.clustering.enabled";

    /// <summary>
    /// Maps the clustering keys, which are still spelled <c>quartz.jobStore.cluster*</c> even though
    /// they no longer land on the job store's own options.
    /// </summary>
    private static void MapClustering(ClusteringOptions options, PropertyReader parser)
    {
        parser.Bool(ClusteredKey, value => options.Enabled = value);
        parser.Milliseconds("quartz.jobStore.clusterCheckinInterval", value => options.CheckinInterval = value);
        parser.Milliseconds("quartz.jobStore.clusterCheckinMisfireThreshold", value => options.CheckinMisfireThreshold = value);

        // The hierarchical spelling of the same three settings, which flattens to this prefix.
        parser.Bool(ClusteringEnabledKey, value => options.Enabled = value);
        parser.Milliseconds("quartz.jobStore.clustering.checkinInterval", value => options.CheckinInterval = value);
        parser.Milliseconds("quartz.jobStore.clustering.checkinMisfireThreshold", value => options.CheckinMisfireThreshold = value);
    }

    private static void ApplyDataSourceOptions(IServiceCollection services, PropertyReader parser)
    {
        foreach (var dataSourceName in parser.Groups(LegacyPropertyKeys.DataSourcePrefix))
        {
            var prefix = $"{LegacyPropertyKeys.DataSourcePrefix}.{dataSourceName}";
            services.Configure<DataSourceOptions>(dataSourceName, options =>
            {
                parser.String($"{prefix}.provider", value => options.Provider = value);
                parser.String($"{prefix}.connectionString", value => options.ConnectionString = value);
                parser.String($"{prefix}.connectionStringName", value => options.ConnectionStringName = value);
            });
        }
    }

    private static void ApplySerializer(IServiceCollection services, PropertyReader parser, string? schedulerName)
    {
        var configured = parser.String(SerializerTypeKey);
        if (configured is null)
        {
            return;
        }

        if (string.Equals(configured, "binary", StringComparison.OrdinalIgnoreCase))
        {
            Throw.SchedulerException(
                "Binary serialization is not supported anymore. Use JSON serialization instead. " +
                "You can also manually configure a custom serializer.");
        }

        if (FeatureSwitches.IsLegacyComponentKeysSupported)
        {
            ApplySerializerByName(services, parser, schedulerName, configured);
            return;
        }

        if (configured.ToLowerInvariant() is not ("stj" or "json"))
        {
            Throw.SchedulerConfigException(LegacyPropertyKeys.ComponentKeyRefused(SerializerTypeKey));
        }

        // The built-in serializer, from its typeof. Any other quartz.serializer.* key would be written
        // onto it by name, which is what the switch is about, so one is refused rather than dropped.
        LegacyPropertyKeys.RefuseComponentKeysUnder(parser.Properties, SerializerPrefix, LegacyPropertyKeys.PluginType);

        RegisterConfigured<IObjectSerializer>(services, schedulerName, static (provider, key) =>
        {
            LegacyPropertyKeys.RefuseComponentKeysUnder(
                provider.GetSchedulerProperties(key as string ?? Options.DefaultName),
                SerializerPrefix,
                LegacyPropertyKeys.PluginType);

            return ActivatorUtilities.CreateInstance<SystemTextJsonObjectSerializer>(SchedulerScopedServiceProvider.For(provider, key));
        });
    }

    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void ApplySerializerByName(IServiceCollection services, PropertyReader parser, string? schedulerName, string configured)
    {
        var serializerType = configured.ToLowerInvariant() switch
        {
            "stj" or "json" => typeof(SystemTextJsonObjectSerializer),
            "newtonsoft" => typeLoader.LoadType("Quartz.Impl.NewtonsoftJsonObjectSerializer, Quartz.Serialization.Newtonsoft"),
            _ => typeLoader.LoadType(configured),
        };

        if (serializerType is null)
        {
            Throw.SchedulerException($"Object serializer type '{configured}' could not be loaded.");
        }

        RegisterConfigured<IObjectSerializer>(services, schedulerName, (provider, key) =>
        {
            var serializer = (IObjectSerializer) ActivatorUtilities.CreateInstance(
                SchedulerScopedServiceProvider.For(provider, key), serializerType!);

            // The serializer's own settings, such as whether to register the optimized trigger
            // converters, are applied before the converter set is built from them on first use.
            ApplyStringProperties(serializer, provider, key, SerializerPrefix);
            return serializer;
        });
    }

    private const string SerializerPrefix = "quartz.serializer";
    private const string SerializerTypeKey = SerializerPrefix + ".type";


    /// <summary>
    /// Registers a configured implementation type, keyed for a named scheduler and unkeyed for the
    /// default one. A <see langword="null"/> type means the key was not set, so the built-in default
    /// registration stands.
    /// </summary>
    /// <remarks>
    /// Construction goes through <see cref="SchedulerScopedServiceProvider"/> rather than being left to
    /// the container, which would resolve the implementation's own dependencies unkeyed and hand a named
    /// scheduler's component the default scheduler's collaborators — or none at all.
    /// </remarks>
    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void Register<TService>(IServiceCollection services, string? schedulerName, Type? implementationType)
        where TService : class
    {
        if (implementationType is null)
        {
            return;
        }

        RegisterConfigured<TService>(services, schedulerName, (provider, key) =>
            (TService) ActivatorUtilities.CreateInstance(SchedulerScopedServiceProvider.For(provider, key), implementationType));
    }

    /// <summary>
    /// Registers a fallback implementation, which an explicit choice made earlier still beats.
    /// </summary>
    private static void RegisterDefault<TService, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] TImplementation>(
        IServiceCollection services,
        string? schedulerName)
        where TService : class
        where TImplementation : class, TService
    {
        RegisterConfigured<TService>(services, schedulerName, (provider, key) =>
            ActivatorUtilities.CreateInstance<TImplementation>(SchedulerScopedServiceProvider.For(provider, key)));
    }

    /// <summary>
    /// Registers a component that needs configuring after construction, keyed for a named scheduler and
    /// unkeyed for the default one.
    /// </summary>
    private static void RegisterConfigured<TService>(
        IServiceCollection services,
        string? schedulerName,
        Func<IServiceProvider, object?, TService> factory) where TService : class
    {
        // A key is a choice, so it replaces a default rather than losing to it - which only arises for a
        // second AddQuartz() of the default scheduler, whose first call has filled its defaults in.
        SchedulerParts.TryAdd(services, schedulerName is null
            ? ServiceDescriptor.Singleton<TService>(provider => factory(provider, null))
            : ServiceDescriptor.KeyedSingleton<TService>(schedulerName, (provider, key) => factory(provider, key)));
    }

    /// <summary>
    /// Applies the leftover <c>&lt;prefix&gt;.*</c> string properties to a component that has no typed
    /// options of its own, which is how third-party implementations stay configurable.
    /// </summary>
    [RequiresUnreferencedCode(LegacyPropertyKeys.ComponentKeysNameTypes)]
    private static void ApplyStringProperties(
        object target,
        IServiceProvider provider,
        object? key,
        string prefix,
        params string[] excludedPrefixes)
    {
        var properties = new PropertyReader(provider.GetSchedulerProperties(key as string ?? Options.DefaultName))
            .Group(prefix);

        properties.Remove(LegacyPropertyKeys.PluginType);
        foreach (var excluded in excludedPrefixes)
        {
            foreach (var name in properties.AllKeys.ToArray())
            {
                if (name is not null && $"{prefix}.{name}".StartsWith(excluded, StringComparison.Ordinal))
                {
                    properties.Remove(name);
                }
            }
        }

        if (properties.Count > 0)
        {
            PropertyBinder.SetObjectProperties(target, properties);
        }
    }

    /// <summary>
    /// Reads flat property values, converting them to the shapes the typed options expect.
    /// </summary>
    private sealed class PropertyReader
    {
        private readonly NameValueCollection properties;

        public PropertyReader(NameValueCollection properties, ITypeLoader? loader = null)
        {
            this.properties = properties;
            this.loader = loader ?? typeLoader;
        }

        private readonly ITypeLoader loader;

        /// <summary>
        /// The bag itself, for a reader that has to look at every key rather than at one it can name.
        /// </summary>
        public NameValueCollection Properties => properties;

        public string? String(string key)
        {
            var value = properties[key];
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        public void String(string key, Action<string> apply)
        {
            if (String(key) is { } value)
            {
                apply(value);
            }
        }

        public void Int(string key, Action<int> apply)
        {
            if (String(key) is { } value)
            {
                apply(int.Parse(value, CultureInfo.InvariantCulture));
            }
        }

        public void Bool(string key, Action<bool> apply)
        {
            if (String(key) is { } value)
            {
                apply(bool.Parse(value));
            }
        }

        /// <summary>
        /// Reads a comma-separated list of names, each trimmed, in the order written. An empty entry
        /// between two commas is handed on as it is, so the validator can refuse it by name rather than
        /// have it vanish.
        /// </summary>
        public void Names(string key, Action<string> apply)
        {
            if (String(key) is not { } value)
            {
                return;
            }

            foreach (string name in value.Split(','))
            {
                apply(name.Trim());
            }
        }

        /// <summary>
        /// Reads a value naming one of an enum's members, case-insensitively.
        /// </summary>
        /// <remarks>
        /// A misspelled member is reported with the names that would have worked. <see cref="Enum.Parse{T}(string, bool)"/>
        /// would otherwise say only that the value "was not found", and it accepts a bare number, which
        /// in a configuration file is a value nobody meant to write.
        /// </remarks>
        public void Enum<TEnum>(string key, Action<TEnum> apply) where TEnum : struct, Enum
        {
            if (String(key) is not { } value)
            {
                return;
            }

            if (!System.Enum.TryParse(value, ignoreCase: true, out TEnum parsed)
                || !System.Enum.IsDefined(parsed))
            {
                Throw.SchedulerConfigException(
                    $"Value '{value}' of '{key}' is not one of {string.Join(", ", System.Enum.GetNames<TEnum>())}.");
            }

            apply(parsed);
        }

        /// <summary>
        /// Reads a duration in either spelling.
        /// </summary>
        /// <remarks>
        /// The legacy format writes a bare integer count of milliseconds; the typed options are
        /// <see cref="TimeSpan"/> and are written <c>00:00:30</c>. Both reach this reader, because the
        /// same setting can be said either way, and the two are told apart by shape: a bare integer is
        /// milliseconds, which is also what stops <c>30000</c> being read as thirty thousand days.
        /// </remarks>
        public void Milliseconds(string key, Action<TimeSpan> apply)
        {
            if (String(key) is not { } value)
            {
                return;
            }

            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var milliseconds))
            {
                apply(TimeSpan.FromMilliseconds(milliseconds));
                return;
            }

            if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeSpan))
            {
                Throw.SchedulerConfigException(
                    $"Value '{value}' of '{key}' is neither a count of milliseconds nor a time span.");
            }

            apply(timeSpan);
        }

        public Type? Type(string key)
        {
            var value = String(key);
            if (value is null)
            {
                return null;
            }

            var type = loader.LoadType(value);
            if (type is null)
            {
                Throw.SchedulerConfigException($"Unable to load type '{value}' configured by '{key}'.");
            }

            return type;
        }

        /// <summary>
        /// Returns the properties directly under a prefix, with the prefix stripped.
        /// </summary>
        public NameValueCollection Group(string prefix)
        {
            var result = new NameValueCollection();
            var start = prefix + ".";
            foreach (var key in properties.AllKeys)
            {
                if (key is not null && key.StartsWith(start, StringComparison.Ordinal))
                {
                    result[key[start.Length..]] = properties[key];
                }
            }

            return result;
        }

        /// <summary>
        /// Returns the distinct group names appearing directly under a prefix.
        /// </summary>
        public HashSet<string> Groups(string prefix)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var start = prefix + ".";
            foreach (var key in properties.AllKeys)
            {
                if (key is null || !key.StartsWith(start, StringComparison.Ordinal))
                {
                    continue;
                }

                var remainder = key[start.Length..];
                var separator = remainder.IndexOf('.');
                var group = separator < 0 ? remainder : remainder[..separator];
                if (group.Length > 0)
                {
                    seen.Add(group);
                }
            }

            return seen;
        }
    }
}
