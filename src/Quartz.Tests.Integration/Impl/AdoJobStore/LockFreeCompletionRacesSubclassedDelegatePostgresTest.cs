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

using Quartz.Impl.AdoJobStore;

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// <see cref="LockFreeCompletionRacesPostgresTest" /> through a subclass of <see cref="PostgreSQLDelegate" />,
/// which Quartz does not count as a delegate it ships: the completion takes the trigger's row as it read it,
/// and deletes through the delegate's own members only once that matched (#4454).
/// </summary>
[Category("db-postgres")]
[NonParallelizable]
public sealed class LockFreeCompletionRacesSubclassedDelegatePostgresTest : LockFreeCompletionRacesPostgresTest
{
    protected override IDriverDelegate CreateDriverDelegate() => new SubclassedPostgresDelegate();

    /// <summary>A delegate of somebody's own that changes nothing: what it inherits is what is under test.</summary>
    private sealed class SubclassedPostgresDelegate : PostgreSQLDelegate;
}
