using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using Fallout.Common.IO;

using Serilog;

/// <summary>
/// Makes the links of the Markdown copies work.
/// </summary>
/// <remarks>
/// The site has a Markdown copy of each documentation page, <c>index.html.md</c> beside <c>index.html</c>, and
/// <c>llms.txt</c> lists them for AI tools. Douze's <c>fork</c> step copies the text as it is, so a link still names
/// the source file it was written for. <c>maintainers/documentation.md</c> says when this can go.
/// </remarks>
public partial class Build
{
    const string DocsAddress = "https://www.quartz-scheduler.net";

    static readonly TimeSpan DocsRegexTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A fenced block, which is kept as it is, or an inline link outside one.
    /// </summary>
    static readonly Regex MarkdownFenceOrLink = new(
        @"(?<fence>^(?<ticks>`{3,})[^\n]*\n.*?^\k<ticks>[ \t]*$)|(?<code>`[^`\n]+`(?!\]))|\[(?<text>[^\]\n]*)\]\((?<target>[^)\s]+)(?<title>\s+""[^""]*"")?\)",
        RegexOptions.Singleline | RegexOptions.Multiline,
        DocsRegexTimeout);

    static readonly Regex SnippetComment = new(@"^<!-- (snippet: \S+|endSnippet) -->\r?\n", RegexOptions.Multiline, DocsRegexTimeout);

    /// <summary>
    /// What <c>_includes/shortcodes/screenshot.html</c> writes: one picture for each theme.
    /// </summary>
    static readonly Regex ScreenshotFigure = new(
        @"<figure class=""shot"">.*?<img src=""(?<source>[^""]+)"" alt=""(?<alt>[^""]*)"".*?</figure>",
        RegexOptions.Singleline,
        DocsRegexTimeout);

    void RewriteMarkdownCopies()
    {
        AbsolutePath site = DocsDirectory / "_site";
        List<string> broken = [];
        int count = 0;

        foreach (string file in Directory.EnumerateFiles(site / "docs", "index.html.md", SearchOption.AllDirectories))
        {
            string page = Path.GetRelativePath(site, Path.GetDirectoryName(file)).Replace('\\', '/');
            bool isIndex = File.Exists(DocsDirectory / "_content" / page / "index.md");
            string sourceFolder = isIndex ? page : page[..page.LastIndexOf('/')];

            string text = SnippetComment.Replace(File.ReadAllText(file), "");
            text = ScreenshotFigure.Replace(text, match => $"![{WebUtility.HtmlDecode(match.Groups["alt"].Value)}]({DocsAddress}{match.Groups["source"].Value})");
            text = MarkdownFenceOrLink.Replace(text, match =>
            {
                string target = match.Groups["target"].Value;
                if (target.Length == 0 || target[0] == '#' || target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    return match.Value;
                }

                string label = match.Groups["text"].Value;
                string address = target.StartsWith("api:", StringComparison.Ordinal)
                    ? ApiAddress(site, page, target["api:".Length..])
                    : PageAddress(site, sourceFolder, target);

                if (address is null)
                {
                    broken.Add($"{page}: {target}");
                    return match.Value;
                }

                if (label.Length == 0)
                {
                    label = $"`{target[(target.LastIndexOf('.') + 1)..]}`";
                }

                return $"[{label}]({DocsAddress}{address}{match.Groups["title"].Value})";
            });

            File.WriteAllText(file, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            count++;
        }

        if (broken.Count > 0)
        {
            throw new InvalidOperationException(
                "Links of the Markdown copies lead nowhere:" + Environment.NewLine + string.Join(Environment.NewLine, broken.Distinct(StringComparer.Ordinal)));
        }

        Log.Information("Rewrote the links of {Count} Markdown copies", count);
    }

    /// <summary>
    /// The address of the copy of a linked page, of the page itself when it has no copy, or of any other file.
    /// </summary>
    static string PageAddress(AbsolutePath site, string sourceFolder, string target)
    {
        int end = target.IndexOfAny(['#', '?']);
        string path = end < 0 ? target : target[..end];
        string rest = end < 0 ? "" : target[end..];

        // The leading slash keeps `..` inside the site.
        string absolute = new Uri(new Uri($"https://site/{sourceFolder}/"), path).AbsolutePath;
        if (absolute.EndsWith(".md", StringComparison.Ordinal))
        {
            absolute = absolute.EndsWith("/index.md", StringComparison.Ordinal)
                ? absolute[..^"index.md".Length]
                : absolute[..^".md".Length] + "/";
        }

        AbsolutePath published = site / absolute.TrimStart('/');
        if (absolute.EndsWith('/'))
        {
            return File.Exists(published / "index.html.md") ? $"{absolute}index.html.md{rest}"
                : File.Exists(published / "index.html") ? absolute + rest
                : null;
        }

        return File.Exists(published) ? absolute + rest : null;
    }

    /// <summary>
    /// The page of a type or namespace of the API reference. A member leads to the page of its type.
    /// </summary>
    static string ApiAddress(AbsolutePath site, string page, string name)
    {
        string version = page.Split('/')[1];
        for (string key = name; key.Length > 0; key = key.Contains('.') ? key[..key.LastIndexOf('.')] : "")
        {
            string address = $"/docs/{version}/api/{key.ToLowerInvariant()}/";
            if (File.Exists(site / address.TrimStart('/') / "index.html"))
            {
                return address;
            }
        }

        return null;
    }
}
