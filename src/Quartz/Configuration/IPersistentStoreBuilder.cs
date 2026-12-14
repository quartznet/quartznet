using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.DependencyInjection;

using Quartz.Impl.AdoJobStore;
using Quartz.Impl.AdoJobStore.Common;
using Quartz.Extensibility;

namespace Quartz;

/// <summary>
/// Configures a database-backed job store.
/// </summary>
/// <remarks>
/// <para>
/// A scheduler has one job store and therefore one database, so there is no data source name to
/// invent: <c>UseSqlServer(connectionString)</c> says everything. Schedulers that need different
/// databases are registered under different names, and their components are keyed accordingly.
/// </para>
/// <para>
/// Serialization and clustering live here rather than on the scheduler because they are properties of
/// how the schedule is stored, and mean nothing for an in-memory store.
/// </para>
/// </remarks>
public interface IPersistentStoreBuilder
{
    /// <summary>
    /// The services this scheduler is built from.
    /// </summary>
    IServiceCollection Services { get; }

    /// <summary>
    /// The name of the scheduler this store belongs to, or an empty string for the default scheduler.
    /// </summary>
    string SchedulerName { get; }

    /// <summary>
    /// Configures the job store itself.
    /// </summary>
    /// <remarks>
    /// These are the same settings, under the same names, as the <c>Quartz:JobStore</c> configuration
    /// section. The name says which of the several things in scope here is being configured — the store,
    /// rather than the scheduler around it or the data source under it.
    /// </remarks>
    IPersistentStoreBuilder ConfigureStore(Action<AdoJobStoreOptions> configure);

    /// <summary>
    /// Says which data source this store reads and writes through, by name.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This <em>refers to</em> a data source rather than defining one:
    /// <see cref="UseDataSource(Action{DataSourceOptions})"/> defines it, and the two are told apart by
    /// what they are given rather than by carrying different names. The settings it names are the
    /// <see cref="DataSourceOptions"/> registered under this name — from a
    /// <c>Quartz:DataSource:&lt;name&gt;</c> configuration section, say, or from another scheduler that
    /// already configured it.
    /// </para>
    /// <para>
    /// The name defaults to the scheduler's name, or <c>quartz</c> for the default scheduler, so it never
    /// has to be invented or kept in step by hand. Naming one explicitly is for the cases where the name
    /// itself matters: two stores that should read the same <c>Quartz:DataSource:&lt;name&gt;</c>
    /// settings, or settings that live under a name the application chose.
    /// </para>
    /// <para>
    /// Call this before choosing the database, since the name is fixed when the data source is
    /// configured.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseDataSource(string name);

    /// <summary>
    /// Defines this store's data source: which ADO.NET driver, and how to reach the database.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Prefer the database-specific methods such as <c>UseSqlServer</c>, which also select the matching
    /// driver delegate. Use this directly only for a provider Quartz does not know about.
    /// </para>
    /// <para>
    /// Where the connection itself comes from is <see cref="DataSourceOptions"/>' to say: a connection
    /// string, the name of one in <c>IConfiguration</c>, or
    /// <see cref="DataSourceOptions.UseRegisteredDataSource"/> for a <c>DbDataSource</c> the application
    /// registered in the container.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseDataSource(Action<DataSourceOptions> configure);

    /// <summary>
    /// Uses a connection provider of your own, which decides how connections and commands are made
    /// rather than leaving that to a connection string and a driver description.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the code spelling of 3.x's
    /// <c>quartz.dataSource.&lt;name&gt;.connectionProvider.type</c>, and of
    /// <c>DBConnectionManager.AddConnectionProvider</c> before it. Reach for it when connections have to
    /// come from somewhere Quartz cannot describe — a pooled or credential-rotating factory, or a driver
    /// whose connections need setting up after they are created.
    /// </para>
    /// <para>
    /// Unlike the rest of this builder, this <em>replaces</em> rather than defers: it wins over the
    /// provider <c>UseSqlServer</c> and its siblings register, in either order, so there is no call
    /// sequence to get right. It also names this store's data source, so a store configured this way
    /// needs no <see cref="UseDataSource(Action{DataSourceOptions})"/> call — though one is still
    /// useful for the driver delegate the database-specific methods select.
    /// </para>
    /// <para>
    /// The provider belongs to this scheduler alone. Registering <c>IDbProvider</c> against
    /// <see cref="Services"/> instead would be invisible to a named scheduler, which resolves its
    /// provider under its own key.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseConnectionProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>()
        where T : class, IDbProvider;

