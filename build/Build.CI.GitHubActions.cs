using System;
using System.Collections.Generic;
using System.Linq;

using Fallout.Common.CI.GitHubActions;
using Fallout.Common.CI.GitHubActions.Configuration;
using Fallout.Components;

using Quartz.Build;

// Every test workflow skips a change that touches documentation only: the pages under docs/ and
// apidoc/ (which the docs workflow builds and checks), the npm files that build them, and the
// markdown no test reads. Markdown a test does read is left out of that list on purpose: AGENTS.md,
// CLAUDE.md, .github/copilot-instructions.md, maintainers/ and .claude/agents/ (AgentInstructionsTest),
// the packaged src/*/README.md files (PackageReadmeTest) and the analyzer release files. The list is spelled three
// times below and once in the hand-written sonar.yml; keep the four the same.
[GitHubActions(
    "pr-tests-unit",
    GitHubActionsImage.WindowsLatest,
    GitHubActionsImage.UbuntuLatest,
    GitHubActionsImage.MacOsLatest,
    OnPullRequestBranches = ["main", "3.x", "4.10.x"],
    OnPullRequestIncludePaths = ["**/*"],
    OnPullRequestExcludePaths = ["docs/**/*", "apidoc/**/*", "package.json", "package-lock.json", "README.md", "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "database/README.md", ".github/SECURITY.md", ".github/pull_request_template.md"],
    PublishArtifacts = false,
    // PublishAot publishes the trim canary as a native executable and runs it, on every image this
    // workflow covers. macOS is included rather than assumed: the runner image ships the Xcode command
    // line tools ILCompiler links with, so there is nothing to install, and if that stops being true the
    // leg says so out loud rather than the claim going unchecked on a third platform.
    //
    // BenchmarkSmoke, WolverineSmoke and ExamplesSmoke are on this workflow alone. Every change reaches
    // main through a pull request, so this is where a broken benchmark or a broken example is caught
    // while somebody is still looking; the push and release legs are budgeted for building, testing and
    // packing and have nothing to do with any of them. ExamplesSmoke runs the two applications PublishTrimmed only ever published,
    // on all three images, because a host that refuses to start does so per platform. ContainerSmoke builds the
    // dashboard host's image and runs it, then publishes both architectures to a local registry as a release does;
    // only ubuntu-latest has a Linux container engine, so the other two legs skip it.
    InvokedTargets = [nameof(VerifyMigrations), nameof(VerifySchema), nameof(ICompile.Compile), nameof(UnitTest), nameof(BenchmarkSmoke), nameof(WolverineSmoke), nameof(ExamplesSmoke), nameof(ContainerSmoke), nameof(PublishTrimmed), nameof(PublishAot)],
    CacheKeyFiles = [],
    // Generating native code is minutes rather than seconds, and it happens after everything else here.
    // Twenty-five since the HTTP API canary joined the trimmed one (#3965): windows-latest ran the whole
    // list in 19 minutes 10 seconds on its first run, too close to twenty to leave to chance. Thirty-five
    // since the side packages joined the canaries (#4051): macos-latest reached PublishTrimmed's last
    // publish at 24 minutes on #4057, every test and both native canaries green, and was cancelled there.
    TimeoutMinutes = 35,
    ConcurrencyCancelInProgress = true,
    ReadPermissions = [GitHubActionsPermissions.Contents]
)]
// Every .NET 11 user runs Quartz's packages on the 11 runtime, Quartz's own net11.0 asset (#4341) and the
// others' net10.0 ones, and gets them as packages in a net11.0 application. Nothing above does either (#4211). This leg builds and packs with the SDK
// global.json names, then builds and runs a net11.0 application from the packages with the .NET 11 SDK
// (Net11ConsumerSmoke). ConfigureSteps installs that SDK, which carries the runtime, gives the leg the time
// zone pr-tests-unit's ubuntu job has, and adds the step that runs the unit tests on what this one compiled.
// UnitTestRuntime is in the leg's environment, so MSBuild sees it too: Compile builds Quartz.Tests.Unit for
// net11.0, which loads Quartz's net11.0 asset, compiled with runtime async (#4341), and the other test projects
// stay net10.0 and roll forward to the newest runtime installed, which UnitTestRuntime requires to be 11.
// Two steps, and the second runs whatever the first said: a test that fails and an application that fails
// are separate findings about the newer runtime, and one run should report both. In this order because
// UnitTest goes before Pack in any one invocation, and the other order would pack in a second invocation,
// which rebuilds the solution under a version of its own.
//
// Ubuntu alone, and only for a change to what is built: about eleven minutes of a runner, of which the unit
// tests are five and the consumer, with both canaries published trimmed and native, about three. The other
// two legs' platforms differ from 10 to 11 far less than what this leg exists to catch.
[GitHubActions(
    "pr-tests-unit-net11",
    GitHubActionsImage.UbuntuLatest,
    OnPullRequestBranches = ["main", "3.x", "4.10.x"],
    // database/ because the unit tests and the canary embed tables_sqlite.sql; testconfig.json and the tool
    // manifest because the test hosts and dotnet fallout read them.
    OnPullRequestIncludePaths = ["src/**/*", "build/**/*", "database/**/*", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", "NuGet.config", "testconfig.json", ".config/dotnet-tools.json", ".github/workflows/pr-tests-unit-net11.yml"],
    PublishArtifacts = false,
    InvokedTargets = [nameof(ICompile.Compile), nameof(IPack.Pack), nameof(Net11ConsumerSmoke)],
    CacheKeyFiles = [],
    TimeoutMinutes = 30,
    ConcurrencyCancelInProgress = true,
    ReadPermissions = [GitHubActionsPermissions.Contents],
    Env = ["UnitTestRuntime: 11"]
)]
// The Quartz.Weasel packages take Weasel [9.39.0, 11.0.0) and compile against the floor, which is what every
// other leg builds and tests (#4451, #4452). This one runs the same assemblies on Weasel 10, the major Marten 10,
// Wolverine 7 and Polecat 6 are built on, as an application beside them restores it: WeaselTestVersion is in
// the leg's environment, so MSBuild sees it, and src/QuartzWeaselTestGraph.targets gives the two test projects
// Weasel 10 with the drivers, Marten and Wolverine it asks for. WeaselTest runs the Weasel tests of both,
// against every database, with the five containers in one job. Ubuntu alone, as the integration legs, and for a
// change to what is built: Quartz's own store and schema code reach Weasel as much as Quartz.Weasel does.
[GitHubActions(
    "pr-tests-weasel10",
    GitHubActionsImage.UbuntuLatest,
    OnPullRequestBranches = ["main"],
    OnPullRequestIncludePaths = ["src/**/*", "build/**/*", "database/**/*", "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", "global.json", "NuGet.config", "testconfig.json", ".config/dotnet-tools.json", ".github/workflows/pr-tests-weasel10.yml"],
    PublishArtifacts = false,
    InvokedTargets = [nameof(ICompile.Compile), nameof(WeaselTest)],
    CacheKeyFiles = [],
    TimeoutMinutes = 25,
    ConcurrencyCancelInProgress = true,
    ReadPermissions = [GitHubActionsPermissions.Contents],
    Env = ["WeaselTestVersion: 10.0.0"]
)]
[DatabaseIntegrationGitHubActions("pr-integration-basic", "basic")]
[DatabaseIntegrationGitHubActions("pr-integration-postgres", "postgres")]
[DatabaseIntegrationGitHubActions("pr-integration-sqlserver", "sqlserver")]
[DatabaseIntegrationGitHubActions("pr-integration-mysql", "mysql")]
[DatabaseIntegrationGitHubActions("pr-integration-oracle", "oracle")]
[DatabaseIntegrationGitHubActions("pr-integration-firebird", "firebird")]
// Firebird 3, 4 and 5 on their official images, each running only the tests that touch the catalog: see
// FirebirdCatalogFilter in Build.cs for what that is and why it is enough.
[DatabaseIntegrationGitHubActions("pr-integration-firebird3", "firebird", FirebirdImage = "firebirdsql/firebird:3")]
[DatabaseIntegrationGitHubActions("pr-integration-firebird4", "firebird", FirebirdImage = "firebirdsql/firebird:4")]
[DatabaseIntegrationGitHubActions("pr-integration-firebird5", "firebird", FirebirdImage = "firebirdsql/firebird:5")]
[DatabaseIntegrationGitHubActions("pr-integration-sqlite", "sqlite")]
[DatabaseIntegrationGitHubActions("pr-integration-redis", "redis")]
// The push leg runs 'basic' — the container-free negation of every db-* category. Left unset the build
// defaults to "all", which starts six database containers inside a thirty-minute job; per-database coverage
// is what the pr-integration-* workflows above are for.
[DatabaseGitHubActions(
    "build",
    "basic",
    GitHubActionsImage.WindowsLatest,
    GitHubActionsImage.UbuntuLatest,
    GitHubActionsImage.MacOsLatest,
    OnPushBranches = ["main", "3.x"],
    OnPushIncludePaths = ["**/*"],
    OnPushExcludePaths = ["docs/**/*", "apidoc/**/*", "package.json", "package-lock.json", "README.md", "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "database/README.md", ".github/SECURITY.md", ".github/pull_request_template.md"],
    PublishArtifacts = true,
    PublishCondition = "${{ runner.os == 'Windows' }}",
    InvokedTargets = [nameof(ICompile.Compile), nameof(UnitTest), nameof(IntegrationTest), nameof(IPack.Pack), nameof(Publish)],
    ImportSecrets = ["FEEDZ_API_KEY"],
    CacheKeyFiles = [],
    // Fifteen rather than ten so that a hung unit test host is named rather than cancelled: on
    // windows-latest the unit tests begin about five and a half minutes in, the suite takes two, and
    // HangDump needs UnitTestHangTimeout of silence before it dumps and kills the host.
    // Ten minutes held a green run and nothing else — see UnitTestHangTimeout in Build.cs.
    // Twenty since 4.5: green windows legs ran 12:47 to 13:55, and one on 5561c80226 was cancelled at
    // fifteen while Publish was still pushing packages, after every test had passed. Thirty since 4.9: the
    // windows leg took 17:34 on 0ee95b0e8d and was cancelled at twenty on dce85a5cdf, while ubuntu and
    // macos finished in ten and twelve.
    TimeoutMinutes = 30,
    ReadPermissions = [GitHubActionsPermissions.Contents]
)]
// Releases live in their own workflow file because a nuget.org trusted publishing policy is scoped by
// workflow file name and offers no branch or tag filter — keeping this separate from 'build' is what
// stops every ordinary CI run from being able to mint a nuget.org API key.
//
// VerifyMigrations and VerifySchema lead, as they do on the pull request leg. Both are generated
// artefacts a release ships — database/migrations/ is what an upgrading deployment runs, and the
// embedded create-if-missing schema is what ProvisionSchema executes — and a tag is the last moment
// either can still be wrong. They cost seconds and they run before anything is built, so a stale
// script fails the release in the first minute rather than after the packages have been made.
//
// DraftRelease is last, and it is why 'contents: write' sits next to 'id-token: write' here — the one
// job that can mint a nuget.org API key can also write to the repository. That was weighed rather than
// assumed: the archive it attaches is already on disk in this job, so a second workflow would have to
// fetch it back across runs through workflow_run, which resolves against the default branch's workflow
// file rather than the tag's. The job is reachable only by pushing a v-tag, it is gated by the 'nuget'
// environment, and it already runs the tagged commit's own build code. DraftRelease is named here for
// the reader even though Publish triggers it — the generated yml is what somebody reads when a release
// goes wrong, and it should say what the release does.
// Ubuntu, not Windows: nothing a release builds needs Windows, since main has no .NET Framework target, and
// the same targets run faster there: 'build' on 0ee95b0e8d took 12:33 on Ubuntu and 17:34 on Windows, and
// v4.9.0's Windows job spent more than 13 minutes in UnitTest alone. Every push to main still builds and
// tests on Windows in 'build'. 3.x keeps Windows, where its UnitTest runs net472.
[GitHubActions(
    "publish",
    GitHubActionsImage.UbuntuLatest,
    OnPushTags = ["v*.*.*"],
    PublishArtifacts = true,
    InvokedTargets = [nameof(VerifyMigrations), nameof(VerifySchema), nameof(ICompile.Compile), nameof(UnitTest), nameof(IPack.Pack), nameof(Publish), nameof(DraftRelease)],
    CacheKeyFiles = [],
    // Forty-five, not twenty: 4.8.0 and 4.8.1 finished at 17:23 and 18:11, Publish taking 15 seconds of it,
    // and v4.9.0 was cancelled at twenty minutes in Publish, after 3:39 of pushes nuget.org answered slowly.
    // A cancelled release is only half pushed, and its rerun pays the whole build again before it pushes
    // the rest, so the limit covers a slow nuget.org rather than the build alone.
    TimeoutMinutes = 45,
    EnvironmentName = "nuget",
    EnableGitHubToken = true,
    // Contents is write here, so it is not repeated as a read: a permission key can only appear once.
    WritePermissions = [GitHubActionsPermissions.IdToken, GitHubActionsPermissions.Contents]
)]
public partial class Build : IConfigureGitHubActions
{
    /// <summary>
    /// Every job installs the .NET 10 runtime beside the SDK <c>global.json</c> names. Every job that runs
    /// <see cref="UnitTest"/> keeps what the run left in <c>artifacts/test-results</c>
    /// when it fails: a TRX per test project, and from a hung host HangDump's <c>*_hang.log</c> naming
    /// the tests that were in flight beside a mini dump of it (<c>*_crash.dmp</c> and
    /// <c>*_crash.sequence.log</c> from one that crashed). Nothing is uploaded from a green job, and a
    /// few days is long enough to read a dump.
    /// </summary>
    public void ConfigureSteps(GitHubActionsStepPipeline pipeline)
    {
        pipeline.Insert(GitHubActionsStepPosition.PreRun, new GitHubActionsCustomStep
        {
            Name = "Setup: .NET 10 runtime",
            // global.json names the .NET 11 SDK, which carries the 11 runtime alone, and every project
            // targets net10.0: the test hosts, the applications the smoke targets start and the build
            // project dotnet fallout runs all need 10. A step of its own because the generated 'Setup: .NET
            // SDK' after it takes global-json-file and nothing else; setup-dotnet installs runtimes only
            // as part of an SDK, and global.json keeps the 11 SDK the one that builds. Explicit rather than
            // left to whatever 10.0 the runner image carries. The release pinned as for the steps below.
            Uses = "actions/setup-dotnet@v6",
            With =
            {
                ["dotnet-version"] = "10.0.x"
            }
        });

        // The .NET 11 leg runs its unit tests from a step of its own, added below.
        bool runtimeLeg = pipeline.WorkflowName == "pr-tests-unit-net11";

        bool runsUnitTests = runtimeLeg || pipeline.BuiltInSteps
            .OfType<GitHubActionsRunStep>()
            .Any(step => step.InvokedTargets.Contains(nameof(UnitTest)));

        if (!runsUnitTests)
        {
            return;
        }

        // Windows and macOS stay in UTC, so this leg runs the tests behind it, with DST, to catch zone assumptions.
        // The .NET 11 leg too: a conversion the 11 runtime changed shows up in a zone with DST or not at all.
        if ((pipeline.WorkflowName == "pr-tests-unit" || runtimeLeg) && pipeline.Image == GitHubActionsImage.UbuntuLatest)
        {
            pipeline.Insert(GitHubActionsStepPosition.PreRun, new GitHubActionsCustomStep
            {
                Name = "Setup: unit test time zone",
                // A parameter rather than TZ itself, so that only the test hosts see it: PublishTrimmed,
                // PublishAot and the smoke targets run in this job too, and keep the runner's zone.
                Run = ["echo \"UnitTestTimeZone=America/Chicago\" >> \"$GITHUB_ENV\""]
            });
        }

        if (runtimeLeg)
        {
            pipeline.Insert(GitHubActionsStepPosition.PreRun, new GitHubActionsCustomStep
            {
                Name = "Setup: .NET 11 SDK",
                // The leg's own, whatever SDK global.json names: today the generated step after this one
                // installs the same release, and when global.json moves past 11 this leg still runs on 11.
                // global.json takes no part in choosing a runtime, and the consumer the leg builds has a
                // global.json of its own. The release the generator pins for its own setup-dotnet step,
                // spelled out for the reason 'Publish: test results' gives.
                Uses = "actions/setup-dotnet@v6",
                With =
                {
                    ["dotnet-version"] = "11.0.x"
                }
            });

            pipeline.Insert(GitHubActionsStepPosition.PostRun, new GitHubActionsCustomStep
            {
                Name = $"Run: {nameof(UnitTest)}",
                // After the consumer whether it passed or not, on what the step before compiled: --skip
                // leaves out every target not named, Restore and Compile among them.
                If = "${{ !cancelled() }}",
                Run = [$"dotnet fallout {nameof(UnitTest)} --skip"]
            });
        }

        pipeline.Insert(GitHubActionsStepPosition.PostRun, new GitHubActionsCustomStep
        {
            Name = "Publish: test results",
            // The same release the generator pins for its own 'Publish: packages' step; Fallout keeps
            // that default internal, so it is spelled here and a drift shows up in the generated yml.
            Uses = "actions/upload-artifact@v7",
            If = "${{ failure() }}",
            With =
            {
                // One job per runner image rather than a matrix, so the runner's OS is what tells the
                // three artifacts of one run apart.
                ["name"] = "test-results-${{ runner.os }}",
                ["path"] = "artifacts/test-results",
                ["if-no-files-found"] = "ignore",
                ["retention-days"] = "5"
            }
        });
    }
}

namespace Quartz.Build
{
    /// <summary>
    /// A workflow that pins the database its integration tests run against. The database is handed to the
    /// build as an <c>env:</c> entry on the generated run step, which Fallout resolves into the
    /// <c>Database</c> parameter — the same mechanism <see cref="GitHubActionsAttribute.ImportSecrets"/>
    /// uses, so no custom step needs to be written. <see cref="FirebirdImage" /> travels the same way.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal class DatabaseGitHubActionsAttribute : GitHubActionsAttribute
    {
        readonly string database;

        public DatabaseGitHubActionsAttribute(
            string name,
            string database,
            GitHubActionsImage image,
            params GitHubActionsImage[] images)
            : base(name, image, images)
        {
            this.database = database;
        }

        /// <summary>The Firebird image the leg runs on in place of the default, or none.</summary>
        public string FirebirdImage { get; set; }

        protected override IEnumerable<(string Key, string Value)> GetImports()
        {
            IEnumerable<(string Key, string Value)> imports = base.GetImports().Concat([("Database", database)]);
            return string.IsNullOrEmpty(FirebirdImage) ? imports : imports.Concat([("FirebirdImage", FirebirdImage)]);
        }
    }

    /// <summary>
    /// Preset for the per-database integration workflows: one Ubuntu job per database, triggered by pull
    /// requests, running nothing but a compile and the integration tests for that one database.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal sealed class DatabaseIntegrationGitHubActionsAttribute : DatabaseGitHubActionsAttribute
    {
        public DatabaseIntegrationGitHubActionsAttribute(string name, string database)
            : base(name, database, GitHubActionsImage.UbuntuLatest)
        {
            OnPullRequestBranches = ["main", "3.x", "4.10.x"];
            OnPullRequestIncludePaths = ["**/*"];
            OnPullRequestExcludePaths = ["docs/**/*", "apidoc/**/*", "package.json", "package-lock.json", "README.md", "CONTRIBUTING.md", "CODE_OF_CONDUCT.md", "database/README.md", ".github/SECURITY.md", ".github/pull_request_template.md"];
            PublishArtifacts = false;
            InvokedTargets = [nameof(ICompile.Compile), "IntegrationTest"];
            CacheKeyFiles = [];
            // Twenty-five, the Weasel leg's: by 4.11 the PostgreSQL leg takes about thirteen and a half minutes and
            // the SQL Server one about twelve, and a slower runner took the SQL Server leg past fifteen. A leg
            // cancelled at the limit reports nothing and has to be run again by hand.
            TimeoutMinutes = 25;
            ConcurrencyCancelInProgress = true;
            ReadPermissions = [GitHubActionsPermissions.Contents];
        }
    }
}
