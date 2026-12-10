// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Markdig.Extensions.Abbreviations;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.TaskLists;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Rendering;

namespace PaulTechGuy.MQ.Docx;

/// <summary>
/// Walks the inlines of one block and appends the runs they become to a paragraph.
///
/// Everything a run can wear is carried down in a <see cref="RunFormat"/> rather than emitted
/// on the way in, because markdown nests what Word flattens - see that type for why.
/// </summary>
internal sealed class InlineRenderer
{
    private readonly RelationshipOwner _owner;
    private readonly BookmarkTable _bookmarks;
    private readonly DocxImages _images;
    private readonly DocxFootnotes _footnotes;
    private readonly PreviewHarvest _preview;
    private readonly ExportReport _report;

    /// <summary>The line of the block being walked, and how many equations it has held.</summary>
    private int _sourceLine = -1;
    private int _mathOrdinal;

    /// <summary>Inline HTML currently open, innermost last.</summary>
    private readonly Stack<RunFormat> _htmlFormat = new();

    /// <summary>How many &lt;q&gt; elements are open, which decides double or single marks.</summary>
    private int _quoteNesting;

    /// <summary>An inline &lt;hr&gt; was met; see <see cref="TakeRule"/>.</summary>
    private bool _ruleAfterParagraph;

    /// <summary>
    /// Whether the paragraph just written held an inline <c>&lt;hr&gt;</c>, clearing it. Word
    /// cannot draw a rule inside a paragraph, so the block walker draws one after it - the same
    /// rule a markdown "---" becomes. It was left out before, and the preview's line under
    /// "A horizontal rule as HTML:" was missing from the document.
    /// </summary>
    public bool TakeRule()
    {
        bool rule = _ruleAfterParagraph;

        _ruleAfterParagraph = false;
        return rule;
    }

    /// <summary>Abbreviations already spelled out, so each is expanded once.</summary>
    private readonly HashSet<string> _expandedAbbreviations = new(StringComparer.Ordinal);
    private readonly DocxColors _colors;
    private readonly int _maximumImageWidthTwips;
    private readonly ILogger _logger;

    /// <summary>
    /// How many containers deep the writing is inside something whose own color bold and
    /// italic keep - a quote, a table's header row. See <see cref="KeepSurroundingInk"/>.
    /// </summary>
    private int _surroundingInk;

    public InlineRenderer(
        RelationshipOwner owner,
        BookmarkTable bookmarks,
        DocxImages images,
        DocxFootnotes footnotes,
        PreviewHarvest preview,
        ExportReport report,
        int maximumImageWidthTwips,
        DocxColors colors,
        ILogger logger)
    {
        _owner = owner;
        _colors = colors;
        _bookmarks = bookmarks;
        _images = images;
        _footnotes = footnotes;
        _preview = preview;
        _report = report;
        _maximumImageWidthTwips = maximumImageWidthTwips;
        _logger = logger;
    }

    /// <summary>
    /// Bold and italic keep the color of what holds them until the returned scope is disposed:
    /// the quote ink inside a blockquote, the header ink in a table's header row - the rule the
    /// preview's stylesheet states for the same places. Elsewhere they wear the color theme's
    /// bold and italic colors.
    /// </summary>
    public IDisposable KeepSurroundingInk()
    {
        _surroundingInk++;

        return new InkScope(this);
    }

