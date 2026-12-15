// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Footnotes;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MarkdigDocument = Markdig.Syntax.MarkdownDocument;

namespace PaulTechGuy.MQ.Rendering;

/// <summary>Where Go to Reference goes: zero-based, in the text it was asked about.</summary>
/// <param name="Length">What to mark there; zero marks the whole line, as for a heading.</param>
public sealed record ReferenceTarget(int Line, int Column, int Length);

/// <summary>
/// The answer to Go to Reference: a place to go, or what to say instead. <see cref="Index"/> is
/// the answer gone to among <see cref="Count"/>, for asking again to step through them.
/// </summary>
public sealed record ReferenceAnswer(ReferenceTarget? Target, int Index, int Count, string Message)
{
    public static ReferenceAnswer Say(string message) => new(null, 0, 0, message);
}

/// <summary>
/// Go to Reference: from what the caret is on to what it refers to, and back.
///
/// Every element a markdown document can navigate within itself, both ways:
///
/// <list type="bullet">
/// <item>a footnote reference <c>[^id]</c> and its definition;</item>
/// <item>a reference-style link or image - full, collapsed or shortcut - and its definition;</item>
/// <item>a link to an anchor in this document, <c>[text](#x)</c> or <c>&lt;a href="#x"&gt;</c>,
/// and what <c>x</c> names: a heading by its slug or explicit <c>{#x}</c>, a block with a generic
/// attribute id, or a raw HTML <c>id</c> or <c>&lt;a name&gt;</c>;</item>
/// <item>a link to this same file by its path, with or without a fragment;</item>
/// <item>an abbreviation in use and its <c>*[ABBR]:</c> definition.</item>
/// </list>
///
/// From a use the answer is its one definition or target. From a definition or target the
/// answers are its uses, in document order, and <c>index</c> picks one, wrapping. The innermost
/// element under the caret wins, so a link inside a heading resolves the link.
///
/// Read from the same parse the preview is drawn from (<see cref="MarqoraMarkdownPipeline"/>), so
/// an anchor resolves here exactly when clicking it in the preview would, and a code span or a
/// fence is never mistaken for a link. Positions come from Markdig's source spans, which are
/// offsets into the text as given.
/// </summary>
public static partial class ReferenceResolver
{
    private static readonly MarkdownPipeline Pipeline = MarqoraMarkdownPipeline.CreateBuilder().Build();

    public const string NothingHere = "Nothing to go to here";
    public const string NothingLinksHere = "Nothing in this document links here";
    public const string NothingUsesThis = "Nothing in this document uses this";
    public const string FootnoteHasNoDefinition = "This footnote has no definition";
    public const string LinkHasNoDefinition = "This link has no definition";
    public const string OnlyUse = "This is the only use";

    /// <summary>Link checking's own wording for the same fault, so the two never disagree.</summary>
    public static string NothingNamed(string anchor) => $"Nothing in this document is named \"#{anchor}\".";

    /// <param name="markdown">The live text.</param>
    /// <param name="line">The caret's line, zero-based.</param>
    /// <param name="column">The caret's column, zero-based, in UTF-16 code units as the editor counts.</param>
    /// <param name="documentPath">Where the document is saved, for links to it by its own path; null when untitled.</param>
    /// <param name="index">Which answer to go to when there are several; taken modulo their count.</param>
    public static ReferenceAnswer Resolve(string markdown, int line, int column, string? documentPath, int index = 0)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        int[] lineStarts = LineStarts(markdown);
        int caret = OffsetOf(lineStarts, markdown.Length, line, column);

        MarkdigDocument document = Markdig.Markdown.Parse(markdown, Pipeline);
        SiteMap map = Read(document, markdown, documentPath);

        Site? site = map.Sites
            .Where(s => s.Start <= caret && caret <= s.End)
            .OrderBy(s => s.End - s.Start)
            .FirstOrDefault();

        if (site is null)
        {
            return ReferenceAnswer.Say(UnresolvedAt(markdown, lineStarts, caret, map) ?? NothingHere);
        }

