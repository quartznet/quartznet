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

namespace Quartz.Tests.Integration.Impl.AdoJobStore;

/// <summary>
/// <see cref="LockFreeCompletionRacesTestBase" /> on MySQL. The test's login cannot read InnoDB's lock waits,
/// but <c>information_schema.PROCESSLIST</c> shows each login its own sessions: a statement blocked on a row lock
/// keeps running until the lock is free, while the side transaction and the store's idle connections sleep.
/// </summary>
[Category("db-mysql")]
[NonParallelizable]
public sealed class LockFreeCompletionRacesMySqlTest : LockFreeCompletionRacesTestBase
{
    public LockFreeCompletionRacesMySqlTest() : base(DataSourceOptions.Providers.MySqlConnector)
    {
    }

    protected override string HoldScheduleRowSql =>
        "SELECT 1 FROM QRTZ_SIMPLE_TRIGGERS WHERE SCHED_NAME = @schedulerName AND TRIGGER_NAME = @name AND TRIGGER_GROUP = @group FOR UPDATE";

    protected override string LockWaitersSql =>
        "SELECT COUNT(*) FROM information_schema.PROCESSLIST WHERE USER = SUBSTRING_INDEX(CURRENT_USER(), '@', 1) AND ID <> CONNECTION_ID() AND COMMAND = 'Query'";
}
