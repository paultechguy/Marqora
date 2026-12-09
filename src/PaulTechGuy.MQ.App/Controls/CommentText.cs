// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Domain;
using Windows.UI;
using Windows.UI.Text;

namespace PaulTechGuy.MQ.App.Controls;

/// <summary>
/// A review comment as the sidebar's card shows it: the five styles of <see cref="CommentMarkup"/>
/// drawn, rather than the asterisks and equals signs that write them.
///
/// Bold, italic and underline are properties of a run. Code and highlight also need a color behind
/// the text, which a run cannot carry, so each is drawn as a small box of its own in the line (see
/// Box). A RichTextBlock's text highlighters were tried for that first; they are placed by
/// character index, and WinUI's count of an inline box and of the runs' boundaries slid the yellow
/// several letters along whenever code came earlier on the line. A box has no position to get
/// wrong. The comment is one RichTextBlock with a paragraph per line, and a blank line between
/// paragraphs becomes a small gap above the next. One block rather than a stack of them, so
/// <see cref="MaxLines"/> can cut a long note after its first lines, with an ellipsis, and say
/// that it did (<see cref="TrimmedChanged"/>).
///
/// The colors are plain colors, not theme brushes looked up in code, which resolve against the
/// operating system's theme rather than the one chosen in Marqora (see PaletteWindow.SurfaceBrush).
/// The highlight is the soft yellow Default draws a ==highlight== in, with black text on it in
/// either theme; code wears a gray that is quiet on both the light card and the dark one. It is
/// the app's own color, not the document's - this is the review panel, which does not follow the
/// color theme any more than the outline row does - so it is written here and nowhere else.
/// </summary>
public sealed partial class CommentText : UserControl
{
    public static readonly DependencyProperty MarkupProperty = DependencyProperty.Register(
        nameof(Markup),
        typeof(string),
        typeof(CommentText),
        new PropertyMetadata(string.Empty, (d, _) => ((CommentText)d).Rebuild()));

    private const string HighlightHex = "#fff3a3";

    private static readonly Color HighlightColor = HexColor.Parse(HighlightHex, nameof(CommentText));

    private static readonly FontFamily CodeFont = new("Cascadia Mono, Consolas");

    private static readonly Color Black = Color.FromArgb(0xFF, 0, 0, 0);

    // Gray at a strength that reads on the light card and the dark one alike, so no theme lookup is needed.
    private static readonly Color CodeFill = Color.FromArgb(0x30, 0x80, 0x80, 0x80);

    private static readonly Color CodeBorder = Color.FromArgb(0x55, 0x80, 0x80, 0x80);

    public static readonly DependencyProperty MaxLinesProperty = DependencyProperty.Register(
        nameof(MaxLines),
        typeof(int),
        typeof(CommentText),
        new PropertyMetadata(0, (d, _) => ((CommentText)d)._block.MaxLines = ((CommentText)d).MaxLines));

    /// <summary>The gap a blank line between paragraphs leaves.</summary>
    private const double ParagraphGap = 6;

    private readonly RichTextBlock _block = new()
    {
        TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
        IsTextSelectionEnabled = true,
    };

