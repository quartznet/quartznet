using System.Xml.Linq;

namespace Quartz.Tests.Unit;

/// <summary>
/// What a shipped package is allowed to depend on.
/// </summary>
/// <remarks>
/// <para>
/// NuGet refuses a stable release that depends on a prerelease — NU5104, which
/// <c>TreatWarningsAsErrors</c> makes fatal — and this repository has never produced a stable version:
/// a local build carries a <c>dev-</c> suffix unconditionally, an untagged CI build a <c>preview-</c>
/// one, and every tag so far has been a prerelease. So the rule has never been evaluated, and the only
/// build that would evaluate it is the tag build that publishes to nuget.org (#3679).
/// </para>
/// <para>
/// Central package management is what makes it checkable from source instead: a version is written in
/// <c>Directory.Packages.props</c> and nowhere else, so a project's <c>PackageReference</c> plus that
/// file is the dependency its nuspec will carry. <c>Directory.Packages.props</c> does pin a preview on
/// purpose — <c>Microsoft.Data.SQLite</c>, for the tests and the trim canary — and this test is what
/// says that pin may not reach a package that ships.
/// </para>
/// <para>
/// The one door it does not walk is transitive pinning, which can add a dependency no project names:
/// that needs a restore graph rather than a file, and the stable-version packing dry run recorded on
/// #3679 is what covers it.
/// </para>
/// <para>
/// The same reading answers a second question, which 4.0.0 got wrong: not whether a dependency is
/// stable but how low it is. Every version here is copied into a nuspec as a *minimum*, and NuGet
/// resolves a minimum by raising everything else to meet it, so a floor at the newest servicing patch
/// stops an application pinning the one before it from restoring at all (#3717). The floors live in
/// their own item group in <c>Directory.Packages.props</c>, under a comment saying why, and
/// <see cref="MicrosoftFloorIsTheMajorItself" /> and <see cref="OtherFloorIsTheRecordedVersion" /> are
/// what hold them there.
/// </para>
/// </remarks>
public class PackageDependencyTest
{
    [TestCaseSource(nameof(ShippedPackageReferences))]
    public void ShippedPackageTakesNoPrereleaseDependency(string project, string package, string version)
    {
        version.Should().NotBeNullOrEmpty(
            $"{project} references {package}, and central package management is the only place its version may be written");

        IsPrerelease(version).Should().BeFalse(
            $"{project} ships, and NuGet refuses a stable release with a prerelease dependency (NU5104) — {package} {version} would fail the tag build rather than this one");
    }

    /// <summary>
    /// A <c>Microsoft.*</c> floor is the major itself — <c>x.0.0</c> — and never a servicing patch of it,
    /// unless a security advisory moved it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the rule 4.0.0 broke. Its nuspecs floored six framework extensions at 10.0.11, the
    /// central version on the day it was built, so an application pinning
    /// <c>Microsoft.Extensions.Options</c> at 10.0.10 — which is what a .NET 10 project or SDK image
    /// carries — was told "detected package downgrade" and stopped restoring (#3717). Nothing in Quartz
    /// needs a servicing patch of the framework extensions, and a floor is a demand made of every
    /// consumer, so the floor is the major.
    /// </para>
    /// <para>
    /// The exception is the one the floors comment in <c>Directory.Packages.props</c> allows: a floor
    /// raised for an advisory, to the version that fixed it. <see cref="AdvisoryFloors" /> records each,
    /// and the floor may sit at that version and no other.
    /// </para>
    /// </remarks>
    [TestCaseSource(nameof(MicrosoftFloors))]
    public void MicrosoftFloorIsTheMajorItself(string package, string version)
    {
        bool raisedForAdvisory = AdvisoryFloors.TryGetValue(package, out AdvisoryFloor advisory)
            && string.Equals(version, advisory.FixedVersion, StringComparison.Ordinal);

        if (!raisedForAdvisory)
        {
            version.Should().MatchRegex(@"^\d+\.0\.0$",
                $"{package} is a floor a consumer inherits from a shipped nuspec, and {version} would make "
                + "every application pinning an earlier patch of it fail to restore with NU1605. See "
                + "\"The floors a consumer inherits\" in Directory.Packages.props: a floor moves for a "
                + "security advisory and nothing else, then to the version that fixed it, recorded in "
                + $"{nameof(AdvisoryFloors)}");
        }
    }

