using System.Globalization;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Extensibility;
using Quartz.Xml;

namespace Quartz.Configuration;

/// <summary>
/// Reuse logic for adding and removing items by using XmlSchedulingDataProcessor.
/// </summary>
internal sealed class ContainerConfigurationProcessor : XmlSchedulingDataProcessor
{
    private readonly ILogger<ContainerConfigurationProcessor> logger;
    private readonly QuartzOptions options;
    private readonly List<IJobDetail> jobs;
    private readonly List<ITrigger> triggers;
    private readonly List<GeneratedIdentity> generatedIdentities;
    private readonly List<SwitchedOffTrigger> switchedOff;

    /// <summary>
    /// What a start does with each declared trigger whose registration said, when its key is stored. A key is
    /// declared once, since a second declaration of it is refused, so the registrations' answers merge.
    /// </summary>
    private readonly Dictionary<TriggerKey, ExistingTriggerHandling> existingTriggerHandling;

    /// <summary>
    /// Every job the registrations declare, those <see cref="WithoutJobsLeftUntriggered" /> leaves out
    /// included: a job is the declarations' whether or not it is stored.
    /// </summary>
    private readonly List<JobKey> declaredJobKeys;

    /// <summary>
    /// The most trigger keys <see cref="ReportPinsUnderGeneratedInstanceId" /> names; the rest are counted.
    /// </summary>
    private const int PinnedTriggerKeysNamed = 5;

    /// <remarks>
    /// Takes the resolved options and this scheduler's own content registrations rather than
    /// <see cref="IOptions{TOptions}"/> and the container's unkeyed services, so that a named scheduler is
    /// handed its own of both instead of every scheduler sharing the default scheduler's.
    /// </remarks>
    public ContainerConfigurationProcessor(
        ILogger<ContainerConfigurationProcessor> logger,
        ITypeLoader typeLoader,
        TimeProvider timeProvider,
        QuartzOptions options,
        IEnumerable<ISchedulerContent> content)
        : base(logger, typeLoader, timeProvider)
    {
        this.logger = logger;
        this.options = options;

        // Materialized once: each registration builds its jobs and triggers when it is first resolved,
        // and enumerating twice would be two passes over the same lazily built content.
        ISchedulerContent[] parts = content.ToArray();
        triggers = parts.SelectMany(x => x.Triggers).ToList();
        switchedOff = parts.SelectMany(x => x.SwitchedOffTriggers).ToList();
        List<IJobDetail> declared = parts.SelectMany(x => x.Jobs).ToList();
        declaredJobKeys = declared.Select(static x => x.Key).ToList();
        jobs = WithoutJobsLeftUntriggered(declared, triggers, switchedOff);
        generatedIdentities = parts.Select(x => x.GeneratedIdentity).OfType<GeneratedIdentity>().ToList();

        existingTriggerHandling = [];
        foreach (ISchedulerContent part in parts)
        {
            foreach ((TriggerKey key, ExistingTriggerHandling handling) in part.ExistingTriggerHandling)
            {
                existingTriggerHandling[key] = handling;
            }
        }
    }

    /// <summary>
    /// The jobs to store, less every non-durable one whose triggers were all switched off.
    /// </summary>
    /// <remarks>
    /// Such a job has nothing left to fire it, and storing a non-durable job without a trigger is refused,
    /// so it is left out rather than failing the start. A copy already stored goes as non-durable jobs do:
    /// with the last of its triggers, which <see cref="ScheduleJobs" /> unschedules.
    /// </remarks>
    private static List<IJobDetail> WithoutJobsLeftUntriggered(
        IEnumerable<IJobDetail> jobs,
        List<ITrigger> triggers,
        List<SwitchedOffTrigger> switchedOff)
    {
        if (switchedOff.Count == 0)
        {
            return jobs.ToList();
        }

        HashSet<JobKey> triggered = [.. triggers.Select(x => x.JobKey)];
        HashSet<JobKey> lostTriggers = [.. switchedOff.Select(x => x.JobKey)];

        return jobs
            .Where(job => job.Durable || triggered.Contains(job.Key) || !lostTriggers.Contains(job.Key))
            .ToList();
    }