    private sealed class InkScope(InlineRenderer owner) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (!_done)
            {
                _done = true;
                owner._surroundingInk--;
            }
        }
    }

    /// <param name="sourceLine">
    /// The line the containing block came from, which is how an equation inside it is found
    /// in what the preview handed back. Several equations can share one paragraph, so they
    /// are counted as they are met - and the count restarts here, with the block.
    /// </param>
    public void Write(
        ContainerInline? container,
        Paragraph paragraph,
        RunFormat format,
        int sourceLine = -1)
    {
        if (container is null)
        {
            return;
        }

        if (sourceLine >= 0)
        {
            _sourceLine = sourceLine;
            _mathOrdinal = 0;
            _quoteNesting = 0;
        }

        foreach (Inline inline in container)
        {
            Write(inline, paragraph, format);
        }

        KeepEquationsInline(paragraph);
    }

    /// <summary>
    /// An inline equation with nothing else in its paragraph stays inline.
    ///
    /// Word sets an equation that is the only thing in its paragraph as a displayed one -
    /// centered, and at display size - whatever the markup says. The cheatsheet's math table
    /// holds <c>$\frac{a}{b}$</c> alone in a cell, which the preview sets small, at the left,
    /// in the line; Word set it large and centered. A zero-width space beside it is text, so
    /// Word keeps the equation in the line, and it neither shows nor takes any room.
    /// </summary>
    private static void KeepEquationsInline(Paragraph paragraph)
    {
        if (paragraph.Elements<DocumentFormat.OpenXml.Math.OfficeMath>().Any()
            && !paragraph.Descendants<Text>().Any(text => text.Text.Length > 0))
        {
            paragraph.AppendChild(new Run(new Text("\u200B")));
        }
    }

    private void Write(Inline inline, Paragraph paragraph, RunFormat format)
    {
        // Inline HTML is written as it is read, so the tags arrive either side of the text
        // rather than wrapped round it. Anything opened is carried on this stack until it is
        // closed, and folded into whatever the surrounding markdown already asked for.
        format = _htmlFormat.Count > 0 ? Combine(format, _htmlFormat.Peek()) : format;

        switch (inline)
        {
            case LiteralInline literal:
                Append(paragraph, format.ToRun(literal.Content.ToString()));
                break;

            case EmphasisInline emphasis:
                Write(emphasis, paragraph, Inked(emphasis, Apply(emphasis, format)));
                break;

            case CodeInline code:
                Append(
                    paragraph,
                    format.WithCharacterStyle(StyleIds.CodeChar).ToRun(code.Content ?? string.Empty));
                break;

            case LinkInline { IsImage: true } image:
                WriteImage(image, paragraph, format);
                break;

            case LinkInline link:
                WriteLink(link, paragraph, format);
                break;

            case AutolinkInline autolink:
                WriteAutolink(autolink, paragraph, format);
                break;

            case LineBreakInline { IsHard: true }:
                paragraph.AppendChild(new Run(new Break()));
                break;

            case LineBreakInline:
                // A soft break is a newline in the source and a space in the output, which is
                // what every other markdown renderer does with it.
                Append(paragraph, format.ToRun(" "));
                break;

            case TaskList task:
                Append(paragraph, TaskBox(task, format));
                paragraph.AppendChild(new Run(new TabChar()));
                break;

            case HtmlEntityInline entity:
                Append(paragraph, format.ToRun(entity.Transcoded.ToString()));
                break;

            // The back-link is the little arrow the preview puts at the end of a note so a
            // reader can get back to where they were. Word does that itself - double-clicking
            // a note jumps to its reference - so writing one would be a second, worse copy.
            case FootnoteLink { IsBackLink: false } footnote:
                paragraph.AppendChild(_footnotes.Reference(footnote.Footnote));
                break;

            case FootnoteLink:
                break;

            case AbbreviationInline abbreviation:
                WriteAbbreviation(abbreviation, paragraph, format);
                break;

            case MathInline math:
                WriteInlineMath(math, paragraph, format);
                break;

            case HtmlInline html:
                ReadHtmlTag(html, paragraph);
                break;

            // An opening bracket nothing closed into a link - "[broken][no-such-ref]", or a
            // stray "x [y" - is left as a delimiter holding the text after it. The bracket is
            // the delimiter itself, not one of its children, so walking it as a plain
            // container lost it and the reader got "broken][no-such-ref]".
            case LinkDelimiterInline delimiter:
                Append(paragraph, format.ToRun(delimiter.ToLiteral()));
                Write(delimiter, paragraph, format);
                break;

            case ContainerInline container:
                Write(container, paragraph, format);
                break;

            default:
                _logger.LogDebug("No Word equivalent for inline {Inline}; dropped.", inline.GetType().Name);
                break;
        }
    }

    /// <summary>
    /// The color theme's bold or italic color on a run of strong or emphasis, unless the text
    /// is inside something that keeps its own color, or already carries an ink of its own from
    /// an outer run. RunFormat writes it only where nothing stronger colors the run.
    /// </summary>
    private RunFormat Inked(EmphasisInline emphasis, RunFormat format)
    {
        if (_surroundingInk > 0 || format.EmphasisInk is not null || emphasis.DelimiterChar is not ('*' or '_'))
        {
            return format;
        }

        return format.WithEmphasisInk(emphasis.DelimiterCount >= 2 ? _colors.Strong : _colors.Emphasis);
    }

    /// <summary>
    /// What a run of emphasis means.
    ///
    /// The delimiter and its count are how Markdig distinguishes the six, and the mapping is
    /// its own: two asterisks or underscores is strong, one is emphasis; two tildes is a
    /// strikethrough and one is a subscript; a caret is superscript, a plus is inserted text
    /// and an equals sign is a highlight. Inserted text becomes an underline, which is the
    /// closest Word has - a tracked-change insertion would be a different claim entirely.
    /// </summary>
    private static RunFormat Apply(EmphasisInline emphasis, RunFormat format) =>
        emphasis.DelimiterChar switch
        {
            '*' or '_' => emphasis.DelimiterCount >= 2 ? format.WithBold() : format.WithItalic(),
            '~' => emphasis.DelimiterCount >= 2 ? format.WithStrike() : format.WithSubscript(),
            '^' => format.WithSuperscript(),
            '+' => format.WithUnderline(),
            '=' => format.WithCharacterStyle(StyleIds.Mark),
            _ => format,
        };

    /// <summary>
    /// A picture, or the alt text when there is no picture to be had.
    ///
    /// The fallback is deliberately visible rather than silent. An image that is missing, or
    /// remote, or in a format Word will not draw, leaves the document with a gap; writing the
    /// alt text in its place means a reader can tell what was meant to be there, and the
    /// caller is separately told so it can say which ones were left out.
    ///
    /// A web address Marqora will not fetch is still one the reader can be sent to - a
    /// hyperlink costs no network call, unlike the picture itself, so the placeholder for a
    /// <see cref="MediaTargetKind.Remote"/> image is clickable. A missing or unreadable local
    /// file has no address worth sending anyone to, so it stays plain text.
    /// </summary>
    private void WriteImage(LinkInline image, Paragraph paragraph, RunFormat format)
    {
        string alt = AltTextOf(image);
        string url = image.Url ?? string.Empty;

        // Pandoc's {width=64px height=64px}, which Markdig keeps as attributes on the image.
        HtmlAttributes? attributes = image.TryGetAttributes();
        (uint?, uint?) requested = (
            Pixels(attributes?.Properties?.FirstOrDefault(p => p.Key == "width").Value),
            Pixels(attributes?.Properties?.FirstOrDefault(p => p.Key == "height").Value));

        if (_images.TryBuild(url, alt, _maximumImageWidthTwips, _sourceLine, requested) is { } run)
        {
            paragraph.AppendChild(run);
            return;
        }

        string placeholder = alt.Length > 0 ? $"[{alt}]" : "[image]";

        // format.Hyperlink means this image is itself the label of an outer link - the
        // "[![alt](img)](page)" shape - and that outer Hyperlink is already being built one
        // level up in WriteInto. w:hyperlink cannot nest inside w:hyperlink, so the placeholder
        // stays a run; it still wears the Hyperlink style, because format.Hyperlink is already set.
        if (!format.Hyperlink
            && MediaTarget.Classify(url) == MediaTargetKind.Remote
            && Uri.TryCreate(
                url.StartsWith("//", StringComparison.Ordinal) ? "https:" + url : url,
                UriKind.Absolute,
                out Uri? target))
        {
            HyperlinkRelationship relationship = _owner.AddHyperlink(target);
            var hyperlink = new Hyperlink { Id = relationship.Id, History = true };

            hyperlink.AppendChild(format.WithHyperlink().WithItalic().ToRun(placeholder));
            paragraph.AppendChild(hyperlink);
            return;
        }

        Append(paragraph, format.WithItalic().ToRun(placeholder));
    }

    /// <summary>
    /// An opening or closing inline HTML tag.
    ///
    /// A tag Word has no form of - and there are many - is stepped over rather than dropping
    /// what it surrounds: the content still reaches the document, only the formatting is lost,
    /// which is the right way round. A closing tag for something never opened is ignored, so a
    /// document with unbalanced markup cannot unwind the stack past the bottom.
    /// </summary>
    private void ReadHtmlTag(HtmlInline html, Paragraph paragraph)
    {
        string tag = html.Tag;

        if (InlineHtml.Parse(tag) is not { } parsed)
        {
            return;
        }

        // A line break is the one inline tag that is content rather than formatting.
        if (parsed.Name == "br")
        {
            paragraph.AppendChild(new Run(new Break()));
            return;
        }

        if (parsed.Name == "img" && !parsed.IsClosing)
        {
            WriteHtmlImage(parsed, paragraph, html.Line);
            return;
        }

        // A rule cannot sit inside a paragraph in Word, so it goes straight after it; the
        // block walker asks for it once the paragraph is written (TakeRule).
        if (parsed.Name == "hr")
        {
            _ruleAfterParagraph = true;
            return;
        }

        if (InlineHtml.IsEmbedded(parsed.Name))
        {
            // The tag's own line rather than its block's. A pipe table cell holding a broken
            // image link - "![dot](data:...<svg ...>)" - is left at line zero by Markdig, and the
            // fixture's row at line 761 was reported as line 1. The tag always knows where it is.
            if (!parsed.IsClosing)
            {
                _report.Note(html.Line, ExportReport.EmbeddedHtmlLeftOut, ExportReport.Shorten(tag));
            }

            return;
        }

        if (!InlineHtml.IsKnown(parsed.Name))
        {
            _logger.LogDebug("Inline <{Tag}> has no Word equivalent; its content is kept.", parsed.Name);
            return;
        }

        // A q is its quotation marks: the browser writes them, and Word has nothing that would.
        // Curly double quotes, single inside another q, as the browser alternates them.
        if (parsed.Name == "q" && !parsed.IsSelfClosing)
        {
            RunFormat around = _htmlFormat.Count > 0 ? _htmlFormat.Peek() : default;

            if (parsed.IsClosing)
            {
                if (_quoteNesting > 0)
                {
                    _quoteNesting--;
                    Append(paragraph, around.ToRun(_quoteNesting % 2 == 0 ? "\u201D" : "\u2019"));
                }
            }
            else
            {
                Append(paragraph, around.ToRun(_quoteNesting % 2 == 0 ? "\u201C" : "\u2018"));
                _quoteNesting++;
            }
        }

        if (parsed.IsClosing)
        {
            if (_htmlFormat.Count > 0)
            {
                _htmlFormat.Pop();
            }

            return;
        }

        // A self-closing tag opens and shuts in one breath and has nothing to wrap.
        if (parsed.IsSelfClosing)
        {
            return;
        }

        RunFormat current = _htmlFormat.Count > 0 ? _htmlFormat.Peek() : default;

        _htmlFormat.Push(InlineHtml.Apply(parsed, current, _colors) ?? current);
    }

    /// <summary>
    /// Folds what the HTML asked for into what the markdown around it already said, so
    /// <c>**&lt;kbd&gt;Ctrl&lt;/kbd&gt;**</c> comes out bold and shaded rather than one or the other.
    /// </summary>
    private static RunFormat Combine(RunFormat markdown, RunFormat html) => markdown with
    {
        Bold = markdown.Bold || html.Bold,
        Italic = markdown.Italic || html.Italic,
        Strike = markdown.Strike || html.Strike,
        Underline = markdown.Underline || html.Underline,
        Small = markdown.Small || html.Small,
        VerticalAlignment = markdown.VerticalAlignment ?? html.VerticalAlignment,
        CharacterStyle = markdown.CharacterStyle ?? html.CharacterStyle,
        Color = html.Color ?? markdown.Color,
        Ink = html.Color is not null ? html.Ink : markdown.Ink,
        Shading = html.Shading ?? markdown.Shading,
        PaletteFill = html.Shading is not null ? html.PaletteFill : markdown.PaletteFill,
    };

    /// <summary>
    /// An abbreviation, and its expansion the first time it appears.
    ///
    /// The preview shows the expansion as a tooltip, which paper and Word both lack. Putting
    /// it in parentheses on first use is what a written document does instead - and only on
    /// first use, or a page mentioning HTML eight times would say what it stands for eight
    /// times.
    /// </summary>
    private void WriteAbbreviation(
        AbbreviationInline abbreviation,
        Paragraph paragraph,
        RunFormat format)
    {
        string label = abbreviation.Abbreviation.Label ?? string.Empty;

        Append(paragraph, format.ToRun(label));

        if (!_expandedAbbreviations.Add(label))
        {
            return;
        }

        string expansion = abbreviation.Abbreviation.Text.ToString();

        if (expansion.Length > 0)
        {
            Append(paragraph, format.ToRun($" ({expansion})"));
        }
    }

    /// <summary>
    /// An equation in the middle of a sentence.
    ///
    /// It goes in as a real Word equation rather than as a picture or as its source, which is
    /// what lets a reader click into it, edit it, and have it set in the same face as the
    /// prose around it. The ordinal is what separates several equations sharing one paragraph:
    /// they all carry that paragraph's line.
    /// </summary>
    private void WriteInlineMath(MathInline math, Paragraph paragraph, RunFormat format)
    {
        int ordinal = _mathOrdinal++;

        if (_sourceLine >= 0 && _preview.TryMath(_sourceLine, ordinal, out string mathml))
        {
            if (MathmlToOmml.Convert(mathml, out string? unsupported) is { } equation)
            {
                paragraph.AppendChild(equation);
                return;
            }

            // As for a display equation (BlockRenderer.WriteDisplayMath): unreadable markup
            // has no other record than this.
            if (unsupported is null)
            {
                _logger.LogWarning(
                    "The equation at line {Line} did not read as MathML: {MathMl}",
                    _sourceLine,
                    mathml);
            }

            // The preview's picture of it, in the line of text, where it gave one.
            if (_preview.TryMathPicture(_sourceLine, ordinal, out MathPicture picture)
                && _images.TryBuildFromBytes(picture.Png, math.Content.ToString(), _maximumImageWidthTwips, scale: 2) is { } run)
            {
                // Lowered by the equation's depth, so its baseline is the line's: Word stands
                // an inline picture on the baseline, which set the whole equation above it.
                // Half-points; a CSS pixel is three quarters of a point.
                if (Math.Round(picture.DepthPixels * 0.75 * 2) is > 0 and var lower)
                {
                    run.PrependChild(new RunProperties(new Position { Val = (-lower).ToString(System.Globalization.CultureInfo.InvariantCulture) }));
                }

                paragraph.AppendChild(run);
                _report.MathAsPicture(_sourceLine, unsupported, math.Content.ToString());
                return;
            }

            _report.UnsupportedMath(_sourceLine, unsupported, math.Content.ToString());
        }
        else
        {
            _report.MathWithoutPreview(_sourceLine, math.Content.ToString());
        }

        Append(
            paragraph,
            format.WithCharacterStyle(StyleIds.CodeChar).ToRun(math.Content.ToString()));
    }

    private void WriteLink(LinkInline link, Paragraph paragraph, RunFormat format)
    {
        string url = link.Url ?? string.Empty;

        // A link into this same document - "#some-heading" - is an anchor rather than an
        // address, and Word addresses those by bookmark name.
        if (url.StartsWith('#'))
        {
            WriteAnchor(link, url[1..], paragraph, format);
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? target))
        {
            // A relative link to another file on disk. Word would write it as a path that
            // means nothing on the machine the document is read on, so the text stays and the
            // link does not.
            Write((ContainerInline)link, paragraph, format);
            return;
        }

        HyperlinkRelationship relationship =
            _owner.AddHyperlink(target);

        var hyperlink = new Hyperlink { Id = relationship.Id, History = true };

        WriteInto(link, hyperlink, format.WithHyperlink());

        paragraph.AppendChild(hyperlink);
    }

    private void WriteAnchor(LinkInline link, string slug, Paragraph paragraph, RunFormat format)
    {
        if (!_bookmarks.Knows(slug))
        {
            // A link to a heading that is not in this document. The preview underlines it as
            // a dead link already, so writing it as a field that goes nowhere would only move
            // the problem into Word.
            Write((ContainerInline)link, paragraph, format);
            return;
        }

        var hyperlink = new Hyperlink { Anchor = _bookmarks.NameFor(slug), History = true };

        WriteInto(link, hyperlink, format.WithHyperlink());

        paragraph.AppendChild(hyperlink);
    }

    private void WriteAutolink(AutolinkInline autolink, Paragraph paragraph, RunFormat format)
    {
        string url = autolink.IsEmail ? $"mailto:{autolink.Url}" : autolink.Url;

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? target))
        {
            Append(paragraph, format.ToRun(autolink.Url));
            return;
        }

        HyperlinkRelationship relationship =
            _owner.AddHyperlink(target);

        var hyperlink = new Hyperlink { Id = relationship.Id, History = true };

        hyperlink.AppendChild(format.WithHyperlink().ToRun(autolink.Url));

        paragraph.AppendChild(hyperlink);
    }

    /// <summary>
    /// A link's own label can be several inlines - a bold word inside the link text - so its
    /// children are walked into the hyperlink element rather than turned into one run.
    /// </summary>
    private void WriteInto(LinkInline link, Hyperlink hyperlink, RunFormat format)
    {
        var scratch = new Paragraph();

        Write(link, scratch, format);

        foreach (OpenXmlElement child in scratch.ChildElements.ToList())
        {
            hyperlink.AppendChild(child.CloneNode(true));
        }

        // A link whose label was empty still needs something clickable in it.
        if (!hyperlink.HasChildren)
        {
            hyperlink.AppendChild(format.ToRun(link.Url ?? string.Empty));
        }
    }

    /// <summary>
    /// The box in front of a task-list item, as a picture of the box the preview draws: filled
    /// with the theme's task-check when ticked, an outline in its task-box color when not. See
    /// TaskBoxPicture for why a picture and not a character.
    ///
    /// Not numbering either, because Word's list formats are defined per level and not per
    /// item: there is no way to say that the third bullet is ticked and the fourth is not.
    ///
    /// The box is the size of the text it sits in, a square 1em on a side, and lowered below the
    /// baseline as far as the preview lowers it, so the two line up the same way.
    /// </summary>
    private Run TaskBox(TaskList task, RunFormat format)
    {
        double sizePoints = format.Small
            ? PaperSpec.Body.SizePoints * 5 / 6
            : PaperSpec.Body.SizePoints;

        Run run = _images.TaskBox(
            task.Checked,
            task.Checked ? _colors.TaskCheck : _colors.TaskBox,
            sizePoints);

        int drop = (int)Math.Round(sizePoints * 2 * TaskBoxPicture.BaselineDrop);
        run.InsertAt(
            new RunProperties(new Position { Val = (-drop).ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            0);

        return run;
    }

    private static string AltTextOf(LinkInline image) => InlinePlainText.Of(image);

    /// <summary>
    /// A size written as CSS pixels - "64" or "64px" - or null for anything else. A percentage
    /// or an em is a size relative to something Word does not have, so it is not guessed at.
    /// </summary>
    private static uint? Pixels(string? value)
    {
        string text = (value ?? string.Empty).Trim();

        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2];
        }

        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pixels)
            && pixels >= 1
            ? (uint)Math.Round(pixels)
            : null;
    }

    /// <summary>
    /// An <c>&lt;img&gt;</c> written in the markdown as HTML, embedded the way a markdown image is.
    /// The picture path reports what it cannot embed, so a miss is a row like any image's.
    /// </summary>
    private void WriteHtmlImage(HtmlTag tag, Paragraph paragraph, int line)
    {
        string url = InlineHtml.AttributeOf(tag, "src") ?? string.Empty;
        string alt = System.Net.WebUtility.HtmlDecode(InlineHtml.AttributeOf(tag, "alt") ?? string.Empty);
        (uint?, uint?) requested = (
            Pixels(InlineHtml.AttributeOf(tag, "width")),
            Pixels(InlineHtml.AttributeOf(tag, "height")));
        RunFormat around = _htmlFormat.Count > 0 ? _htmlFormat.Peek() : default;

        if (_images.TryBuild(url, alt, _maximumImageWidthTwips, line, requested) is { } run)
        {
            paragraph.AppendChild(run);
            return;
        }

        Append(paragraph, around.WithItalic().ToRun(alt.Length > 0 ? $"[{alt}]" : "[image]"));
    }

    private static void Append(Paragraph paragraph, Run run) => paragraph.AppendChild(run);
}
