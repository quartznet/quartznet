namespace Quartz.Documentation.Samples.Triggers;

// The jobs the samples of docs/_content/docs/4.x/triggers/ schedule. A page that shows a job in full has
// it in a region of its own; these are here only so that the samples that name them compile.

public sealed class SyncOrders : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public sealed class SendDigest : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public sealed class RunPayroll : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public sealed class CleanUp : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}

public sealed record ImportRequest(string Region);

public sealed class ImportOrders : IJob<ImportRequest>
{
    public ValueTask Execute(IJobExecutionContext context, ImportRequest input, CancellationToken cancellationToken = default) => default;
}

public sealed class ReconcileOrders : IJob<ImportRequest>
{
    public ValueTask Execute(IJobExecutionContext context, ImportRequest input, CancellationToken cancellationToken = default) => default;
}

public interface IOrderApi
{
    ValueTask Sync(CancellationToken cancellationToken = default);
}
