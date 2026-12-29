using System.Security.Claims;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;

namespace Quartz.Tests.AspNetCore.Dashboard.Support;

/// <summary>
/// An <see cref="IAuthorizationService" /> that answers for a fixed set of scheduler names, so a test can
/// say which tenant the visitor is without writing a policy and a handler for it.
/// </summary>
/// <remarks>
/// It records what it was asked, because the resource and the policy name are half of what the dashboard
/// promises: one <c>AuthorizationHandler&lt;TRequirement, SchedulerResource&gt;</c> answers for every
/// scheduler-scoped decision. The end-to-end shape — a real policy, a real handler — is exercised against
/// the HTTP API, where the container is a real one.
/// </remarks>
internal sealed class TestSchedulerAuthorizationService : IAuthorizationService
{
    /// <summary>
    /// The schedulers the visitor passes for. Compared ignoring case, the way every scheduler lookup in
    /// Quartz is.
    /// </summary>
    public HashSet<string> Allowed { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every (policy, resource) pair this service was asked about, in order.
    /// </summary>
    public List<(string PolicyName, object? Resource)> Asked { get; } = [];

    /// <summary>
    /// Whether the answer arrives asynchronously, which is what any handler that reads a tenant table
    /// does. A policy that completes synchronously hides every ordering bug the dashboard can have
    /// between "the visitor changed the scheduler" and "the frame has decided about the new one".
    /// </summary>
    public bool Yields { get; set; }

    /// <summary>The schedulers whose answer waits for something, by name.</summary>
    public Dictionary<string, Task> Waits { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
    {
        throw new NotSupportedException("The dashboard evaluates a named policy, never a bare requirement set.");
    }

    /// <summary>
    /// The operator role the visitor holds under the operation policy, or <see langword="null" /> for none:
    /// what <c>RequireSchedulerRoles</c> would answer, without a principal and a role claim to read it from.
    /// </summary>
    public SchedulerAccess? Role { get; set; }

    /// <summary>
    /// Operations moved to another level, by operation name, as <c>SchedulerRoles.Operations</c> moves them.
    /// An operation not named here needs the level the dashboard asks with.
    /// </summary>
    public Dictionary<string, SchedulerAccess> Operations { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The policy name the operation policy is configured under, which is how a question is told from the
    /// scheduler policy's: the dashboard asks both about the same <see cref="SchedulerResource" /> shape.
    /// </summary>
    public const string OperationPolicyName = "QuartzOperators";

    public async Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
    {
        Asked.Add((policyName, resource));

        if (Yields)
        {
            await Task.Yield();
        }

        if (resource is SchedulerResource { SchedulerName: { } asked } && Waits.TryGetValue(asked, out Task? answer))
        {
            await answer;
        }

        bool succeeded = policyName == OperationPolicyName
            ? resource is SchedulerResource { Access: { } access } operation && Role >= Needed(operation.Operation, access)
            : resource is SchedulerResource scheduler && Allowed.Contains(scheduler.SchedulerName);
        return succeeded ? AuthorizationResult.Success() : AuthorizationResult.Failed();
    }

    private SchedulerAccess Needed(string? operation, SchedulerAccess asked)
    {
        return operation is not null && Operations.TryGetValue(operation, out SchedulerAccess moved) ? moved : asked;
    }
}

/// <summary>
/// The visitor a rendered dashboard belongs to. The real one is the circuit's, seeded by the framework
/// from the request that started it; bUnit renders no circuit, so a test supplies the principal itself.
/// </summary>
internal sealed class TestAuthenticationStateProvider : AuthenticationStateProvider
{
    public ClaimsPrincipal User { get; set; } = new(new ClaimsIdentity());

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        return Task.FromResult(new AuthenticationState(User));
    }
}
