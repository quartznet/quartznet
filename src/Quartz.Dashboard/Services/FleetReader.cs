#region License

/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */

#endregion

using Quartz.Configuration;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Reads something from each of several schedulers, a few at a time and each under a deadline of its own, so that one
/// that does not answer costs its own answer and nobody else's.
/// </summary>
internal static class FleetReader
{
    /// <summary>
    /// How many schedulers are read at once: enough that a few silent ones hold up nothing, few enough that one
    /// visitor's page is not a request to every target in the same instant.
    /// </summary>
    internal const int AtOnce = 8;

    /// <summary>How long one scheduler has, the listing's own budget for a status.</summary>
    internal static TimeSpan Deadline => ContainerSchedulerRegistry.StatusTimeout;

    /// <summary>
    /// Calls <paramref name="read" /> for each of <paramref name="schedulers" /> and hands each answer to
    /// <paramref name="answered" /> as it arrives, one at a time. Completes when every scheduler has answered, failed or
    /// run out of time.
    /// </summary>
    /// <remarks>
    /// Called from a component, <paramref name="read" /> and <paramref name="answered" /> run on its dispatcher. A client
    /// that ignores its token is not waited for past the deadline either.
    /// </remarks>
    /// <param name="schedulers">The schedulers to read, already narrowed to those the visitor may see.</param>
    /// <param name="read">Reads one scheduler; its token is cancelled at the deadline.</param>
    /// <param name="answered">Takes one scheduler's answer.</param>
    /// <param name="timeProvider">The clock the deadline is kept on.</param>
    /// <param name="cancellationToken">The caller's own cancellation, which ends the whole read and is thrown.</param>
    public static async Task ReadEach<T>(
        IReadOnlyCollection<SchedulerHeaderDto> schedulers,
        Func<SchedulerHeaderDto, CancellationToken, Task<T>> read,
        Action<FleetAnswer<T>> answered,
        TimeProvider timeProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedulers);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(answered);
        ArgumentNullException.ThrowIfNull(timeProvider);

        using SemaphoreSlim slots = new(AtOnce);
        Lock handing = new();

        // The caller's context is kept throughout: a component's reads and its rows belong to its dispatcher.
        await Task.WhenAll(schedulers.Select(ReadOne)).ConfigureAwait(true);

        async Task ReadOne(SchedulerHeaderDto scheduler)
        {
            await slots.WaitAsync(cancellationToken).ConfigureAwait(true);
            FleetAnswer<T> answer;
            try
            {
                answer = await Ask(scheduler, read, timeProvider, cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                slots.Release();
            }

            lock (handing)
            {
                answered(answer);
            }
        }
    }

    private static async Task<FleetAnswer<T>> Ask<T>(
        SchedulerHeaderDto scheduler,
        Func<SchedulerHeaderDto, CancellationToken, Task<T>> read,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = new(Deadline, timeProvider);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            T value = await read(scheduler, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            return new FleetAnswer<T>(scheduler, value, Error: null);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (timeout.IsCancellationRequested)
        {
            return new FleetAnswer<T>(scheduler, default, $"No answer within {(int) Deadline.TotalSeconds} seconds.");
        }
        catch (Exception ex)
        {
            return new FleetAnswer<T>(scheduler, default, ex.Message);
        }
    }
}

/// <summary>What one scheduler answered a <see cref="FleetReader" />.</summary>
/// <param name="Scheduler">The scheduler asked.</param>
/// <param name="Value">What it answered, or the default when it did not.</param>
/// <param name="Error">Why there is no answer, as a sentence to show, or <see langword="null" /> when there is one.</param>
internal sealed record FleetAnswer<T>(SchedulerHeaderDto Scheduler, T? Value, string? Error);
