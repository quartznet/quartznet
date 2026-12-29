using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

using Fallout.Common;
using Fallout.Common.IO;
using Fallout.Common.Tooling;
using Fallout.Common.Tools.DotNet;

using Serilog;

using static Fallout.Common.Tools.DotNet.DotNetTasks;

/// <summary>
/// Builds the documentation site, <c>https://www.quartz-scheduler.net</c>, with Douze.
/// </summary>
/// <remarks>
/// <c>docs/douze.yml</c> says how the pages become a site. What it cannot make itself is prepared here: the
/// assemblies the API references are read from, and Quartz as WebAssembly for the page that tries a schedule.
/// <c>maintainers/documentation.md</c> is the guide to both.
/// </remarks>
public partial class Build
{
    /// <summary>
    /// The assemblies and XML files of the two API references, one folder per version. <c>docs/douze.yml</c> reads them.
    /// </summary>
    AbsolutePath DocsApiDirectory => DocsDirectory / "_api";

    /// <summary>
    /// The released 3.x packages the 3.x reference documents, each at its newest 3.x version.
    /// </summary>
    static readonly string[] Quartz3Packages =
    [
        "Quartz",
        "Quartz.AspNetCore",
        "Quartz.Dashboard",
        "Quartz.Extensions.DependencyInjection",
        "Quartz.Extensions.Hosting",
        "Quartz.Extensions.Redis",
        "Quartz.Jobs",
        "Quartz.OpenTelemetry.Instrumentation",
        "Quartz.OpenTracing",
        "Quartz.Plugins",
        "Quartz.Plugins.TimeZoneConverter",
        "Quartz.Serialization.Json",
        "Quartz.Serialization.SystemTextJson"
    ];

    /// <summary>
    /// The warnings the site may print. Any other fails <see cref="Docs" />.
    /// </summary>
    static readonly Regex ToleratedDocsWarning = new(
        // The two JSON serializer packages of 3.x both have this type. The reference documents the first one.
        @"api-3: the type 'Quartz\.JsonConfigurationExtensions' is defined by both"
        // A preview is running in the same checkout. The build is slower without the cache, and the same.
        + "|the cache '.+' is used by another build",
        RegexOptions.None,
        TimeSpan.FromSeconds(5));