    /// <summary>
    /// The <c>Microsoft.*</c> floors raised above their major for a security advisory: the advisory, and
    /// the version that fixed it.
    /// </summary>
    private static readonly Dictionary<string, AdvisoryFloor> AdvisoryFloors = new(StringComparer.OrdinalIgnoreCase)
    {
        // Every earlier 10.x brings a Microsoft.AspNetCore.SignalR.Common the advisory covers.
        ["Microsoft.AspNetCore.SignalR.Client"] = new("GHSA-334f-vvp4-7g6p", "10.0.13"),
    };

    private sealed record AdvisoryFloor(string Advisory, string FixedVersion);

    /// <summary>
    /// Every other floor is the version recorded for it in <see cref="RecordedFloors" />, where its reason
    /// is written down.
    /// </summary>
    /// <remarks>
    /// Outside the framework's lockstep families a floor has no shape to check: it is the lowest release
    /// that is correct for Quartz, or the one that fixed an advisory, and only its reason says which. Without
    /// a record such a floor moved unseen. An Oracle driver patch asked for
    /// <c>System.Security.Cryptography.Pkcs</c> 10.0.13, Dependabot raised the 9.0.21 floor with it as a
    /// required dependency, past its ignore entry, and every check passed (#4366).
    /// </remarks>
    [TestCaseSource(nameof(OtherFloors))]
    public void OtherFloorIsTheRecordedVersion(string package, string version)
    {
        RecordedFloors.Should().ContainKey(package,
            $"{package} is a floor a consumer inherits from a shipped nuspec. Record it in {nameof(RecordedFloors)} "
            + "with the reason it is that version: the lowest release that is correct for Quartz, or the one "
            + "that fixed an advisory");

        RecordedFloor recorded = RecordedFloors[package];
        version.Should().Be(recorded.Version,
            $"{package} is floored at {recorded.Version}: {recorded.Reason}. A floor moves for a security "
            + "advisory or a fix Quartz needs, and for nothing else. If this one has to, change its entry in "
            + $"{nameof(RecordedFloors)} and its reason in the same change, with the comment above the row in "
            + "Directory.Packages.props");
    }

    /// <summary>
    /// Every entry of <see cref="RecordedFloors" /> is still a floor, so the record says nothing of a row
    /// that has gone.
    /// </summary>
    [Test]
    public void EveryRecordedFloorIsAFloor()
    {
        Floors().Keys.Should().Contain(RecordedFloors.Keys,
            $"{nameof(RecordedFloors)} records the rows of the \"{FloorsLabel}\" group in Directory.Packages.props. "
            + "Drop the entry of a floor that has left it");
    }

    private const string WeaselRange = "[9.39.0, 11.0.0)";

    private const string WeaselReason = "9.39.0 is the first release with Weasel.Firebird, the ceiling admits Weasel 10, "
        + "which pr-tests-weasel10 runs the tests on, and every Weasel row moves with the others";

