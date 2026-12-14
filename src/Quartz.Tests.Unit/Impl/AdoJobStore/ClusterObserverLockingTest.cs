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

#nullable enable

using Microsoft.Extensions.Logging;

using Quartz.Impl.AdoJobStore;
using Quartz.Tests.Unit.Plugin.History;

namespace Quartz.Tests.Unit.Impl.AdoJobStore;

/// <summary>
/// A cluster observer locks with the database whether or not it is clustered (#4582), so an admin process
/// that left clustering off is serialized with the clustered nodes it writes beside.
/// </summary>
/// <remarks>
/// A store left to choose its own lock handler, over a delegate that is not SQLite's, which gets a handler
/// of its own whatever is configured. Schema validation is off and the database provider never connects:
/// the choice is made before anything is read, and the observer's check of its scheduler name, which does
/// read, fails here and is logged at debug.
/// </remarks>
public sealed class ClusterObserverLockingTest
{
    /// <summary>Event id of <c>ClusterLog.SchedulerNamesUnreadable</c>.</summary>
    private const int SchedulerNamesUnreadable = 3532;

    [TestCase(true, typeof(SelectForUpdateLockHandler))]
    [TestCase(false, typeof(InProcessLockHandler))]
    public async Task AStoreThatIsNotClusteredLocksWithTheDatabaseWhenItIsAnObserver(bool observer, Type expected)
    {
        RecordingLoggerProvider logs = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));

        LocalTransactionJobStore store = new(TestJobStores.Dependencies(
                storeOptions: TestJobStores.StoreOptions(configure: options =>
                {
                    options.SchemaProvisioning = SchemaProvisioning.None;
                    options.ClusterObserver = observer;
                }),
                loggerFactory: loggerFactory)
            // Through `with`, because the fixture's null means "the default double", and null here means
            // "none configured", the case in which the store chooses.
            with
            { LockHandler = null });

        await store.Initialize(TestJobStores.Identity());

        store.Clustered.Should().BeFalse("the premise: clustering is off");
        store.LockHandler.Should().BeOfType(expected,
            observer
                ? "an observer writes a schedule other processes run, and an in-process lock excludes none of them"
                : "a store that is not clustered and is no observer keeps the in-process lock");
        logs.Entries.Count(x => x.EventId.Id == SchedulerNamesUnreadable).Should().Be(observer ? 1 : 0,
            "only an observer checks its scheduler name, and a check that cannot read says so at debug and goes on");
    }
}
