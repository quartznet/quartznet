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

using System.Reflection;

namespace Quartz;

/// <summary>
/// The Weasel the run asked the tests to run on: the floor of the Quartz.Weasel packages' range, or the version
/// <c>WeaselTestVersion</c> names, which <c>src/QuartzWeaselTestGraph.targets</c> turns into a graph.
/// </summary>
/// <remarks>
/// <para>
/// Shared by source with the integration project, whose hosting tests check the Marten and Wolverine they ran
/// beside.
/// </para>
/// <para>
/// Read from the environment, where <c>pr-tests-weasel10</c> sets it for the whole job and <c>build/Build.cs</c>
/// puts a command-line value, so the build that restored the graph and the hosts that test it see one value. Not
/// from the assembly's metadata: a design-time build, an IDE's or a language server's, regenerates the
/// assembly attributes without a command-line property, and a build racing one compiled the empty value.
/// </para>
/// </remarks>
internal static class WeaselTestGraph
{
    /// <summary>The floor of the range the Quartz.Weasel packages depend on, and compile against.</summary>
    public static readonly Version Floor = new(9, 39, 0);

    /// <summary>The version <c>WeaselTestVersion</c> named, or <c>null</c> when the tests run on the floor.</summary>
    public static Version? Requested { get; } = ReadRequested();

    /// <summary>The version every Weasel assembly the tests load has to be.</summary>
    public static Version Expected => Requested ?? Floor;

    /// <summary>An assembly's version without its revision, as a package version reads.</summary>
    public static Version VersionOf(Assembly assembly)
    {
        Version version = assembly.GetName().Version!;
        return new Version(version.Major, version.Minor, version.Build);
    }

    private static Version? ReadRequested()
    {
        string? value = Environment.GetEnvironmentVariable("WeaselTestVersion");
        return string.IsNullOrEmpty(value) ? null : Version.Parse(value);
    }
}
