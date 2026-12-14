using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Configuration;
using Quartz.Core;
using Quartz.Diagnostics;
using Quartz.Extensibility;
using Quartz.Impl;
using Quartz.Util;

namespace Quartz;

/// <summary>
/// Adds jobs, triggers and calendars to a scheduler, and selects the built-in type loader.
/// </summary>
/// <remarks>
/// These extend <see cref="IQuartzBuilder"/>, so they read the same whether the scheduler is being
/// registered with <c>AddQuartz</c> or built by <see cref="QuartzSchedulerBuilder"/>. They are
/// extension methods rather than interface members because each is a composition of what the
/// interface already offers, and an implementation of it should not have to reproduce them.
/// </remarks>
public static class QuartzBuilderExtensions
{
    /// <summary>
    /// Uses the default type loader, which resolves type names against loaded assemblies.
    /// </summary>
    /// <remarks>
    /// This is the public way to ask for the built-in loader: <c>SimpleTypeLoader</c> is internal,
    /// because a type-loading strategy is not something to derive from, so there is no
    /// <c>UseTypeLoader&lt;SimpleTypeLoader&gt;()</c> to write instead. It is also already the
    /// default, so calling it only matters where something else registered a loader first.
    /// </remarks>
    public static IQuartzBuilder UseSimpleTypeLoader(this IQuartzBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseTypeLoader<SimpleTypeLoader>();
    }

    /// <summary>
    /// Configures the type loader, which is where a job type that was renamed says what it is called
    /// now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>UseTypeLoader&lt;T&gt;()</c> replaces the loader; this configures the one Quartz ships.
    /// Declaring a rename here is the declarative form of the rename-aware loader the troubleshooting
    /// page used to be the only answer — one line per renamed type instead of a class to write, register
    /// and keep — and the same map can arrive from configuration under
    /// <c>Quartz:TypeLoader:Aliases</c>, so a rename can ship with the deployment that performs it.
    /// </para>
    /// <para>
    /// The options are the container's rather than one scheduler's, because the loader is: a rename
    /// declared through any scheduler's builder is in force for every scheduler in the container. An
    /// alias whose target names no loadable type fails validation at startup.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Declares the renames.</param>
    public static IQuartzBuilder UseTypeLoader(this IQuartzBuilder builder, Action<TypeLoaderOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        // Registered here as well as by AddQuartz, because this is reachable from a builder that has not
        // registered a scheduler yet, and an alias with no validator is one that fails on first use.
        builder.Services.AddQuartzOptionsValidation();
        builder.Services.Configure<TypeLoaderOptions>(configure);
        return builder;
    }

    /// <summary>
    /// Prepares the dependency injection scope each job is built in, so services that are scoped can be
    /// given the ambient context of the job about to run.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The callback runs before the job is resolved, so anything it sets is in place while the job and
    /// everything it injects are constructed. It is synchronous by design: an asynchronous hook would be
    /// awaited, and the <see cref="System.Threading.ExecutionContext"/> restored on the way back would
    /// discard exactly the <see cref="System.Threading.AsyncLocal{T}"/> values it exists to set.
    /// </para>
    /// <para>
    /// Callbacks combine rather than replace, and run in the order they were added. This was previously
    /// reachable only by deriving from <c>MicrosoftDependencyInjectionJobFactory</c> and overriding a
    /// protected method, which is a great deal of ceremony for setting one ambient value.
    /// </para>
    /// <para>
    /// <see cref="TriggerFiredBundle"/> comes from <c>Quartz.Extensibility</c>, which is the one place
    /// on this builder where a mainstream caller meets that namespace without supplying a component.
    /// It is ratified rather than papered over: the callback runs <em>before</em> the job exists, and
    /// <see cref="IJobExecutionContext"/> — the type this would otherwise hand over — is constructed
    /// around a job instance. The bundle is what a firing is before there is a job to put in a context,
    /// so a mainstream stand-in would be a second bundle carrying the same four values.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">
    /// Prepares the scope, given the scope, the fire it was opened for and the scheduler firing it.
    /// </param>
    public static IQuartzBuilder ConfigureJobScope(
        this IQuartzBuilder builder,
        Action<IServiceScope, TriggerFiredBundle, IScheduler> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        return builder.ConfigureOptions<JobFactoryOptions>(options => options.ConfigureScope += configure);
    }

