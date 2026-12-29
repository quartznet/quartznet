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

namespace Quartz.Dashboard.Services;

internal enum ToastLevel
{
    Info,
    Success,
    Warning,
    Error
}

internal sealed record ToastMessage(int Id, string Message, ToastLevel Level);

/// <summary>
/// The circuit's toasts: at most five on screen, each removed after its lifetime.
/// </summary>
/// <remarks>
/// A success or a note goes after <see cref="ShortLifetime" />: it confirms what the page already shows. A warning or
/// an error stays <see cref="LongLifetime" />, because it is what the visitor has to read: a refusal and its reason, a
/// failure, an audit record that could not be written (#4505). The lifetimes run on the container's
/// <see cref="TimeProvider" />.
/// They are for the visitor who did what they are about: an action that ends after its visitor has left tells the next
/// one nothing. The action log has it.
/// </remarks>
internal sealed class ToastService
{
    /// <summary>How long a success or a note stays.</summary>
    internal static readonly TimeSpan ShortLifetime = TimeSpan.FromSeconds(4);

    /// <summary>How long a warning or an error stays.</summary>
    internal static readonly TimeSpan LongLifetime = TimeSpan.FromSeconds(10);

    private readonly Lock gate = new();
    private readonly List<ToastMessage> messages = [];
    private readonly TimeProvider timeProvider;
    private readonly DashboardConnection? connection;
    private int nextId;

    /// <param name="timeProvider">The clock the lifetimes run on; the system's when the container has none.</param>
    /// <param name="connection">Whose action is running; <see langword="null" /> where there is no circuit.</param>
    public ToastService(TimeProvider? timeProvider = null, DashboardConnection? connection = null)
    {
        this.connection = connection;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<ToastMessage> Messages
    {
        get
        {
            lock (gate)
            {
                return messages.ToArray();
            }
        }
    }

    public void Info(string message)
    {
        Add(message, ToastLevel.Info);
    }

    public void Success(string message)
    {
        Add(message, ToastLevel.Success);
    }

    /// <summary>
    /// Something the visitor has to notice that is not a failure of what they asked: a request the page declined and
    /// why, or a change whose audit record could not be written.
    /// </summary>
    public void Warning(string message)
    {
        Add(message, ToastLevel.Warning);
    }

    public void Error(string message)
    {
        Add(message, ToastLevel.Error);
    }

    public void Dismiss(int id)
    {
        bool removed;
        lock (gate)
        {
            removed = messages.RemoveAll(x => x.Id == id) > 0;
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Takes every toast away: they are what the visitor before did.</summary>
    public void Clear()
    {
        bool removed;
        lock (gate)
        {
            removed = messages.Count > 0;
            messages.Clear();
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Add(string message, ToastLevel level)
    {
        if (string.IsNullOrWhiteSpace(message) || connection is { IsActingForSomebodyWhoLeft: true })
        {
            return;
        }

        int id = Interlocked.Increment(ref nextId);

        lock (gate)
        {
            messages.Add(new ToastMessage(id, message, level));
            while (messages.Count > 5)
            {
                messages.RemoveAt(0);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        _ = RemoveAfterDelay(id, Lifetime(level));
    }

    /// <summary>How long a toast of <paramref name="level" /> stays.</summary>
    internal static TimeSpan Lifetime(ToastLevel level)
    {
        return level is ToastLevel.Warning or ToastLevel.Error ? LongLifetime : ShortLifetime;
    }

    private async Task RemoveAfterDelay(int id, TimeSpan delay)
    {
        await Task.Delay(delay, timeProvider).ConfigureAwait(false);
        Dismiss(id);
    }
}