    /// <summary>
    /// The floors outside the <c>Microsoft.*</c> families: the version each one is, and why.
    /// </summary>
    private static readonly Dictionary<string, RecordedFloor> RecordedFloors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Aspire.Hosting"] = new("13.6.5", "it is the lowest release outside GHSA-f7vh-h5g3-7jrh"),
        ["ModelContextProtocol.AspNetCore"] = new("2.3.1", "it is the lowest release outside GHSA-x863-g495-4cjc, which covers every 2.x from 2.0.0-preview.1 below it"),
        ["MySqlConnector"] = new("2.6.1", "Weasel.MySql 9.39.0 declares 2.4.0, under GHSA-473q-m89c-ghf8, and 2.6.1 fixed it"),
        ["Newtonsoft.Json"] = new("13.0.2", "13.0.1 round-trips a TimeOnly without its seconds (JobDataMapPortabilityTest)"),
        ["OpenTelemetry.Extensions.Hosting"] = new("1.15.3", "it fixed GHSA-g94r-2vxg-569j, which every earlier 1.x brings in through OpenTelemetry.Api"),
        ["StackExchange.Redis"] = new("3.0.0", "it is the lowest release of the major Quartz.Extensions.Redis builds against"),
        ["System.Security.Cryptography.Pkcs"] = new("9.0.21", "it is the lowest release both database drivers accept that fixes GHSA-2fmv-rv2c-59x7 and GHSA-846f-f764-76mx"),
        ["TimeZoneConverter"] = new("7.1.0", "it is the lowest release that resolves a Windows id whose CLDR name is a tzdata-legacy link (TimeZoneConverter #177)"),
        ["Weasel.Core"] = new(WeaselRange, WeaselReason),
        ["Weasel.Firebird"] = new(WeaselRange, WeaselReason),
        ["Weasel.MySql"] = new(WeaselRange, WeaselReason),
        ["Weasel.Oracle"] = new(WeaselRange, WeaselReason),
        ["Weasel.Postgresql"] = new(WeaselRange, WeaselReason),
        ["Weasel.Sqlite"] = new(WeaselRange, WeaselReason),
        ["Weasel.SqlServer"] = new(WeaselRange, WeaselReason),
        ["YamlDotNet"] = new("18.1.2", "Aspire.Hosting 13.6.5 asks for 18.1.0, under GHSA-r5w3-c3gf-w53h, and 18.1.2 fixed it"),
    };

    private sealed record RecordedFloor(string Version, string Reason);

    /// <summary>
    /// Every <c>Microsoft.*</c> a shipped project references is declared with the floors, so the list
    /// this file checks, the comment that explains them and the Dependabot ignore entries are one set.
    /// </summary>
    /// <remarks>
    /// Without this a new package reference would land in the alphabetical group at whatever version
    /// Dependabot last proposed, pass the test above because that test never sees it, and ship a floor
    /// nobody chose. Transitive pinning makes the reach wider than the reference: <c>Quartz.Jobs</c>
    /// names no framework extension at all and carries six of them in its nuspec, inherited from
    /// <c>Quartz</c>.
    /// </remarks>
    [TestCaseSource(nameof(ShippedMicrosoftReferences))]
    public void ShippedMicrosoftDependencyIsDeclaredAsAFloor(string project, string package)
    {
        Floors().Keys.Should().Contain(package,
            $"{project} ships, so the version it resolves {package} at becomes a floor in its nuspec. "
            + $"Move the PackageVersion into the \"{FloorsLabel}\" group in Directory.Packages.props, "
            + "at the lowest version of its major that still compiles, and add an ignore entry for it "
            + "in .github/dependabot.yml");
    }

    /// <summary>
    /// A shipped project takes its versions from the central file and nowhere else.
    /// </summary>
    /// <remarks>
    /// On a shipped project a <c>VersionOverride</c> would write its version into a nuspec, where it
    /// becomes a demand made of every consumer, and it would do it out of sight of both this file's
    /// floor list and Dependabot's ignore entries. The overrides that remain are on projects that ship
    /// nothing and pin ids that are not floors: the released Quartz 3.20.0 in the seeder, and the
    /// analyzers' compiler.
    /// </remarks>
    [TestCaseSource(nameof(PackableProjects))]
    public void ShippedProjectOverridesNoVersion(FileInfo project)
    {
        IEnumerable<string> overridden = XDocument.Load(project.FullName)
            .Descendants("PackageReference")
            .Where(x => x.Attribute("VersionOverride") is not null)
            .Select(x => (string) x.Attribute("Include"));

        overridden.Should().BeEmpty(
            $"{project.Name} ships, so every version it resolves becomes a floor in its nuspec — and a "
            + "VersionOverride is a floor written where neither Directory.Packages.props nor "
            + ".github/dependabot.yml can see it");
    }

    /// <summary>
    /// A project that ships nothing does not pin transitively, so a test package can ask for a newer
    /// patch of a floored id without the floor moving.
    /// </summary>
    /// <remarks>
    /// With transitive pinning on, the floor row was also every test project's version of that id.
    /// <c>Microsoft.Extensions.Diagnostics.Testing</c> 10.10.0 asks for 10.0.12 of
    /// <c>Microsoft.Extensions.Logging</c>, so allowing it forced the row up, and Dependabot raised it as
    /// a required dependency, which no ignore entry blocks (#3855).
    /// </remarks>
    [Test]
    public void ProjectThatShipsNothingDoesNotPinTransitively()
    {
        FileInfo targets = new(Path.Combine(RepositoryRoot.Find().FullName, "Directory.Build.targets"));

        IEnumerable<string> unpinned = XDocument.Load(targets.FullName)
            .Descendants("PropertyGroup")
            .Where(x => string.Equals(
                ((string) x.Attribute("Condition"))?.Replace(" ", "", StringComparison.Ordinal),
                "'$(IsPackable)'!='true'",
                StringComparison.Ordinal))
            .Elements("CentralPackageTransitivePinningEnabled")
            .Select(x => x.Value.Trim());

        unpinned.Should().Equal(["false"],
            "Directory.Build.targets turns transitive pinning off for every project that ships nothing. With "
            + "it on, a test package asking for a newer patch of a framework extension can only be satisfied "
            + "by raising the floor every consumer inherits (#3855)");
    }

    /// <summary>
    /// A project that ships nothing never steps over a floor with <c>VersionOverride</c>.
    /// </summary>
    /// <remarks>
    /// It has no need to: it does not pin transitively, so it resolves whatever its packages ask for.
    /// An override also misleads Dependabot. Dependabot reads the override as the id's current version
    /// and writes its bump into the floor row, which is how #3847 proposed three floors at 10.0.12.
    /// </remarks>
    [TestCaseSource(nameof(UnshippedProjects))]
    public void UnshippedProjectOverridesNoFloor(FileInfo project)
    {
        IReadOnlyDictionary<string, string> floors = Floors();

        IEnumerable<string> overridden = XDocument.Load(project.FullName)
            .Descendants("PackageReference")
            .Where(x => x.Attribute("VersionOverride") is not null)
            .Select(x => (string) x.Attribute("Include"))
            .Where(floors.ContainsKey);

        overridden.Should().BeEmpty(
            $"{project.Name} ships nothing and does not pin transitively, so it already resolves the patch its "
            + "packages ask for. A VersionOverride on a floor is what Dependabot reads as the current version and "
            + "writes back into the floor row in Directory.Packages.props. Delete the reference, or drop the "
            + "override if the project's own code needs the package");
    }

    /// <summary>
    /// The projects under <c>src</c> that have turned packing off, F# included.
    /// </summary>
    public static IEnumerable<TestCaseData> UnshippedProjects()
    {
        List<FileInfo> projects = RepositoryRoot.Find()
            .GetDirectories("src")
            .Single()
            .GetDirectories()
            .SelectMany(x => x.GetFiles("*.*proj", SearchOption.TopDirectoryOnly))
            .Where(x => x.Extension is ".csproj" or ".fsproj")
            .Where(x => XDocument.Load(x.FullName)
                .Descendants("IsPackable")
                .Any(p => string.Equals(p.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

        projects.Should().NotBeEmpty(
            "the tests, examples and benchmarks all turn packing off, and a walk that finds none of them would pass anything");

        return projects.Select(x => new TestCaseData(x).SetArgDisplayNames(x.Directory!.Name));
    }

    /// <summary>
    /// A shim carries exactly one dependency, on the package that replaced it, at its own version.
    /// </summary>
    /// <remarks>
    /// That single dependency is the entire payload of the four empty packages 4.0.1 publishes under the
    /// ids 4.0 folded away, and both halves of it matter. A second dependency, or one on something other
    /// than the replacement, and a consumer who takes the shim by accident gets a graph nobody designed;
    /// a version that is not this build's, and the group a dependency bot resolves stops being pinned to
    /// the release the shim was published with, which is the whole reason the package exists (#3717). A
    /// <c>ProjectReference</c> gives the version for free, so this test is really about keeping it one.
    /// </remarks>
    [TestCaseSource(nameof(ShimProjects))]
    public void ShimDependsOnItsReplacementAndNothingElse(FileInfo project)
    {
        XDocument document = XDocument.Load(project.FullName);

        document.Descendants("PackageReference").Should().BeEmpty(
            $"{project.Name} is a shim, and a PackageReference would be a version resolved from "
            + "Directory.Packages.props rather than this build's own — the shim has to move with the "
            + "release it is published beside");

        List<string> replacements = document
            .Descendants("ProjectReference")
            .Select(x => Path.GetFileNameWithoutExtension(((string) x.Attribute("Include")).Replace('\\', '/')))
            .ToList();

        replacements.Should().ContainSingle(
            $"{project.Name} ships one dependency and nothing else: the package that replaced it")
            .Which.Should().BeOneOf(["Quartz", "Quartz.Serialization.Newtonsoft"],
                "those are the two packages the four folded ids were folded into");

        ShimProps().Descendants("CentralPackageTransitivePinningEnabled")
            .Select(x => x.Value.Trim())
            .Should().Equal(["false"],
                "transitive pinning writes every centrally versioned id in the graph into the nuspec as a "
                + "dependency of its own, which turned this package into one with seven of them the first "
                + "time it was packed. A shim has no assembly to pin anything for");
    }

    /// <summary>
    /// A shim packs no assembly, which is what keeps it clear of the types it used to hold.
    /// </summary>
    /// <remarks>
    /// Eight type names exist in both a 3.x assembly under one of these ids and <c>Quartz</c> 4.x, and the
    /// migration guide documents the <c>CS0433</c> a consumer gets when both are referenced. A shim that
    /// packed its (empty) build output would put an assembly with that identity back on the compiler's
    /// reference list; <c>IncludeBuildOutput=false</c> in <c>src/QuartzShimPackage.props</c> is what does
    /// not, and the import is how a project gets it.
    /// </remarks>
    [TestCaseSource(nameof(ShimProjects))]
    public void ShimPacksNoAssembly(FileInfo project)
    {
        IEnumerable<string> imports = XDocument.Load(project.FullName)
            .Descendants("Import")
            .Select(x => ((string) x.Attribute("Project"))?.Replace('\\', '/'))
            .Where(x => x is not null);

        imports.Should().Contain(x => x.EndsWith(ShimPropsFileName, StringComparison.Ordinal),
            $"{project.Name} is a shim, and {ShimPropsFileName} is what turns IncludeBuildOutput off — a "
            + "shim that packed an assembly would reintroduce the CS0433 the migration guide documents");

        ShimProps().Descendants("IncludeBuildOutput")
            .Select(x => x.Value.Trim())
            .Should().Equal(["false"],
                $"{ShimPropsFileName} is the one place that decides a shim carries no assembly");
    }

    /// <summary>
    /// The shared properties the four shims import, which is where what makes a shim a shim is written.
    /// </summary>
    private const string ShimPropsFileName = "QuartzShimPackage.props";

    private static XDocument ShimProps()
    {
        FileInfo file = new(Path.Combine(RepositoryRoot.Find().FullName, "src", ShimPropsFileName));
        file.Exists.Should().BeTrue("the four shim projects import it, and it is where they say what they are");

        return XDocument.Load(file.FullName);
    }

    public static IEnumerable<TestCaseData> ShimProjects()
    {
        List<FileInfo> shims = ShippedProjects.Find().Where(ShippedProjects.IsShim).ToList();

        shims.Should().HaveCount(4,
            "the four ids 4.0 folded away are each published as an empty package at every 4.x version, and "
            + "a shim that stops being one takes its whole guard with it rather than failing anything");

        return shims.Select(x => new TestCaseData(x).SetArgDisplayNames(x.Directory!.Name));
    }

    public static IEnumerable<TestCaseData> PackableProjects() => ShippedProjects.Find()
        .Select(x => new TestCaseData(x).SetArgDisplayNames(x.Directory!.Name));

    public static IEnumerable<TestCaseData> MicrosoftFloors() => Floors()
        .Where(x => IsMicrosoft(x.Key))
        .OrderBy(x => x.Key, StringComparer.Ordinal)
        .Select(x => new TestCaseData(x.Key, x.Value).SetArgDisplayNames(x.Key));

    public static IEnumerable<TestCaseData> OtherFloors() => Floors()
        .Where(x => !IsMicrosoft(x.Key))
        .OrderBy(x => x.Key, StringComparer.Ordinal)
        .Select(x => new TestCaseData(x.Key, x.Value).SetArgDisplayNames(x.Key));

    /// <remarks>
    /// A tool is left out: its nuspec names no dependency, because the package carries the assemblies
    /// themselves, so what it resolves is what it runs on rather than a floor anybody inherits.
    /// <c>Quartz.Dashboard.Host</c> takes the current drivers and the current sign-in packages for that
    /// reason.
    /// </remarks>
    public static IEnumerable<TestCaseData> ShippedMicrosoftReferences() => ShippedProjects.Find()
        .Where(project => !ShippedProjects.IsTool(project))
        .SelectMany(project => PackageReferences(project)
            .Where(IsMicrosoft)
            .Select(package => new TestCaseData(project.Directory!.Name, package)
                .SetArgDisplayNames(project.Directory!.Name, package)));

    /// <summary>
    /// The ids that come out of <c>dotnet/runtime</c> and <c>dotnet/aspnetcore</c>, which are the ones
    /// versioned in lockstep with the framework a consumer is already on.
    /// </summary>
    private static bool IsMicrosoft(string package) =>
        package.StartsWith("Microsoft.", StringComparison.Ordinal);

    /// <summary>
    /// The <c>Label</c> on the item group holding the floors, which is what makes the set readable from
    /// here rather than guessed at by prefix.
    /// </summary>
    private const string FloorsLabel = "Dependency floors";

    /// <summary>
    /// The floors, read out of the labelled item group in <c>Directory.Packages.props</c>.
    /// </summary>
    private static IReadOnlyDictionary<string, string> Floors()
    {
        XElement group = PackagesProps()
            .Descendants("ItemGroup")
            .SingleOrDefault(x => string.Equals((string) x.Attribute("Label"), FloorsLabel, StringComparison.Ordinal));

        group.Should().NotBeNull(
            $"the floors are read from the item group labelled \"{FloorsLabel}\" in Directory.Packages.props, "
            + "and this test cannot check a set it cannot find");

        return group.Elements("PackageVersion").ToDictionary(
            x => (string) x.Attribute("Include"),
            x => (string) x.Attribute("Version"),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Every (project, package) pair that becomes a dependency in a shipped package's nuspec.
    /// </summary>
    /// <remarks>
    /// A reference marked <c>PrivateAssets="all"</c> is a build-time tool rather than a dependency, so
    /// it is left out — the analyzer every shipped project gets from <c>Directory.Build.targets</c> is
    /// exactly that, and it is why the nuspecs list no analyzer.
    /// </remarks>
    public static IEnumerable<TestCaseData> ShippedPackageReferences()
    {
        IReadOnlyDictionary<string, string> versions = CentralPackageVersions();

        List<TestCaseData> cases = ShippedProjects.Find()
            .SelectMany(project => PackageReferences(project)
                .Select(package => new TestCaseData(project.Directory!.Name, package, versions.GetValueOrDefault(package))
                    .SetArgDisplayNames(project.Directory!.Name, package)))
            .ToList();

        cases.Should().NotBeEmpty(
            "the pairs are found by reading the shipped projects, and a walk that reaches none of them would pass anything");

        return cases;
    }

    /// <summary>
    /// Whether a version string names a prerelease: everything after the first <c>-</c> and before the
    /// build metadata, which is what NuGet reads to decide that NU5104 applies.
    /// </summary>
    private static bool IsPrerelease(string version) =>
        version.Split('+')[0].Contains('-', StringComparison.Ordinal);

    private static IEnumerable<string> PackageReferences(FileInfo project) => XDocument
        .Load(project.FullName)
        .Descendants("PackageReference")
        .Where(x => !string.Equals((string) x.Attribute("PrivateAssets"), "all", StringComparison.OrdinalIgnoreCase))
        .Select(x => (string) x.Attribute("Include"))
        .Where(x => !string.IsNullOrEmpty(x));

    /// <summary>
    /// Every <c>PackageVersion</c> in <c>Directory.Packages.props</c>, with the property references a
    /// few of them use resolved against the same file's own properties.
    /// </summary>
    private static IReadOnlyDictionary<string, string> CentralPackageVersions()
    {
        XDocument document = PackagesProps();

        Dictionary<string, string> properties = document
            .Descendants("PropertyGroup")
            .Elements()
            .ToDictionary(x => x.Name.LocalName, x => x.Value.Trim(), StringComparer.OrdinalIgnoreCase);

        return document
            .Descendants("PackageVersion")
            .ToDictionary(
                x => (string) x.Attribute("Include"),
                x => Resolve((string) x.Attribute("Version"), properties),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// <c>Directory.Packages.props</c>, which is where every version in this repository is written.
    /// </summary>
    private static XDocument PackagesProps()
    {
        FileInfo file = new(Path.Combine(RepositoryRoot.Find().FullName, "Directory.Packages.props"));
        file.Exists.Should().BeTrue("every version in this repository is centrally managed, so this file is where they all are");

        return XDocument.Load(file.FullName);
    }

    /// <summary>
    /// Substitutes a single <c>$(Name)</c> property reference, which is the only form the file uses —
    /// Aspire ships its packages as one version, so the example's are written as a property.
    /// </summary>
    private static string Resolve(string version, IReadOnlyDictionary<string, string> properties)
    {
        if (version is null || !version.StartsWith("$(", StringComparison.Ordinal) || !version.EndsWith(')'))
        {
            return version;
        }

        return properties.GetValueOrDefault(version[2..^1], version);
    }
}
