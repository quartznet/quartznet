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

namespace Quartz.Tests.Unit.Weasel;

/// <summary>
/// Every Weasel assembly the tests load is one version, the one the build asked for.
/// </summary>
/// <remarks>
/// This is what makes a green <c>pr-tests-weasel10</c> say that the Quartz.Weasel packages run on Weasel 10,
/// rather than that the tests ran on whatever restored (#4451). Each Weasel package resolves at the range's
/// floor unless something asks for more, and a Marten or Wolverine raises only the ones it uses, so a graph
/// missing a row of <c>src/QuartzWeaselTestGraph.targets</c> would mix majors and still restore. On the floor
/// it is the other half: the Quartz.Weasel packages compile against 9.39.0, and the tests run on it.
/// </remarks>
public sealed class WeaselTestGraphTest
{
    [TestCaseSource(nameof(WeaselAssemblies))]
    public void EveryWeaselAssemblyIsTheVersionTheBuildAskedFor(Assembly assembly)
    {
        WeaselTestGraph.VersionOf(assembly).Should().Be(WeaselTestGraph.Expected,
            WeaselTestGraph.Requested is null
                ? "the tests restore the floor of the Quartz.Weasel packages' range, the Weasel they compile against"
                : "WeaselTestVersion names the Weasel the tests run on, and src/QuartzWeaselTestGraph.targets references every Weasel package at it");
    }

    public static IEnumerable<TestCaseData> WeaselAssemblies() =>
        new[]
            {
                typeof(global::Weasel.Core.Migrator),
                typeof(global::Weasel.Firebird.Tables.Table),
                typeof(global::Weasel.MySql.Tables.Table),
                typeof(global::Weasel.Oracle.Tables.Table),
                typeof(global::Weasel.Postgresql.Tables.Table),
                typeof(global::Weasel.Sqlite.Tables.Table),
                typeof(global::Weasel.SqlServer.Tables.Table),
            }
            .Select(x => x.Assembly)
            .Select(x => new TestCaseData(x).SetArgDisplayNames(x.GetName().Name!));
}
