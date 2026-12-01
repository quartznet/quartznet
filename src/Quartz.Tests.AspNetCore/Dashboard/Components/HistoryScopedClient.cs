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

using System.Reflection;
using System.Runtime.ExceptionServices;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// A fake client that also answers whether a scheduler's history is kept in this process's memory, as the in-process
/// client does. Every member of <see cref="IQuartzApiClient" /> goes to the fake, so a case configures and inspects the
/// fake as it always does.
/// </summary>
/// <remarks>
/// A proxy rather than a fake of both interfaces: <see cref="IHistoryScopeReader" /> is internal, and FakeItEasy
/// generates its fakes in an assembly <c>Quartz.Dashboard</c> does not show its internals to. Public and unsealed
/// because <see cref="DispatchProxy" /> derives the proxy from it.
/// </remarks>
public class HistoryScopedClient : DispatchProxy, IHistoryScopeReader
{
    private IQuartzApiClient inner = null!;
    private bool inMemory;

    public static IQuartzApiClient Over(IQuartzApiClient inner, bool inMemory)
    {
        IQuartzApiClient proxy = Create<IQuartzApiClient, HistoryScopedClient>();
        HistoryScopedClient scoped = (HistoryScopedClient) (object) proxy;
        scoped.inner = inner;
        scoped.inMemory = inMemory;
        return proxy;
    }

    public bool IsHistoryInProcessMemory(string schedulerName) => inMemory;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        try
        {
            return targetMethod!.Invoke(inner, args);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }
}