    /// <summary>
    /// An ANSI escape sequence, which a tool may colour its lines with.
    /// </summary>
    static readonly Regex AnsiEscapeSequence = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.None, TimeSpan.FromSeconds(5));

    Target Docs => _ => _
        .Description("Builds the documentation site into docs/_site")
        .DependsOn(DocsSnippets, DocsApi, DocsPlayground)
        .Executes(() =>
        {
            var process = ProcessTasks.StartProcess("dotnet", "douze build -s docs --plain", workingDirectory: RootDirectory);
            process.AssertZeroExitCode();

            List<string> warnings = process.Output
                .Select(x => AnsiEscapeSequence.Replace(x.Text ?? "", ""))
                .Where(x => x.StartsWith("warning: ", StringComparison.Ordinal) && !ToleratedDocsWarning.IsMatch(x))
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (warnings.Count > 0)
            {
                throw new InvalidOperationException(
                    "The documentation site has warnings. Fix them, or add one that cannot be fixed to "
                    + $"{nameof(ToleratedDocsWarning)} with the reason:"
                    + Environment.NewLine
                    + string.Join(Environment.NewLine, warnings));
            }

            RewriteMarkdownCopies();

            Log.Information("The site is in {Directory}. 'dotnet douze serve -s docs' shows it", DocsDirectory / "_site");
        });

    Target DocsPlayground => _ => _
        .Description("Publishes Quartz as WebAssembly for the documentation page that tries a schedule")
        .Executes(() =>
        {
            AbsolutePath output = ArtifactsDirectory / "docs-playground";
            output.CreateOrCleanDirectory();
            DotNetPublish(_ => _
                .SetProject(SourceDirectory / "Quartz.Documentation.Playground" / "Quartz.Documentation.Playground.csproj")
                .SetConfiguration("Release")
                .SetVerbosity(DotNetVerbosity.quiet)
                .SetOutput(output));

            // Beside worker.js, which loads it.
            AbsolutePath playground = DocsDirectory / "_playground" / "assets" / "playground";
            playground.CreateOrCleanDirectory();
            (output / "wwwroot" / "_framework").CopyToDirectory(playground);
        });

    Target DocsApi => _ => _
        .Description("Collects the assemblies the API references of the documentation site are read from")
        .Executes(() =>
        {
            CollectCurrentApi(DocsApiDirectory / "4.x");
            CollectQuartz3Api(DocsApiDirectory / "3.x");
        });

    /// <summary>
    /// The 4.x reference documents what this checkout builds, so a page can link to a member the change it comes with adds.
    /// </summary>
    /// <remarks>
    /// The public API baselines say which assemblies have an API, so a new package is in the reference as soon as it
    /// has one. A solution filter builds them at once and each project once.
    /// </remarks>
    void CollectCurrentApi(AbsolutePath directory)
    {
        const string prefix = "PublicApiTest_";
        const string suffix = ".verified.txt";

        List<string> projects = SourceDirectory
            .GlobFiles($"*/Verify/{prefix}*{suffix}")
            .Where(x => File.ReadAllText(x).Contains("public ", StringComparison.Ordinal))
            .Select(x => x.Name[prefix.Length..^suffix.Length])
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(projects, $"No {prefix}*{suffix} baseline was found under src/*/Verify, so there is nothing to document.");

        AbsolutePath filter = ArtifactsDirectory / "docs-api.slnf";
        ArtifactsDirectory.CreateDirectory();
        File.WriteAllText(filter, JsonSerializer.Serialize(new
        {
            solution = new
            {
                path = "../Quartz.slnx",
                projects = projects.Select(x => $"src/{x}/{x}.csproj")
            }
        }));

        DotNetBuild(_ => _
            .SetProjectFile(filter)
            .SetConfiguration("Release")
            .SetVerbosity(DotNetVerbosity.quiet));

        directory.CreateOrCleanDirectory();
        foreach (string project in projects)
        {
            // Quartz also targets net11.0, with the same public API, and then the folder names the framework.
            AbsolutePath output = ArtifactsDirectory / "bin" / project;
            AbsolutePath release = (output / "release").DirectoryExists() ? output / "release" : output / "release_net10.0";

            foreach (string extension in (string[]) ["dll", "xml", "pdb"])
            {
                (release / $"{project}.{extension}").CopyToDirectory(directory);
            }
        }
    }

    /// <summary>
    /// The 3.x reference documents the released packages: a project that references them has their files copied to its output.
    /// </summary>
    void CollectQuartz3Api(AbsolutePath directory)
    {
        // Generated rather than committed, so that Dependabot does not propose 4.x for it.
        AbsolutePath project = ArtifactsDirectory / "docs-api-3" / "docs-api-3.csproj";
        project.Parent.CreateOrCleanDirectory();
        File.WriteAllText(
            project,
            $"""
             <Project Sdk="Microsoft.NET.Sdk">
               <PropertyGroup>
                 <TargetFramework>net10.0</TargetFramework>
                 <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
                 <CopyDocumentationFilesFromPackages>true</CopyDocumentationFilesFromPackages>
                 <NuGetAudit>false</NuGetAudit>
               </PropertyGroup>
               <ItemGroup>
             {string.Join(Environment.NewLine, Quartz3Packages.Select(x => $"""    <PackageReference Include="{x}" Version="3.*" />"""))}
               </ItemGroup>
             </Project>
             """);

        // The repository's own properties and central package versions are not this project's.
        DotNetBuild(_ => _
            .SetProjectFile(project)
            .SetVerbosity(DotNetVerbosity.quiet)
            .SetProperty("ImportDirectoryBuildProps", false)
            .SetProperty("ImportDirectoryBuildTargets", false)
            .SetProperty("ImportDirectoryPackagesProps", false)
            .SetOutputDirectory(project.Parent / "out"));

        directory.CreateOrCleanDirectory();
        foreach (string package in Quartz3Packages)
        {
            foreach (string extension in (string[]) ["dll", "xml"])
            {
                (project.Parent / "out" / $"{package}.{extension}").CopyToDirectory(directory);
            }
        }
    }
}
