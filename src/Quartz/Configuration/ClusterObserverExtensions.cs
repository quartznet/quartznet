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

namespace Quartz;

/// <summary>
/// Makes a scheduler that shares a cluster's store a watcher of that cluster rather than a node of it.
/// </summary>
/// <remarks>
/// <para>
/// A class of its own rather than a member of <see cref="IPersistentStoreBuilder" />, which is a
/// published interface, and rather than a method of <see cref="PersistentStoreBuilderExtensions" />,
/// whose methods are the database registrations and each say whether they name a driver.
/// </para>
/// </remarks>
public static class ClusterObserverExtensions
{
    /// <summary>
    /// Makes this scheduler an observer of the cluster whose store it shares: it reads and writes the
    /// schedule, refuses <see cref="IScheduler.Start" />, and never lists itself among the nodes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For an admin process that writes a schedule other processes run, under their scheduler name.
    /// Shorthand for <c>ConfigureStore(options =&gt; options.ClusterObserver = true)</c>; see
    /// <see cref="AdoJobStoreOptions.ClusterObserver" /> for what it refuses and what it changes.
    /// </para>
    /// <para>
    /// Pair it with <c>UseThreadPool&lt;ZeroSizeThreadPool&gt;()</c>, which keeps the process from
    /// creating threads, and leave a hosted service's <c>AutoStart</c> off. The pool alone does not
    /// stop a start: before the pool is asked for anything, a store that is not clustered recovers the
    /// cluster's in-flight firings, and a clustered one checks in as a node and recovers at its first
    /// check-in.
    /// </para>
    /// </remarks>
    /// <param name="builder">The store being configured.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static IPersistentStoreBuilder UseClusterObserver(this IPersistentStoreBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.ConfigureStore(static options => options.ClusterObserver = true);
    }
}
