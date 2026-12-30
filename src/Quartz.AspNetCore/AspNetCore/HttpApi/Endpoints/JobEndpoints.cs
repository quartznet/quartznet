using System.ComponentModel;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;

using Quartz.AspNetCore.HttpApi.Util;
using Quartz.HttpApiContract;
using Quartz.Extensibility;
using Quartz.Util;

namespace Quartz.AspNetCore.HttpApi.Endpoints;

internal static class JobEndpoints
{
    public static IEnumerable<RouteHandlerBuilder> MapEndpoints(IEndpointRouteBuilder builder, QuartzHttpApiOptions options)
    {
        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.QueryJobs), QueryJobs)
            .WithQuartzDefaults(SchedulerRoutes.QueryJobs, "Query jobs");

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.FetchJobs), FetchJobs)
            .WithQuartzDefaults(SchedulerRoutes.FetchJobs, "Fetch jobs by key");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.GetJobDetails), GetJobDetails)
            .WithQuartzDefaults(SchedulerRoutes.GetJobDetails, "Get job details");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.CheckJobExists), CheckJobExists)
            .WithQuartzDefaults(SchedulerRoutes.CheckJobExists, "Check job exists");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.GetJobTriggers), GetJobTriggers)
            .WithQuartzDefaults(SchedulerRoutes.GetJobTriggers, "Get job triggers");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.QueryFireInstances), QueryFireInstances)
            .WithQuartzDefaults(SchedulerRoutes.QueryFireInstances, "Query fire instances");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.GetFireInstanceLog), GetFireInstanceLog)
            .WithQuartzDefaults(SchedulerRoutes.GetFireInstanceLog, "Get a running firing's log");

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.PauseJob), PauseJob)
            .WithQuartzDefaults(SchedulerRoutes.PauseJob, "Pause job")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.PauseJobs), PauseJobs)
            .WithQuartzDefaults(SchedulerRoutes.PauseJobs, "Pause jobs")
            .WithQuartzMutation(options);

        // The key-set forms live under "keys" because the collection-level "pause" and "resume"
        // already belong to the group-matcher forms, which select by query string rather than body.
        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.PauseJobKeys), PauseJobKeys)
            .WithQuartzDefaults(SchedulerRoutes.PauseJobKeys, "Pause jobs by key")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.ResumeJob), ResumeJob)
            .WithQuartzDefaults(SchedulerRoutes.ResumeJob, "Resume job")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.ResumeJobs), ResumeJobs)
            .WithQuartzDefaults(SchedulerRoutes.ResumeJobs, "Resume jobs")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.ResumeJobKeys), ResumeJobKeys)
            .WithQuartzDefaults(SchedulerRoutes.ResumeJobKeys, "Resume jobs by key")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.TriggerJob), TriggerJob)
            .WithQuartzDefaults(SchedulerRoutes.TriggerJob, "Trigger job")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.InterruptJob), InterruptJob)
            .WithQuartzDefaults(SchedulerRoutes.InterruptJob, "Interrupt job")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.InterruptJobInstance), InterruptJobInstance)
            .WithQuartzDefaults(SchedulerRoutes.InterruptJobInstance, "Interrupt job instance")
            .WithQuartzMutation(options);

        yield return builder.MapDelete(options.PatternFor(SchedulerRoutes.DeleteJob), DeleteJob)
            .WithQuartzDefaults(SchedulerRoutes.DeleteJob, "Delete job")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.DeleteJobs), DeleteJobs)
            .WithQuartzDefaults(SchedulerRoutes.DeleteJobs, "Delete jobs")
            .WithQuartzMutation(options);

        // "delete" was taken by the key-set form before there was a group form, so the group form
        // says so in its path rather than taking the plain one away from an endpoint that has it.
        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.DeleteJobsByGroup), DeleteJobsByGroup)
            .WithQuartzDefaults(SchedulerRoutes.DeleteJobsByGroup, "Delete jobs by group")
            .WithQuartzMutation(options);

        yield return builder.MapPost(options.PatternFor(SchedulerRoutes.AddJob), AddJob)
            .WithQuartzDefaults(SchedulerRoutes.AddJob, "Add job")
            .WithQuartzMutation(options)
            .ProducesJobTypeRefusal(options);

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.QueryJobGroups), QueryJobGroups)
            .WithQuartzDefaults(SchedulerRoutes.QueryJobGroups, "Query job groups");

        yield return builder.MapGet(options.PatternFor(SchedulerRoutes.IsJobGroupPaused), IsJobGroupPaused)
            .WithQuartzDefaults(SchedulerRoutes.IsJobGroupPaused, "Is job group paused");
    }

    [ProducesResponseType(typeof(PagedResultDto<JobHeaderDto>), StatusCodes.Status200OK)]
    private static Task<IResult> QueryJobs(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        int skip = 0,
        [Description(EndpointHelper.TakeDescription)] string? take = null,
        bool includeTotalCount = false,
        string? groupContains = null,
        string? groupEndsWith = null,
        string? groupStartsWith = null,
        string? groupEquals = null,
        string? nameContains = null,
        string? nameEndsWith = null,
        string? nameStartsWith = null,
        string? nameEquals = null,
        [Description("Compare the group and name filters ignoring upper and lower case")] bool ignoreCase = false,
        CancellationToken cancellationToken = default)
    {
        ListingParameters listing = endpointHelper.Listing(skip, take, includeTotalCount) with
        {
            GroupContains = groupContains,
            GroupEndsWith = groupEndsWith,
            GroupStartsWith = groupStartsWith,
            GroupEquals = groupEquals,
            NameContains = nameContains,
            NameEndsWith = nameEndsWith,
            NameStartsWith = nameStartsWith,
            NameEquals = nameEquals,
            IgnoreCase = ignoreCase
        };

        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.QueryJobs(scheduler, listing, cancellationToken));
    }

    [ProducesResponseType(typeof(JobDetailDto[]), StatusCodes.Status200OK)]
    private static Task<IResult> FetchJobs(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        KeyDto[] request,
        CancellationToken cancellationToken = default)
    {
        EndpointHelper.AssertKeysToFetch(request);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            async scheduler =>
            {
                JobDataMask mask = await endpointHelper.MaskFor(httpContext, schedulerName, SchedulerRoutes.FetchJobs, cancellationToken).ConfigureAwait(false);
                return await SchedulerOperations.FetchJobs(scheduler, request, mask, cancellationToken).ConfigureAwait(false);
            });
    }

    [ProducesResponseType(typeof(JobDetailDto), StatusCodes.Status200OK)]
    private static Task<IResult> GetJobDetails(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository, async scheduler =>
        {
            JobKey jobKey = new(jobName, jobGroup);
            JobDataMask mask = await endpointHelper.MaskFor(httpContext, schedulerName, SchedulerRoutes.GetJobDetails, cancellationToken).ConfigureAwait(false);
            return await SchedulerOperations.GetJobDetails(scheduler, jobKey, mask, cancellationToken).ConfigureAwait(false)
                   ?? throw NotFoundException.ForJob(jobKey);
        });
    }

    [ProducesResponseType(typeof(ExistsResponse), StatusCodes.Status200OK)]
    private static Task<IResult> CheckJobExists(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.CheckJobExists(scheduler, new JobKey(jobName, jobGroup), cancellationToken));
    }

    [ProducesResponseType(typeof(OpenApi.Trigger[]), StatusCodes.Status200OK)]
    private static Task<IResult> GetJobTriggers(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            async scheduler =>
            {
                JobDataMask mask = await endpointHelper.MaskFor(httpContext, schedulerName, SchedulerRoutes.GetJobTriggers, cancellationToken).ConfigureAwait(false);
                return await SchedulerOperations.GetJobTriggers(scheduler, new JobKey(jobName, jobGroup), mask, cancellationToken).ConfigureAwait(false);
            });
    }

    [ProducesResponseType(typeof(PagedResultDto<FireInstanceDto>), StatusCodes.Status200OK)]
    private static Task<IResult> QueryFireInstances(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        int skip = 0,
        [Description(EndpointHelper.TakeDescription)] string? take = null,
        bool includeTotalCount = false,
        string? groupContains = null,
        string? groupEndsWith = null,
        string? groupStartsWith = null,
        string? groupEquals = null,
        string? nameContains = null,
        string? nameEndsWith = null,
        string? nameStartsWith = null,
        string? nameEquals = null,
        string? jobName = null,
        string? jobGroup = null,
        string? schedulerInstanceId = null,
        string? state = null,
        CancellationToken cancellationToken = default)
    {
        ListingParameters listing = endpointHelper.Listing(skip, take, includeTotalCount, state) with
        {
            GroupContains = groupContains,
            GroupEndsWith = groupEndsWith,
            GroupStartsWith = groupStartsWith,
            GroupEquals = groupEquals,
            NameContains = nameContains,
            NameEndsWith = nameEndsWith,
            NameStartsWith = nameStartsWith,
            NameEquals = nameEquals
        };

        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.QueryFireInstances(scheduler, listing, jobName, jobGroup, schedulerInstanceId, cancellationToken));
    }

    /// <summary>
    /// The lines a running firing has logged after a cursor, read in this process, where it runs (#4437).
    /// </summary>
    /// <remarks>
    /// <c>{ status, schedulerInstanceId, entries, next, missed, hasMore }</c>. <c>status</c> is <c>Running</c>,
    /// <c>NotCaptured</c> for a scheduler that does not call <c>UseExecutionLogCapture()</c>, <c>NotRunning</c> under
    /// this node's id for a firing it does not run, or <c>Unreachable</c> through a store window, which no process
    /// here runs. <c>after</c> below 0 or <c>take</c> outside 1 to 1000 is a <c>400</c>; an answer stops before the
    /// entry that would take it past 64 KB, but carries one entry at least. A scheduler that cannot read a running
    /// firing's log is a <c>501</c> naming <see cref="NotSupportedException" />.
    /// </remarks>
    [ProducesResponseType(typeof(FireInstanceLogResponse), StatusCodes.Status200OK)]
    private static Task<IResult> GetFireInstanceLog(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string fireInstanceId,
        [Description("How many entries the reader already has: the next of its last answer, 0 at first")] long after = 0,
        [Description("How many entries to answer, from 1 to 1000")] int take = Quartz.Impl.FireInstanceLogs.DefaultTake,
        [Description("The node that runs the firing, as its row lists it: a cluster of targets asks that node alone")] string? schedulerInstanceId = null,
        CancellationToken cancellationToken = default)
    {
        return EndpointHelper.ExecuteWithResolution(schedulerName, target, httpContext, schedulerRepository, async resolution =>
        {
            // A window is a scheduler never started: asked, it would answer "not running" under its own id, and a
            // reader would take that for another node.
            if (resolution.IsWindow)
            {
                return endpointHelper.JsonResponse(SchedulerOperations.GetFireInstanceLogThroughAWindow(after, take));
            }

            FireInstanceLogResponse response;
            try
            {
                response = await SchedulerOperations.GetFireInstanceLog(resolution.Scheduler, fireInstanceId, after, take, schedulerInstanceId, cancellationToken).ConfigureAwait(false);
            }
            catch (NotSupportedException e)
            {
                // A scheduler that cannot read a running firing's log, one this host did not build, or a target
                // that cannot: a 501 naming why, as a history store that cannot answer is, never a server fault.
                throw new NotServedException(e);
            }

            return endpointHelper.JsonResponse(response);
        });
    }

    /// <summary>
    /// Pauses a job's triggers, recording why and who asked.
    /// </summary>
    /// <remarks>
    /// The body is optional, and so is each of its members. No body — or one that says nothing — is the
    /// reasonless pause, made through the reasonless member as before 4.3; with a body, a missing
    /// <c>requestedBy</c> is the authenticated user.
    /// </remarks>
    [ProducesResponseType(typeof(OperationAppliedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> PauseJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        HttpContext httpContext,
        string schedulerName,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PauseRequest? request,
        CancellationToken cancellationToken = default)
    {
        PauseDetails? details = EndpointHelper.PauseDetailsFor(request, httpContext);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.PauseJob(scheduler, new JobKey(jobName, jobGroup), HttpOperatorAudit.PauseOf(httpContext, details), cancellationToken));
    }

    /// <summary>
    /// Pauses the matching job groups, recording why and who asked.
    /// </summary>
    /// <remarks>
    /// The body is optional, as on the single-job pause.
    /// </remarks>
    [ProducesResponseType(typeof(AffectedGroupsResponse), StatusCodes.Status200OK)]
    private static Task<IResult> PauseJobs(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        HttpContext httpContext,
        string schedulerName,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] PauseRequest? request,
        string? groupContains = null,
        string? groupEndsWith = null,
        string? groupStartsWith = null,
        string? groupEquals = null,
        CancellationToken cancellationToken = default)
    {
        PauseDetails? details = EndpointHelper.PauseDetailsFor(request, httpContext);
        ListingParameters groups = ListingParameters.Groups(groupContains, groupEndsWith, groupStartsWith, groupEquals);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.PauseJobs(scheduler, groups, HttpOperatorAudit.PauseOf(httpContext, details), cancellationToken));
    }

    /// <summary>
    /// Pauses a set of jobs, recording why and who asked when the body says so.
    /// </summary>
    /// <remarks>
    /// As on the key-set trigger pause: a body with neither <c>reason</c> nor <c>requestedBy</c> is the
    /// reasonless pause, even from an authenticated caller.
    /// </remarks>
    [ProducesResponseType(typeof(AppliedJobKeysResponse), StatusCodes.Status200OK)]
    private static Task<IResult> PauseJobKeys(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        HttpContext httpContext,
        string schedulerName,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        JobKeySetPauseRequest request,
        CancellationToken cancellationToken = default)
    {
        EndpointHelper.AssertIsValid(request);
        PauseDetails? details = EndpointHelper.KeySetPauseDetailsFor(request, httpContext);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.PauseJobKeys(scheduler, request, HttpOperatorAudit.PauseOf(httpContext, details), cancellationToken));
    }

    [ProducesResponseType(typeof(OperationAppliedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> ResumeJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.ResumeJob(scheduler, new JobKey(jobName, jobGroup), cancellationToken));
    }

    [ProducesResponseType(typeof(AffectedGroupsResponse), StatusCodes.Status200OK)]
    private static Task<IResult> ResumeJobs(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string? groupContains = null,
        string? groupEndsWith = null,
        string? groupStartsWith = null,
        string? groupEquals = null,
        CancellationToken cancellationToken = default)
    {
        ListingParameters groups = ListingParameters.Groups(groupContains, groupEndsWith, groupStartsWith, groupEquals);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.ResumeJobs(scheduler, groups, cancellationToken));
    }

    [ProducesResponseType(typeof(AppliedJobKeysResponse), StatusCodes.Status200OK)]
    private static Task<IResult> ResumeJobKeys(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        JobKeySetRequest request,
        CancellationToken cancellationToken = default)
    {
        EndpointHelper.AssertIsValid(request);
        HttpOperatorAudit.Describe(httpContext, request);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.ResumeJobKeys(scheduler, request, cancellationToken));
    }

    /// <summary>
    /// Fires a stored job now, with the job data the body carries, recording who asked for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The route needs <see cref="SchedulerAccess.Operate" />, which the operation policy has already
    /// asked; a body that carries job data is asked again at <see cref="SchedulerAccess.Administer" /> here,
    /// once it is read, because a stored <c>NativeJob</c> runs the command its job data names.
    /// </para>
    /// <para>
    /// The run records the body's <c>requestedBy</c>, else the authenticated user, as a pause does (#4504). It
    /// goes on the firing's copy of the data after the caller's own data has been judged, so it never raises
    /// the role, and a dashboard calling with a service identity names its visitor.
    /// </para>
    /// </remarks>
    [ProducesResponseType(StatusCodes.Status200OK)]
    private static async Task<IResult> TriggerJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        HttpContext httpContext,
        string schedulerName,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        TriggerJobRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        // Said before the data is judged, so a refusal for the data is recorded with the run's requester too (#4505).
        string? requestedBy = TriggerJobRequest.RequesterOf(request, EndpointHelper.AuthenticatedUser(httpContext));
        bool carriesJobData = SchedulerRoutes.CarriesJobData(request?.JobData);
        HttpOperatorAudit.Describe(httpContext, requestedBy, carriesJobData: carriesJobData);

        if (await OperationAuthorization.RefuseJobData(httpContext, schedulerName, request?.JobData, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return refusal;
        }

        endpointHelper.AssertHoldsNoMask(request?.JobData);

        if (carriesJobData)
        {
            AuditNote.Add(httpContext, "with job data");
        }

        // The requester is read when the run is made, after the application's audit, which may name another.
        return await EndpointHelper.ExecuteWithOkResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.TriggerJob(
                scheduler, new JobKey(jobName, jobGroup), request, HttpOperatorAudit.RequesterOf(httpContext, requestedBy), cancellationToken)).ConfigureAwait(false);
    }

    [ProducesResponseType(typeof(OperationAppliedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> InterruptJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        AuditNote.IfNotApplied(httpContext, "no firing of the job was running");
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.InterruptJob(scheduler, new JobKey(jobName, jobGroup), cancellationToken));
    }

    [ProducesResponseType(typeof(OperationAppliedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> InterruptJobInstance(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string fireInstanceId,
        CancellationToken cancellationToken = default)
    {
        AuditNote.IfNotApplied(httpContext, "the firing is no longer running");
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.InterruptJobInstance(scheduler, fireInstanceId, cancellationToken));
    }

    [ProducesResponseType(typeof(OperationAppliedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> DeleteJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        string jobName,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.DeleteJob(scheduler, new JobKey(jobName, jobGroup), cancellationToken));
    }

    /// <summary>
    /// Deletes a set of jobs, answering with the keys it deleted.
    /// </summary>
    /// <remarks>
    /// A partial hit deletes the jobs it found, so the answer is the keys rather than a flag: a key
    /// that names no job is absent from the list, and <c>jobs.length == request.jobs.length</c> is
    /// the "every key was found" question a caller used to have to take on trust.
    /// </remarks>
    [ProducesResponseType(typeof(AppliedJobKeysResponse), StatusCodes.Status200OK)]
    private static Task<IResult> DeleteJobs(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        DeleteJobsRequest request,
        CancellationToken cancellationToken = default)
    {
        EndpointHelper.AssertIsValid(request);
        HttpOperatorAudit.Describe(httpContext, request);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.DeleteJobs(scheduler, request, cancellationToken));
    }

    /// <summary>
    /// Deletes every job in the matching groups, answering with the keys it deleted.
    /// </summary>
    /// <remarks>
    /// The group matcher is the same one the pause and resume endpoints take, and the answer is the
    /// keys rather than the group names: a delete leaves nothing behind to remember about a group,
    /// so what a caller can use is what went.
    /// </remarks>
    [ProducesResponseType(typeof(AppliedJobKeysResponse), StatusCodes.Status200OK)]
    private static Task<IResult> DeleteJobsByGroup(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string? groupContains = null,
        string? groupEndsWith = null,
        string? groupStartsWith = null,
        string? groupEquals = null,
        CancellationToken cancellationToken = default)
    {
        ListingParameters groups = ListingParameters.Groups(groupContains, groupEndsWith, groupStartsWith, groupEquals);
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.DeleteJobsByGroup(scheduler, groups, cancellationToken));
    }

    [ProducesResponseType(StatusCodes.Status200OK)]
    private static Task<IResult> AddJob(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        AddJobRequest request,
        CancellationToken cancellationToken = default)
    {
        EndpointHelper.AssertIsValid(request);
        HttpOperatorAudit.Describe(httpContext, request);
        endpointHelper.AssertHoldsNoMask(request.Job.JobDataMap);
        return EndpointHelper.ExecuteWithOkResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.AddJob(scheduler, request, dto => RequestedJobDetail.From(dto, endpointHelper.IsJobTypeAllowed), cancellationToken));
    }

    [ProducesResponseType(typeof(PagedResultDto<JobGroupDto>), StatusCodes.Status200OK)]
    private static Task<IResult> QueryJobGroups(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        int skip = 0,
        [Description(EndpointHelper.TakeDescription)] string? take = null,
        bool includeTotalCount = false,
        bool? paused = null,
        string? nameContains = null,
        string? nameEndsWith = null,
        string? nameStartsWith = null,
        string? nameEquals = null,
        CancellationToken cancellationToken = default)
    {
        ListingParameters listing = endpointHelper.Listing(skip, take, includeTotalCount) with
        {
            NameContains = nameContains,
            NameEndsWith = nameEndsWith,
            NameStartsWith = nameStartsWith,
            NameEquals = nameEquals
        };

        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.QueryJobGroups(scheduler, listing, paused, cancellationToken));
    }

    [ProducesResponseType(typeof(GroupPausedResponse), StatusCodes.Status200OK)]
    private static Task<IResult> IsJobGroupPaused(
        EndpointHelper endpointHelper,
        ISchedulerRepository schedulerRepository,
        string schedulerName,
        HttpContext httpContext,
        [FromQuery(Name = HttpApiConstants.TargetQueryParameter)] string? target,
        string jobGroup,
        CancellationToken cancellationToken = default)
    {
        return endpointHelper.ExecuteWithJsonResponse(schedulerName, target, httpContext, schedulerRepository,
            scheduler => SchedulerOperations.IsJobGroupPaused(scheduler, jobGroup, cancellationToken));
    }
}