    public CommentText()
    {
        Content = _block;
        IsTabStop = false;
        _block.IsTextTrimmedChanged += (_, _) => TrimmedChanged?.Invoke(this, EventArgs.Empty);

        // Also on every change of size. A note shown whole, then saved shorter and shown short
        // again, is not cut either before or after, so its trimmed state never changes, and a
        // listener that set its answer aside while the note was whole would never hear again.
        SizeChanged += (_, _) => TrimmedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raised when the note starts or stops being cut short by <see cref="MaxLines"/>, and when
    /// its size changes; read <see cref="IsTrimmed"/> for the answer.
    /// </summary>
    public event EventHandler? TrimmedChanged;

    /// <summary>The comment as written, markup and all.</summary>
    public string Markup
    {
        get => (string)GetValue(MarkupProperty);
        set => SetValue(MarkupProperty, value);
    }

    /// <summary>How many lines to show, wrapped lines counted; 0 shows them all.</summary>
    public int MaxLines
    {
        get => (int)GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    /// <summary>Whether <see cref="MaxLines"/> is cutting the note short.</summary>
    public bool IsTrimmed => _block.IsTextTrimmed;

    private void Rebuild()
    {
        _block.Blocks.Clear();

        string text = (Markup ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        double gap = 0;

        foreach (string line in text.Split('\n'))
        {
            if (line.Trim().Length == 0)
            {
                gap += ParagraphGap;
                continue;
            }

            Paragraph paragraph = BuildLine(line);
            paragraph.Margin = new Thickness(0, gap, 0, 0);
            _block.Blocks.Add(paragraph);
            gap = 0;
        }
    }

    private static Paragraph BuildLine(string line)
    {
        var paragraph = new Paragraph();

        foreach (CommentSpan span in CommentMarkup.Parse(line))
        {
            // Code and highlight each need a color behind the text, and both are drawn as a small
            // box in the line. A TextHighlighter was tried for the highlight first; it is placed
            // by character index, and WinUI counts a code box and the runs' own boundaries in ways
            // that slid the yellow several letters along whenever code came earlier on the line.
            // A box has no position to get wrong.
            if (span.Style.HasFlag(CommentStyle.Code) || span.Style.HasFlag(CommentStyle.Highlight))
            {
                paragraph.Inlines.Add(Box(span));
                continue;
            }

            var run = new Run { Text = span.Text };
            ApplyStyle(run, span.Style);
            paragraph.Inlines.Add(run);
        }

        return paragraph;
    }

    private static void ApplyStyle(Run run, CommentStyle style)
    {
        if (style.HasFlag(CommentStyle.Bold))
        {
            run.FontWeight = FontWeights.SemiBold;
        }

        if (style.HasFlag(CommentStyle.Italic))
        {
            run.FontStyle = FontStyle.Italic;
        }

        if (style.HasFlag(CommentStyle.Underline))
        {
            run.TextDecorations = TextDecorations.Underline;
        }
    }

    /// <summary>
    /// Inline code, or highlighted words, as the preview draws them: a small box of their own in
    /// the line. Code has rounded corners and a hairline border, as the preview's inline code does;
    /// a highlight is the preview's yellow with black text, as its ==highlight== is, and code that
    /// is highlighted as well is a yellow code box. The box sits on the line's baseline by its
    /// bottom edge, which would lift it above the words beside it, so it is moved down by about a
    /// descent's worth. It does not break across lines - a code span in a comment is a name or a
    /// short command, and one that is not wraps inside its own box instead.
    /// </summary>
    private static InlineUIContainer Box(CommentSpan span)
    {
        bool highlighted = span.Style.HasFlag(CommentStyle.Highlight);
        bool code = span.Style.HasFlag(CommentStyle.Code);

        var text = new TextBlock
        {
            Text = span.Text,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = false,
        };

        if (code)
        {
            text.FontFamily = CodeFont;
            text.FontSize = 12.5;
        }

        if (span.Style.HasFlag(CommentStyle.Bold))
        {
            text.FontWeight = FontWeights.SemiBold;
        }

        if (span.Style.HasFlag(CommentStyle.Italic))
        {
            text.FontStyle = FontStyle.Italic;
        }

        if (span.Style.HasFlag(CommentStyle.Underline))
        {
            text.TextDecorations = TextDecorations.Underline;
        }

        if (highlighted)
        {
            text.Foreground = new SolidColorBrush(Black);
        }

        return new InlineUIContainer
        {
            Child = new Border
            {
                Child = text,
                CornerRadius = new CornerRadius(code ? 4 : 3),
                BorderThickness = new Thickness(code ? 1 : 0),
                BorderBrush = new SolidColorBrush(CodeBorder),
                Background = new SolidColorBrush(highlighted ? HighlightColor : CodeFill),
                Padding = code ? new Thickness(4, 0, 4, 1) : new Thickness(2, 0, 2, 1),
                Margin = new Thickness(1, 0, 1, 0),
                MaxWidth = 280,
                RenderTransform = new TranslateTransform { Y = 4 },
            },
        };
    }
}
