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

using AngleSharp.Dom;

using Bunit;

using Quartz.Dashboard.Components.Shared;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The job data editor with masked keys (#4321): a masked value is never drawn, and a map saved without one being typed
/// over it keeps it.
/// </summary>
public sealed class JobDataMapEditorTest
{
    private const string Secret = "hunter2";

    private DashboardComponentContext context = null!;

    [SetUp]
    public void SetUp()
    {
        context = new DashboardComponentContext(options => options.MaskedJobDataKeys.Add("*password*"));
    }

    [TearDown]
    public void TearDown()
    {
        context.Dispose();
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WithNoPatternsEveryValueIsShown(bool readOnly)
    {
        context.Options.MaskedJobDataKeys.Clear();

        IRenderedComponent<JobDataMapEditor> editor = Render(Map(), readOnly);

        editor.Markup.Should().Contain(Secret);
        editor.FindAll("[data-testid=job-data-masked]").Should().BeEmpty();
    }

    [Test]
    public void AReadOnlyMapHidesAMaskedValueAndShowsTheOthers()
    {
        IRenderedComponent<JobDataMapEditor> editor = Render(Map(), readOnly: true);

        editor.Markup.Should().NotContain(Secret);
        editor.Markup.Should().Contain("DbPassword").And.Contain("alice");
        IElement cell = editor.Find("[data-testid=job-data-masked]");
        cell.QuerySelector("[aria-hidden=true]")!.TextContent.Should().Be("••••••");
        cell.QuerySelector(".qz-sr-only")!.TextContent.Should().Be("Hidden value");
    }

    [Test]
    public void AnEditableMapHasNoInputForAMaskedKeyOrItsValue()
    {
        IRenderedComponent<JobDataMapEditor> editor = Render(Map(), readOnly: false);

        editor.Markup.Should().NotContain(Secret);
        editor.FindAll(".qz-job-data-key").Select(input => input.GetAttribute("value")).Should().Equal(["user"],
            "a renamed key would show its value");
        editor.FindAll(".qz-job-data-value").Select(input => input.GetAttribute("value")).Should().Equal(["alice"]);
        editor.FindAll(".qz-job-data-type").Should().ContainSingle();
        editor.Find(".qz-job-data-key-cell .qz-mono").TextContent.Should().Be("DbPassword");
        editor.Find("[data-testid=job-data-masked] [aria-hidden=true]").TextContent.Should().Be("••••••");
        editor.Find("[data-testid=job-data-replace]").GetAttribute("aria-label").Should().Be("Replace the value of DbPassword");
    }

    [Test]
    public void EditingAnotherEntryKeepsTheMaskedValue()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find(".qz-job-data-value").Input("bob");

        map["user"].Should().Be("bob");
        map["DbPassword"].Should().Be(Secret);
    }

    [Test]
    public void ReplaceOpensAnEmptyInputAndTypingNothingKeepsTheValue()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find("[data-testid=job-data-replace]").Click();

        editor.WaitForAssertion(() =>
        {
            IElement input = editor.Find("input[aria-label='Value of entry 1']");
            input.GetAttribute("value").Should().BeNullOrEmpty();
            context.LastFocused().Should().Be(input.ReferenceOf());
        });
        editor.Markup.Should().NotContain(Secret);
        editor.FindAll(".qz-job-data-key").Should().ContainSingle("the key stays text");
        editor.FindAll(".qz-job-data-type").Should().HaveCount(2);
        editor.Find("[data-testid=job-data-keep]").GetAttribute("aria-label").Should().Be("Keep the current value of DbPassword");

        // Another entry's edit writes the whole map again.
        editor.Find("input[aria-label='Value of entry 2']").Input("bob");

        map["DbPassword"].Should().Be(Secret);
    }

    [Test]
    public void TypingAfterReplaceWritesTheNewValue()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find("[data-testid=job-data-replace]").Click();
        editor.WaitForElement("input[aria-label='Value of entry 1']").Input("new");

        editor.WaitForAssertion(() => map["DbPassword"].Should().Be("new"));
    }

    [Test]
    public void ATypeChosenAfterReplaceWithNothingTypedKeepsTheValue()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find("[data-testid=job-data-replace]").Click();
        editor.WaitForElement("select[aria-label='Type of entry 1']").Change("int");
        map["DbPassword"].Should().Be(Secret, "the reader has not said what to put in its place");

        editor.Find("input[aria-label='Value of entry 1']").Input("42");

        editor.WaitForAssertion(() => map["DbPassword"].Should().Be(42));
    }

    [Test]
    public void KeepCurrentPutsTheStoredValueBack()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        // Read as it is first drawn: bunit's markup names the reference only on the render that adds the element.
        string replace = editor.Find("[data-testid=job-data-replace]").ReferenceOf();

        editor.Find("[data-testid=job-data-replace]").Click();
        editor.WaitForElement("input[aria-label='Value of entry 1']").Input("new");
        editor.Find("select[aria-label='Type of entry 1']").Change("int");
        editor.Find("[data-testid=job-data-keep]").Click();

        editor.WaitForAssertion(() =>
        {
            map["DbPassword"].Should().Be(Secret);
            context.LastFocused().Should().Be(replace);
        });
        editor.Find(".qz-job-data-type-cell").TextContent.Trim().Should().Be("string", "the type is the stored value's again");

        editor.Find("[data-testid=job-data-replace]").Click();

        editor.WaitForAssertion(() => editor.Find("input[aria-label='Value of entry 1']").GetAttribute("value").Should().BeNullOrEmpty(
            "what was typed before is gone"));
    }

    /// <summary>A button that goes hands its focus on: to the entry that took its place, or to Add entry after the last.</summary>
    [Test]
    public void RemoveHandsTheFocusOn()
    {
        IRenderedComponent<JobDataMapEditor> editor = Render(Map(), readOnly: false);

        // Read as they are first drawn: bunit's markup names the references only on that render.
        string next = editor.Find("button[aria-label='Remove entry 2, user']").ReferenceOf();
        string add = editor.Find(".qz-job-data-add").ReferenceOf();

        editor.Find("button[aria-label='Remove entry 1, DbPassword']").Click();
        editor.WaitForAssertion(() => context.LastFocused().Should().Be(next));

        editor.Find("button[aria-label='Remove entry 1, user']").Click();
        editor.WaitForAssertion(() => context.LastFocused().Should().Be(add));
    }

    [Test]
    public void AMaskedEntryCanBeRemoved()
    {
        JobDataMap map = Map();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find("button[aria-label='Remove entry 1, DbPassword']").Click();

        editor.WaitForAssertion(() => map.ContainsKey("DbPassword").Should().BeFalse());
        map["user"].Should().Be("alice");
    }

    [Test]
    public void AnUntouchedMaskedValueKeepsItsType()
    {
        JobDataMap map = new() { ["DbPassword"] = 1234, ["user"] = "alice" };
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find(".qz-job-data-value").Input("bob");

        editor.Markup.Should().NotContain("1234");
        editor.Find(".qz-job-data-type-cell").TextContent.Trim().Should().Be("int");
        map["DbPassword"].Should().BeOfType<int>().Which.Should().Be(1234);
    }

    [Test]
    public void AnEntryTheReaderAddsIsNotMasked()
    {
        JobDataMap map = new();
        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly: false);

        editor.Find(".qz-job-data-add").Click();
        editor.WaitForElement(".qz-job-data-key").Input("NewPassword");
        editor.Find(".qz-job-data-value").Input("typed");

        editor.FindAll(".qz-job-data-key").Should().ContainSingle();
        editor.FindAll("[data-testid=job-data-masked]").Should().BeEmpty();
        map["NewPassword"].Should().Be("typed");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ATypedInputHasItsMaskedPropertiesHidden(bool readOnly)
    {
        context.Options.MaskedJobDataKeys.Clear();
        context.Options.MaskedJobDataKeys.Add("password");
        JobDataMap map = new() { [SchedulerConstants.JobInput] = """{"user":"a","password":"hunter2"}""" };

        IRenderedComponent<JobDataMapEditor> editor = Render(map, readOnly);

        editor.Markup.Should().NotContain(Secret);
        editor.Find("tbody tr").TextContent.Should().Contain("\"user\":\"a\"");
    }

    private IRenderedComponent<JobDataMapEditor> Render(JobDataMap map, bool readOnly)
    {
        return context.Render<JobDataMapEditor>(parameters => parameters
            .Add(x => x.DataMap, map)
            .Add(x => x.ReadOnly, readOnly));
    }

    private static JobDataMap Map() => new() { ["DbPassword"] = Secret, ["user"] = "alice" };
}
