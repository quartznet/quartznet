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

using System.Threading.Channels;

using Microsoft.Extensions.Time.Testing;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard;

/// <summary>
/// That a read of several schedulers is bounded, and that one that does not answer costs only its own answer.
/// </summary>
public class FleetReaderTest
{
    private readonly FakeTimeProvider clock = new();

    [Test]
    public async Task ASilentSchedulerRunsOutOfTimeAndTheOthersAnswer()
    {
        List<FleetAnswer<int>> answers = [];
        TaskCompletionSource<int> silent = new();

        Task reading = FleetReader.ReadEach(
            Headers(3),
            (header, _) => header.SchedulerName == "s1" ? silent.Task : Task.FromResult(7),
            answers.Add,
            clock);

        answers.Select(answer => answer.Scheduler.SchedulerName).Should().Equal("s0", "s2");
        reading.IsCompleted.Should().BeFalse();

        clock.Advance(FleetReader.Deadline);
        await reading.WaitAsync(TimeSpan.FromSeconds(10));

        answers.Should().HaveCount(3);
        answers[2].Scheduler.SchedulerName.Should().Be("s1");
        answers[2].Error.Should().Be("No answer within 2 seconds.", "its client never looked at the token");
    }

    [Test]
    public async Task AFailureIsThatSchedulersOwn()
    {
        List<FleetAnswer<int>> answers = [];

        await FleetReader.ReadEach(
            Headers(2),
            (header, _) => header.SchedulerName == "s0" ? Task.FromException<int>(new InvalidOperationException("down")) : Task.FromResult(7),
            answers.Add,
            clock);

        answers.Single(answer => answer.Scheduler.SchedulerName == "s0").Error.Should().Be("down");
        answers.Single(answer => answer.Scheduler.SchedulerName == "s1").Value.Should().Be(7);
    }

    [Test]
    public async Task NoMoreThanEightAreReadAtOnce()
    {
        // A channel, because nothing here is a component's dispatcher: slots freed together are taken on several threads.
        Channel<TaskCompletionSource<int>> asked = Channel.CreateUnbounded<TaskCompletionSource<int>>();

        Task reading = FleetReader.ReadEach(
            Headers(20),
            (_, _) =>
            {
                TaskCompletionSource<int> one = new();
                asked.Writer.TryWrite(one);
                return one.Task;
            },
            _ => { },
            clock);

        asked.Reader.Count.Should().Be(FleetReader.AtOnce);

        for (int i = 0; i < 20; i++)
        {
            TaskCompletionSource<int> one = await asked.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            one.SetResult(i);
        }

        await reading.WaitAsync(TimeSpan.FromSeconds(10));
        asked.Reader.Count.Should().Be(0, "each of the twenty was asked once");
    }

    [Test]
    public async Task TheCallersOwnCancellationEndsTheRead()
    {
        using CancellationTokenSource left = new();
        List<FleetAnswer<int>> answers = [];

        Task reading = FleetReader.ReadEach(Headers(1), (_, _) => new TaskCompletionSource<int>().Task, answers.Add, clock, left.Token);
        await left.CancelAsync();

        Func<Task> act = () => reading.WaitAsync(TimeSpan.FromSeconds(10));
        await act.Should().ThrowAsync<OperationCanceledException>();
        answers.Should().BeEmpty("a reader who left is not told anything");
    }

    private static List<SchedulerHeaderDto> Headers(int count)
        => [.. Enumerable.Range(0, count).Select(i => new SchedulerHeaderDto("s" + i, "node", SchedulerStatus.Running, SchedulerOrigin.Remote))];
}
