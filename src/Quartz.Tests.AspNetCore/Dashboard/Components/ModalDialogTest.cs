using Bunit;

using FakeItEasy;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

using Quartz.Dashboard.Components.Pages;
using Quartz.Dashboard.Components.Shared;
using Quartz.Dashboard.Services;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// Every dialog the dashboard draws is modal for a keyboard (#4413's browser check): focus moves into it as it
/// opens, Tab and Shift+Tab stay inside it, Escape cancels it, and focus goes back to what opened it as it closes.
/// </summary>
/// <remarks>
/// The focus moves themselves are the browser's, made by <c>quartzDashboardDialog</c> in the dashboard's script;
/// what is held here is that the dialog asks for each one at the right moment, with the dialog it means.
/// </remarks>
public sealed class ModalDialogTest
{
    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext();
        context.WithScheduler();
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [Test]
    public void AConfirmDialogTakesFocusAsItOpensAndGivesItBackAsItCloses()
    {
        IRenderedComponent<ConfirmDialog> dialog = context.Render<ConfirmDialog>(parameters => parameters
            .Add(x => x.IsOpen, true)
            .Add(x => x.Title, "Delete calendar"));

        context.Invoked("quartzDashboardDialog.open").Should().ContainSingle("focus moves into the dialog as it opens");
        context.Invoked("quartzDashboardDialog.close").Should().BeEmpty();
        dialog.Find("[role=dialog]").GetAttribute("aria-modal").Should().Be("true");
        dialog.Find("[role=dialog]").GetAttribute("aria-labelledby").Should().Be(dialog.Find("h3").Id,
            "the dialog is named by its heading");

        dialog.Render(parameters => parameters.Add(x => x.IsOpen, false));

        // Sent after the render that removed the dialog, so focus moves to the page as it now is.
        dialog.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.close").Should().ContainSingle(
            "focus goes back to what opened the dialog as it closes"));
    }

    /// <summary>
    /// A script that did not load, on a 404 or a dropped connection, fails every helper call with a
    /// <see cref="JSException" /> (#4553). The dialog still opens, wraps and closes, without the focus moves, and the
    /// exception never reaches the renderer, where it would end the circuit.
    /// </summary>
    [Test]
    public void ADialogOpensAndClosesWhenTheScriptDidNotLoad()
    {
        context.JSInterop.SetupVoid("import", DashboardScript.Path)
            .SetException(new JSException("Failed to fetch dynamically imported module"));

        IRenderedComponent<ConfirmDialog> dialog = context.Render<ConfirmDialog>(parameters => parameters.Add(x => x.IsOpen, true));
        dialog.Find("[data-testid=modal-guard-end]").Focus();
        dialog.Render(parameters => parameters.Add(x => x.IsOpen, false));

        dialog.WaitForAssertion(() => context.Invoked("import").Should().HaveCountGreaterThanOrEqualTo(3,
            "opening, wrapping and closing each asked for the script"));
        dialog.FindAll("[role=dialog]").Should().BeEmpty("the dialog closed");
        context.Invoked("quartzDashboardDialog.open").Should().BeEmpty("no helper is called without its script");
    }

    [Test]
    public void TabAndShiftTabWrapInsideTheDialog()
    {
        IRenderedComponent<ConfirmDialog> dialog = context.Render<ConfirmDialog>(parameters => parameters.Add(x => x.IsOpen, true));
        string opened = ElementOf(context.Invoked("quartzDashboardDialog.open").Single());

        dialog.Find("[data-testid=modal-guard-end]").Focus();
        dialog.Find("[data-testid=modal-guard-start]").Focus();

        ElementOf(context.Invoked("quartzDashboardDialog.focusFirst").Should().ContainSingle(
            "Tab past the last action lands on the closing guard, which sends focus back to the first").Subject).Should().Be(opened);
        ElementOf(context.Invoked("quartzDashboardDialog.focusLast").Should().ContainSingle(
            "Shift+Tab before the first action lands on the opening guard, which sends focus round to the last").Subject).Should().Be(opened);
    }

    [Test]
    public void EscapeIsTheDialogsCancel()
    {
        int cancelled = 0;
        IRenderedComponent<ConfirmDialog> dialog = context.Render<ConfirmDialog>(parameters => parameters
            .Add(x => x.IsOpen, true)
            .Add(x => x.OnCancel, () => cancelled++));

        dialog.Find("[data-testid=modal-overlay]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cancelled.Should().Be(0, "only Escape cancels");

        dialog.Find("[data-testid=modal-overlay]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        cancelled.Should().Be(1);
    }

    [Test]
    public void TheCalendarsListsDeleteQuestionClosesOnEscapeAndReturnsFocus()
    {
        A.CallTo(() => context.Api.GetCalendarNames(A<string>._, A<CancellationToken>._)).Returns(new List<string> { "holidays" });
        IRenderedComponent<Calendars> page = context.Render<Calendars>();
        page.WaitForAssertion(() => page.FindAll("button").First(button => button.TextContent.Trim() == "Delete").Click());

        page.WaitForAssertion(() => context.Invoked("quartzDashboardDialog.open").Should().ContainSingle());
        page.Find("[data-testid=modal-overlay]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        page.WaitForAssertion(() => page.FindAll(".qz-confirm-dialog").Should().BeEmpty("Escape is Cancel"));
        context.Invoked("quartzDashboardDialog.close").Should().ContainSingle();
        A.CallTo(() => context.Api.DeleteCalendar(A<string>._, A<string>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    [Test]
    public void APromptWithAFieldPutsFocusInTheField()
    {
        IRenderedComponent<PauseDialog> dialog = context.Render<PauseDialog>(parameters => parameters.Add(x => x.IsOpen, true));

        dialog.Find("#qz-pause-reason").HasAttribute("data-autofocus").Should().BeTrue(
            "the reason is what the prompt asks for, so focus goes to it rather than to the dialog");
        context.Invoked("quartzDashboardDialog.open").Should().ContainSingle();
    }

    /// <summary>The element an invocation was given, by the id Blazor gives an element reference.</summary>
    private static string ElementOf(JSRuntimeInvocation invocation)
    {
        return invocation.Arguments.Should().ContainSingle().Which.Should().BeOfType<ElementReference>().Subject.Id;
    }
}
