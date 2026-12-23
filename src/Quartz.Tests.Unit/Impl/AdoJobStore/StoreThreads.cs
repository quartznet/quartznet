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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// The threads an ADO.NET store's start creates for its loops, each seen as it starts, so that a test can tell
/// whether one is left behind when no field refers to it.
/// </summary>
/// <remarks>
/// A new thread runs in the execution context of the code that created it, and an <see cref="AsyncLocal{T}" /> with a
/// handler reports the change on the thread that took the context over. The scheduler's own thread is older than its
/// start, and is not a store's.
/// </remarks>
public sealed class StoreThreads
{
    private static readonly string[] loops = { "_ClusterManager (0)", "_MisfireHandler (0)" };

    private readonly List<Thread> threads = new List<Thread>();
    private readonly AsyncLocal<StoreThreads> origin;

    public StoreThreads()
    {
        origin = new AsyncLocal<StoreThreads>(Moved);
    }

    /// <summary>The threads seen so far.</summary>
    public IReadOnlyList<Thread> Seen
    {
        get
        {
            lock (threads)
            {
                return threads.ToList();
            }
        }
    }

    /// <summary>Runs a start, and sees the threads it creates.</summary>
    public Task Watch(Func<Task> start)
    {
        origin.Value = this;
        try
        {
            return start();
        }
        finally
        {
            origin.Value = null;
        }
    }

    /// <summary>
    /// The names of the threads that have not ended ten seconds from now: none, as soon as all have ended.
    /// </summary>
    public async Task<IReadOnlyList<string>> LeftBehind()
    {
        // A thread created just now may not have been seen yet.
        await Task.Delay(200);

        DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            List<string> alive = Seen.Where(x => x.IsAlive).Select(x => x.Name).ToList();
            if (alive.Count == 0 || DateTime.UtcNow > giveUp)
            {
                return alive;
            }

            await Task.Delay(20);
        }
    }

    private void Moved(AsyncLocalValueChangedArgs<StoreThreads> change)
    {
        Thread thread = Thread.CurrentThread;
        if (change.CurrentValue is null || thread.Name is not { } name || !loops.Any(x => name.EndsWith(x, StringComparison.Ordinal)))
        {
            return;
        }

        lock (threads)
        {
            if (!threads.Contains(thread))
            {
                threads.Add(thread);
            }
        }
    }
}