    /// <summary>
    /// Uses a connection provider the caller builds, for cases where it needs configuring first.
    /// </summary>
    /// <inheritdoc cref="UseConnectionProvider{T}()" path="/remarks" />
    IPersistentStoreBuilder UseConnectionProvider(Func<IServiceProvider, IDbProvider> factory);

    /// <summary>
    /// Uses a specific driver delegate, which adapts Quartz's SQL to a particular database.
    /// </summary>
    IPersistentStoreBuilder UseDriverDelegate<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>()
        where T : class, IDriverDelegate;

    /// <summary>
    /// Uses a driver delegate the caller builds, for cases where it needs configuring first.
    /// </summary>
    /// <remarks>
    /// As with <see cref="UseSerializer(Func{IServiceProvider, IObjectSerializer})"/>, this registers
    /// under the scheduler's own key, which registering against <see cref="Services"/> would not.
    /// </remarks>
    IPersistentStoreBuilder UseDriverDelegate(Func<IServiceProvider, IDriverDelegate> factory);

    /// <summary>
    /// Takes part in a cluster with every other scheduler sharing this database.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Clustering requires database locking, which this enables as well — the two have never been
    /// separable in practice.
    /// </para>
    /// <para>
    /// It also requires a distinct <see cref="QuartzSchedulerOptions.InstanceId" /> per node. A scheduler
    /// still on <see cref="QuartzSchedulerOptions.DefaultInstanceId" /> once its options are resolved gets
    /// <see cref="QuartzSchedulerOptions.GenerateInstanceId" /> turned on. An id set before or after this
    /// call, or a generator chosen with <c>UseInstanceIdGenerator</c>, is kept.
    /// </para>
    /// <para>
    /// Everything about clustering is said here, on <see cref="ClusteringOptions" />. The job store has
    /// no clustering settings of its own to disagree with these, and reports whether it is clustered
    /// rather than offering a second place to say so.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseClustering(Action<ClusteringOptions>? configure = null);

    /// <summary>
    /// Runs the schedule inside a transaction somebody else owns — an application server or another
    /// framework that manages transactions — instead of one the store begins and commits itself.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is how the second of the two shipped ADO.NET stores is chosen. Left uncalled,
    /// <c>UsePersistentStore</c> builds the local-transaction store, which begins the transaction each
    /// operation runs in and commits or rolls it back; the ambient store does neither, because the
    /// connections it creates enlist in the <see cref="System.Transactions.Transaction"/> already in
    /// progress and its owner is what decides whether the scheduler's work is kept. It is
    /// <c>quartz.jobStore.type = Quartz.Impl.AdoJobStore.ExternalTransactionJobStore, Quartz</c>
    /// spelled in code — 3.x's <c>JobStoreCMT</c>.
    /// </para>
    /// <para>
    /// Not the same thing as <see cref="AdoJobStoreOptions.AcceptEnlistedTransactions"/>, which leaves
    /// the local store in charge and only lets an operation join a transaction the application enlisted
    /// for that flow, managing its own whenever nothing is enlisted. This hands the whole store over.
    /// </para>
    /// <para>
    /// The store requires database locking — an in-process lock would be released before its owner
    /// commits — and turns it on for itself unless <see cref="UseLockHandler{T}"/> supplied one.
    /// <see cref="AdoJobStoreOptions.OpenConnection"/>, which nothing else reads, says whether the
    /// store opens the connections it creates or leaves that to the transaction's owner.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseAmbientTransactions();

