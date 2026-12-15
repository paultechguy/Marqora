// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.Exporting;

/// <summary>
/// The contents list an HTML export can open with: the headings <see cref="ContentsListing"/>
/// picks for Word and the PDF, each linked to its heading, under the same title.
///
/// Built here from the outline rather than in the webshell from the page. The outline already
/// knows each heading's level, its words, its number apart from its words, and its anchor,
/// which comes from the same Markdig pass that writes the heading's id. Building it in the
/// shell would mean a new field through the bridge and both render hosts, for a list this
/// side can already write.
///
/// The class names are the PDF's contents page's (<c>print.js</c>), so the two read as one
/// thing; nothing in the preview's stylesheet or the Folio uses them.
/// </summary>
public static class HtmlContents
{
    /// <summary>
    /// The list and where it goes, or null when nothing in the outline is listed or reachable.
    ///
    /// It goes just before the first heading it lists, so the title area stays above it: a
    /// document's H1 title, and whatever opening words come before the first section. When the
    /// H1 is listed itself - numbering from Heading 1 - that puts the list at the top. A heading
    /// inside a quote or a list is not a place to put it, so the first one that is not is used.
    /// </summary>
    /// <param name="renderedHtml">
    /// The page the list will sit in. An entry whose anchor is not in it is left out: in the
    /// app the page is whatever the preview is showing, and the outline is a fresh parse of the
    /// document's text, so a heading typed a moment before exporting can be in one and not yet
    /// the other. A dead link is worse than a missing line. The PDF's contents has the same
    /// guard, for the same reason.
    /// </param>
    public static PageContents? Markup(IEnumerable<OutlineHeading> outline, HeadingNumbering numbering, string renderedHtml)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(renderedHtml);

        int first = ContentsListing.Levels(numbering).First;

        OutlineHeading[] entries =
            [.. ContentsListing.Entries(outline, numbering).Where(heading => HasAnchor(renderedHtml, heading.Slug))];

        if (entries.Length == 0)
        {
            return null;
        }

        var html = new StringBuilder();

        html.Append(CultureInfo.InvariantCulture, $"<nav class=\"mq-contents\" aria-label=\"{WebUtility.HtmlEncode(ContentsListing.Title)}\">");
        html.Append(CultureInfo.InvariantCulture, $"<div class=\"mq-contents-title\">{WebUtility.HtmlEncode(ContentsListing.Title)}</div>");
        html.Append("<ol>");

        foreach (OutlineHeading heading in entries)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=\"mq-toc-{heading.Level - first + 1}\">");
            html.Append(CultureInfo.InvariantCulture, $"<a href=\"#{WebUtility.HtmlEncode(Uri.EscapeDataString(heading.Slug))}\">");
            html.Append(WebUtility.HtmlEncode(ContentsListing.Label(heading)));
            html.Append("</a></li>");
        }

        html.Append("</ol></nav>");

        return new PageContents(html.ToString(), [.. entries.Where(heading => !heading.IsNested).Select(heading => heading.Slug)]);
    }

    /// <summary>
    /// The page with the list in it: just before the first heading of
    /// <see cref="PageContents.BeforeAnchors"/> the page carries, or at the top when it carries none.
    /// </summary>
    public static string Place(string body, PageContents contents)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(contents);

        int at = contents.BeforeAnchors
            .Select(anchor => HeadingStart(body, anchor))
            .FirstOrDefault(start => start >= 0, -1);

        return at < 0
            ? contents.Markup + Environment.NewLine + body
            : string.Concat(body.AsSpan(0, at), contents.Markup, Environment.NewLine, body.AsSpan(at));
    }

    /// <summary>
    /// Where the heading carrying the id opens, or -1.
    ///
    /// Every element carrying the id is looked at, not only the first. A document converted from
    /// Word or Google Docs often puts a hand-written <c>&lt;a id="..."&gt;&lt;/a&gt;</c> just above
    /// a heading under the heading's own name, and taking that for the only match put the list at
    /// the top of the page instead of after the title.
    /// </summary>
    private static int HeadingStart(string body, string anchor)
    {
        string attribute = $"id=\"{AttributeValue(anchor)}\"";

        for (int id = body.IndexOf(attribute, StringComparison.Ordinal);
             id >= 0;
             id = body.IndexOf(attribute, id + attribute.Length, StringComparison.Ordinal))
        {
            int open = body.LastIndexOf('<', id);

            bool isHeading = open >= 0
                && open + 2 < body.Length
                && body[open + 1] is 'h' or 'H'
                && body[open + 2] is >= '1' and <= '6'
                && body.IndexOf('>', open, id - open) < 0;

            if (isHeading)
            {
                return open;
            }
        }

        return -1;
    }

    /// <summary>
    /// The list's look, written only when the list is.
    ///
    /// It sits inside <c>.mq-preview</c>, and the whole preview stylesheet comes with the page,
    /// so every list and link rule the body's own lists and links wear reaches it: the list
    /// indent, the item spacing, the marker color, the link's underline. Each is put back here
    /// on purpose rather than left to chance. The look is the PDF contents page's: the title in
    /// the first-level heading's color at a second-level heading's size, the entries in body
    /// text, no underline.
    ///
    /// Appended after the packaged styles, and kept out of <see cref="HtmlPageLayout.PageCss"/>,
    /// which the review page and the Folio share.
    /// </summary>
    public const string Css = """
        .mq-preview nav.mq-contents { margin: 1.5em 0 2em; }
        .mq-preview > nav.mq-contents:first-child { margin-top: 0; }
        .mq-preview .mq-contents-title {
          color: var(--mq-theme-heading-1);
          font-size: 1.55em;
          font-weight: 640;
          line-height: 1.28;
          margin: 0 0 0.6em;
        }
        .mq-preview .mq-contents ol { list-style: none; margin: 0; padding: 0; }
        .mq-preview .mq-contents li { margin: 0.3em 0; }
        .mq-preview .mq-contents li::marker { content: none; }
        .mq-preview .mq-contents li.mq-toc-2 { padding-left: 1.4em; }
        .mq-preview .mq-contents li.mq-toc-3 { padding-left: 2.8em; }
        .mq-preview .mq-contents a { color: inherit; border-bottom: 0; text-decoration: none; }
        .mq-preview .mq-contents a:hover { color: var(--mq-theme-link); }
        """;

    /// <summary>
    /// Whether the page carries the anchor, as <c>id="..."</c>.
    ///
    /// The value is escaped the way Markdig and a browser's serializer both write an attribute -
    /// the ampersand, the angle brackets and the quote, and nothing else. Not
    /// <see cref="WebUtility.HtmlEncode(string)"/>, which also turns an accented letter into a
    /// numeric reference and would miss every slug that has one.
    /// </summary>
    private static bool HasAnchor(string renderedHtml, string slug) =>
        renderedHtml.Contains($"id=\"{AttributeValue(slug)}\"", StringComparison.Ordinal);

    private static string AttributeValue(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}
