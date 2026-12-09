// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;

namespace PaulTechGuy.MQ.Domain;

/// <summary>One comment as the shared page's summary lists it.</summary>
/// <param name="Number">The comment's number on the page, the same one its note carries.</param>
/// <param name="Quote">The passage, or a diagram's type.</param>
/// <param name="Note">The comment as its author wrote it, markup and all; the summary shows it plain.</param>
/// <param name="Placed">
/// Whether the page has a note in its margin to link to. One it does not - a passage the preview
/// could not find - is listed with its whole note, because the summary is then the only place
/// in the page it can be read.
/// </param>
public sealed record ReviewSummaryEntry(int Number, ReviewCommentType Type, string Quote, string Note, bool IsDiagram, bool Placed);

/// <summary>
/// The parts of a shared review page that are about comment types: their colors, the filter
/// chips at the top, the line a filtered print carries, and the summary of every comment by type.
///
/// None of it runs. The filter is a checkbox per type and a rule per type that hides what that
/// type's box no longer shows, through <c>:has()</c> - as the page's hover pairing already
/// works - so it reads the same from an email attachment, in a locked-down browser, and in five
/// years. A browser without <c>:has()</c> shows every comment and ignores the boxes; nothing is
/// lost. docs/ReviewCommentTypes-Plan.md, D7 and D8, has the design.
/// </summary>
public static partial class ReviewPage
{
    /// <summary>How much of a passage the summary quotes before cutting it.</summary>
    public const int SummaryQuoteLength = 80;

    /// <summary>How much of a placed comment's note the summary shows; its note in the margin has the rest.</summary>
    public const int SummaryNoteLength = 120;

