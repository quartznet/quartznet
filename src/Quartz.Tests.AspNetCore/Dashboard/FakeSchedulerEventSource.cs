using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

using Quartz.Extensibility;
using Quartz.HttpApiContract;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// An event stream a test pushes into, so that a page or the hub forwarder can be driven without a
/// scheduler, a broker or a socket.
/// </summary>
/// <remarks>
/// It is the seam both of them read: the Live Logs page resolves a source per scheduler, and so does the
/// forwarder that feeds the hub. A fake of it is therefore the whole of what either needs to be exercised —
/// where the page used to need a SignalR connection and the events used to need a scheduler to raise them.
/// </remarks>
internal sealed class FakeSchedulerEventSource : ISchedulerEventSource
{
    private readonly ConcurrentDictionary<string, Channel<SchedulerEvent>> streams = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> subscribed = [];
    private int open;

    /// <summary>
    /// The schedulers that have been subscribed to, in order, so a test can say what was watched — and what
    /// was not.
    /// </summary>
    public List<string> Subscribed
    {
        get
        {
            lock (subscribed)
            {
                return [.. subscribed];
            }
        }
    }

    /// <summary>How many subscriptions are being read now.</summary>
    public int Open => Volatile.Read(ref open);

    /// <summary>
    /// What <see cref="Subscribe" /> should raise instead of streaming, for the case a target serves no
    /// event stream at all.
    /// </summary>
    public Exception? Failure { get; set; }

    public async IAsyncEnumerable<SchedulerEvent> Subscribe(
        string schedulerName,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Failure is { } failure)
        {
            Record(schedulerName);
            throw failure;
        }

        // The stream exists before the subscription is recorded. A test that sees the subscription in
        // Subscribed and ends or fails the stream at once must reach this one, not find no stream and
        // leave the subscriber waiting forever.
        Channel<SchedulerEvent> stream = Stream(schedulerName);
        Record(schedulerName);

        // Cancellation completes the enumeration rather than raising, which is what the contract says and
        // what the broker and the HTTP reader both do.
        using CancellationTokenRegistration registration = cancellationToken.Register(
            static state => ((Channel<SchedulerEvent>) state!).Writer.TryComplete(), stream);

        Interlocked.Increment(ref open);
        try
        {
            while (await stream.Reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                while (stream.Reader.TryRead(out SchedulerEvent? schedulerEvent))
                {
                    yield return schedulerEvent;
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref open);
        }
    }

    /// <summary>
    /// Hands one event to whoever is watching the scheduler it names.
    /// </summary>
    public void Push(SchedulerEvent schedulerEvent) => Stream(schedulerEvent.SchedulerName).Writer.TryWrite(schedulerEvent);

    /// <summary>
    /// Ends one scheduler's stream, the way a scheduler that went away does. A later subscription gets a
    /// stream of its own, as one to a scheduler that came back, or to an agent redeployed under the same
    /// target, does.
    /// </summary>
    public void End(string schedulerName) => Close(schedulerName, failure: null);

    /// <summary>
    /// Fails one scheduler's stream with <paramref name="failure" />, the way a connection that broke does.
    /// A later subscription gets a stream of its own.
    /// </summary>
    public void Fail(string schedulerName, Exception failure) => Close(schedulerName, failure);

    private void Close(string schedulerName, Exception? failure)
    {
        if (streams.TryRemove(schedulerName, out Channel<SchedulerEvent>? stream))
        {
            stream.Writer.TryComplete(failure);
        }
    }

    private void Record(string schedulerName)
    {
        lock (subscribed)
        {
            subscribed.Add(schedulerName);
        }
    }

    private Channel<SchedulerEvent> Stream(string schedulerName) =>
        streams.GetOrAdd(schedulerName, _ => Channel.CreateUnbounded<SchedulerEvent>());
}
