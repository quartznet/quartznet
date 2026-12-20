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
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

using AwesomeAssertions.Execution;

using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace Quartz.Tests;

/// <summary>
/// Compares text with its snapshot, <c>Verify/{name}.verified.{extension}</c> in the test project, and fails
/// with the changed lines when they differ. A failed comparison also writes the text to the
/// <c>*.received.*</c> file beside the snapshot: once its diff is the intended change, move it over the
/// verified file to accept it (<c>maintainers/testing.md</c>, "Snapshots").
/// </summary>
/// <remarks>
/// The comparison is exact but for line endings, which are LF on both sides. DiffPlex only renders the
/// diff, with whitespace not ignored, which is not its default. The files keep the byte-order mark the
/// Verify library wrote before this replaced it, so an accepted received file is byte for byte the file it
/// replaces, and the baselines <c>3.x</c> carries, which Verify still writes there, compare line for line.
/// Shared by every test project with snapshots, as a linked file.
/// </remarks>
internal static class Snapshot
{
    private static readonly UTF8Encoding Utf8WithByteOrderMark = new(encoderShouldEmitUTF8Identifier: true);

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        // A value reads as it was sent: an offset stays "+00:00", its plus sign not escaped.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// The project's <c>Verify</c> folder, written into the test assembly by <c>Directory.Build.props</c>.
    /// <c>[CallerFilePath]</c> would do only while the compiler leaves source paths unmapped, which CI does not:
    /// Verify's build props turned the mapping off for the test projects, and nothing does since.
    /// </summary>
    private static readonly string SnapshotDirectory =
        typeof(Snapshot).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "SnapshotDirectory").Value!;

    /// <summary>The path of <c>Verify/{name}.verified.{extension}</c>, for a test that reads a snapshot another one writes.</summary>
    public static string VerifiedPath(string name, string extension) => Path.Combine(SnapshotDirectory, $"{name}.verified.{extension}");

    /// <summary>Compares <paramref name="actual" /> with <c>Verify/{name}.verified.{extension}</c>.</summary>
    public static async Task Verify(string actual, string name, string extension = "txt")
    {
        string verifiedPath = VerifiedPath(name, extension);
        string receivedPath = Path.Combine(SnapshotDirectory, $"{name}.received.{extension}");

        actual = Normalize(actual);
        string? expected = File.Exists(verifiedPath) ? Normalize(await File.ReadAllTextAsync(verifiedPath)) : null;

        if (string.Equals(expected, actual, StringComparison.Ordinal))
        {
            File.Delete(receivedPath);
            return;
        }

        await File.WriteAllTextAsync(receivedPath, actual, Utf8WithByteOrderMark);

        string verifiedName = Path.GetFileName(verifiedPath);
        string receivedName = Path.GetFileName(receivedPath);
        string message = expected is null
            ? $"{verifiedName} does not exist yet; read {receivedName} beside where it goes and, if it is right, rename it."
            : $"{verifiedName} differs; once the change is the one intended, accept it by moving {receivedName} over it."
              + Environment.NewLine
              + Describe(InlineDiffBuilder.Diff(expected, actual, ignoreWhiteSpace: false));

        AssertionEngine.TestFramework.Throw(message);
    }

    /// <summary>
    /// Compares a JSON document with <c>Verify/{name}.verified.json</c>, indented two spaces, so that the
    /// snapshot shows each member on a line of its own and a change as the lines it moved.
    /// </summary>
    public static Task VerifyJson(string json, string name)
    {
        return Verify(JsonNode.Parse(json)!.ToJsonString(IndentedJson), name, "json");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    /// <summary>Lists the changed lines, each run of them headed by its line number in the received text.</summary>
    private static string Describe(DiffPaneModel diff)
    {
        StringBuilder builder = new();
        int line = 1;
        bool inChange = false;
        foreach (DiffPiece piece in diff.Lines)
        {
            if (piece.Type == ChangeType.Unchanged)
            {
                line++;
                inChange = false;
                continue;
            }

            if (!inChange)
            {
                builder.Append("@@ line ").Append(line).AppendLine(" @@");
                inChange = true;
            }

            if (piece.Type == ChangeType.Deleted)
            {
                builder.Append("- ").AppendLine(piece.Text);
            }
            else
            {
                builder.Append("+ ").AppendLine(piece.Text);
                line++;
            }
        }

        // Lines that compare equal and texts that do not: only the final newline differs.
        return builder.Length > 0 ? builder.ToString() : "The texts differ only in whether they end with a newline.";
    }
}