    /// <summary>
    /// Adds a job the scheduler should carry.
    /// </summary>
    /// <remarks>
    /// <inheritdoc cref="TryRegisterJobType" path="/summary" />
    /// <inheritdoc cref="TryRegisterJobType" path="/remarks" />
    /// </remarks>
    /// <typeparam name="T">The job's type.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">
    /// Configures the job. Its identity is set here with <c>WithIdentity</c>; a job given none gets a
    /// generated one, which a persistent store cannot recognise again on the next start.
    /// </param>
    public static IQuartzBuilder AddJob<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)]
    T>(
        this IQuartzBuilder builder,
        Action<IJobConfigurator<T>> configure) where T : IJob
    {
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddJob<T>((_, jobConfigurator) => configure.Invoke(jobConfigurator));
    }

    /// <inheritdoc cref="AddJob{T}(IQuartzBuilder, Action{IJobConfigurator{T}})" />
    public static IQuartzBuilder AddJob<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)]
    T>(
        this IQuartzBuilder builder,
        Action<IServiceProvider, IJobConfigurator<T>> configure) where T : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        TryRegisterJobType(builder, typeof(T));

        SchedulerContent.Register(builder.Services, builder.SchedulerName, serviceProvider =>
            ConfigureAndBuildJob(serviceProvider, JobBuilder.Create<T>(), configure, $"AddJob<{typeof(T).FullName}>"));

        return builder;
    }

    /// <summary>
    /// Adds a job of a type only known at runtime.
    /// </summary>
    /// <inheritdoc cref="AddJob{T}(IQuartzBuilder, Action{IJobConfigurator{T}})" path="/remarks" />
    /// <param name="builder">The builder.</param>
    /// <param name="jobType">The job's type, which must implement <see cref="IJob"/>.</param>
    /// <param name="configure">
    /// Configures the job. Its identity is set here with <c>WithIdentity</c>; a job given none gets a
    /// generated one, which a persistent store cannot recognise again on the next start.
    /// </param>
    public static IQuartzBuilder AddJob(
        this IQuartzBuilder builder,
           [DynamicallyAccessedMembers(JobTypeMembers.Required)]
        Type jobType,
        Action<IJobConfigurator<IJob>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddJob(jobType, (_, jobConfigurator) => configure.Invoke(jobConfigurator));
    }

    /// <inheritdoc cref="AddJob(IQuartzBuilder, Type, Action{IJobConfigurator{IJob}})" />
    public static IQuartzBuilder AddJob(
        this IQuartzBuilder builder,
           [DynamicallyAccessedMembers(JobTypeMembers.Required)]
        Type jobType,
        Action<IServiceProvider, IJobConfigurator<IJob>> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(jobType);
        ArgumentNullException.ThrowIfNull(configure);

        if (!typeof(IJob).IsAssignableFrom(jobType))
        {
            Throw.ArgumentException("jobType must implement the IJob interface", nameof(jobType));
        }

        TryRegisterJobType(builder, jobType);

        SchedulerContent.Register(builder.Services, builder.SchedulerName, serviceProvider =>
            ConfigureAndBuildJob(serviceProvider, JobBuilder.Create().OfType(jobType), configure, $"AddJob(typeof({jobType.FullName}))"));

        return builder;
    }

    /// <summary>
    /// Adds a trigger for a job of a known type.
    /// </summary>
    /// <remarks>
    /// Naming the job type is what lets the trigger's job data name the job's properties. The trigger still
    /// has to be pointed at a job with <c>ForJob</c>, and since that is done by key here, nothing checks
    /// that the key resolves to a <typeparamref name="TJob" /> - the type names the properties, it does not
    /// pick the job. Use <c>AddTrigger&lt;IJob&gt;</c> for a trigger whose job data names nothing.
    /// </remarks>
    /// <typeparam name="TJob">The type of job the trigger fires.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Configures the trigger.</param>
    public static IQuartzBuilder AddTrigger<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IQuartzBuilder builder,
        Action<ITriggerConfigurator<TJob>> configure) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddTrigger<TJob>((_, triggerConfigurator) => configure.Invoke(triggerConfigurator));
    }

    /// <inheritdoc cref="AddTrigger{TJob}(IQuartzBuilder, Action{ITriggerConfigurator{TJob}})" />
    public static IQuartzBuilder AddTrigger<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IQuartzBuilder builder,
        Action<IServiceProvider, ITriggerConfigurator<TJob>> configure) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        SchedulerContent.Register(builder.Services, builder.SchedulerName, serviceProvider =>
        {
            (ITrigger trigger, bool identityGenerated, ExistingTriggerHandling handling) = BuildRegisteredTrigger(serviceProvider, configure);

            SchedulerContent content = new SchedulerContent().Add(trigger, handling);
            if (identityGenerated)
            {
                string registration = typeof(TJob) == typeof(IJob)
                    ? $"AddTrigger for job '{trigger.JobKey}'"
                    : $"AddTrigger<{typeof(TJob).FullName}>";

                content.WithGeneratedIdentity(registration, "trigger", trigger.Key.ToString());
            }

            return content;
        });

        return builder;
    }

    /// <summary>
    /// Adds a trigger for a job added elsewhere, named by key.
    /// </summary>
    /// <remarks>
    /// The job type on <see cref="AddTrigger{TJob}(IQuartzBuilder, Action{ITriggerConfigurator{TJob}})" />
    /// is what lets a trigger's job data name the job's properties; a trigger that only points at a job
    /// with <c>ForJob</c> has no use for it, and this is that call without the <c>&lt;IJob&gt;</c>.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Configures the trigger, which must name its job with <c>ForJob</c>.</param>
    public static IQuartzBuilder AddTrigger(
        this IQuartzBuilder builder,
        Action<ITriggerConfigurator<IJob>> configure)
    {
        return builder.AddTrigger<IJob>(configure);
    }

    /// <inheritdoc cref="AddTrigger(IQuartzBuilder, Action{ITriggerConfigurator{IJob}})" />
    public static IQuartzBuilder AddTrigger(
        this IQuartzBuilder builder,
        Action<IServiceProvider, ITriggerConfigurator<IJob>> configure)
    {
        return builder.AddTrigger<IJob>(configure);
    }

    /// <summary>
    /// Adds a trigger whose schedule a configuration value can replace or switch off: what Quartz's source
    /// generator writes for a <c>[CronTrigger]</c> or <c>[SimpleTrigger]</c> with a <c>ConfigurationKey</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="read" /> reads the value as the scheduler is built. Exactly <c>-</c>, surrounding
    /// white space aside, switches the trigger off: it is not scheduled, and one stored under its key is
    /// unscheduled as the registrations are applied, with log event <c>4032</c>. A non-durable job whose
    /// every trigger is switched off is not stored, and a stored copy goes with its last trigger.
    /// </para>
    /// <para>
    /// Any other value, <see langword="null" /> where the key is not set, is handed to
    /// <paramref name="configure" />, which spells the schedule from it and refuses one it cannot read.
    /// Switched off, <paramref name="configure" /> is handed <see langword="null" /> and builds the declared
    /// schedule, for the key the trigger would have had; nothing it builds is stored.
    /// </para>
    /// <para>
    /// The read is the caller's, so the generated file is the one that names <c>IConfiguration</c>, and
    /// <c>QZ1005</c> can say when an assembly cannot. Generated code calls this; an application can too.
    /// </para>
    /// </remarks>
    /// <typeparam name="TJob">The type of job the trigger fires.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="configurationKey">The key the schedule is read from, named in the log when it switches the trigger off.</param>
    /// <param name="read">Reads the value at a key, given the scheduler's view of the container.</param>
    /// <param name="configure">Configures the trigger, given the container and the configured value.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null" />.</exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static IQuartzBuilder AddConfiguredTrigger<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IQuartzBuilder builder,
        string configurationKey,
        Func<IServiceProvider, string, string?> read,
        Action<IServiceProvider, string?, ITriggerConfigurator<TJob>> configure) where TJob : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configurationKey);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(configure);

        SchedulerContent.Register(builder.Services, builder.SchedulerName, serviceProvider =>
        {
            string? configured = read(serviceProvider, configurationKey);
            bool switchedOff = ConfiguredSchedule.IsSwitchedOff(configured);

            (ITrigger trigger, _, ExistingTriggerHandling handling) = BuildRegisteredTrigger<TJob>(
                serviceProvider,
                (services, triggerConfigurator) => configure(services, switchedOff ? null : configured, triggerConfigurator));

            return switchedOff
                ? new SchedulerContent().Add(new SwitchedOffTrigger(trigger.Key, trigger.JobKey, configurationKey))
                : new SchedulerContent().Add(trigger, handling);
        });

        return builder;
    }

    /// <summary>
    /// Builds the trigger a container registration configures, refusing one that names no job.
    /// </summary>
    /// <returns>
    /// The trigger, whether its key was generated because it was given none, and what a start does with it
    /// when its key is stored.
    /// </returns>
    private static (ITrigger Trigger, bool IdentityGenerated, ExistingTriggerHandling Handling) BuildRegisteredTrigger<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        IServiceProvider serviceProvider,
        Action<IServiceProvider, ITriggerConfigurator<TJob>> configure) where TJob : IJob
    {
        var c = TriggerBuilder.Create<TJob>(serviceProvider.GetService<TimeProvider>());
        configure.Invoke(serviceProvider, c);

        // Read before Build, which generates a key for a trigger given none and keeps it.
        bool identityGenerated = c.Key is null;
        var trigger = c.Build();

        if (trigger.JobKey is null)
        {
            Throw.InvalidOperationException(
                $"Trigger '{trigger.Key}' hasn't been associated with a job. Point it at one with .ForJob(...), "
                + "or add the job and its trigger together with ScheduleJob<T>(...).");
        }

        return (trigger, identityGenerated, c.ExistingTriggerHandling);
    }

    /// <summary>
    /// Adds a job together with the one trigger that fires it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The job takes the trigger's identity unless it is given one of its own, so a job and its only
    /// trigger can be referred to by a single name.
    /// </para>
    /// <inheritdoc cref="TryRegisterJobType" path="/summary" />
    /// <inheritdoc cref="TryRegisterJobType" path="/remarks" />
    /// </remarks>
    /// <typeparam name="T">The job's type.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="trigger">Configures the trigger.</param>
    /// <param name="job">Configures the job, which most schedules do not need to.</param>
    public static IQuartzBuilder ScheduleJob<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)]
    T>(
        this IQuartzBuilder builder,
        Action<ITriggerConfigurator<T>> trigger,
        Action<IJobConfigurator<T>>? job = null) where T : IJob
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return builder.ScheduleJob<T>((_, triggerConfigurator) => trigger(triggerConfigurator), (_, jobConfigurator) => job?.Invoke(jobConfigurator));
    }

    /// <inheritdoc cref="ScheduleJob{T}(IQuartzBuilder, Action{ITriggerConfigurator{T}}, Action{IJobConfigurator{T}})" />
    public static IQuartzBuilder ScheduleJob<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)]
    T>(
        this IQuartzBuilder builder,
        Action<IServiceProvider, ITriggerConfigurator<T>> trigger,
        Action<IServiceProvider, IJobConfigurator<T>>? job = null) where T : IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(trigger);

        TryRegisterJobType(builder, typeof(T));

        // One registration carrying both, because the job's key may be derived from the trigger's: built
        // as two independent registrations they could not agree on it.
        SchedulerContent.Register(builder.Services, builder.SchedulerName, serviceProvider =>
        {
            var jobBuilder = JobBuilder.Create<T>();
            job?.Invoke(serviceProvider, jobBuilder);

            var triggerBuilder = TriggerBuilder.Create<T>(serviceProvider.GetService<TimeProvider>());

            // Pointed at the job before the caller configures the trigger, so a ForJob of their own
            // still wins — and is then checked below rather than silently ignored.
            if (jobBuilder.Key is not null)
            {
                triggerBuilder.ForJob(jobBuilder.Key);
            }

            trigger.Invoke(serviceProvider, triggerBuilder);

            // Read before Build, which generates a key for a trigger given none and keeps it. A job given
            // no identity takes the trigger's, so a generated trigger key is the one key to warn about.
            bool identityGenerated = triggerBuilder.Key is null;
            var builtTrigger = triggerBuilder.Build();

            if (jobBuilder.Key is null)
            {
                // The job was given no identity of its own, so it takes the trigger's. That is only
                // knowable once the trigger is built, because a trigger given no identity is generated
                // one there; the builder keeps it, so building again produces the same trigger with the
                // job it now points at.
                jobBuilder.WithIdentity(builtTrigger.Key.Name, builtTrigger.Key.Group);
                triggerBuilder.ForJob(new JobKey(builtTrigger.Key.Name, builtTrigger.Key.Group));
                builtTrigger = triggerBuilder.Build();
            }

            var jobDetail = jobBuilder.Build();

            if (builtTrigger.JobKey is null || !builtTrigger.JobKey.Equals(jobDetail.Key))
            {
                Throw.InvalidOperationException(
                    $"Trigger '{builtTrigger.Key}' refers to job '{builtTrigger.JobKey}', not to job '{jobDetail.Key}' being scheduled. "
                    + "ScheduleJob adds the job its trigger fires: leave ForJob out, or add the job with AddJob and the trigger with AddTrigger.");
            }

            SchedulerContent content = new SchedulerContent().Add(jobDetail).Add(builtTrigger, triggerBuilder.ExistingTriggerHandling);
            if (identityGenerated)
            {
                content.WithGeneratedIdentity($"ScheduleJob<{typeof(T).FullName}>", "trigger", builtTrigger.Key.ToString());
            }

            return content;
        });

        return builder;
    }

    /// <summary>
    /// Runs a job once each time this scheduler starts, beside whatever triggers it has.
    /// </summary>
    /// <remarks>
    /// <para>
    /// On its first start — not when it is built, and not when it leaves standby — the scheduler
    /// schedules a one-shot trigger for the job, due at once, in <see cref="SchedulerConstants.StartupGroup" />
    /// under a name new to that start. A scheduler built in standby runs it when it is started; a restart
    /// runs it again. It is deleted once it has fired.
    /// </para>
    /// <para>
    /// It is an ordinary trigger, so <see cref="DisallowConcurrentExecutionAttribute" />, the job's
    /// listeners and the execution history apply to it as to any other. A persistent store keeps it until
    /// it has fired, so a firing a crash interrupts is recovered as any firing is. A run a crash prevented
    /// is replaced by the next start's run of the same node rather than added to it; one already reserved
    /// or running is left to finish.
    /// </para>
    /// <para>
    /// In a cluster it runs once per node that starts: each node's trigger is pinned to that node with
    /// <see cref="PreferredNode.For" />, and fails over to another node only while that one is down.
    /// </para>
    /// <para>
    /// The job has to be stored by then — durable, or with a trigger of its own — or the start fails with
    /// <see cref="SchedulerException" />. Naming the job again registers nothing more: one run at each
    /// start. This is what a cron
    /// <c>@reboot</c> would have meant, which a cron expression cannot express: it has no instant to fire
    /// at.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="jobKey">The job to run.</param>
    public static IQuartzBuilder RunAtStartup(this IQuartzBuilder builder, JobKey jobKey)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(jobKey);

        // Once per job per scheduler, however often it is said: a registration made by two modules that
        // both want the job warm is one run at each start, not two.
        StartupRunRegistration registration = new(builder.SchedulerName ?? "", jobKey);
        foreach (ServiceDescriptor descriptor in builder.Services)
        {
            if (descriptor.ServiceType == typeof(StartupRunRegistration) && registration.Equals(descriptor.ImplementationInstance))
            {
                return builder;
            }
        }

        builder.Services.AddSingleton(registration);
        return builder.AddPlugin(_ => new StartupRunPlugin(jobKey));
    }

    /// <summary>
    /// Adds a job whose code is a delegate, and whose parameters are what that code needs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each parameter is bound when the job is added: <see cref="IJobExecutionContext" /> is the firing,
    /// <see cref="CancellationToken" /> is the firing's token, <see cref="IServiceProvider" /> is the
    /// firing's scope, and any other type is a required service resolved from that scope. The handler
    /// returns <see cref="ValueTask" />, <see cref="Task" /> or nothing. Its parameters need their types
    /// written out: a lambda without them has no delegate type to be passed as.
    /// </para>
    /// <para>
    /// A parameter whose type belongs to one scheduler — <see cref="IScheduler" />,
    /// <see cref="ISchedulerFactory" />, a scheduler's options — fails validation at startup, as it does in a
    /// registered job's constructor. Read the scheduler running the job from
    /// <see cref="IJobExecutionContext.Scheduler" /> instead.
    /// </para>
    /// <para>
    /// The job is durable, so it stays stored with no trigger; it fires when a trigger of its own names
    /// it, or through <see cref="IScheduler.TriggerJob(JobKey, JobDataMap, CancellationToken)" />. It is
    /// stored as <c>Quartz.Impl.DelegateJob</c>, and its key is what a firing finds the handler by, so the
    /// handler has to be registered on every node that runs the scheduler.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="name">
    /// The job's name, which makes its key in the default group unless <paramref name="configure" />
    /// gives it another identity.
    /// </param>
    /// <param name="handler">The job's code.</param>
    /// <param name="configure">Configures the job, which most jobs do not need to.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="name" /> is empty, or <paramref name="handler" /> cannot be run as a job: it returns
    /// something other than <see cref="ValueTask" />, <see cref="Task" /> or nothing, is <c>async void</c>,
    /// takes a <c>ref</c>, <c>out</c>, <c>in</c>, pointer or ref struct parameter, or combines several delegates.
    /// </exception>
    public static IQuartzBuilder AddJob(
        this IQuartzBuilder builder,
        string name,
        Delegate handler,
        Action<IJobConfigurator<IJob>>? configure = null)
    {
        return builder.AddJob(name, handler, (_, jobConfigurator) => configure?.Invoke(jobConfigurator));
    }

    /// <inheritdoc cref="AddJob(IQuartzBuilder, string, Delegate, Action{IJobConfigurator{IJob}})" path="/summary" />
    /// <inheritdoc cref="AddJob(IQuartzBuilder, string, Delegate, Action{IJobConfigurator{IJob}})" path="/remarks" />
    /// <inheritdoc cref="AddJob(IQuartzBuilder, string, Delegate, Action{IJobConfigurator{IJob}})" path="/exception" />
    /// <param name="builder">The builder.</param>
    /// <param name="name">
    /// The job's name, which makes its key in the default group unless <paramref name="configure" />
    /// gives it another identity.
    /// </param>
    /// <param name="handler">The job's code.</param>
    /// <param name="configure">Configures the job, given this scheduler's view of the container.</param>
    public static IQuartzBuilder AddJob(
        this IQuartzBuilder builder,
        string name,
        Delegate handler,
        Action<IServiceProvider, IJobConfigurator<IJob>> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);

        DelegateJobBinding binding = DelegateJobBinding.Bind(handler, nameof(handler));
        DelegateJobRegistry registry = DeclareDelegateJob(builder, name, binding);
        string? schedulerName = builder.SchedulerName;

        SchedulerContent.Register(builder.Services, schedulerName, serviceProvider =>
        {
            JobBuilder<IJob> jobBuilder = JobBuilder.Create()
                .OfType<DelegateJob>()
                .WithIdentity(name)
                .StoreDurably();

            configure.Invoke(serviceProvider, jobBuilder);

            IJobDetail jobDetail = jobBuilder.Build();
            if (jobDetail.Description is null)
            {
                jobDetail = jobBuilder.WithDescription(DelegateJobDescription(jobDetail.Key)).Build();
            }

            registry.Bind(RunningSchedulerName(serviceProvider, schedulerName), jobDetail.Key, binding);
            return new SchedulerContent().Add(jobDetail);
        });

        return builder;
    }

    /// <summary>
    /// Adds a job whose code is a delegate, together with the one trigger that fires it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The trigger is named <paramref name="name" /> unless <paramref name="trigger" /> gives it another
    /// identity, and the job takes the trigger's identity, as it does with
    /// <see cref="ScheduleJob{T}(IQuartzBuilder, Action{ITriggerConfigurator{T}}, Action{IJobConfigurator{T}})" />.
    /// </para>
    /// <para>
    /// Parameters bind as they do for
    /// <see cref="AddJob(IQuartzBuilder, string, Delegate, Action{IJobConfigurator{IJob}})" />: the firing,
    /// its token, its scope, and required services from that scope. The job is stored as
    /// <c>Quartz.Impl.DelegateJob</c>, and its key is what a firing finds the handler by, so the handler
    /// has to be registered on every node that runs the scheduler.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="name">The trigger's name, and so the job's, unless the trigger is given another.</param>
    /// <param name="handler">The job's code.</param>
    /// <param name="trigger">Configures the trigger.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="name" /> is empty, or <paramref name="handler" /> cannot be run as a job: it returns
    /// something other than <see cref="ValueTask" />, <see cref="Task" /> or nothing, is <c>async void</c>,
    /// takes a <c>ref</c>, <c>out</c>, <c>in</c>, pointer or ref struct parameter, or combines several delegates.
    /// </exception>
    public static IQuartzBuilder ScheduleJob(
        this IQuartzBuilder builder,
        string name,
        Delegate handler,
        Action<ITriggerConfigurator<IJob>> trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return builder.ScheduleJob(name, handler, (_, triggerConfigurator) => trigger(triggerConfigurator));
    }

    /// <inheritdoc cref="ScheduleJob(IQuartzBuilder, string, Delegate, Action{ITriggerConfigurator{IJob}})" path="/summary" />
    /// <inheritdoc cref="ScheduleJob(IQuartzBuilder, string, Delegate, Action{ITriggerConfigurator{IJob}})" path="/remarks" />
    /// <inheritdoc cref="ScheduleJob(IQuartzBuilder, string, Delegate, Action{ITriggerConfigurator{IJob}})" path="/exception" />
    /// <param name="builder">The builder.</param>
    /// <param name="name">The trigger's name, and so the job's, unless the trigger is given another.</param>
    /// <param name="handler">The job's code.</param>
    /// <param name="trigger">Configures the trigger, given this scheduler's view of the container.</param>
    public static IQuartzBuilder ScheduleJob(
        this IQuartzBuilder builder,
        string name,
        Delegate handler,
        Action<IServiceProvider, ITriggerConfigurator<IJob>> trigger)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(trigger);

        DelegateJobBinding binding = DelegateJobBinding.Bind(handler, nameof(handler));
        DelegateJobRegistry registry = DeclareDelegateJob(builder, name, binding);
        string? schedulerName = builder.SchedulerName;

        SchedulerContent.Register(builder.Services, schedulerName, serviceProvider =>
        {
            TriggerBuilder<IJob> triggerBuilder = TriggerBuilder.Create(serviceProvider.GetService<TimeProvider>());
            triggerBuilder.WithIdentity(name);
            trigger.Invoke(serviceProvider, triggerBuilder);

            ITrigger builtTrigger = triggerBuilder.Build();
            JobKey jobKey = new(builtTrigger.Key.Name, builtTrigger.Key.Group);

            // This call adds the job the trigger fires, so a trigger pointed at some other job would leave
            // the handler with nothing to run it.
            if (builtTrigger.JobKey is not null && !builtTrigger.JobKey.Equals(jobKey))
            {
                Throw.InvalidOperationException(
                    $"The trigger of delegate job '{name}' was pointed at job '{builtTrigger.JobKey}', but ScheduleJob "
                    + "adds the job its trigger fires. Leave ForJob out, or add the handler with AddJob and the "
                    + "trigger with AddTrigger.");
            }

            builtTrigger = triggerBuilder.ForJob(jobKey).Build();

            IJobDetail jobDetail = JobBuilder.Create()
                .OfType<DelegateJob>()
                .WithIdentity(jobKey)
                .WithDescription(DelegateJobDescription(jobKey))
                .Build();

            registry.Bind(RunningSchedulerName(serviceProvider, schedulerName), jobKey, binding);
            return new SchedulerContent().Add(jobDetail).Add(builtTrigger, triggerBuilder.ExistingTriggerHandling);
        });

        return builder;
    }

    /// <summary>
    /// A delegate job's handler together with the code that binds it, for Quartz's source generator to
    /// pass to <c>AddJob</c> and <c>ScheduleJob</c> in the handler's place.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generator intercepts each <c>AddJob(name, handler, …)</c> and <c>ScheduleJob(name, handler, …)</c>
    /// whose handler is a lambda or a method group. It writes an <paramref name="invoker" /> that resolves
    /// each of the handler's parameters and calls it, so a firing runs no reflection. The handler is still
    /// checked and read as it is without the generator: the same refusals, the same startup validation,
    /// the same exceptions.
    /// </para>
    /// <para>
    /// Generated code calls this; an application does not need to. An <paramref name="invoker" /> that
    /// does not call <paramref name="handler" /> runs anyway: nothing here can tell.
    /// </para>
    /// </remarks>
    /// <param name="handler">The handler as the application wrote it.</param>
    /// <param name="invoker">
    /// Runs the handler for one firing, given the firing, the firing's scope and the firing's token.
    /// </param>
    /// <returns>The value to pass as the <c>handler</c> of <c>AddJob</c> or <c>ScheduleJob</c>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="handler" /> or <paramref name="invoker" /> is <see langword="null" />.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static Delegate WithCompiledBinding(
        Delegate handler,
        Func<IJobExecutionContext, IServiceProvider, CancellationToken, ValueTask> invoker)
    {
        return DelegateJobBinding.WithCompiledInvoker(handler, invoker);
    }

    /// <summary>
    /// Registers what every delegate job needs and records that this scheduler carries one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="DelegateJob" /> is registered like any job type, so the job factory builds it inside the
    /// firing's scope and container validation reads its constructor; the declaration is what
    /// <see cref="RegisteredJobConstructorValidator" /> checks the handler's parameters against.
    /// </para>
    /// <para>
    /// It is registered whatever the scheduler's job factory, unlike an application's job type. It is
    /// Quartz's type, its constructor takes nothing a container can lack, and a factory of the
    /// application's own that does not know the type can still hand it to the container.
    /// </para>
    /// </remarks>
    private static DelegateJobRegistry DeclareDelegateJob(IQuartzBuilder builder, string name, DelegateJobBinding binding)
    {
        builder.Services.TryAddScoped<DelegateJob>();
        RegisteredJobTypes.For(builder.Services).Add(builder.SchedulerName, typeof(DelegateJob));

        DelegateJobRegistry registry = DelegateJobRegistry.For(builder.Services);
        registry.Declare(builder.SchedulerName, name, binding);
        return registry;
    }

    /// <summary>
    /// What a delegate job says it is when nobody said otherwise, since its type names every delegate job
    /// alike.
    /// </summary>
    private static string DelegateJobDescription(JobKey key)
    {
        return $"Delegate job '{key.Name}'";
    }

    /// <summary>
    /// The name a scheduler runs as, which is the name a firing reads off its context.
    /// </summary>
    /// <remarks>
    /// A named scheduler runs as its name. The default one runs as whatever its options say: the rule its
    /// resources are named by, read from the same options.
    /// </remarks>
    private static string RunningSchedulerName(IServiceProvider serviceProvider, string? schedulerName)
    {
        return string.IsNullOrEmpty(schedulerName)
            ? serviceProvider.GetRequiredService<IOptionsMonitor<QuartzSchedulerOptions>>().Get(Options.DefaultName).InstanceName
            : schedulerName;
    }

    private static SchedulerContent ConfigureAndBuildJob<[DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        IServiceProvider serviceProvider,
        JobBuilder<TJob> builder,
        Action<IServiceProvider, IJobConfigurator<TJob>> configure,
        string registration) where TJob : IJob
    {
        configure.Invoke(serviceProvider, builder);

        IJobDetail job = builder.Build();
        SchedulerContent content = new SchedulerContent().Add(job);

        // The builder's key stays null when none was given; Build generated the one the job carries.
        if (builder.Key is null)
        {
            content.WithGeneratedIdentity(registration, "job", job.Key.ToString());
        }

        return content;
    }

    /// <summary>
    /// Registers how <em>this</em> scheduler builds a job type, so two schedulers in one container can
    /// build the same job type differently.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="AddJob{T}(IQuartzBuilder, Action{IJobConfigurator{T}})"/> registers the job type with
    /// the container unkeyed, which is what a single-scheduler application wants and what container
    /// validation reads. Under a scheduler per tenant that one registration is shared: whichever
    /// implementation or lifetime was registered first is what every scheduler gets. This says the
    /// registration belongs to one scheduler, and the job factory looks there first.
    /// </para>
    /// <para>
    /// The registration is made under this scheduler's service key, or unkeyed for the default
    /// scheduler — whose registrations are the unkeyed ones, so an empty key would not be the same
    /// thing. It replaces rather than defers to what <c>AddJob</c> registered: naming the
    /// implementation is the whole point of the call.
    /// </para>
    /// <para>
    /// A job is built with <see cref="ServiceLifetime.Scoped"/> unless another lifetime is named, which
    /// matches the lifetime the job factory resolves with: a scope is opened per fire, the job is
    /// resolved from it, and the scope is disposed once the job returns.
    /// </para>
    /// <para>
    /// The lifetime is an overload rather than an optional parameter deliberately. A default value that
    /// is an enum from an assembly which only exists in a shared framework —
    /// <see cref="ServiceLifetime"/> is one — is a metadata constant whose type Cecil has to resolve to
    /// write it, and coverlet's resolver cannot: it fails to instrument the <em>whole</em> assembly and
    /// reports Quartz as untested, silently. One optional parameter cost the core assembly its entire
    /// coverage figure; overloads carry no constant.
    /// </para>
    /// </remarks>
    /// <typeparam name="TJob">The job type, as named on the job detail.</typeparam>
    /// <param name="builder">The builder.</param>
    public static IQuartzBuilder AddJobType<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IQuartzBuilder builder) where TJob : class, IJob
    {
        return builder.AddJobType<TJob, TJob>(ServiceLifetime.Scoped);
    }

    /// <inheritdoc cref="AddJobType{TJob}(IQuartzBuilder)" path="/summary|/remarks|/typeparam" />
    /// <param name="builder">The builder.</param>
    /// <param name="lifetime">How long one instance lives.</param>
    public static IQuartzBuilder AddJobType<
            [DynamicallyAccessedMembers(JobTypeMembers.Required)] TJob>(
        this IQuartzBuilder builder,
        ServiceLifetime lifetime) where TJob : class, IJob
    {
        return builder.AddJobType<TJob, TJob>(lifetime);
    }

    /// <summary>
    /// Registers the implementation this scheduler builds a job type with.
    /// </summary>
    /// <inheritdoc cref="AddJobType{TJob}(IQuartzBuilder)" path="/remarks" />
    /// <typeparam name="TJob">The job type, as named on the job detail.</typeparam>
    /// <typeparam name="TImplementation">The type actually constructed.</typeparam>
    /// <param name="builder">The builder.</param>
    public static IQuartzBuilder AddJobType<
            TJob,
            [DynamicallyAccessedMembers(JobTypeMembers.Required)] TImplementation>(
        this IQuartzBuilder builder)
        where TJob : class, IJob
        where TImplementation : class, TJob
    {
        return builder.AddJobType<TJob, TImplementation>(ServiceLifetime.Scoped);
    }

    /// <inheritdoc cref="AddJobType{TJob, TImplementation}(IQuartzBuilder)" path="/summary|/remarks|/typeparam" />
    /// <param name="builder">The builder.</param>
    /// <param name="lifetime">How long one instance lives.</param>
    public static IQuartzBuilder AddJobType<
            TJob,
            [DynamicallyAccessedMembers(JobTypeMembers.Required)] TImplementation>(
        this IQuartzBuilder builder,
        ServiceLifetime lifetime)
        where TJob : class, IJob
        where TImplementation : class, TJob
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Add(Describe(builder, typeof(TJob), lifetime, implementationType: typeof(TImplementation)));
        RegisteredJobTypes.For(builder.Services).Add(builder.SchedulerName, typeof(TJob));

        // Both halves by name too, for the readers that only ever see a name - a store, a request body,
        // a schedule file - and that in a trimmed publish resolve nothing else. The job detail names
        // TJob, which the container resolves; TImplementation is what it builds, and the one the fire
        // path reflects over, which its annotation above is for.
        RegisteredTypeNames.RegisterServiceType(typeof(TJob));
        RegisteredTypeNames.Register(typeof(TImplementation));
        return builder;
    }

    /// <summary>
    /// Registers how this scheduler constructs a job type, with a factory of your own.
    /// </summary>
    /// <inheritdoc cref="AddJobType{TJob}(IQuartzBuilder)" path="/remarks" />
    /// <remarks>
    /// The factory is handed the provider the job is being built from, which is the per-fire scope — so
    /// a scoped dependency resolved out of it belongs to that fire.
    /// </remarks>
    /// <typeparam name="TJob">The job type, as named on the job detail.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="implementationFactory">Builds the job.</param>
    public static IQuartzBuilder AddJobType<TJob>(
        this IQuartzBuilder builder,
        Func<IServiceProvider, TJob> implementationFactory) where TJob : class, IJob
    {
        return builder.AddJobType(implementationFactory, ServiceLifetime.Scoped);
    }

    /// <inheritdoc cref="AddJobType{TJob}(IQuartzBuilder, Func{IServiceProvider, TJob})" path="/summary|/remarks|/typeparam" />
    /// <param name="builder">The builder.</param>
    /// <param name="implementationFactory">Builds the job.</param>
    /// <param name="lifetime">How long one instance lives.</param>
    public static IQuartzBuilder AddJobType<TJob>(
        this IQuartzBuilder builder,
        Func<IServiceProvider, TJob> implementationFactory,
        ServiceLifetime lifetime) where TJob : class, IJob
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(implementationFactory);

        // Recorded like any other job-type registration even though a job built by a factory has no
        // constructor to check: what it says is that this scheduler builds TJob its own way, which is
        // what makes an AddJob<TJob> registration of the same type stop being the one that would be used.
        builder.Services.Add(Describe(builder, typeof(TJob), lifetime, factory: provider => implementationFactory(provider)));
        RegisteredJobTypes.For(builder.Services).Add(builder.SchedulerName, typeof(TJob));
        RegisteredTypeNames.RegisterServiceType(typeof(TJob));
        return builder;
    }

    /// <summary>
    /// Describes a job-type registration belonging to one scheduler: keyed by its name, or unkeyed for
    /// the default scheduler.
    /// </summary>
    private static ServiceDescriptor Describe(
        IQuartzBuilder builder,
        Type serviceType,
        ServiceLifetime lifetime,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementationType)
    {
        string? key = SchedulerServiceKey(builder);

        return key is null
            ? ServiceDescriptor.Describe(serviceType, implementationType, lifetime)
            : ServiceDescriptor.DescribeKeyed(serviceType, key, implementationType, lifetime);
    }

    /// <inheritdoc cref="Describe(IQuartzBuilder, Type, ServiceLifetime, Type)" />
    private static ServiceDescriptor Describe(
        IQuartzBuilder builder,
        Type serviceType,
        ServiceLifetime lifetime,
        Func<IServiceProvider, object> factory)
    {
        string? key = SchedulerServiceKey(builder);

        return key is null
            ? ServiceDescriptor.Describe(serviceType, factory, lifetime)
            : ServiceDescriptor.DescribeKeyed(serviceType, key, (provider, _) => factory(provider), lifetime);
    }

    /// <summary>
    /// The service key a scheduler's own registrations go under.
    /// </summary>
    /// <remarks>
    /// <c>Options.DefaultName</c> is the empty string, and <see cref="IQuartzBuilder.SchedulerName"/> is
    /// that for the default scheduler. A key of <c>""</c> is not the same as no key to a container, and
    /// the default scheduler's parts are the unkeyed registrations, so the two spellings cannot be
    /// collapsed.
    /// </remarks>
    private static string? SchedulerServiceKey(IQuartzBuilder builder)
    {
        return string.IsNullOrEmpty(builder.SchedulerName) ? null : builder.SchedulerName;
    }

    /// <summary>
    /// Registers the job type with the container, so a dependency it cannot be given is reported when
    /// the container is validated rather than when the trigger fires.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The registration is <em>scoped</em>, matching the lifetime the job factory resolves with: a scope
    /// is opened per fire, the job is resolved from it, and the scope is disposed once the job returns.
    /// A singleton would serve every fire from one instance and capture the scoped dependencies handed
    /// to the first one; a transient would leave two resolutions inside one fire — the job and something
    /// it injects — disagreeing about which unit of work they are in.
    /// </para>
    /// <para>
    /// It is a <c>TryAdd</c>, so a registration the application made itself — with its own lifetime,
    /// factory or implementation type — is kept, and adding the same job twice is harmless.
    /// </para>
    /// <para>
    /// It is made only for a scheduler whose job factory builds jobs from the container:
    /// <c>MicrosoftDependencyInjectionJobFactory</c>, the default, or a factory derived from it. A
    /// scheduler given a job factory of its own with <c>UseJobFactory</c> registers nothing, because its
    /// factory builds the job its own way and container validation would fail the job on dependencies
    /// only that factory supplies. The factory is read once the scheduler's registration is complete, so
    /// <c>UseJobFactory</c> may come before or after this call.
    /// </para>
    /// <para>
    /// Being registered is also what makes the job the container's to build rather than the job
    /// factory's to activate, so the scheduler is recorded as having been given it and
    /// <see cref="RegisteredJobConstructorValidator"/> checks at startup that its constructor asks for
    /// nothing that belongs to one scheduler.
    /// </para>
    /// </remarks>
    private static void TryRegisterJobType(
        IQuartzBuilder builder,
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type jobType)
    {
        // A job named by an interface or an abstract type is one the container could not construct
        // anyway, and registering it would turn a job the factory can still activate into a startup
        // failure. JobBuilder rejects it when the job detail is built.
        if (jobType.IsAbstract || jobType.IsInterface)
        {
            return;
        }

        RegisteredJobTypes jobTypes = RegisteredJobTypes.For(builder.Services);
        jobTypes.Request(builder.SchedulerName, ServiceDescriptor.Scoped(jobType, jobType));

        // A scheduler whose registration is already complete - one ConfigureAllQuartzSchedulers reaches
        // after its AddQuartz call, or the default scheduler added to by a second AddQuartz() - has a job
        // factory already, so what it asked for is decided now, and decided again if a factory chosen
        // later replaces the default. Otherwise the end of its registration decides it.
        if (SchedulerNameRegistry.For(builder.Services).IsRegistered(builder.SchedulerName))
        {
            jobTypes.RegisterRequested(builder.SchedulerName);
        }
    }

    /// <summary>
    /// Adds a calendar the scheduler should carry, which triggers exclude days with.
    /// </summary>
    /// <typeparam name="T">The calendar's type.</typeparam>
    /// <param name="builder">The builder.</param>
    /// <param name="name">The name triggers refer to the calendar by.</param>
    /// <param name="options">How the calendar is added: whether it replaces one of the same name, and
    /// whether triggers using that name are recomputed. Defaults to replacing nothing.</param>
    /// <param name="configure">Configures the calendar, which is created with its default constructor.</param>
    public static IQuartzBuilder AddCalendar<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>(
        this IQuartzBuilder builder,
        string name,
        AddCalendarOptions options = default,
        Action<T>? configure = null) where T : ICalendar, new()
    {
        return builder.AddCalendar<T>(name, options, (_, calendar) => configure?.Invoke(calendar));
    }

    /// <inheritdoc cref="AddCalendar{T}(IQuartzBuilder, string, AddCalendarOptions, Action{T})" />
    public static IQuartzBuilder AddCalendar<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicMethods)] T>(
        this IQuartzBuilder builder,
        string name,
        AddCalendarOptions options,
        Action<IServiceProvider, T> configure) where T : ICalendar, new()
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);

        SchedulerContentRegistration.Add(builder, serviceProvider =>
        {
            var calendar = new T();
            configure(serviceProvider, calendar);

            return new CalendarConfiguration(name, calendar, options);
        });
        return builder;
    }

    /// <summary>
    /// Adds a calendar built from the container.
    /// </summary>
    /// <remarks>
    /// The generic forms above create the calendar with <c>new T()</c>, so a calendar that needs a
    /// dependency — a holiday list read from a database, a clock, an options snapshot — cannot use them.
    /// This one hands the factory the scheduler-scoped <see cref="IServiceProvider" />, so a calendar
    /// registered for a named scheduler is given that scheduler's parts. The factory runs once, when the
    /// scheduler's content is resolved.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="name">The name triggers refer to the calendar by.</param>
    /// <param name="factory">Builds the calendar from the container.</param>
    /// <param name="options">How the calendar is added: whether it replaces one of the same name, and
    /// whether triggers using that name are recomputed. Defaults to replacing nothing.</param>
    public static IQuartzBuilder AddCalendar(
        this IQuartzBuilder builder,
        string name,
        Func<IServiceProvider, ICalendar> factory,
        AddCalendarOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(factory);

        SchedulerContentRegistration.Add(
            builder,
            serviceProvider => new CalendarConfiguration(name, factory(serviceProvider), options));
        return builder;
    }

    /// <summary>
    /// Adds a calendar the caller has already built.
    /// </summary>
    /// <param name="builder">The builder.</param>
    /// <param name="name">The name triggers refer to the calendar by.</param>
    /// <param name="calendar">The calendar.</param>
    /// <param name="options">How the calendar is added: whether it replaces one of the same name, and
    /// whether triggers using that name are recomputed. Defaults to replacing nothing.</param>
    public static IQuartzBuilder AddCalendar(
        this IQuartzBuilder builder,
        string name,
        ICalendar calendar,
        AddCalendarOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(calendar);

        SchedulerContentRegistration.Add(builder, new CalendarConfiguration(name, calendar, options));
        return builder;
    }

    /// <inheritdoc cref="IQuartzBuilder.UseExecutionLimits(Action{ExecutionLimitsBuilder})" path="/summary" />
    /// <remarks>
    /// <para>
    /// The same thing as <see cref="IQuartzBuilder.UseExecutionLimits(Action{ExecutionLimitsBuilder})" />,
    /// asked of the container: the callback runs when the scheduler is built rather than when the limits
    /// are declared, and is handed this scheduler's view of it. That is what makes a limit read from
    /// <c>IOptions&lt;T&gt;</c> the configured number — the options are resolved after the container
    /// exists, so everything the application's <c>Configure</c>, <c>PostConfigure</c> and
    /// <c>IValidateOptions</c> contribute has been applied by then, which reading configuration at
    /// registration time cannot say.
    /// </para>
    /// <para>
    /// Precedence is unchanged, and is the same for both shapes: the first declaration in code wins, and
    /// limits declared in code beat the same limits spelled as <c>quartz.executionLimit.*</c> keys.
    /// </para>
    /// <para>
    /// It is an extension rather than a member of <see cref="IQuartzBuilder" /> for the reason the other
    /// shapes that take an <see cref="IServiceProvider" /> are — <c>AddJob</c>, <c>AddTrigger</c>,
    /// <c>ScheduleJob</c>, <c>AddCalendar</c>: an implementation of the interface should not have to
    /// reproduce it.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Configures the limits, given this scheduler's view of the container.</param>
    public static IQuartzBuilder UseExecutionLimits(
        this IQuartzBuilder builder,
        Action<IServiceProvider, ExecutionLimitsBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        SchedulerExecutionLimits.Register(builder.Services, builder.SchedulerName, configure);
        return builder;
    }

    /// <summary>
    /// Bounds how long a firing may run: when its budget is spent the execution is interrupted, and the
    /// overrun is reported as the job's own failure.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A middleware, registered where the call is written, so it takes its place in the chain like any
    /// other — outside a log scope registered after it, inside one registered before. It is an extension
    /// rather than a member of <see cref="IQuartzBuilder" /> for the reason everything else here is: it
    /// is <c>AddJobMiddleware</c> with the built-in middleware, and an implementation of the interface
    /// should not have to reproduce it.
    /// </para>
    /// <para>
    /// <strong>How the budget is found.</strong> A budget given with <c>WithJobTimeout</c> on the trigger
    /// decides, then one given on the job, then the job type's <see cref="JobTimeoutAttribute" />, and
    /// <paramref name="defaultTimeout" /> applies to every firing that has none of them. Any of them
    /// declaring zero means no timeout at all, so a long-running job is exempt from a scheduler-wide default
    /// rather than fighting it. Called with no argument, only the firings that carry a budget are bounded.
    /// See <see cref="JobTimeoutExtensions" />.
    /// </para>
    /// <para>
    /// <strong>What a timeout does.</strong> The firing is interrupted through
    /// <see cref="IScheduler.InterruptFireInstance" />, exactly as an operator's interrupt would, so the
    /// job's <see cref="IJobExecutionContext.CancellationToken" /> — the one it was handed — is
    /// cancelled and <see cref="ISchedulerListener.JobInterrupted(IScheduler, JobKey, string, CancellationToken)" /> is raised. The middleware then
    /// raises a <see cref="JobExecutionException" /> naming the budget, which is what makes a timeout a
    /// <em>failure</em>: without it an interrupt looks like a completed job, and the firing's
    /// <see cref="RetryPolicy" /> would never be consulted. With it, a timed-out firing is retried like
    /// any other failure, and each attempt gets the whole budget again. Its cause is a
    /// <see cref="JobTimeoutException" /> carrying the budget, and
    /// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> answers
    /// <see cref="FiringCancellationCause.Timeout" /> for the firing.
    /// </para>
    /// <para>
    /// <strong>A job that ignores its token cannot be stopped.</strong> Cancellation is cooperative;
    /// nothing here aborts a thread. A job that never looks at its token runs to completion and is
    /// reported as timed out when it finally returns — which is worth knowing before a budget is relied
    /// on to free a thread-pool slot. <c>CA2016</c> is what polices forwarding the token.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="defaultTimeout">
    /// How long a firing may run when neither its trigger, its job nor its job type's
    /// <see cref="JobTimeoutAttribute" /> says. <see langword="null" />, the default, bounds only the
    /// firings that carry a budget of their own.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="defaultTimeout" /> is zero or negative. A scheduler-wide default of nothing is
    /// what leaving it out already says.
    /// </exception>
    public static IQuartzBuilder AddJobTimeout(this IQuartzBuilder builder, TimeSpan? defaultTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (defaultTimeout is { } timeout && timeout <= TimeSpan.Zero)
        {
            Throw.ArgumentOutOfRangeException(
                nameof(defaultTimeout),
                "A scheduler-wide job timeout must be positive. Leave it out to bound only the firings that carry a budget of their own.");
        }

        return builder.AddJobMiddleware(provider => new JobTimeoutMiddleware(
            defaultTimeout ?? TimeSpan.Zero,
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetSchedulerLoggerFactory()));
    }

    /// <inheritdoc cref="AddJobTimeout(IQuartzBuilder, TimeSpan?)" path="/summary" />
    /// <remarks>
    /// <para>
    /// Where a budget is found, what a timeout does to the trigger and why a job that ignores its token
    /// cannot be stopped are all as <see cref="AddJobTimeout(IQuartzBuilder, TimeSpan?)" /> describes.
    /// </para>
    /// <para>
    /// What differs is <strong>when the budget is read</strong>: here it is read as the scheduler is
    /// built rather than as the call is written, so it can come from a service — options the application
    /// configured, most often. Everything <c>Configure</c>, <c>PostConfigure</c> and
    /// <c>IValidateOptions</c> contribute has run by the time <c>IOptions&lt;T&gt;</c> answers here,
    /// which reading configuration at registration time cannot say. Refusing a budget moves with it: a
    /// zero or negative one is reported when the scheduler is built, not when this is called.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="defaultTimeout">
    /// Answers how long a firing may run when neither its trigger, its job nor its job type's
    /// <see cref="JobTimeoutAttribute" /> says, given this scheduler's view of the container.
    /// <see langword="null" /> bounds only the firings that carry a budget of their own.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="defaultTimeout" /> answered zero or negative. A scheduler-wide default of nothing
    /// is what answering <see langword="null" /> already says.
    /// </exception>
    public static IQuartzBuilder AddJobTimeout(this IQuartzBuilder builder, Func<IServiceProvider, TimeSpan?> defaultTimeout)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(defaultTimeout);

        return builder.AddJobMiddleware(provider =>
        {
            TimeSpan? resolved = defaultTimeout(provider);
            if (resolved is { } timeout && timeout <= TimeSpan.Zero)
            {
                Throw.ArgumentOutOfRangeException(
                    nameof(defaultTimeout),
                    "A scheduler-wide job timeout must be positive. Answer null to bound only the firings that carry a budget of their own.");
            }

            return new JobTimeoutMiddleware(
                resolved ?? TimeSpan.Zero,
                provider.GetService<TimeProvider>() ?? TimeProvider.System,
                provider.GetSchedulerLoggerFactory());
        });
    }

    /// <summary>
    /// Opens a logging scope around every firing that names its job, its trigger and its fire instance,
    /// so each line the job logs says which firing wrote it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The scope carries <c>quartz.job.name</c>, <c>quartz.job.group</c>, <c>quartz.trigger.name</c>,
    /// <c>quartz.trigger.group</c> and <c>quartz.fire.instance.id</c>: the <see cref="Diagnostics.ActivityTags" />
    /// names the execution span carries, so a log line and the span of its firing are found by the same
    /// values. A provider shows a scope only when it includes scopes, as <c>IncludeScopes</c> does on the
    /// console formatter and on OpenTelemetry's logger.
    /// </para>
    /// <para>
    /// Opt-in because it is not free: a scope is an <c>AsyncLocal</c> write, which copies the execution
    /// context once per firing. The scope naming the scheduler is opened once per scheduling loop instead,
    /// and costs a firing nothing.
    /// </para>
    /// <para>
    /// A middleware, registered where the call is written: called first, the scope is outside every other
    /// middleware, so what they log carries it too. The job and trigger listeners and the run shell's own
    /// lines about the firing are outside the pipeline, and do not. Calling it twice for one scheduler
    /// opens one scope, in the place of the first call.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    public static IQuartzBuilder AddJobLogScope(this IQuartzBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        foreach (ServiceDescriptor descriptor in builder.Services)
        {
            if (descriptor.ServiceType == typeof(JobLogScopeMarker)
                && descriptor.ImplementationInstance is JobLogScopeMarker marker
                && marker.SchedulerName == builder.SchedulerName)
            {
                return builder;
            }
        }

        builder.Services.AddSingleton(new JobLogScopeMarker(builder.SchedulerName));
        return builder.AddJobMiddleware(static provider => new JobLogScopeMiddleware(provider.GetSchedulerLoggerFactory()));
    }

    /// <summary>
    /// Says a scheduler's log scope has been registered, so a second call registers no second one.
    /// </summary>
    /// <remarks>
    /// A descriptor rather than a field, because what is made idempotent is a registration into one
    /// <see cref="IServiceCollection" />, and it carries the scheduler's name because each scheduler in
    /// that collection has a pipeline of its own.
    /// </remarks>
    private sealed record JobLogScopeMarker(string SchedulerName);

    /// <summary>
    /// Retries a failed firing under <paramref name="policy" /> when neither its trigger nor its job type
    /// names a policy of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The last of three places a policy is looked for: the trigger's own
    /// <see cref="ITrigger.RetryPolicy" />, then the job type's <see cref="RetryPolicyAttribute" />, then
    /// this. A trigger given <see cref="RetryPolicy.None" />, or a job type declaring
    /// <c>[RetryPolicy(0)]</c>, is never retried whatever the default says.
    /// </para>
    /// <para>
    /// Looked up when a firing fails, not written to triggers as they are stored, so it covers triggers
    /// stored before it was set, and a trigger's <c>RETRY_POLICY</c> column stays its own. Each node of a
    /// cluster applies its own default, so set the same one on every node; a node older than 4.4 has none.
    /// </para>
    /// <para>
    /// Set in code only, because a <see cref="RetryPolicy" /> is built by its factories. Calling this
    /// again replaces the default.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="policy">The policy, for example <c>RetryPolicy.Exponential(5, TimeSpan.FromSeconds(30))</c>.</param>
    public static IQuartzBuilder UseDefaultRetryPolicy(this IQuartzBuilder builder, RetryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(policy);

        builder.Services.Configure<SchedulerRetryOptions>(builder.SchedulerName, options => options.DefaultPolicy = policy);
        return builder;
    }

    /// <summary>
    /// Gives every cron, calendar-interval, daily time-interval and recurrence trigger that names no time
    /// zone <paramref name="timeZone" /> when it is scheduled, instead of <see cref="TimeZoneInfo.Local" />.
    /// </summary>
    /// <remarks>
    /// Sugar over <see cref="QuartzSchedulerOptions.DefaultTimeZone" />, which says which triggers take it
    /// and when. A trigger given a zone of its own, <see cref="TimeZoneInfo.Local" /> included, keeps it.
    /// Calling this again replaces the default.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="timeZone">The zone, for example <c>TimeZoneInfo.Utc</c> or <c>TimeZones.FindById("Europe/Helsinki")</c>.</param>
    public static IQuartzBuilder UseDefaultTimeZone(this IQuartzBuilder builder, TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(timeZone);

        builder.Services.Configure<QuartzSchedulerOptions>(builder.SchedulerName, options => options.DefaultTimeZone = timeZone);
        return builder;
    }

    /// <summary>
    /// Makes this node acquire and misfire-handle only the execution groups named, and nothing else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Sugar over <see cref="QuartzSchedulerOptions.ServedExecutionGroups" />: a group name, or
    /// <c>_</c> for the triggers that carry none. A trigger in a group no live node serves waits until a
    /// serving node arrives; the health check and the dashboard report such a group. Calling this
    /// again adds to the list; naming a group twice is refused at startup, as is naming any group here
    /// and in <see cref="RefuseExecutionGroups" /> both.
    /// </para>
    /// <para>
    /// A route, not a limit: how many of a served group run at once is still
    /// <see cref="IQuartzBuilder.UseExecutionLimits" />' business.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="groups">The execution groups this node serves.</param>
    public static IQuartzBuilder ServeExecutionGroups(this IQuartzBuilder builder, params string[] groups)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(groups);

        builder.Services.Configure<QuartzSchedulerOptions>(builder.SchedulerName, options => AddGroups(options.ServedExecutionGroups, groups));
        return builder;
    }

    /// <summary>
    /// Makes this node never acquire or misfire-handle the execution groups named, and serve every
    /// other.
    /// </summary>
    /// <remarks>
    /// Sugar over <see cref="QuartzSchedulerOptions.RefusedExecutionGroups" />, with the spellings and
    /// the rules of <see cref="ServeExecutionGroups" />. A node that refuses every group in use is an
    /// administration node: it runs nothing and serves the dashboard.
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="groups">The execution groups this node refuses.</param>
    public static IQuartzBuilder RefuseExecutionGroups(this IQuartzBuilder builder, params string[] groups)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(groups);

        builder.Services.Configure<QuartzSchedulerOptions>(builder.SchedulerName, options => AddGroups(options.RefusedExecutionGroups, groups));
        return builder;
    }

    /// <summary>
    /// Appends what is not already listed, so a group named by configuration and by code is listed once
    /// rather than refused as a duplicate.
    /// </summary>
    private static void AddGroups(List<string> list, string[] groups)
    {
        foreach (string group in groups)
        {
            if (!list.Contains(group, StringComparer.Ordinal))
            {
                list.Add(group);
            }
        }
    }

    /// <summary>
    /// Pauses a trigger whose retry policy has given up, recording why, so it stops failing on schedule
    /// until an operator resumes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Registers a trigger listener that answers <see cref="ITriggerListener.TriggerRetriesExhausted" />
    /// with <see cref="IScheduler.PauseTriggerWith" />: the reason is the message of what the job threw,
    /// cut to <see cref="PauseDetails.MaxReasonLength" />, and the requester
    /// <c>quartz:retries-exhausted</c>. <see cref="IScheduler.GetTriggerPause" /> and the dashboard show
    /// both. Only a firing that a retry policy applies to — the trigger's, its job type's or the
    /// scheduler's default — can exhaust its retries, so only those triggers are ever paused.
    /// </para>
    /// <para>
    /// A trigger with no next occurrence is finished by the same completion, and there is nothing left of
    /// it to pause. Calling this twice for one scheduler registers one listener.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    public static IQuartzBuilder PauseTriggerWhenRetriesExhausted(this IQuartzBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        foreach (ServiceDescriptor descriptor in builder.Services)
        {
            if (descriptor.ServiceType == typeof(RetriesExhaustedPauseMarker)
                && descriptor.ImplementationInstance is RetriesExhaustedPauseMarker marker
                && marker.SchedulerName == builder.SchedulerName)
            {
                return builder;
            }
        }

        builder.Services.AddSingleton(new RetriesExhaustedPauseMarker(builder.SchedulerName));
        return builder.AddTriggerListener(new RetriesExhaustedPauseListener());
    }

    /// <summary>
    /// Says a scheduler's retries-exhausted pause has been registered, so a second call registers no
    /// second listener; for the reason <see cref="JobLogScopeMarker" /> is a descriptor.
    /// </summary>
    private sealed record RetriesExhaustedPauseMarker(string SchedulerName);

    /// <summary>
    /// Keeps what each of this scheduler's jobs logs while it runs, and records it with the execution's
    /// history row.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A line is kept when it is logged through the container's <c>ILoggerFactory</c> on the firing's own
    /// flow — by the job, by a service it calls, by work it starts and awaits — from the moment the job
    /// starts until the firing ends. Lines logged anywhere else are not kept, so two jobs running at once
    /// keep only their own. What is kept is bounded by <see cref="ExecutionLogCaptureOptions" />, oldest
    /// line dropped first, and lands on <see cref="ExecutionHistoryEntry.Log" />, which
    /// <see cref="Extensibility.IExecutionHistoryStore.GetExecution" /> reads back.
    /// </para>
    /// <para>
    /// Two registrations: a logger provider for the container, added once however many schedulers ask,
    /// and a middleware for this scheduler, which is what makes its firings the captured ones. The
    /// middleware takes its place in the chain where the call is written; register this first to keep
    /// what other middleware logs too. The provider is filtered like any other, and its alias for
    /// <c>Logging</c> configuration is <c>QuartzExecutionLog</c>.
    /// </para>
    /// <para>
    /// A <c>Use*</c> call because what it installs is a capability of the scheduler rather than something
    /// it holds, as <c>UseTimeZoneConverter</c> is. Without it nothing is captured and nothing is paid:
    /// no provider is registered, so no log call anywhere reaches this code.
    /// </para>
    /// </remarks>
    /// <param name="builder">The builder.</param>
    /// <param name="configure">Sets the bounds; the defaults are 200 entries and 16 KB per execution.</param>
    /// <exception cref="SchedulerConfigException">
    /// Raised when the scheduler is built, around an <see cref="OptionsValidationException" />, for a
    /// <see cref="ExecutionLogCaptureOptions.MaxLines" /> below <c>1</c> or a
    /// <see cref="ExecutionLogCaptureOptions.MaxBytes" /> below <c>256</c>.
    /// </exception>
    public static IQuartzBuilder UseExecutionLogCapture(this IQuartzBuilder builder, Action<ExecutionLogCaptureOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureOptions(configure);
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<ExecutionLogCaptureOptions>, ExecutionLogCaptureOptionsValidator>());
        builder.Services.TryAddEnumerable(
            ServiceDescriptor.Singleton<ILoggerProvider, ExecutionLogCaptureProvider>());

        return builder.AddJobMiddleware(provider => new ExecutionLogCaptureMiddleware(
            provider.GetRequiredService<IOptions<ExecutionLogCaptureOptions>>().Value,
            provider.GetService<TimeProvider>() ?? TimeProvider.System));
    }
}
