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

using Quartz.Extensibility;
using Quartz.Impl;

using static Quartz.Documentation.Samples.JobPages.MiddlewareSamples;

namespace Quartz.Tests.Unit.Core;

/// <summary>
/// The random-delay middleware the middleware page shows, invoked directly: a job that asks for a delay
/// runs after it, one that does not ask runs at once, and one interrupted while it waits never runs.
/// </summary>
/// <remarks>
/// The sample draws from <see cref="Random.Shared" /> and waits on the real clock, so the length of the
/// delay is not asserted.
/// </remarks>
public sealed class RandomDelayMiddlewareSampleTest
{
    /// <summary>
    /// A day, so that a draw short enough to end before the test interrupts it does not happen.
    /// </summary>
    private const int LongDelaySeconds = 24 * 60 * 60;

    [Test]
    public async Task AJobThatAsksForADelayRunsOnceItHasPassed()
    {
        RandomDelay middleware = new RandomDelay();
        Counter job = new Counter();

        using JobExecutionContextImpl firing = Firing(maxDelaySeconds: 1);
        await middleware.Invoke(firing, job.Run, firing.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30));

        job.Runs.Should().Be(1, "the job runs once, as soon as the delay is over");
    }

    [Test]
    public async Task AJobThatDoesNotAskForADelayRunsAtOnce()
    {
        RandomDelay middleware = new RandomDelay();
        Counter job = new Counter();

        using JobExecutionContextImpl firing = Firing(maxDelaySeconds: null);
        ValueTask invocation = middleware.Invoke(firing, job.Run, firing.CancellationToken);

        invocation.IsCompleted.Should().BeTrue("without the key there is nothing to wait for");
        await invocation;
        job.Runs.Should().Be(1);
    }

    [Test]
    public async Task AMaximumOfZeroRunsAtOnce()
    {
        RandomDelay middleware = new RandomDelay();
        Counter job = new Counter();

        using JobExecutionContextImpl firing = Firing(maxDelaySeconds: 0);
        ValueTask invocation = middleware.Invoke(firing, job.Run, firing.CancellationToken);

        invocation.IsCompleted.Should().BeTrue("a maximum of zero means no delay");
        await invocation;
        job.Runs.Should().Be(1);
    }

    [Test]
    public async Task AJobInterruptedWhileItWaitsNeverRuns()
    {
        RandomDelay middleware = new RandomDelay();
        Counter job = new Counter();

        using CancellationTokenSource interrupt = new CancellationTokenSource();
        using JobExecutionContextImpl firing = Firing(LongDelaySeconds);
        Task waiting = middleware.Invoke(firing, job.Run, interrupt.Token).AsTask();

        waiting.IsCompleted.Should().BeFalse("the firing is waiting out its delay");
        await interrupt.CancelAsync();

        Func<Task> act = () => waiting;
        await act.Should().ThrowAsync<OperationCanceledException>(
            "the wait is on the firing's token, so an interrupt ends it, and the run shell reports that as a cancelled firing");
        job.Runs.Should().Be(0, "a firing interrupted while it waited never reaches the job");
    }

    private static JobExecutionContextImpl Firing(int? maxDelaySeconds)
    {
        JobBuilder<NoOpJob> jobBuilder = JobBuilder.Create<NoOpJob>().WithIdentity("report");
        if (maxDelaySeconds is { } seconds)
        {
            jobBuilder.UsingJobData("max-delay-seconds", seconds);
        }

        ITrigger trigger = TriggerBuilder.Create()
            .ForJob("report")
            .StartNow()
            .Build();

        return JobExecutionContextBuilder.For(new NoOpJob())
            .WithJob(jobBuilder.Build())
            .WithTrigger(trigger)
            .Build();
    }

    /// <summary>
    /// Stands for the rest of the pipeline and the job at its end, and counts how often it was reached.
    /// </summary>
    private sealed class Counter
    {
        private int runs;

        public int Runs => Volatile.Read(ref runs);

        public ValueTask Run(IJobExecutionContext context, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref runs);
            return default;
        }
    }

    private sealed class NoOpJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
