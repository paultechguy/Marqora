// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>A heading discovered while rendering, used for the outline flyout and jump-to.</summary>
public sealed record OutlineHeading
{
    public required int Level { get; init; }

    public required string Text { get; init; }

    /// <summary>Anchor id emitted into the preview HTML.</summary>
    public required string Slug { get; init; }

    /// <summary>
    /// The section number shown beside the heading, as "1.2.1", or empty when numbering is
    /// off or the heading sits above the level the count starts at.
    ///
    /// Kept apart from <see cref="Text"/> rather than folded into it. The outline panel
    /// dims the number and leaves the words alone, the filter box searches the words only,
    /// and neither is possible once the two are one string.
    ///
    /// Not required, and defaulted, so every existing construction site still compiles.
    /// </summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>Zero-based line in the markdown source that produced this heading.</summary>
    public required int SourceLine { get; init; }

    /// <summary>
    /// Whether the heading is inside a quote, a list or a container. Such a heading belongs to the
    /// section around it: it has no section of its own and ends no other.
    /// </summary>
    public bool IsNested { get; init; }

    /// <summary>
    /// The highest level (the smallest number) among the headings just before this one that the
    /// outline leaves out because they have no words, or zero. Unlisted, they still end the
    /// sections above them.
    /// </summary>
    public int ClosesLevel { get; init; }
}

/// <summary>
/// What sort of thing a reference loads, for the questions where that matters.
///
/// <see cref="LinkReference.IsImage"/> answers "would the renderer fetch this by itself", which
/// is the right question for marking blocked content and is true of an iframe. It is the wrong
/// question for a Folio, which asks "could this be downloaded and carried inside the file" - and
/// a live page cannot be. Told apart here rather than by guessing from a file extension.
/// </summary>
public enum MediaKind
{
    /// <summary>A still picture: markdown's own syntax, img, a source set, a video poster.</summary>
    Picture = 0,

    /// <summary>A whole document loaded in place: iframe, embed, object.</summary>
    Frame,

    /// <summary>Timed media: video, audio, a subtitle track.</summary>
    Timed,
}

/// <summary>
/// A link or image found while rendering, with where it came from in the source.
///
/// Collected during the same parse that produces the HTML, so checking a document's links
/// costs no extra work beyond walking a tree that already exists.
/// </summary>
public sealed record LinkReference
{
    /// <summary>What the link points at, exactly as written.</summary>
    public required string Url { get; init; }

    /// <summary>True for an image, false for a link. Markdig models both the same way.</summary>
    public required bool IsImage { get; init; }

    /// <summary>
    /// What this actually loads, when <see cref="IsImage"/> is true.
    ///
    /// Defaulted to <see cref="MediaKind.Picture"/> so markdown's own image syntax, and every
    /// construction site that predates this, keep meaning exactly what they did. Only the raw
    /// HTML reader has a tag to read, and only it says otherwise.
    /// </summary>
    public MediaKind MediaKind { get; init; } = MediaKind.Picture;

    /// <summary>Zero-based line in the markdown source.</summary>
    public required int SourceLine { get; init; }

    /// <summary>Zero-based column in the markdown source.</summary>
    public required int SourceColumn { get; init; }

    /// <summary>How many characters the whole link occupies, for underlining it.</summary>
    public required int Length { get; init; }

    /// <summary>
    /// The label between the brackets - an image's alt text. Empty when there is none.
    ///
    /// Not required, and defaulted, so every existing construction site still compiles. Note
    /// this is the label's <em>text</em>: Markdig's own LinkInline.Label is the reference name in
    /// "![alt][ref]", which is a different thing and the wrong property to read.
    /// </summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>
    /// Whether this image sits inside a link, as a badge does: "[![](badge.svg)](https://ci)".
    ///
    /// The surrounding link carries the accessible name in that arrangement, so the image is
    /// decorative and an empty alt text is correct rather than a defect. Without this, a README
    /// full of shields would light up on every line, which is the fastest way to teach someone
    /// to switch a check off.
    /// </summary>
    public bool IsInsideLink { get; init; }

    /// <summary>
    /// Whether this came from a raw HTML tag rather than from markdown's own image syntax.
    ///
    /// Two things turn on it. The alt-text rule skips these, because nothing reads an "alt"
    /// attribute here and every one of them would otherwise look like an image nobody had
    /// described. And a repair cannot use <see cref="LinkTargetSpan"/>, which reads the "](url)"
    /// syntax an attribute does not have - so for these <see cref="SourceColumn"/> and
    /// <see cref="Length"/> cover the address itself, and a repair replaces exactly what was
    /// marked.
    ///
    /// Defaulted false, so every existing construction site still means what it always did.
    /// </summary>
    public bool IsRawHtml { get; init; }
}

/// <summary>The result of rendering markdown to a preview fragment.</summary>
public sealed record RenderedMarkdown
{
    public required string Html { get; init; }

    public required IReadOnlyList<OutlineHeading> Outline { get; init; }

    /// <summary>Every link and image in the document, for the analyzer to check.</summary>
    public IReadOnlyList<LinkReference> Links { get; init; } = [];

    /// <summary>
    /// Anchor ids written by hand as raw HTML, as in &lt;a id="notes"&gt;&lt;/a&gt;.
    ///
    /// Headings carry anchors of their own and are already in <see cref="Outline"/>. These
    /// are the ones an author placed deliberately, usually to give a paragraph or a glossary
    /// entry a target of its own, and nothing else in the document records them.
    /// </summary>
    public IReadOnlyList<string> Anchors { get; init; } = [];

    /// <summary>True when the source contains at least one mermaid block, so the shell can lazy-load mermaid.</summary>
    public bool ContainsDiagrams { get; init; }

    public static RenderedMarkdown Empty { get; } = new() { Html = string.Empty, Outline = [] };
}