        return site.Role switch
        {
            Role.Use => Forward(site, map, markdown, lineStarts),
            _ => Back(site, map, markdown, lineStarts, index),
        };
    }

    /// <summary>
    /// Go to Next Use (Shift+F12): the uses of what the caret is on, one at a time. On a use, the
    /// next use after it, wrapping; on a definition or a target, the first. With
    /// <paramref name="afterLine"/> given, the first use after that place instead, wrapping: how a
    /// split source steps its other half while the caret stays where it was. <see cref="ReferenceAnswer.Index"/>
    /// is the use gone to among <see cref="ReferenceAnswer.Count"/>.
    /// </summary>
    /// <param name="afterLine">Zero-based; negative for none.</param>
    public static ReferenceAnswer NextUse(
        string markdown, int line, int column, string? documentPath, int afterLine = -1, int afterColumn = 0)
    {
        ArgumentNullException.ThrowIfNull(markdown);

        int[] lineStarts = LineStarts(markdown);
        int caret = OffsetOf(lineStarts, markdown.Length, line, column);

        MarkdigDocument document = Markdig.Markdown.Parse(markdown, Pipeline);
        SiteMap map = Read(document, markdown, documentPath);

        Site? site = map.Sites
            .Where(s => s.Start <= caret && caret <= s.End)
            .OrderBy(s => s.End - s.Start)
            .FirstOrDefault();

        if (site is null)
        {
            return ReferenceAnswer.Say(UnresolvedAt(markdown, lineStarts, caret, map) ?? NothingHere);
        }

        List<Site> uses = UsesOf(site, map);

        if (uses.Count == 0)
        {
            return ReferenceAnswer.Say(site.Kind == Kind.Anchor ? NothingLinksHere : NothingUsesThis);
        }

        int at;

        if (afterLine >= 0)
        {
            int after = OffsetOf(lineStarts, markdown.Length, afterLine, afterColumn);
            at = uses.FindIndex(u => u.Goes.Offset > after);
        }
        else if (site.Role == Role.Use)
        {
            if (uses.Count == 1)
            {
                return ReferenceAnswer.Say(OnlyUse);
            }

            at = uses.FindIndex(u => u.Start > site.Start);
        }
        else
        {
            at = 0;
        }

        if (at < 0)
        {
            at = 0;
        }

        return Found(uses[at].Goes, at, uses.Count, markdown, lineStarts);
    }

    /// <summary>
    /// Every use of what a site is about, in document order. For a use of an anchor, the uses of
    /// the target it reaches, so a link written in another case steps with the rest.
    /// </summary>
    private static List<Site> UsesOf(Site site, SiteMap map)
    {
        List<Site> uses;

        if (site.Kind == Kind.Anchor)
        {
            string key = site.Key;

            if (site.Role == Role.Use)
            {
                Site? target = map.Sites.FirstOrDefault(s => s.Kind == Kind.Anchor && s.Role == Role.Target
                        && string.Equals(s.Key, key, StringComparison.Ordinal))
                    ?? map.Sites.FirstOrDefault(s => s.Kind == Kind.Anchor && s.Role == Role.Target
                        && string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

                key = target?.Key ?? key;
            }

            uses = key.Length == 0 ? [] : AnchorUses(map, key);
        }
        else
        {
            uses = [.. map.Sites.Where(s => s.Kind == site.Kind && s.Role == Role.Use && s.Key == site.Key)];
        }

        uses.Sort((a, b) => a.Start.CompareTo(b.Start));
        return uses;
    }

    // --------------------------------------------------------------- answers

    private static ReferenceAnswer Forward(Site site, SiteMap map, string markdown, int[] lineStarts)
    {
        if (site.Kind == Kind.Anchor)
        {
            // A link to this file with no fragment: the top of the document.
            if (site.Key.Length == 0)
            {
                return Found(new Spot(0, 0), 0, 1, markdown, lineStarts);
            }

            Spot? target = FindAnchor(map, site.Key);

            return target is { } spot
                ? Found(spot, 0, 1, markdown, lineStarts)
                : ReferenceAnswer.Say(NothingNamed(site.Key));
        }

        Site? definition = map.Sites.FirstOrDefault(s =>
            s.Kind == site.Kind && s.Role == Role.Definition && s.Key == site.Key);

        return definition is null
            ? ReferenceAnswer.Say(site.Kind == Kind.Footnote ? FootnoteHasNoDefinition : LinkHasNoDefinition)
            : Found(definition.Goes, 0, 1, markdown, lineStarts);
    }

    private static ReferenceAnswer Back(Site site, SiteMap map, string markdown, int[] lineStarts, int index)
    {
        List<Site> uses = site.Kind == Kind.Anchor
            ? AnchorUses(map, site.Key)
            : [.. map.Sites.Where(s => s.Kind == site.Kind && s.Role == Role.Use && s.Key == site.Key)];

        if (uses.Count == 0)
        {
            return ReferenceAnswer.Say(site.Kind == Kind.Anchor ? NothingLinksHere : NothingUsesThis);
        }

        uses.Sort((a, b) => a.Start.CompareTo(b.Start));

        int at = ((index % uses.Count) + uses.Count) % uses.Count;
        return Found(uses[at].Goes, at, uses.Count, markdown, lineStarts);
    }

    /// <summary>What an anchor names: an exact match first, then one in another case, as link checking judges it.</summary>
    private static Spot? FindAnchor(SiteMap map, string key)
    {
        Site? exact = map.Sites.FirstOrDefault(s => s.Kind == Kind.Anchor && s.Role == Role.Target
            && string.Equals(s.Key, key, StringComparison.Ordinal));

        Site? loose = exact ?? map.Sites.FirstOrDefault(s => s.Kind == Kind.Anchor && s.Role == Role.Target
            && string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

        return loose?.Goes;
    }

    /// <summary>
    /// The links that reach one target: those naming it exactly, and those naming it in another
    /// case when no target has that exact name - the same rule <see cref="FindAnchor"/> follows.
    /// </summary>
    private static List<Site> AnchorUses(SiteMap map, string key) =>
    [
        .. map.Sites.Where(s => s.Kind == Kind.Anchor && s.Role == Role.Use && s.Key.Length > 0
            && (string.Equals(s.Key, key, StringComparison.Ordinal)
                || (string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase)
                    && !map.Sites.Any(t => t.Kind == Kind.Anchor && t.Role == Role.Target
                        && string.Equals(t.Key, s.Key, StringComparison.Ordinal))))),
    ];

    private static ReferenceAnswer Found(Spot spot, int index, int count, string markdown, int[] lineStarts)
    {
        int offset = Math.Clamp(spot.Offset, 0, markdown.Length);
        int line = LineOf(lineStarts, offset);

        return new ReferenceAnswer(
            new ReferenceTarget(line, offset - lineStarts[line], Math.Max(0, spot.Length)),
            index,
            count,
            string.Empty);
    }

    /*
      Nothing parsed under the caret, but something that looks like a reference is: a footnote
      reference or a full or collapsed reference link with no definition, which Markdig leaves as
      plain text. Said, rather than "nothing here", because the author has written a reference and
      the reason it goes nowhere is the useful part. Never inside code, where brackets are text.
    */
    private static string? UnresolvedAt(string markdown, int[] lineStarts, int caret, SiteMap map)
    {
        if (map.Code.Any(c => c.Start <= caret && caret <= c.End))
        {
            return null;
        }

        int line = LineOf(lineStarts, Math.Min(caret, markdown.Length));
        int start = lineStarts[line];
        int end = line + 1 < lineStarts.Length ? lineStarts[line + 1] : markdown.Length;
        string text = markdown[start..end];
        int at = caret - start;

        // A footnote definition nothing refers to: Markdig drops it from the document, so it
        // is found here by its shape, at the start of its line.
        Match unused = UnusedFootnoteDefinition().Match(text);

        if (unused.Success && at <= unused.Index + unused.Length)
        {
            return NothingUsesThis;
        }

        foreach (Match match in UnresolvedFootnote().Matches(text))
        {
            if (match.Index <= at && at <= match.Index + match.Length)
            {
                return FootnoteHasNoDefinition;
            }
        }

        foreach (Match match in UnresolvedReference().Matches(text))
        {
            if (match.Index <= at && at <= match.Index + match.Length)
            {
                return LinkHasNoDefinition;
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- reading

    private enum Kind
    {
        Footnote,
        Reference,
        Anchor,
        Abbreviation,
    }

    private enum Role
    {
        /// <summary>Points somewhere: a footnote reference, a reference link, a link to an anchor.</summary>
        Use,

        /// <summary>Defines a key that uses name: a footnote, a link reference, an abbreviation.</summary>
        Definition,

        /// <summary>Is named by anchor links: a heading, a block's id, a raw HTML anchor.</summary>
        Target,
    }

    /// <summary>A place to go: an offset into the text and how much of it to mark.</summary>
    private readonly record struct Spot(int Offset, int Length);

    /// <summary>
    /// One navigable thing: where it sits (Start to End, inclusive of the caret just after it),
    /// what it is and its key, and where going to it lands.
    /// </summary>
    private sealed record Site(Kind Kind, Role Role, string Key, int Start, int End, Spot Goes);

    private sealed class SiteMap
    {
        public List<Site> Sites { get; } = [];

        /// <summary>Code spans and code blocks, where nothing is a reference.</summary>
        public List<(int Start, int End)> Code { get; } = [];
    }

    private static SiteMap Read(MarkdigDocument document, string markdown, string? documentPath)
    {
        SiteMap map = new();

        foreach (MarkdownObject node in document.Descendants())
        {
            switch (node)
            {
                case CodeInline or CodeBlock:
                    map.Code.Add((node.Span.Start, node.Span.End + 1));
                    break;
            }

            switch (node)
            {
                case FootnoteLink { IsBackLink: false } link when link.Footnote is { } footnote:
                    AddUse(map, Kind.Footnote, KeyOf(footnote), link.Span);
                    break;

                case Footnote footnote:
                {
                    // The block's own span starts at its text, after "[^label]:". The label's
                    // span covers "^label", so the bracket is one before it.
                    int start = footnote.LabelSpan.IsEmpty
                        ? footnote.Span.Start
                        : Math.Max(0, footnote.LabelSpan.Start - 1);

                    map.Sites.Add(new Site(Kind.Footnote, Role.Definition, KeyOf(footnote),
                        start, LineEnd(markdown, start), new Spot(start, LabelWidth(footnote.LabelSpan))));
                    break;
                }

                case LinkInline link:
                    ReadLink(map, link, documentPath);
                    break;

                // Markdig also files each footnote as a link reference definition, under its
                // "^label". The footnote itself is read above; this copy is not a link's.
                case FootnoteLinkReferenceDefinition:
                    break;

                case LinkReferenceDefinition definition:
                    ReadDefinition(map, definition, markdown, documentPath);
                    break;

                case AbbreviationInline { Abbreviation: { } abbreviation } inline:
                    AddUse(map, Kind.Abbreviation, abbreviation.Label ?? string.Empty, inline.Span);
                    break;

                case HeadingBlock heading:
                    AddTarget(map, heading.TryGetAttributes()?.Id, heading.Span.Start,
                        heading.Span.End, new Spot(heading.Span.Start, 0));
                    break;

                case HtmlInline html:
                    ReadHtml(map, html.Tag, html.Span.Start, documentPath);
                    break;

                case HtmlBlock html:
                    for (int i = 0; i < html.Lines.Count; i++)
                    {
                        var slice = html.Lines.Lines[i].Slice;
                        ReadHtml(map, slice.ToString(), slice.Start, documentPath);
                    }

                    break;
            }

            // A generic attribute id on anything but a heading, which has its own case above:
            // ::: {#x}, a fence, a table, an image, a paragraph. The thing itself is the target,
            // and only its first line answers to the caret, so the inside of a long block is not
            // all one big link target.
            if (node is not HeadingBlock && node.TryGetAttributes()?.Id is { Length: > 0 } id)
            {
                int start = node.Span.Start;
                AddTarget(map, id, start, LineEnd(markdown, start), new Spot(start, 0));
            }
        }

        // Abbreviation definitions are kept in the document's data rather than in the tree.
        if (document.HasAbbreviations())
        {
            foreach (Abbreviation abbreviation in (IEnumerable<Abbreviation>?)document.GetAbbreviations()?.Values ?? [])
            {
                int start = abbreviation.Span.Start;
                map.Sites.Add(new Site(Kind.Abbreviation, Role.Definition, abbreviation.Label ?? string.Empty,
                    start, LineEnd(markdown, start), new Spot(start, 0)));
            }
        }

        return map;
    }

    private static void ReadLink(SiteMap map, LinkInline link, string? documentPath)
    {
        if (link.Reference is { } reference)
        {
            AddUse(map, Kind.Reference, KeyOf(reference), link.Span);
            return;
        }

        if (link.IsAutoLink || AnchorOf(link.Url, documentPath) is not { } anchor)
        {
            return;
        }

        AddUse(map, Kind.Anchor, anchor, link.Span);
    }

    private static void ReadDefinition(SiteMap map, LinkReferenceDefinition definition, string markdown, string? documentPath)
    {
        int start = definition.Span.Start;
        int end = LineEnd(markdown, start);

        // The label answers back to the definition's uses. A definition whose address is an
        // anchor in this document is a use as well, by its address: the address is the smaller
        // site, so the caret on it goes forward and the caret on the label goes back.
        map.Sites.Add(new Site(Kind.Reference, Role.Definition, KeyOf(definition),
            start, end, new Spot(start, LabelWidth(definition.LabelSpan))));

        if (AnchorOf(definition.Url, documentPath) is { } anchor && !definition.UrlSpan.IsEmpty)
        {
            map.Sites.Add(new Site(Kind.Anchor, Role.Use, anchor,
                definition.UrlSpan.Start, definition.UrlSpan.End + 1,
                new Spot(definition.UrlSpan.Start, definition.UrlSpan.Length)));
        }
    }

    /// <summary>Raw HTML: ids and names as targets, and same-document hrefs as uses.</summary>
    private static void ReadHtml(SiteMap map, string? html, int offset, string? documentPath)
    {
        if (string.IsNullOrEmpty(html))
        {
            return;
        }

        foreach (Match tag in HtmlTag().Matches(html))
        {
            Group attributes = tag.Groups["attributes"];
            bool isAnchor = tag.Groups["tag"].Value.Equals("a", StringComparison.OrdinalIgnoreCase);

            foreach (Match attribute in HtmlAttribute().Matches(attributes.Value))
            {
                string key = attribute.Groups["key"].Value;
                Group value = attribute.Groups["value"];
                int at = offset + attributes.Index + attribute.Index;
                int length = attribute.Length;

                if (key.Equals("href", StringComparison.OrdinalIgnoreCase))
                {
                    if (isAnchor && AnchorOf(value.Value, documentPath) is { } anchor)
                    {
                        map.Sites.Add(new Site(Kind.Anchor, Role.Use, anchor,
                            offset + tag.Index, offset + tag.Index + tag.Length, new Spot(at, length)));
                    }

                    continue;
                }

                // "name" only on an anchor, where it is the old spelling of id; see MarkdownAnchorReader.
                if (key.Equals("name", StringComparison.OrdinalIgnoreCase) && !isAnchor)
                {
                    continue;
                }

                if (value.Value.Length > 0)
                {
                    AddTarget(map, value.Value, at, at + length, new Spot(at, length));
                }
            }
        }
    }

    private static void AddUse(SiteMap map, Kind kind, string key, SourceSpan span)
    {
        if (span.IsEmpty)
        {
            return;
        }

        map.Sites.Add(new Site(kind, Role.Use, key, span.Start, span.End + 1, new Spot(span.Start, span.Length)));
    }

    private static void AddTarget(SiteMap map, string? id, int start, int end, Spot goes)
    {
        if (string.IsNullOrEmpty(id))
        {
            return;
        }

        map.Sites.Add(new Site(Kind.Anchor, Role.Target, id, start, end + 1, goes));
    }

    /*
      The anchor a link's address names in this document, or null when it names somewhere else.
      "#x" is x. A path that is this file - relative, in pointy brackets (already taken off by the
      parser), percent-encoded, in another case, as Windows allows - is its fragment, or empty for
      the top of the document. An untitled document has no path for a link to name.
    */
    private static string? AnchorOf(string? url, string? documentPath)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = url.Trim();

        if (url[0] == '#')
        {
            return Unescape(url[1..]);
        }

        if (string.IsNullOrEmpty(documentPath) || HasScheme().IsMatch(url))
        {
            return null;
        }

        int hash = url.IndexOf('#', StringComparison.Ordinal);
        string path = Unescape(hash < 0 ? url : url[..hash]);
        string fragment = hash < 0 ? string.Empty : Unescape(url[(hash + 1)..]);

        if (path.Length == 0)
        {
            return null;
        }

        try
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(documentPath)) ?? string.Empty;
            string target = Path.GetFullPath(Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)));

            return string.Equals(target, Path.GetFullPath(documentPath), StringComparison.OrdinalIgnoreCase)
                ? fragment
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string Unescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    private static string KeyOf(Footnote footnote) => (footnote.Label ?? string.Empty).ToUpperInvariant();

    // Markdig matches link labels without regard to case or runs of white space; so does this.
    private static string KeyOf(LinkReferenceDefinition definition) =>
        Whitespace().Replace((definition.Label ?? string.Empty).Trim(), " ").ToUpperInvariant();

    /// <summary>
    /// The label with its brackets, from the label's own span: "[label]" for a link, whose span is
    /// the label, and "[^id]" for a footnote, whose span already includes the caret.
    /// </summary>
    private static int LabelWidth(SourceSpan label) => label.IsEmpty ? 0 : label.Length + 2;

    // ------------------------------------------------------------- positions

    private static int[] LineStarts(string text)
    {
        List<int> starts = [0];

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }

    private static int OffsetOf(int[] lineStarts, int length, int line, int column)
    {
        int row = Math.Clamp(line, 0, lineStarts.Length - 1);
        return Math.Clamp(lineStarts[row] + Math.Max(0, column), 0, length);
    }

    private static int LineOf(int[] lineStarts, int offset)
    {
        int at = Array.BinarySearch(lineStarts, offset);
        return at >= 0 ? at : ~at - 1;
    }

    /// <summary>The offset of the last character on the line holding <paramref name="offset"/>.</summary>
    private static int LineEnd(string text, int offset)
    {
        int newline = text.IndexOf('\n', Math.Clamp(offset, 0, text.Length));
        return newline < 0 ? text.Length : newline;
    }

    [GeneratedRegex(@"\[\^[^\]\s]+\](?!:)", RegexOptions.CultureInvariant)]
    private static partial Regex UnresolvedFootnote();

    [GeneratedRegex(@"^ {0,3}\[\^[^\]\s]+\]:", RegexOptions.CultureInvariant)]
    private static partial Regex UnusedFootnoteDefinition();

    [GeneratedRegex(@"\[[^\]]*\]\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex UnresolvedReference();

    [GeneratedRegex(@"<(?<tag>[a-zA-Z][a-zA-Z0-9\-]*)(?<attributes>[^>]*)>", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(
        """(?<=[\s"'])(?<key>id|name|href)\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s"'=<>`]+))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlAttribute();

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9+.\-]*:", RegexOptions.CultureInvariant)]
    private static partial Regex HasScheme();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}
