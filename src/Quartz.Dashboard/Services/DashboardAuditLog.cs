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

using Microsoft.Extensions.Logging;

using Quartz.AspNetCore;

namespace Quartz.Dashboard.Services;

/// <summary>
/// Where the dashboard logs an <see cref="IOperatorActionAuditor" /> that threw: <c>9120</c> and <c>9121</c>, in
/// the category the dashboard's other action lines are written under.
/// </summary>
internal sealed class DashboardAuditLog : IOperatorAuditLog
{
    private readonly ILogger logger;

    public DashboardAuditLog(ILogger<DashboardActionLog> logger)
    {
        this.logger = logger;
    }

    public void AuthorizeFailed(string auditor, OperatorAction action, Exception exception)
    {
        logger.AuditorAuthorizeFailed(auditor, action.Operation, Key(action), exception);
    }

    public void RecordFailed(string auditor, OperatorAction action, OperatorActionResult result, Exception exception)
    {
        logger.AuditorRecordFailed(auditor, action.Operation, Key(action), result, exception);
    }

    private static string Key(OperatorAction action) => new SchedulerRef(action.SchedulerName, action.Target).Key;
}
