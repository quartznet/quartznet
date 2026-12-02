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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// How long a toast stays: a success or a note four seconds, a warning or an error ten, since those are what a
/// visitor has to read — a missing audit record, a refusal and its reason (#4505).
/// </summary>
/// <remarks>
/// The service is resolved from a container as the dashboard resolves it, on the container's clock.
/// </remarks>
public class ToastServiceTest
{
    [Test]
    public async Task WarningsAndErrorsStayTenSecondsAndSuccessesAndNotesFour()
    {
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddScoped<ToastService>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        using IServiceScope circuit = provider.CreateScope();
        ToastService toasts = circuit.ServiceProvider.GetRequiredService<ToastService>();

        toasts.Success("saved");
        toasts.Info("nothing to do");
        toasts.Warning("the audit could not record it");
        toasts.Error("refused");

        clock.Advance(TimeSpan.FromSeconds(4) - TimeSpan.FromMilliseconds(1));
        Levels(toasts).Should().Equal(ToastLevel.Success, ToastLevel.Info, ToastLevel.Warning, ToastLevel.Error);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        (await Settled(toasts, static levels => levels.Count == 2)).Should().Equal(
            [ToastLevel.Warning, ToastLevel.Error], "a success and a note go after four seconds");

        clock.Advance(TimeSpan.FromSeconds(6) - TimeSpan.FromMilliseconds(1));
        Levels(toasts).Should().Equal([ToastLevel.Warning, ToastLevel.Error], "a warning and an error stay ten seconds");

        clock.Advance(TimeSpan.FromMilliseconds(1));
        (await Settled(toasts, static levels => levels.Count == 0)).Should().BeEmpty("a warning and an error go after ten seconds");
    }

    private static List<ToastLevel> Levels(ToastService toasts) => toasts.Messages.Select(static toast => toast.Level).ToList();

    /// <summary>
    /// The toasts once their removal, which the clock has started, has run: a second of wall time at most, far
    /// short of the four a toast would wait for on the system clock.
    /// </summary>
    private static async Task<List<ToastLevel>> Settled(ToastService toasts, Func<List<ToastLevel>, bool> settled)
    {
        using CancellationTokenSource budget = new(TimeSpan.FromSeconds(1));
        List<ToastLevel> levels = Levels(toasts);
        while (!settled(levels) && !budget.IsCancellationRequested)
        {
            await Task.Delay(10, CancellationToken.None);
            levels = Levels(toasts);
        }

        return levels;
    }
}