    /// <summary>
    /// Creates whatever this store's schema is missing when the scheduler starts, instead of
    /// requiring it to be there already.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Shorthand for <c>ConfigureStore(options =&gt; options.SchemaProvisioning =
    /// SchemaProvisioning.CreateIfMissing)</c>, spelled as the decision it is.
    /// </para>
    /// <para>
    /// Only ever creates. Nothing is altered and nothing is dropped, so this cannot turn a mis-typed
    /// <see cref="AdoJobStoreOptions.TablePrefix"/> into data loss — but it will happily create a
    /// second, empty schema under the mis-typed one, so the prefix is still worth reading twice.
    /// Neither is it an upgrade: a schema that has every table but is missing a column a later
    /// release added is left as it is. <c>database/migrations/</c> is what moves a schema forward.
    /// </para>
    /// <para>
    /// The account the store connects with needs permission to create tables and indexes, which a
    /// production database is usually right not to grant, and which is why this is opt-in rather than
    /// the default. Several schedulers may call it against one database at once: whichever loses the
    /// race finds the schema the winner created.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder ProvisionSchema();

    /// <summary>
    /// Keeps what this scheduler runs and misses in its own database, so that a cluster has one
    /// execution history rather than one per node.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The history Quartz keeps without this is per process and in memory, which is why a dashboard
    /// attached to a cluster through a shared store sees nothing: no node wrote what it is reading.
    /// This puts both feeds — executions and misfires — in <c>QRTZ_EXECUTION_HISTORY</c> and
    /// <c>QRTZ_MISFIRE_HISTORY</c>, and a <see cref="JobRunStatus" /> per job in <c>QRTZ_JOB_STATUS</c>,
    /// where every node writes and any of them can read the lot.
    /// </para>
    /// <para>
    /// <strong>The three tables and their columns have to be there.</strong> A fresh install creates
    /// them and <see cref="ProvisionSchema" /> creates them. An older database needs the optional
    /// scripts after its own version: <c>database/migrations/4.2/add_execution_history_&lt;dialect&gt;.sql</c>,
    /// <c>4.3/add_execution_log</c> and <c>add_misfire_reason</c>, and <c>4.4/add_execution_outcome</c>.
    /// This store refuses to start without them, naming the oldest script missing. The migrations are
    /// needed by nothing else, so a deployment that leaves this uncalled never has to run them.
    /// </para>
    /// <para>
    /// The store keeps itself trimmed to <see cref="ExecutionHistoryOptions" /> — an age per result, a cap
    /// per job, and 2,000 rows per scheduler by default — sweeping on a timer of its own and never inside
    /// a job's transaction or under the trigger lock. A pass deletes a bounded number of rows and gives its
    /// connection back; one that stops on that bound brings the next pass forward to a minute later, so
    /// the sweep keeps up with a busy scheduler rather than falling further behind every interval. A
    /// history write that fails is logged and dropped: the execution it describes has already happened,
    /// and losing the record of it must not fail the firing. In a cluster one node sweeps: the live node
    /// with the lowest instance id in <c>QRTZ_SCHEDULER_STATE</c>.
    /// </para>
    /// <para>
    /// A scheduler that also calls <c>UseClusterObserver()</c> only reads the history, so it applies only the
    /// ages its process stated, and shows every row the nodes keep unless it stated one. Its store refuses
    /// writes with <see cref="NotSupportedException" />, so the process never sweeps the nodes' rows.
    /// </para>
    /// <para>
    /// It also calls <c>AddQuartzExecutionHistory()</c> if nothing has, so the recorder and the bounds
    /// are in place. An application that registered an <see cref="Extensibility.IExecutionHistoryStore" />
    /// of its own keeps it: this replaces the shipped in-memory default and only that.
    /// </para>
    /// <para>
    /// It is one scheduler's choice. A named scheduler that does not call it records into the
    /// container's shared, unkeyed history store — and when the <em>default</em> scheduler called it,
    /// that store is the default scheduler's database-backed one, so the named scheduler's executions
    /// land in the default scheduler's database under the named scheduler's own name, and are swept
    /// there. Call it on each scheduler whose history belongs in its own database.
    /// </para>
    /// <para>
    /// In a mixed cluster nothing has to be co-ordinated. A 4.1 node cannot see these tables, and a 4.2
    /// node that does not call this neither writes nor reads them; the nodes that do call it share one
    /// history, and a page read from any of them shows every node's rows, told apart by
    /// <see cref="ExecutionHistoryEntry.SchedulerInstanceId" />.
    /// </para>
    /// </remarks>
    IPersistentStoreBuilder UseExecutionHistory()
    {
        // The schema check covers the history's three tables and their columns now, and only now: they
        // are optional, so probing for them unconditionally would make their migrations mandatory for
        // every existing database.
        ConfigureStore(static options => options.ExecutionHistory = true);

        Configuration.ExecutionHistoryRegistration.Apply(
            Services,
            string.IsNullOrEmpty(SchedulerName) ? null : SchedulerName);

        return this;
    }