    /// <summary>
    /// Unschedules every switched-off trigger a store already holds, saying so once for each, then stores
    /// the rest.
    /// </summary>
    /// <remarks>
    /// First, as a file's delete commands are: a non-durable job whose only stored trigger is switched off is
    /// deleted with it, before the registrations that remain are applied.
    /// </remarks>
    public override async ValueTask ScheduleJobs(IScheduler scheduler, CancellationToken cancellationToken = default)
    {
        // What the base records is only what it stores; a switched-off trigger, its job, and a job left out
        // for having nothing to fire it are the declarations' too, so the first start does not prune them.
        DeclaredContent.Of(scheduler)?.Declare(
            declaredJobKeys.Concat(switchedOff.Select(static x => x.JobKey)),
            switchedOff.Select(static x => x.Key));

        foreach (SwitchedOffTrigger trigger in switchedOff)
        {
            bool unscheduled = await scheduler.UnscheduleJob(trigger.Key, cancellationToken).ConfigureAwait(false);
            logger.TriggerSwitchedOffByConfiguration(trigger.Key, trigger.Source, unscheduled);
        }

        await base.ScheduleJobs(scheduler, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Warns once for each registration whose job or trigger was stored under a generated key, when the
    /// store keeps it.
    /// </summary>
    /// <remarks>
    /// A generated key is new on every start, so a persistent store finds nothing to replace and keeps
    /// another copy each time. The in-memory store starts empty, which makes the same key harmless there.
    /// </remarks>
    /// <param name="storePersists">Whether the scheduler's store keeps what it is given across starts.</param>
    public void ReportGeneratedIdentities(bool storePersists)
    {
        if (!storePersists)
        {
            return;
        }

        foreach (GeneratedIdentity identity in generatedIdentities)
        {
            logger.GeneratedIdentityInPersistentStore(identity.Registration, identity.Kind, identity.Key);
        }
    }

    /// <summary>
    /// Warns once when declared triggers are pinned to a node by name and this node's instance id was
    /// generated (#4139).
    /// </summary>
    /// <remarks>
    /// <para>
    /// A pin names an instance id, and a generated one carries the clock, so it is never the name a pin
    /// carries; a pin taken from it breaks at that node's next start. Such a trigger runs on whichever
    /// node acquires it, and nothing else says why. Only a pin named with <see cref="PreferredNode.For" />
    /// counts: <see cref="PreferredNode.Auto" /> is claimed by whichever node fires the trigger, whatever
    /// its id.
    /// </para>
    /// <para>
    /// The declared triggers are the ones registered in code, by attribute and in a <c>Quartz:Schedule</c>
    /// file. One warning for all of them, naming the first few, rather than one per trigger: the fix is the
    /// node's configuration, not each trigger.
    /// </para>
    /// </remarks>
    /// <param name="schedulerName">The scheduler's name.</param>
    /// <param name="instanceId">The instance id this node generated.</param>
    public void ReportPinsUnderGeneratedInstanceId(string schedulerName, string instanceId)
    {
        List<TriggerKey> pinned = [];
        foreach (ITrigger trigger in triggers)
        {
            if (trigger.PreferredNode is { IsNone: false, IsAutomatic: false })
            {
                pinned.Add(trigger.Key);
            }
        }

        if (pinned.Count == 0)
        {
            return;
        }

        string named = string.Join(", ", pinned.Take(PinnedTriggerKeysNamed).Select(static key => $"'{key}'"));
        string keys = pinned.Count > PinnedTriggerKeysNamed
            ? $"{named} and {(pinned.Count - PinnedTriggerKeysNamed).ToString(CultureInfo.InvariantCulture)} more"
            : named;

        logger.PinnedTriggersUnderGeneratedInstanceId(schedulerName, instanceId, pinned.Count, keys);
    }

    /// <remarks>
    /// The effective value rather than the property: <see cref="SchedulingOptions.OverwriteExistingData" />
    /// defaults to <see langword="true" />, and setting only
    /// <see cref="SchedulingOptions.IgnoreDuplicates" /> means the default was never a statement.
    /// </remarks>
    public override bool OverwriteExistingData => options.Scheduling.EffectiveOverwriteExistingData;
    public override bool IgnoreDuplicates => options.Scheduling.IgnoreDuplicates;
    public override bool ScheduleTriggerRelativeToReplacedTrigger => options.Scheduling.ScheduleTriggerRelativeToReplacedTrigger;

    /// <remarks>
    /// The trigger's registration first, in either direction, then the scheduler's
    /// <see cref="SchedulingOptions.ExistingTriggers" />.
    /// </remarks>
    protected override ExistingTriggerHandling ExistingTriggerHandlingOf(ITrigger trigger)
    {
        return existingTriggerHandling.TryGetValue(trigger.Key, out ExistingTriggerHandling handling)
            ? handling
            : options.Scheduling.ExistingTriggers;
    }

    protected override List<IJobDetail> LoadedJobs => jobs;
    protected override List<ITrigger> LoadedTriggers => triggers;
}