    /// <summary>
    /// The type colors and the styles of everything that shows a type. Always written, a page that
    /// is all Info included: its numbers and rules take Info's gray.
    ///
    /// A type color is never put directly on a teal wash, which reaches 40% while a comment is lit:
    /// the reference sits on a white plate, the dot of a diagram's badge is ringed in white (that
    /// rule comes from app.css, which every page carries), and the notes' washes are light enough
    /// that every shade passes on them. ReviewCommentColorsTests holds all of it.
    /// </summary>
    /// <param name="measurePixels">The export's text measure, or 0 for none - the filter and the summary line up with the stamp.</param>
    public static string TypeCss(int measurePixels)
    {
        string width = measurePixels > 0
            ? string.Create(CultureInfo.InvariantCulture, $"max-width: calc({measurePixels}px + var(--mq-note-width) + var(--mq-note-gap));")
            : "max-width: none;";

        var css = new StringBuilder();

        css.Append(".mq-review {\n");

        foreach (ReviewCommentType type in ReviewCommentTypes.All)
        {
            css.Append(CultureInfo.InvariantCulture, $"  --mq-comment-{ReviewCommentTypes.Token(type)}: {ReviewCommentTypes.LightHex(type)};\n");
        }

        css.Append("}\n\n");

        css.Append(CultureInfo.InvariantCulture, $$"""
            .mq-review a.mq-comment-ref {
              padding: 0 1px;
              border-radius: 2px;
              background: #ffffff;
              color: var(--mq-comment-color, var(--mq-review-accent));
            }

            .mq-review .mq-diagram-refs a.mq-comment-ref {
              padding: 0;
              background: none;
              color: var(--mq-review-accent);
            }

            .mq-review .mq-type-label {
              display: inline-block;
              margin-right: 0.35rem;
              padding: 0 0.45rem;
              border: 1px solid var(--mq-review-accent);
              border-radius: 999px;
              font-size: 0.6875rem;
              font-weight: 600;
              line-height: 1.45;
              color: var(--mq-text, #1f2328);
              vertical-align: 1px;
            }

            .mq-review-filter,
            .mq-review-summary {
              {{width}}
              margin: 0 auto 0.75rem;
              font-size: 0.875rem;
              color: var(--mq-text, #1f2328);
            }

            .mq-review-filter {
              display: flex;
              flex-wrap: wrap;
              align-items: center;
              gap: 0.4rem;
            }

            .mq-review-filter .mq-filter-lead { margin-right: 0.25rem; color: var(--mq-text-secondary, #656d76); }

            /* Hidden from sight, never from the keyboard: Tab reaches it and Space toggles it. */
            .mq-review .mq-filter-box {
              position: absolute;
              width: 1px;
              height: 1px;
              margin: -1px;
              padding: 0;
              border: 0;
              overflow: hidden;
              clip-path: inset(50%);
              white-space: nowrap;
            }

            .mq-review .mq-filter-chip {
              display: inline-flex;
              align-items: center;
              gap: 0.4rem;
              min-height: 2rem;
              padding: 0 0.75rem;
              border: 1px solid var(--mq-review-accent);
              border-radius: 999px;
              cursor: pointer;
              user-select: none;
            }

            .mq-review .mq-filter-chip .mq-filter-count { font-variant-numeric: tabular-nums; color: var(--mq-text-secondary, #656d76); }
            .mq-review .mq-filter-box:focus-visible + .mq-filter-chip { outline: 2px solid var(--mq-review-accent); outline-offset: 2px; }

            /* Off: struck through and faded, so its state is not told by color alone. */
            .mq-review .mq-filter-box:not(:checked) + .mq-filter-chip {
              background: #ffffff;
              text-decoration: line-through;
              opacity: 0.65;
            }

            .mq-review-summary > summary { cursor: pointer; font-weight: 600; }
            .mq-review-summary .mq-summary-heading { margin: 0.75rem 0 0.25rem; font-weight: 700; }
            .mq-review-summary .mq-summary-list { margin: 0; padding: 0; list-style: none; }
            .mq-review-summary .mq-summary-item { margin: 0.2rem 0; line-height: 1.45; }
            .mq-review-summary .mq-summary-number { display: inline-block; min-width: 1.75rem; font-weight: 700; }

            /* A placed comment's whole line is its link, read as text until the pointer is on it. */
            .mq-review-summary a.mq-summary-link {
              display: block;
              margin: 0 -0.4rem;
              padding: 0.15rem 0.4rem;
              border-radius: 4px;
              color: inherit;
              text-decoration: none;
            }

            .mq-review-summary a.mq-summary-link:hover { background: var(--mq-review-note-hot); }
            .mq-review-summary a.mq-summary-link:focus-visible { outline: 2px solid var(--mq-review-accent); outline-offset: 1px; }
            .mq-review-summary a.mq-summary-link .mq-summary-number { color: var(--mq-review-accent); }
            .mq-review-summary .mq-summary-missing { color: var(--mq-text-secondary, #656d76); font-style: italic; }

            .mq-review-print-notice { display: none; }

            @media print {
              .mq-review-filter { display: none; }
              .mq-review-print-notice { font-size: 0.875rem; }
              .mq-review-print-notice > span { display: none; margin-left: 0.35rem; }
              .mq-review:has(.mq-review-filter > .mq-filter-box:not(:checked)) .mq-review-print-notice { display: block; }
            }

            """);

        foreach (ReviewCommentType type in ReviewCommentTypes.All)
        {
            string token = ReviewCommentTypes.Token(type);
            string color = ReviewCommentTypes.LightHex(type);
            string wash = ReviewCommentTypes.PillWash(type);

            css.Append(CultureInfo.InvariantCulture, $".mq-review .mq-sidenote[data-type=\"{token}\"] {{ border-left-color: {color}; }}\n");
            css.Append(CultureInfo.InvariantCulture, $".mq-review .mq-sidenote[data-type=\"{token}\"] .mq-sidenote-number {{ color: {color}; }}\n");
            css.Append(CultureInfo.InvariantCulture, $".mq-review .mq-sidenote[data-type=\"{token}\"] .mq-type-label, .mq-review .mq-filter-chip[data-type=\"{token}\"] {{ border-color: {color}; background: {wash}; }}\n");
            css.Append(CultureInfo.InvariantCulture, $".mq-review-summary .mq-summary-group[data-type=\"{token}\"] .mq-summary-heading {{ color: {color}; }}\n");
        }

        return css.ToString();
    }