    /// <summary>
    /// Uses a specific serializer for job data held in the database.
    /// </summary>
    IPersistentStoreBuilder UseSerializer<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>()
        where T : class, IObjectSerializer;

    /// <summary>
    /// Uses a serializer the caller builds, for cases where it needs configuring first.
    /// </summary>
    /// <remarks>
    /// The serializer belongs to this store rather than to the container, so use this rather than
    /// registering <see cref="IObjectSerializer"/> against <see cref="Services"/>: a named scheduler
    /// resolves its serializer under its own key and would never see an unkeyed registration.
    /// </remarks>
    IPersistentStoreBuilder UseSerializer(Func<IServiceProvider, IObjectSerializer> factory);

    /// <summary>
    /// Uses a specific lock handler, which decides how competing schedulers serialize their work.
    /// </summary>
    /// <remarks>
    /// Left unset, the store chooses for itself once it knows which database it is talking to: database
    /// row locks when clustered, and an in-process monitor otherwise.
    /// </remarks>
    IPersistentStoreBuilder UseLockHandler<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>()
        where T : class, ILockHandler;

    /// <summary>
    /// Uses a lock handler the caller builds, for cases where it needs configuring first.
    /// </summary>
    /// <remarks>
    /// As with <see cref="UseSerializer(Func{IServiceProvider, IObjectSerializer})"/>, this registers
    /// under the scheduler's own key, which registering against <see cref="Services"/> would not.
    /// </remarks>
    IPersistentStoreBuilder UseLockHandler(Func<IServiceProvider, ILockHandler> factory);

    /// <summary>
    /// Adds a trigger persistence delegate, which stores and rebuilds a custom trigger type's
    /// scheduling data in its own tables rather than as a serialized blob.
    /// </summary>
    /// <remarks>
    /// The built-in delegates for the five shipped trigger types are always present; delegates added
    /// here serve additional trigger types. Call once per delegate — repeated registrations of the
    /// same type collapse to one.
    /// </remarks>
    IPersistentStoreBuilder UseTriggerPersistenceDelegate<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>()
        where T : class, ITriggerPersistenceDelegate;

    /// <summary>
    /// Adds a trigger persistence delegate the caller builds, for cases where it needs configuring
    /// first.
    /// </summary>
    /// <remarks>
    /// As with <see cref="UseSerializer(Func{IServiceProvider, IObjectSerializer})"/>, this registers
    /// under the scheduler's own key, which registering against <see cref="Services"/> would not.
    /// </remarks>
    IPersistentStoreBuilder UseTriggerPersistenceDelegate(Func<IServiceProvider, ITriggerPersistenceDelegate> factory);
}
