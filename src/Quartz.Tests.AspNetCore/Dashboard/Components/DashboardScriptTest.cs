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

using System.Text.RegularExpressions;

using FakeItEasy;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

using Quartz.Dashboard.Services;

namespace Quartz.Tests.AspNetCore.Dashboard.Components;

/// <summary>
/// The dashboard's script is no Blazor JS initializer: its components import it themselves, through
/// <see cref="DashboardScript" />, the first time one of them calls a helper (#4553).
/// </summary>
/// <remarks>
/// A file named <c>*.lib.module.js</c> in a Razor class library's web root is an initializer by its name alone, and Blazor
/// loads every referenced library's initializers into every Blazor app in the process. The dashboard's ran on every page of
/// the host's own app, and another Blazor app mounted at a sub-path asked for it under its own path, got a 404, and never
/// started.
/// </remarks>
public class DashboardScriptTest
{
    [Test]
    public void ThePackageShipsNoBlazorJsInitializer()
    {
        string project = ProjectDirectory();
        string webRoot = Path.Combine(project, "wwwroot");
        Directory.GetFiles(webRoot, "*.js", SearchOption.AllDirectories)
            .Should().NotBeEmpty("the web root holds the dashboard's script, so a scan that sees no script is scanning nothing");

        Directory.GetFiles(webRoot, "*.lib.module.js", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(project, file))
            .Should().BeEmpty("Blazor loads a library's JS initializers into every Blazor app in the host, not only the dashboard");

        File.ReadAllText(Path.Combine(project, "Quartz.Dashboard.csproj"))
            .Should().NotContain("<JSModule", "a JSModule item declares an initializer without a file name to catch it");
    }

    /// <summary>
    /// The script is where the loader looks for it, and defines every helper a component calls by name.
    /// </summary>
    [Test]
    public void TheScriptDefinesEveryHelperTheComponentsCall()
    {
        const string AssetRoot = "./_content/Quartz.Dashboard/";
        DashboardScript.Path.Should().StartWith(AssetRoot, "it is a static web asset of this package, relative to the document's base");

        string project = ProjectDirectory();
        string script = File.ReadAllText(Path.Combine([project, "wwwroot", .. DashboardScript.Path[AssetRoot.Length..].Split('/')]));

        List<(string Owner, string Member)> helpers = SourceFiles(Path.Combine(project, "Components"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), "\"(?<owner>quartzDashboard\\w+)\\.(?<member>\\w+)\""))
            .Select(match => (match.Groups["owner"].Value, match.Groups["member"].Value))
            .Distinct()
            .ToList();
        helpers.Should().NotBeEmpty("the components call the script's helpers by name");

        foreach ((string owner, string member) in helpers)
        {
            script.Should().Contain($"window.{owner} = window.{owner} ||", "a component calls {0}.{1}", owner, member);
            script.Should().MatchRegex($@"\b{member}: (async )?function\b", "a component calls {0}.{1}", owner, member);
        }
    }

    /// <summary>
    /// A helper call waits for the script only when it goes through <see cref="DashboardScript" />: a component holding
    /// the JavaScript runtime itself could call a helper before the script is there.
    /// </summary>
    [Test]
    public void OnlyDashboardScriptTalksToTheJavaScriptRuntime()
    {
        string project = ProjectDirectory();
        File.Exists(Path.Combine(project, "Services", "DashboardScript.cs")).Should().BeTrue("the scan reads the dashboard's sources");

        SourceFiles(project)
            .Where(static file => Path.GetFileName(file) != "DashboardScript.cs")
            .Where(static file => File.ReadAllText(file).Contains("IJSRuntime", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(project, file))
            .Should().BeEmpty("a component calls the script's helpers through DashboardScript");
    }

    [Test]
    public void AddQuartzDashboardRegistersTheScriptPerCircuit()
    {
        ServiceCollection services = new();
        services.AddQuartzDashboard();

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(DashboardScript))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped, "a circuit is a scope, and each circuit's page imports the script");
    }

    [Test]
    public async Task TheFirstCallImportsTheScriptAndLaterCallsGoStraightToTheHelper()
    {
        IJSRuntime runtime = A.Fake<IJSRuntime>();
        DashboardScript script = new(runtime);

        await script.InvokeVoidAsync("quartzDashboardKeys.holdArrowKeys", "table");
        await script.InvokeAsync<string?>("quartzDashboardPrefs.get", "qz_theme");
        await script.InvokeVoidAsync("quartzDashboardPrefs.set", "qz_theme", "dark");

        Fake.GetCalls(runtime).Select(static call => (string) call.Arguments[0]!)
            .Should().Equal(["import", "quartzDashboardKeys.holdArrowKeys", "quartzDashboardPrefs.get", "quartzDashboardPrefs.set"]);
        A.CallTo(() => runtime.InvokeAsync<IJSVoidResult>("import", A<object?[]?>.That.Matches(args => args != null && args.Length == 1 && Equals(args[0], DashboardScript.Path))))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A failed import fails the call that waited for it, as a missing script failed it before, and the next call imports
    /// again: a page left open over a host's restart is not left without its script for the rest of the circuit.
    /// </summary>
    [Test]
    public async Task AFailedImportFailsTheCallAndTheNextCallImportsAgain()
    {
        IJSRuntime runtime = A.Fake<IJSRuntime>();
        A.CallTo(() => runtime.InvokeAsync<IJSVoidResult>("import", A<object?[]?>._))
            .Throws(new JSException("Failed to fetch dynamically imported module")).Once();
        DashboardScript script = new(runtime);

        Func<Task> first = async () => await script.InvokeVoidAsync("quartzDashboardDialog.close");
        await first.Should().ThrowAsync<JSException>();
        A.CallTo(() => runtime.InvokeAsync<IJSVoidResult>("quartzDashboardDialog.close", A<object?[]?>._)).MustNotHaveHappened();

        await script.InvokeVoidAsync("quartzDashboardDialog.close");

        A.CallTo(() => runtime.InvokeAsync<IJSVoidResult>("import", A<object?[]?>._)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => runtime.InvokeAsync<IJSVoidResult>("quartzDashboardDialog.close", A<object?[]?>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// A box read on every key is bound. Beside a plain handler the server does not know what the box already holds, and
    /// an answer to an earlier key writes the older text over the newer: letters go missing from what is typed, and
    /// behind a mask nobody sees it.
    /// </summary>
    [Test]
    public void ABoxReadOnEveryKeyIsBound()
    {
        SourceFiles(Path.Combine(ProjectDirectory(), "Components"))
            .Where(static file => Regex.IsMatch(File.ReadAllText(file), @"@oninput\s*="))
            .Select(static file => Path.GetFileName(file))
            .Should().BeEmpty("@bind with @bind:event=\"oninput\" tells the server what the reader has typed so far");
    }

    private static string ProjectDirectory()
    {
        return new FileInfo(HistoryPageTest.DashboardStylesheet()).Directory!.Parent!.Parent!.FullName;
    }

    /// <summary>The <c>.razor</c> and <c>.cs</c> files under <paramref name="directory" />, outside the build's output.</summary>
    private static IEnumerable<string> SourceFiles(string directory)
    {
        string bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        string obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(static file => file.EndsWith(".razor", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(file => !file.Contains(bin, StringComparison.Ordinal) && !file.Contains(obj, StringComparison.Ordinal));
    }
}
