using Microsoft.AspNetCore.Components;

namespace Quartz.Documentation.Samples;

// The types the samples of several pages name in passing. None of them appears on a page; they are here
// only so that the samples that name them compile.

public interface IEmailSender
{
    ValueTask SendDigest(CancellationToken cancellationToken = default);
}

/// <summary>
/// An application service the scheduler's own options are configured from.
/// </summary>
public interface ITablePrefixSource
{
    string TablePrefix { get; }
}

public sealed class LoggingJobListener : IJobListener;

/// <summary>
/// Stands in for the Blazor root component an application hosting the dashboard alongside its own
/// Razor components would have. Written in C# rather than as a .razor file so that the samples project
/// does not need the Razor SDK.
/// </summary>
public sealed class App : IComponent
{
    public void Attach(RenderHandle renderHandle)
    {
    }

    public Task SetParametersAsync(ParameterView parameters) => Task.CompletedTask;
}