    /// <summary>The types present on a page, most urgent first, each with its count.</summary>
    public static IReadOnlyList<(ReviewCommentType Type, int Count)> TypeCounts(IEnumerable<ReviewCommentType> types)
    {
        ArgumentNullException.ThrowIfNull(types);

        var counts = types.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());

        return [.. ReviewCommentTypes.MostUrgentFirst.Where(counts.ContainsKey).Select(t => (t, counts[t]))];
    }

    /// <summary>
    /// The checkbox chips under the stamp, one per type present, most urgent first, all ticked.
    /// Empty when fewer than two types are present: there is nothing to filter.
    ///
    /// <c>autocomplete="off"</c> because a browser that restores form state on reload would
    /// otherwise reopen the page quietly filtered.
    /// </summary>
    public static string FilterBar(IEnumerable<ReviewCommentType> types)
    {
        IReadOnlyList<(ReviewCommentType Type, int Count)> counts = TypeCounts(types);

        if (counts.Count < 2)
        {
            return string.Empty;
        }

        var html = new StringBuilder("<nav class=\"mq-review-filter\" aria-label=\"Show comments by type\"><span class=\"mq-filter-lead\">Show:</span>");

        foreach ((ReviewCommentType type, int count) in counts)
        {
            string token = ReviewCommentTypes.Token(type);

            html.Append(CultureInfo.InvariantCulture, $"<input type=\"checkbox\" id=\"mq-show-{token}\" class=\"mq-filter-box\" checked autocomplete=\"off\" />");
            html.Append(CultureInfo.InvariantCulture, $"<label for=\"mq-show-{token}\" class=\"mq-filter-chip\" data-type=\"{token}\">{ReviewCommentTypes.Label(type)} <span class=\"mq-filter-count\">{count}</span></label>");
        }

        return html.Append("</nav>").ToString();
    }

    /// <summary>
    /// The rules that make the chips work: for each type present, what its box hides while it is
    /// unticked - the notes, the summary's group, the references and a diagram's badges, and the
    /// highlight's wash. Empty when the bar is.
    ///
    /// The ids are reached through the bar (<c>.mq-review-filter &gt; #id</c>), so an element in
    /// the document's own raw HTML that happens to carry the same id, and is never checked, cannot
    /// hide a type for good. Written after <see cref="HoverCss"/>: its <c>:target</c> rule would
    /// otherwise light a filtered highlight back up.
    /// </summary>
    public static string FilterCss(IEnumerable<ReviewCommentType> types)
    {
        IReadOnlyList<(ReviewCommentType Type, int Count)> counts = TypeCounts(types);

        if (counts.Count < 2)
        {
            return string.Empty;
        }

        var css = new StringBuilder();

        foreach ((ReviewCommentType type, _) in counts)
        {
            string token = ReviewCommentTypes.Token(type);
            string off = $".mq-review:has(.mq-review-filter > #mq-show-{token}:not(:checked))";

            css.Append(CultureInfo.InvariantCulture, $"{off} :is(.mq-sidenote[data-type=\"{token}\"], .mq-summary-group[data-type=\"{token}\"], .mq-comment-ref[data-type=\"{token}\"], .mq-diagram-refs mark.mq-comment[data-type=\"{token}\"]) {{ display: none; }}\n");
            css.Append(CultureInfo.InvariantCulture, $"{off} .mq-preview mark.mq-comment[data-type=\"{token}\"] {{ background: none; border-bottom: none; }}\n");
            css.Append(CultureInfo.InvariantCulture, $"@media print {{ {off} .mq-review-print-notice > span[data-type=\"{token}\"] {{ display: inline; }} }}\n");
        }

        return css.ToString();
    }

    /// <summary>
    /// The line a filtered page prints in place of the chips: "Not printed: Info Suggestion",
    /// naming only the types whose boxes are unticked. Shown only on paper, and only when
    /// something is left out, so paper that leaves comments out says so. Empty when the bar is.
    /// </summary>
    public static string PrintNotice(IEnumerable<ReviewCommentType> types)
    {
        IReadOnlyList<(ReviewCommentType Type, int Count)> counts = TypeCounts(types);

        if (counts.Count < 2)
        {
            return string.Empty;
        }

        var html = new StringBuilder("<p class=\"mq-review-print-notice\">Comments not printed:");

        foreach ((ReviewCommentType type, _) in counts)
        {
            html.Append(CultureInfo.InvariantCulture, $"<span data-type=\"{ReviewCommentTypes.Token(type)}\">{ReviewCommentTypes.Label(type)}</span>");
        }

        return html.Append("</p>").ToString();
    }

    /// <summary>
    /// Every comment, grouped by type with the most urgent first and in reading order within a
    /// group, in a <c>&lt;details&gt;</c> that is closed, so a page with fifty comments still opens
    /// on the document. Each placed comment links to its note. Empty with no comments.
    ///
    /// Shown even when every comment is one type: it is the one place in the page that carries a
    /// comment the margin could not.
    /// </summary>
    public static string Summary(IReadOnlyList<ReviewSummaryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return string.Empty;
        }

        var html = new StringBuilder("<details class=\"mq-review-summary\"><summary>All comments, by type</summary>");

        foreach (ReviewCommentType type in ReviewCommentTypes.MostUrgentFirst)
        {
            List<ReviewSummaryEntry> group = [.. entries.Where(e => e.Type == type).OrderBy(e => e.Number)];

            if (group.Count == 0)
            {
                continue;
            }

            string token = ReviewCommentTypes.Token(type);

            html.Append(CultureInfo.InvariantCulture, $"<div class=\"mq-summary-group\" data-type=\"{token}\">");
            html.Append(CultureInfo.InvariantCulture, $"<p class=\"mq-summary-heading\">{ReviewCommentTypes.Label(type)} ({group.Count})</p>");
            html.Append("<ul class=\"mq-summary-list\">");

            foreach (ReviewSummaryEntry entry in group)
            {
                string number = entry.Number.ToString(CultureInfo.InvariantCulture);
                string quote = entry.IsDiagram
                    ? "Diagram (" + Flat(entry.Quote) + ")"
                    : Cut(Flat(entry.Quote), SummaryQuoteLength);
                string note = PlainNote(entry.Note);

                html.Append("<li class=\"mq-summary-item\">");

                if (entry.Placed)
                {
                    // The whole line is the link, not only its number: it is a target the size
                    // of what is being read, and on a phone the number alone is too small to hit.
                    html.Append(CultureInfo.InvariantCulture, $"<a class=\"mq-summary-link\" href=\"#mq-note-{number}\">");
                    html.Append(CultureInfo.InvariantCulture, $"<span class=\"mq-summary-number\">{number}</span> ");
                    html.Append("<q>").Append(WebUtility.HtmlEncode(quote)).Append("</q> - ");
                    html.Append(WebUtility.HtmlEncode(Cut(note, SummaryNoteLength)));
                    html.Append("</a>");
                }
                else
                {
                    html.Append(CultureInfo.InvariantCulture, $"<span class=\"mq-summary-number\">{number}</span> ");
                    html.Append("<q>").Append(WebUtility.HtmlEncode(quote)).Append("</q> ");
                    html.Append("<span class=\"mq-summary-missing\">(not on the page)</span> - ");
                    html.Append(WebUtility.HtmlEncode(note));
                }

                html.Append("</li>");
            }

            html.Append("</ul></div>");
        }

        return html.Append("</details>").ToString();
    }

    /// <summary>A note as plain words on one line: its five styles' markers gone, its line breaks spaces.</summary>
    private static string PlainNote(string note) =>
        Flat(string.Concat(CommentMarkup.Parse(note).Select(span => span.Text)));

    private static string Flat(string text) =>
        string.Join(' ', text.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The text cut to at most <paramref name="length"/> text elements, with an ellipsis, never
    /// splitting an emoji or an accented letter.
    /// </summary>
    private static string Cut(string text, int length)
    {
        var info = new StringInfo(text);

        return info.LengthInTextElements <= length
            ? text
            : info.SubstringByTextElements(0, length).TrimEnd() + "…";
    }
}
