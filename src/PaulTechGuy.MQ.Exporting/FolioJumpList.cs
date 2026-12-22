// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text;
using PaulTechGuy.MQ.Folio;

namespace PaulTechGuy.MQ.Exporting;

/// <summary>
/// The button at the lower right of a Folio that brings up its list of documents from anywhere
/// in the page, so that reaching the ninth of twelve is not a scroll back to the top first.
///
/// It is the browser's own popover, opened by a <c>popovertarget</c> button, because a Folio
/// carries no script. That gives the panel the top layer, and closing on Escape or on a click
/// outside it, for nothing. Picking a document leaves it open: an anchor inside a popover does
/// not close it, and the ways of making it do so without script lean on where each browser puts
/// the focus. Staying open also lets a reader try several documents in a row.
///
/// A browser too old for popovers shows neither the button nor the panel, and still has the
/// contents list at the top of the page.
///
/// The markup and the stylesheet are one mechanism and have to agree about names, so they are
/// stated together here, as <see cref="DiagramViewer"/>'s are.
/// </summary>
public static class FolioJumpList
{
    private const string PanelId = "mq-folio-jump";

    /// <summary>The button and its panel, or nothing for a Folio of one document.</summary>
    /// <param name="titles">The documents' titles, in the order they appear in the page.</param>
    public static string Markup(IReadOnlyList<string> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);

        if (titles.Count < 2)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();

        builder.AppendLine(CultureInfo.InvariantCulture,
            $"<button type=\"button\" class=\"mq-folio-jump-button\" popovertarget=\"{PanelId}\" aria-label=\"Documents in this Folio\" title=\"Documents in this Folio\">");
        builder.AppendLine(Icon);
        builder.AppendLine("</button>");
        builder.AppendLine(CultureInfo.InvariantCulture,
            $"<nav popover id=\"{PanelId}\" class=\"mq-folio-jump\" aria-label=\"Documents in this Folio\">");
        builder.AppendLine("<ol>");

        for (int i = 0; i < titles.Count; i++)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"<li><a href=\"#{FolioLinks.Anchor(i)}\">{WebUtility.HtmlEncode(titles[i])}</a></li>");
        }

        builder.AppendLine("</ol>");
        builder.AppendLine("</nav>");

        return builder.ToString();
    }

    /// <summary>A page with a folded corner and lines of text.</summary>
    private const string Icon = """
        <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z"/><path d="M14 3v5h5M8.5 12.5h7M8.5 16.5h7"/></svg>
        """;

    /// <summary>
    /// The stylesheet. The button sits under a diagram opened by <see cref="DiagramViewer"/>,
    /// whose overlay starts at 901; the panel is in the browser's top layer and needs no number.
    /// </summary>
    public const string Css = """
        /* ------------------------------------------ the list of documents, from anywhere (no script) */

        .mq-folio-jump-button,
        .mq-folio-jump { display: none; }

        @supports selector(:popover-open) {
          .mq-folio-jump-button {
            position: fixed;
            right: 1.25rem;
            bottom: 1.25rem;
            z-index: 900;
            display: flex;
            align-items: center;
            justify-content: center;
            width: 44px;
            height: 44px;
            padding: 0;
            color: var(--mq-text);
            background: var(--mq-bg);
            border: 1px solid var(--mq-border-strong);
            border-radius: 50%;
            box-shadow: var(--mq-shadow);
            cursor: pointer;
            opacity: 0.55;
            transition: opacity 120ms;
          }

          .mq-folio-jump-button:hover,
          .mq-folio-jump-button:focus-visible,
          .mq-folio-jump-button:has(+ .mq-folio-jump:popover-open) { opacity: 1; }

          .mq-folio-jump-button:focus-visible {
            outline: 2px solid var(--mq-accent);
            outline-offset: 2px;
          }

          /* Every edge is named: a popover's own style centers it in the window. */
          .mq-folio-jump:popover-open {
            position: fixed;
            inset: auto 1.25rem calc(1.25rem + 44px + 0.5rem) auto;
            display: block;
            box-sizing: border-box;
            width: max-content;
            max-width: min(24rem, calc(100vw - 2.5rem));
            max-height: min(70vh, calc(100vh - 6rem));
            margin: 0;
            padding: 0.75rem 1.25rem 0.75rem 0.5rem;
            overflow-y: auto;
            overscroll-behavior: contain;
            font-size: 15px;
            color: var(--mq-text);
            background: var(--mq-bg);
            border: 1px solid var(--mq-border-strong);
            border-radius: 8px;
            box-shadow: var(--mq-shadow);
          }

          /* Room for a three-figure number, which hangs to the left of the text. */
          .mq-folio-jump ol { margin: 0; padding-left: 2.5rem; }

          .mq-folio-jump li { margin: 0.35rem 0; overflow-wrap: anywhere; }
        }

        @media print {
          .mq-folio-jump-button,
          .mq-folio-jump:popover-open { display: none; }
        }
        """;
}
