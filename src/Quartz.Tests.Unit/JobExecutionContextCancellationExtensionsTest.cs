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

using FakeItEasy;

using Quartz.Core;
using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Tests.Unit;

/// <summary>
/// <see cref="JobExecutionContextCancellationExtensions.GetCancellationCause" /> over the context Quartz builds,
/// one request to stop at a time and in every order (#4587). What a real scheduler records for each cause is
/// <c>JobTimeoutMiddlewareTest</c>, <c>ClusteredInterruptTest</c> and <c>ShutdownHandBackInMemoryTest</c>.
/// </summary>
public sealed class JobExecutionContextCancellationExtensionsTest
{
    [Test]
    public void AFiringNothingAskedToStopAnswersNone()
    {
        using JobExecutionContextImpl context = NewContext();

        context.GetCancellationCause().Should().Be(FiringCancellationCause.None);
        _ = context.CancellationToken;
        context.GetCancellationCause().Should().Be(FiringCancellationCause.None, "reading the token signals nothing");
    }

    [TestCase(Request.Interrupt, FiringCancellationCause.Interrupt)]
    [TestCase(Request.Shutdown, FiringCancellationCause.Shutdown)]
    [TestCase(Request.Timeout, FiringCancellationCause.Timeout)]
    public void EachRequestIsItsOwnCause(Request request, FiringCancellationCause expected)
    {
        using JobExecutionContextImpl context = NewContext();

        Ask(context, request);

        context.CancellationToken.IsCancellationRequested.Should().BeTrue();
        context.GetCancellationCause().Should().Be(expected);
    }

    /// <summary>
    /// The first request decides, whatever the second is.
    /// </summary>
    [TestCase(Request.Interrupt, Request.Shutdown)]
    [TestCase(Request.Interrupt, Request.Timeout)]
    [TestCase(Request.Shutdown, Request.Interrupt)]
    [TestCase(Request.Shutdown, Request.Timeout)]
    [TestCase(Request.Timeout, Request.Interrupt)]
    [TestCase(Request.Timeout, Request.Shutdown)]
    public void TheFirstRequestToStopDecides(Request first, Request second)
    {
        using JobExecutionContextImpl context = NewContext();
        Ask(context, first);
        FiringCancellationCause expected = context.GetCancellationCause();

        Ask(context, second);

        context.GetCancellationCause().Should().Be(expected, $"the firing was asked to stop by {first} before {second} asked");
        expected.Should().NotBe(FiringCancellationCause.None);
    }

    /// <summary>
    /// The timeout is recorded before its interrupt cancels the token, and is no cancellation until it does: a
    /// reader between the two sees a token nothing has signalled.
    /// </summary>
    [Test]
    public void ATimeoutIsNoCancellationUntilItsInterruptSignalsTheToken()
    {
        using JobExecutionContextImpl context = NewContext();

        context.RecordTimeout();

        context.CancellationToken.IsCancellationRequested.Should().BeFalse();
        context.GetCancellationCause().Should().Be(FiringCancellationCause.None, "the token has not been signalled yet");

        ((IInterruptableJobExecutionContext) context).Interrupt();

        context.GetCancellationCause().Should().Be(FiringCancellationCause.Timeout,
            "the interrupt the middleware makes through the scheduler is a caller's, and the timeout recorded first outranks it");
    }

    /// <summary>
    /// The answer is there for the code the cancellation runs: a callback registered on the token reads it as
    /// the token is signalled.
    /// </summary>
    [TestCase(Request.Interrupt, FiringCancellationCause.Interrupt)]
    [TestCase(Request.Shutdown, FiringCancellationCause.Shutdown)]
    [TestCase(Request.Timeout, FiringCancellationCause.Timeout)]
    public void ACallbackOnTheTokenReadsTheCause(Request request, FiringCancellationCause expected)
    {
        using JobExecutionContextImpl context = NewContext();
        FiringCancellationCause? seen = null;
        using CancellationTokenRegistration registration = context.CancellationToken.Register(() => seen = context.GetCancellationCause());

        Ask(context, request);

        seen.Should().Be(expected, "the cause is recorded before the token is cancelled, so its callbacks already read it");
    }

    /// <summary>
    /// A hand-back is what the run shell did next with a firing the shutdown cancelled, not another cause.
    /// </summary>
    [Test]
    public void AFiringHandedBackIsStillTheShutdowns()
    {
        using JobExecutionContextImpl context = NewContext();
        ((IInterruptableJobExecutionContext) context).InterruptForShutdown();

        context.HandBack();

        context.HandedBack.Should().BeTrue();
        context.GetCancellationCause().Should().Be(FiringCancellationCause.Shutdown);
    }

    /// <summary>
    /// The token a built context is linked to is none of the causes Quartz records, and it was first.
    /// </summary>
    [Test]
    public void ALinkedTokenIsExternalAndStaysSo()
    {
        using CancellationTokenSource test = new();
        using JobExecutionContextImpl context = JobExecutionContextBuilder.For(A.Fake<IJob>())
            .WithCancellation(test.Token)
            .Build();

        test.Cancel();

        context.GetCancellationCause().Should().Be(FiringCancellationCause.External);

        Ask(context, Request.Interrupt);
        Ask(context, Request.Shutdown);
        Ask(context, Request.Timeout);

        context.GetCancellationCause().Should().Be(FiringCancellationCause.External,
            "the linked token signalled the firing first, and a later request changes nothing");
        context.CancelledByShutdown.Should().BeFalse("the shutdown was not the first to ask, so the firing is not the shutdown's to hand back");
    }

    /// <summary>
    /// A context Quartz did not build has nothing recorded, and answers from its token rather than throwing.
    /// </summary>
    [Test]
    public void AContextQuartzDidNotBuildAnswersFromItsToken()
    {
        IJobExecutionContext quiet = A.Fake<IJobExecutionContext>();
        quiet.GetCancellationCause().Should().Be(FiringCancellationCause.None);

        IJobExecutionContext signalled = A.Fake<IJobExecutionContext>();
        A.CallTo(() => signalled.CancellationToken).Returns(new CancellationToken(canceled: true));
        signalled.GetCancellationCause().Should().Be(FiringCancellationCause.External,
            "its token was signalled, and nothing Quartz records says by what");
    }

    [Test]
    public void ANullContextIsRefused()
    {
        Action act = () => ((IJobExecutionContext) null!).GetCancellationCause();

        act.Should().Throw<ArgumentNullException>().WithParameterName("context");
    }

    public enum Request
    {
        Interrupt,
        Shutdown,
        Timeout
    }

    /// <summary>
    /// Asks the firing to stop as the scheduler would: a timeout is recorded, then interrupted through
    /// <see cref="IScheduler.InterruptFireInstance" />, which is a caller's interrupt of the context.
    /// </summary>
    private static void Ask(JobExecutionContextImpl context, Request request)
    {
        IInterruptableJobExecutionContext interruptable = context;
        switch (request)
        {
            case Request.Interrupt:
                interruptable.Interrupt();
                break;
            case Request.Shutdown:
                interruptable.InterruptForShutdown();
                break;
            case Request.Timeout:
                context.RecordTimeout();
                interruptable.Interrupt();
                break;
        }
    }

    private static JobExecutionContextImpl NewContext()
    {
        return new JobExecutionContextImpl(A.Fake<IScheduler>(), TestUtil.NewMinimalTriggerFiredBundle(), A.Fake<IJob>());
    }
}
