// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Exporting;

/// <summary>
/// Turns the live preview's markup into something that survives leaving the app.
///
/// The markup itself comes from the preview pane, so mermaid diagrams are already inline
/// SVG, math is already laid out by KaTeX and code is already highlighted. What is missing
/// is everything the page was relying on the app to provide: stylesheets that were linked,
/// fonts that resolved against the app's own folders, and images that pointed at a virtual
/// origin only WebView2 knows about. This class supplies all three.
///
/// Both destinations that need this — the HTML export and the clipboard — go through here,
/// so a document exported to a file and one pasted into Word come from the same pipeline.
///
/// Output is always light. A dark background is rarely wanted in something printed or
/// dropped into someone else's document.
/// </summary>
public sealed partial class RenderedHtmlPackager(
    IAppPaths paths,
    ThemeCatalog colorThemes,
    ISettingsService settings,
    ILogger<RenderedHtmlPackager> logger)
{
    /// <summary>Images above this size stay as links; base64 would bloat the output absurdly.</summary>
    private const long MaxEmbeddedImageBytes = 8 * 1024 * 1024;

    /// <summary>
    /// A self-contained fragment: a style block followed by the document, with no surrounding
    /// html or head element.
    ///
    /// This is the shape the clipboard wants. Custom properties are resolved on the way out,
    /// because a fragment has no root element to declare them on and the applications this is
    /// aimed at — Word, Outlook — do not implement them in any case.
    ///
    /// Translucency goes the same way and for the same reason. Those applications read this
    /// style block and apply most of it — the highlighting theme is plain hex and arrives
    /// intact — but they do not recognize <c>rgba()</c> or <c>color-mix()</c> as colors, so
    /// each declaration written with one was being dropped rather than approximated. That cost
    /// the table header its only background and left all five callout tints showing the solid
    /// gray underneath them. <see cref="CssAlphaFlattening"/> composites them onto the white
    /// this fragment is always dropped onto; the order matters, since both are written in terms
    /// of custom properties and there is nothing to composite until those are resolved.
    /// </summary>
    /// <param name="diagrams">
    /// The rasterized diagrams, by hash, which the caller fetches before calling because this is
    /// synchronous and each one is a round trip to the shell. A diagram with no picture here is
    /// removed rather than carried across; see <see cref="DiagramPictures"/> for why an inline
    /// SVG is worse than nothing in Word.
    /// </param>
    public string BuildFragment(
        string renderedHtml,
        DocumentImages images,
        IReadOnlyDictionary<string, byte[]>? diagrams = null)
    {
        var builder = new StringBuilder();

        string styles = CssAlphaFlattening.OverWhite(
            FlattenCustomProperties(ReadStyles(renderedHtml, embedMathFonts: false)));

        builder.AppendLine("<style>");
        builder.AppendLine(styles);
        builder.AppendLine(FragmentOverrides);
        builder.AppendLine("</style>");
        builder.AppendLine("<article class=\"mq-preview\">");

        // The clipboard has nowhere to report a skipped image and no second chance to ask, so
        // this is the one caller that discards the list rather than showing it.
        string body = EmbedLocalImages(renderedHtml, images, out _);

        // Before the table pass, so that a diagram is already a picture rather than an SVG full
        // of text nodes by the time anything else walks the markup.
        body = DiagramPictures.Substitute(body, diagrams ?? new Dictionary<string, byte[]>());

        // A task's box is a placeholder from the shell until here, where it becomes the same
        // picture the Word export draws.
        body = TaskBoxPictures.Substitute(body);

        // A table is the one thing the style block above cannot deliver, whatever it says. The
        // rules are carried onto the cells themselves, read back out of that same block so the
        // color is still only written down in app.css.
        builder.AppendLine(InlineTableStyles.Stamp(body, styles));

        builder.AppendLine("</article>");

        return builder.ToString();
    }

    /// <summary>
    /// The stylesheets this particular document needs, concatenated.
    ///
    /// The app's own stylesheet is reused rather than maintaining a second one, which keeps
    /// output looking like the preview and stops the two drifting apart. It carries some
    /// rules for panes and the splitter that a standalone document has no use for, a fair
    /// trade for not having a parallel stylesheet to keep in step.
    ///
    /// The math and highlighting themes are included only when the document actually
    /// contains them. KaTeX's stylesheet alone is around 25 KB, which is most of the file
    /// for a document with no equations in it.
    /// </summary>
    /// <param name="embedMathFonts">
    /// False for the clipboard, where the math fonts are dead weight. The shell reduces an
    /// equation to its MathML on that path, so no <c>.katex</c> element survives to be set in
    /// KaTeX_Main and the twenty woff2 files behind it render nothing - around 430 KB of base64
    /// on every copy of a document containing math. The one rule still worth shipping is
    /// <c>.katex-display</c>, which the wrapper around a display equation keeps, so the
    /// stylesheet goes across with its <c>@font-face</c> blocks taken out rather than being
    /// dropped altogether. The HTML export and a Folio are untouched: both carry the drawn
    /// rendering and genuinely need the fonts.
    /// </param>
    public string ReadStyles(string renderedHtml, bool embedMathFonts = true)
    {
        ArgumentNullException.ThrowIfNull(renderedHtml);

        var builder = new StringBuilder();

        builder.AppendLine(WithoutDarkScreen(ReadAsset("app.css")));
        builder.AppendLine(AccentDeclarations());

        // app.css reads every document color as a theme slot and declares none, so a page with
        // no host to post it a theme carries the light palette written out - the export theme:
        // the one named for exports in Preferences, or else the one the app is showing.
        AppSettings current = settings.Current;

        builder.AppendLine(ColorThemePayloads.LightDeclarations(
            colorThemes.Find(colorThemes.Contains(current.ExportColorTheme) ? current.ExportColorTheme : current.ColorTheme)));

        // The token colors are theme slots too, so the one sheet serves every theme.
        if (renderedHtml.Contains("hljs", StringComparison.Ordinal))
        {
            builder.AppendLine(ReadAsset("syntax.css"));
        }

        if (renderedHtml.Contains("katex", StringComparison.Ordinal))
        {
            string katex = ReadAsset(Path.Combine("vendor", "katex", "katex.min.css"));

            builder.AppendLine(embedMathFonts ? EmbedKatexFonts(katex) : WithoutFontFaces(katex));
        }

        return builder.ToString();
    }

    /// <summary>
    /// The stylesheet with its font declarations removed, for markup that has no element left
    /// to set in them.
    ///
    /// Taking the blocks out rather than merely not embedding the files matters: left in, they
    /// would name twenty relative paths that resolve to nothing wherever the fragment is
    /// pasted, and a destination that tried to fetch them would be reaching for files it
    /// cannot see on a machine that is not this one.
    /// </summary>
    private static string WithoutFontFaces(string css) => FontFaceBlock().Replace(css, string.Empty);

    /// <summary>
    /// app.css without what only the dark screen reads. Everything that leaves the app is light
    /// (CLAUDE.md, Screen and output), and every page this stylesheet goes into is fixed to
    /// data-theme="light", so a dark rule there could never apply: it was dead weight, and a
    /// false lead for anyone looking through an export for dark colors.
    ///
    /// Three shapes, taken in this order: the dark root named beside the light one in a selector
    /// list (the print block), where only the dark name goes; a rule of the dark root's own,
    /// with whatever it selects beneath it; and an @media block that held nothing else.
    /// </summary>
    private static string WithoutDarkScreen(string css)
    {
        css = DarkRootInSelectorList().Replace(css, string.Empty);
        css = DarkRootRule().Replace(css, string.Empty);

        return EmptyMediaBlock().Replace(css, string.Empty);
    }

    /// <summary>
    /// The accent, written out for a document that has left the app.
    ///
    /// app.css names no teal. It is chosen once, in <see cref="DocumentAccent"/>, because the
    /// window paints the same color with WinUI brushes, and the shell is posted it at
    /// startup - but a file on somebody else's disk has no host to be told by. So the value is
    /// stated here instead, after the stylesheet, where a plain :root block wins.
    ///
    /// Less rides on it than used to. Links, note callouts and table headers are the color
    /// theme's now and arrive in <see cref="ColorThemePayloads.LightDeclarations"/>; what still
    /// reads the accent is the handful of preview marks that can be carried out in the markup,
    /// which is why it is still written here.
    ///
    /// The light shade whichever theme the app is in: an exported page and a pasted fragment
    /// are white, as the data-theme="light" their writers put on the html tag says.
    /// </summary>
    private static string AccentDeclarations()
    {
        // Two dollars, so a brace is a brace and an interpolation takes two of them: the block
        // below is CSS, which is mostly braces.
        return string.Create(
            CultureInfo.InvariantCulture,
            $$"""
            :root {
              --mq-accent-screen: {{DocumentAccent.LightHex}};
              --mq-accent-print: {{DocumentAccent.LightHex}};
            }
            """);
    }

    /// <summary>
    /// Rewrites images that point at the document's folder into data URIs.
    ///
    /// In the preview those resolve through the marqora.document virtual origin, which
    /// exists only inside the app. Reading the bytes here rather than in the page avoids the
    /// content-security policy and the cross-origin rules entirely: the host already knows
    /// where the document lives and can simply open the file.
    ///
    /// Where a picture is comes from <see cref="DocumentImages"/>, the lookup every export asks:
    /// the document's folder, or for a review resumed from its page, the pictures that page
    /// carried.
    /// </summary>
    /// <param name="skipped">
    /// Images that were left as links because they are past <see cref="MaxEmbeddedImageBytes"/>,
    /// so the caller can say so.
    ///
    /// Only the size skips. A reference with no file behind it is a dead link, which the
    /// analyzer already underlines in the source as you write - but a picture that is simply too
    /// big is invisible until somebody opens the exported file somewhere else and finds a hole
    /// in it, and nothing else in the app will ever mention it. The ceiling holds for a page's
    /// pictures too: a page is a file somebody sent, and one enormous picture in it would
    /// otherwise become several times its size in base64 on the way to a file or the clipboard.
    /// </param>
    /// <param name="markAssets">
    /// Adds <c>data-mq-asset</c> naming the path each embedded image was written under, so a
    /// shared review page can hand its pictures back when it is resumed. Off for every export,
    /// whose output stays as it was.
    /// </param>
    public string EmbedLocalImages(
        string html,
        DocumentImages images,
        out IReadOnlyList<string> skipped,
        bool markAssets = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(images);

        List<string> tooLarge = [];

        skipped = tooLarge;

        if (!images.HasSource || (!images.IsPage && (images.Folder is null || !Directory.Exists(images.Folder))))
        {
            return html;
        }

        return DocumentAssetReference().Replace(html, match =>
        {
            DocumentImage image = images.Find(match.Groups["path"].Value);

            if (image.Status != DocumentImageStatus.Found)
            {
                logger.LogDebug("Leaving {Reference} as-is; no readable picture behind it.", match.Value);
                return match.Value;
            }

            string? key = ReviewAssets.NormalizeKey(match.Groups["path"].Value);
            string mark = markAssets && key is not null
                ? $"data-mq-asset=\"{WebUtility.HtmlEncode(key)}\" "
                : string.Empty;

            if (image.Asset is { } asset)
            {
                if (asset.Bytes.LongLength > MaxEmbeddedImageBytes)
                {
                    tooLarge.Add($"{image.Reference} ({asset.Bytes.LongLength / (1024.0 * 1024.0):0.0} MB)");
                    return match.Value;
                }

                return $"{mark}{match.Groups["attr"].Value}=\"data:{asset.MediaType};base64,{Convert.ToBase64String(asset.Bytes)}\"";
            }

            string full = image.FilePath!;

            try
            {
                var info = new FileInfo(full);

                if (info.Length > MaxEmbeddedImageBytes)
                {
                    logger.LogInformation(
                        "{Path} is {Size:N0} bytes, too large to embed; left as a link.", full, info.Length);

                    tooLarge.Add(
                        $"{image.Reference} ({info.Length / (1024.0 * 1024.0):0.0} MB)");

                    return match.Value;
                }

                string data = Convert.ToBase64String(File.ReadAllBytes(full));

                return $"{mark}{match.Groups["attr"].Value}=\"data:{MediaTypeFor(full)};base64,{data}\"";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not embed {Path}.", full);
                return match.Value;
            }
        });
    }

    /// <summary>
    /// Rewrites images into data URIs from a Folio's own plan, rather than from the preview's
    /// virtual origin.
    ///
    /// <see cref="EmbedLocalImages"/> cannot do this job. It matches the marqora.document origin,
    /// which exists only for whichever document the preview is showing, and it refuses to leave
    /// that document's folder - so a Folio, whose whole point is gathering images from wherever
    /// they were, would lose every one it had just collected.
    ///
    /// The plan already knows the answer: it decided what each image would be called inside the
    /// Folio and where the bytes are now. This looks each reference up in that, which is why it
    /// needs no origin, no containment test and no folder at all.
    ///
    /// <b>No size ceiling here, unlike its neighbour, and deliberately.</b> The Folio's preflight
    /// has already shown the author the total and asked; leaving a picture out at that point
    /// would break a file they had just agreed to the size of, and break the round trip with it,
    /// since an image with no bytes in the page has nothing to unpack. What guards against an
    /// absurd total is the preflight steering to the zip, not this quietly dropping things.
    /// </summary>
    /// <param name="entryToSource">Entry name inside the Folio, to the file it was collected from.</param>
    /// <param name="unresolved">Entry names that were referenced but had no file behind them.</param>
    public string EmbedFolioAssets(
        string html,
        IReadOnlyDictionary<string, string> entryToSource,
        out IReadOnlyList<string> unresolved)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(entryToSource);

        List<string> missing = [];

        string result = MediaReference().Replace(html, match =>
        {
            string reference = match.Groups["path"].Value;

            // Already inline, or someone else's server. Neither is ours to touch.
            if (reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                || reference.Contains("://", StringComparison.Ordinal))
            {
                return match.Value;
            }

            // The written reference can be percent-encoded - a folder named after a document
            // with a space in it - while the plan holds the decoded path it resolved to.
            string entry = WebUtility.UrlDecode(reference).Replace('\\', '/');

            if (!entryToSource.TryGetValue(entry, out string? source))
            {
                missing.Add(entry);
                return match.Value;
            }

            try
            {
                string data = Convert.ToBase64String(File.ReadAllBytes(source));

                // The attribute rides alongside the bytes rather than in the payload, and is
                // what lets a Folio be taken apart again: it names where this picture belongs
                // without the file having to carry it twice.
                return $"data-mq-asset=\"{WebUtility.HtmlEncode(entry)}\" "
                    + $"{match.Groups["attr"].Value}=\"data:{MediaTypeFor(source)};base64,{data}\"";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not embed {Path} in the Folio.", source);
                missing.Add(entry);

                return match.Value;
            }
        });

        unresolved = missing;

        return result;
    }

    /// <summary>
    /// Substitutes the stylesheet's custom properties for their light-theme values.
    ///
    /// Every color in the app's stylesheet is a var(--mq-...) declared on :root and
    /// re-pointed for dark mode. That works in a whole page, but a clipboard fragment has no
    /// root element to carry the declarations, and Word and Outlook do not implement custom
    /// properties regardless. Folding the values in leaves plain CSS they understand, and
    /// taking them from the bare :root block — never the dark one — is what keeps a pasted
    /// document light even when the app is not.
    /// </summary>
    private static string FlattenCustomProperties(string css)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);

        // Anchored at column zero, which is the light :root and only the light one. The dark
        // overrides are written as :root[data-theme="dark"], and the print block indents.
        foreach (Match block in LightRootBlock().Matches(css))
        {
            foreach (Match declaration in CustomProperty().Matches(block.Groups["body"].Value))
            {
                values[declaration.Groups["name"].Value] = declaration.Groups["value"].Value.Trim();
            }
        }

        if (values.Count == 0)
        {
            return css;
        }

        // A value can itself be a var() reference, so this runs more than once. Three passes
        // is deeper than the stylesheet nests and cannot spin.
        for (int pass = 0; pass < 3; pass++)
        {
            string previous = css;

            css = VarReference().Replace(css, match => values.TryGetValue(match.Groups["name"].Value, out string? value)
                ? value
                : match.Groups["fallback"].Success
                    ? match.Groups["fallback"].Value.Trim()
                    : match.Value);

            if (css == previous)
            {
                break;
            }
        }

        return css;
    }

    private string ReadAsset(string relativePath)
    {
        string full = Path.Combine(paths.WebAssetsDirectory, relativePath);

        if (File.Exists(full))
        {
            return File.ReadAllText(full);
        }

        logger.LogWarning("Stylesheet {Path} is missing; the output will be missing its styling.", full);

        return string.Empty;
    }

    /// <summary>
    /// Inlines the KaTeX web fonts as data URIs.
    ///
    /// The stylesheet refers to them as fonts/KaTeX_Main-Regular.woff2 and similar, relative
    /// paths that resolve inside the app but nowhere else. Left alone, every equation would
    /// silently fall back to a serif face and look wrong. The woff and truetype sources are
    /// dropped at the same time: the restore script keeps only woff2, so those entries point
    /// at files that were never shipped.
    /// </summary>
    private string EmbedKatexFonts(string css)
    {
        if (css.Length == 0)
        {
            return css;
        }

        string fontFolder = Path.Combine(paths.WebAssetsDirectory, "vendor", "katex", "fonts");

        // Drop the sources whose files are not shipped, before embedding what is.
        css = UnshippedFontSource().Replace(css, string.Empty);

        return KatexFontReference().Replace(css, match =>
        {
            string file = match.Groups["file"].Value;
            string full = Path.Combine(fontFolder, file);

            if (!File.Exists(full))
            {
                logger.LogDebug("KaTeX font {File} is not present; leaving the reference alone.", file);
                return match.Value;
            }

            try
            {
                return $"url(data:font/woff2;base64,{Convert.ToBase64String(File.ReadAllBytes(full))})";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not embed KaTeX font {File}.", file);
                return match.Value;
            }
        });
    }

    private static string MediaTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".avif" => "image/avif",
        ".svg" => "image/svg+xml",
        _ => "application/octet-stream",
    };

    /// <summary>
    /// A whole <c>@font-face</c> rule. The stylesheet is minified and these carry no nested
    /// braces, so the first closing brace is the end of the block.
    /// </summary>
    [GeneratedRegex(@"@font-face\s*\{[^}]*\}", RegexOptions.IgnoreCase)]
    private static partial Regex FontFaceBlock();

    /// <summary>Matches a woff2 reference in the KaTeX stylesheet.</summary>
    [GeneratedRegex(@"url\(fonts/(?<file>[A-Za-z0-9_\-]+\.woff2)\)", RegexOptions.IgnoreCase)]
    private static partial Regex KatexFontReference();

    /// <summary>Matches the woff and truetype sources, which the restore script does not ship.</summary>
    [GeneratedRegex(
        @",\s*url\(fonts/[A-Za-z0-9_\-]+\.(?:woff|ttf)\)\s*format\(\x22[^\x22]+\x22\)",
        RegexOptions.IgnoreCase)]
    private static partial Regex UnshippedFontSource();

    /// <summary>
    /// Matches src or poster attributes pointing at the document virtual origin. Quotes are
    /// written as \x22 so the pattern itself contains none, which keeps it readable in a
    /// C# string without escaping games.
    /// </summary>
    [GeneratedRegex(
        @"(?<attr>src|poster)\s*=\s*\x22https://marqora\.document/(?<path>[^\x22]*)\x22",
        RegexOptions.IgnoreCase)]
    private static partial Regex DocumentAssetReference();

    /// <summary>
    /// Any src or poster attribute, whatever it points at. Unlike its neighbour above this is
    /// not anchored to an origin, because a Folio's references are plain relative paths; the
    /// deciding is done by the lookup rather than by the pattern.
    /// </summary>
    [GeneratedRegex(
        @"(?<attr>src|poster)\s*=\s*\x22(?<path>[^\x22]*)\x22",
        RegexOptions.IgnoreCase)]
    private static partial Regex MediaReference();

    /// <summary>The light :root block, and nothing indented or qualified.</summary>
    [GeneratedRegex(@"^:root[ \t]*\{(?<body>[^}]*)\}", RegexOptions.Multiline)]
    private static partial Regex LightRootBlock();

    /// <summary>", :root[data-theme="dark"]" just before a rule's opening brace.</summary>
    [GeneratedRegex(@",\s*:root\[data-theme=""dark""\](?=\s*\{)")]
    private static partial Regex DarkRootInSelectorList();

    /// <summary>A rule whose selector starts at the dark root, with its declarations (which hold no braces).</summary>
    [GeneratedRegex(@":root\[data-theme=""dark""\][^{}]*\{[^{}]*\}")]
    private static partial Regex DarkRootRule();

    [GeneratedRegex(@"@media[^{}]*\{\s*\}")]
    private static partial Regex EmptyMediaBlock();

    [GeneratedRegex(@"--(?<name>[A-Za-z0-9_\-]+)\s*:\s*(?<value>[^;]+);")]
    private static partial Regex CustomProperty();

    [GeneratedRegex(@"var\(\s*--(?<name>[A-Za-z0-9_\-]+)\s*(?:,(?<fallback>[^()]*))?\)")]
    private static partial Regex VarReference();

    /// <summary>
    /// Undoes the app's layout for a fragment that is about to be dropped into someone
    /// else's document, where it is content rather than a pane in a split view.
    /// </summary>
    private const string FragmentOverrides = """
        .mq-preview {
          max-width: none;
          margin: 0;
          padding: 0;
          height: auto;
          overflow: visible;
          font-size: 16px;
        }
        """;
}
