// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// Every slot a theme colors, and the only place their ids are written down.
///
/// A theme file names each of these once for light and once for dark. The stylesheet reads
/// them as <c>--mq-theme-&lt;id&gt;</c> without declaring them - the host delivers the values
/// as a stylesheet of its own - and the tests check that nothing in the webshell's CSS names a
/// slot that is not here. The authoring document's table is generated from this list, so a new
/// slot reaches the person writing the next theme without anyone remembering to tell them.
///
/// What is deliberately not a slot: the page background and the body text, which stay neutral
/// in every theme; the gray borders of the page furniture; and everything the preview draws to
/// talk to the user rather than to show the document - find hits, review marks, squiggles, the
/// blocked-picture chip. Those keep Marqora's own colors whatever the document wears.
///
/// Each value is an opaque <c>#rrggbb</c>. A tint a theme wants, such as a callout's fill, is
/// written already flattened over its page, because Word cannot express alpha and the rich-text
/// clipboard throws <c>rgba()</c> away; the page is neutral, so the flattened value is exact.
/// </summary>
public static class ThemeSlots
{
    /// <summary>The page behind the document: not a slot, and the same in every theme.</summary>
    public const string Page = "page";

    /// <summary>The document's running text: not a slot, and the same in every theme.</summary>
    public const string BodyText = "body-text";

    public const string HeadingsGroup = "Headings and rules";
    public const string LinksGroup = "Links";
    public const string EmphasisGroup = "Emphasis";
    public const string ListsGroup = "Lists";
    public const string QuotesGroup = "Quotes";
    public const string CalloutsGroup = "Callouts";
    public const string TablesGroup = "Tables";
    public const string CodeGroup = "Code";
    public const string SyntaxGroup = "Syntax";
    public const string HighlightGroup = "Highlight";

    /// <summary>
    /// The one group a theme may leave out. A theme that says <c>"diagrams": "stock"</c> keeps
    /// mermaid's own light and dark themes, which compute dozens of colors from one another
    /// and cannot be reproduced through the handful mermaid's <c>base</c> theme accepts.
    /// Default is that theme: it is what keeps today's diagrams exactly as they are.
    /// </summary>
    public const string DiagramsGroup = "Diagrams";

    /// <summary>
    /// The colors an author gives their own text and the background behind it, written as
    /// <c>&lt;span class="mq-red"&gt;</c> and <c>&lt;span class="mq-bg-yellow"&gt;</c>. Shared:
    /// no theme names these. Their values come from <c>Shared/text-colors.json</c> and are folded
    /// into every theme as the catalog loads, because a color picked for a word is the author's,
    /// not the theme's - red stays red whichever theme is on.
    /// </summary>
    public const string SharedGroup = "Shared document colors";

    /// <summary>The text colors, in swatch order. Each is <c>mq-&lt;name&gt;</c> in a document.</summary>
    public static IReadOnlyList<string> TextColorNames { get; } =
        ["red", "orange", "green", "teal", "blue", "purple", "pink", "brown", "gray"];

    /// <summary>The background colors, in swatch order. Each is <c>mq-bg-&lt;name&gt;</c> in a document.</summary>
    public static IReadOnlyList<string> TextFillNames { get; } =
        ["red", "orange", "yellow", "green", "blue", "purple", "gray"];

    /// <summary>The slot holding a text color, such as <c>text-color-red</c>.</summary>
    public static string TextColor(string name) => $"text-color-{name}";

    /// <summary>The slot holding a background color, such as <c>text-fill-yellow</c>.</summary>
    public static string TextFill(string name) => $"text-fill-{name}";

    /// <summary>
    /// The revision of this list, which a theme file may carry as <c>"slots"</c>.
    ///
    /// It is what lets an older Marqora read a newer theme: a color it has not heard of is a
    /// typo in a file from its own revision, and simply newer in a file from a later one. Raise
    /// it when a slot is added or removed. A slot added after revision 1 must also be given a
    /// color for the files that predate it, or every theme a user has made stops passing the
    /// day the slot arrives; a removed one must go on being ignored by name.
    /// </summary>
    public const int Revision = 1;

    /// <summary>
    /// The fills a word an author colored can sit on, so every shared text color has to read on
    /// each of them. Not mark-fill: a palette text color inside a ==highlight== is dropped by
    /// the stylesheet, because on some dark highlights it would read at about 2.5:1.
    /// </summary>
    public static IReadOnlyList<string> ColoredTextFills { get; } =
    [
        "quote-fill", "table-stripe", "table-header-fill",
        "callout-note-fill", "callout-tip-fill", "callout-important-fill", "callout-warning-fill", "callout-caution-fill",
    ];

    private static readonly ContrastRule OnPage = new(Page, Contrast.Text);
    private static readonly ContrastRule LargeOnPage = new(Page, Contrast.LargeText);
    private static readonly ContrastRule OnCode = new("code-block-fill", Contrast.Text);

    public static IReadOnlyList<ThemeSlot> All { get; } =
    [
        new("heading-1", HeadingsGroup, "Level 1 heading text", "Level 1 heading text.", LargeOnPage),
        new("heading-2", HeadingsGroup, "Level 2 heading text", "Level 2 heading text.", LargeOnPage),
        new("heading-3", HeadingsGroup, "Level 3 heading text", "Level 3 heading text.", LargeOnPage),
        new("heading-4", HeadingsGroup, "Level 4 heading text", "Level 4 heading text.", OnPage),
        new("heading-5", HeadingsGroup, "Level 5 heading text", "Level 5 heading text.", OnPage),
        new("heading-6", HeadingsGroup, "Level 6 heading text", "Level 6 heading text, small and uppercase.", OnPage),
        new("heading-rule", HeadingsGroup, "Line under a level 2 heading", "The line under a level 2 heading."),
        new("rule", HeadingsGroup, "Horizontal rule", "A horizontal rule (---)."),

        new("link", LinksGroup, "Link text", "Link text.", OnPage),
        new("link-underline", LinksGroup, "Link underline", "The quiet line under a link at rest; hover draws it in the link color."),

        new("strong", EmphasisGroup, "Bold text", "Bold text.", OnPage),
        new("emphasis", EmphasisGroup, "Italic text", "Italic text.", OnPage),

        new("list-marker", ListsGroup, "List marker", "Bullets and the numbers of an ordered list.", OnPage),
        new("task-check", ListsGroup, "Ticked task box", "A ticked task list checkbox: its fill, with the tick cut out so the page shows through.", new ContrastRule(Page, Contrast.NonText)),
        new("task-box", ListsGroup, "Unticked task box border", "The border of an unticked task list checkbox: task-check about 75% over the page, darker if 3:1 needs it.", new ContrastRule(Page, Contrast.NonText)),
        new("footnote-ref", ListsGroup, "Footnote number", "The superscript footnote number in the text.", OnPage),

        new("quote-bar", QuotesGroup, "Quote bar", "The bar down the left of a blockquote."),
        new("quote-fill", QuotesGroup, "Quote background", "Behind a blockquote's text; the page color for none."),
        new("quote-text", QuotesGroup, "Quote text", "A blockquote's text.", new ContrastRule("quote-fill", Contrast.Text)),

        .. Callout("note", "A Note callout"),
        .. Callout("tip", "A Tip callout"),
        .. Callout("important", "An Important callout"),
        .. Callout("warning", "A Warning callout"),
        .. Callout("caution", "A Caution callout"),

        new("table-header-fill", TablesGroup, "Table header background", "Behind the header row."),
        new("table-header-text", TablesGroup, "Table header text", "Header row text.", new ContrastRule("table-header-fill", Contrast.Text)),
        new("table-header-rule", TablesGroup, "Line under a table header", "The heavier line under the header row."),
        new("table-border", TablesGroup, "Table border", "Cell borders."),
        new("table-stripe", TablesGroup, "Table stripe", "Behind every other body row."),

        new("code-inline-text", CodeGroup, "Inline code text", "Inline code text.", new ContrastRule("code-inline-fill", Contrast.Text)),
        new("code-inline-fill", CodeGroup, "Inline code background", "Behind inline code."),
        new("code-inline-border", CodeGroup, "Inline code border", "The outline around inline code."),
        new("code-block-text", CodeGroup, "Code block text", "Code block text that no syntax color claims.", OnCode),
        new("code-block-fill", CodeGroup, "Code block background", "Behind a code block."),
        new("code-block-border", CodeGroup, "Code block border", "The outline around a code block."),

        new("syntax-keyword", SyntaxGroup, "Code keyword", "Keywords: if, return, class, and the language's own variables such as this.", OnCode),
        new("syntax-type", SyntaxGroup, "Code type name", "Type names.", OnCode),
        new("syntax-function", SyntaxGroup, "Code function name", "Function, method and class names where they are declared.", OnCode),
        new("syntax-variable", SyntaxGroup, "Code variable", "Variables.", OnCode),
        new("syntax-number", SyntaxGroup, "Code number", "Numbers and literals, attributes, operators, selectors, and a markdown section.", OnCode),
        new("syntax-string", SyntaxGroup, "Code string", "Strings and regular expressions.", OnCode),
        new("syntax-builtin", SyntaxGroup, "Code built-in name", "Built-ins and symbols, and a list bullet inside a markdown block.", OnCode),
        new("syntax-comment", SyntaxGroup, "Code comment", "Comments.", OnCode),
        new("syntax-tag", SyntaxGroup, "Code tag name", "Tag and element names, and quotes.", OnCode),
        new("syntax-punctuation", SyntaxGroup, "Code punctuation", "Punctuation.", OnCode),
        new("syntax-addition", SyntaxGroup, "Added line text", "An added line in a diff.", new ContrastRule("syntax-addition-fill", Contrast.Text)),
        new("syntax-addition-fill", SyntaxGroup, "Added line background", "Behind an added line in a diff."),
        new("syntax-deletion", SyntaxGroup, "Removed line text", "A removed line in a diff.", new ContrastRule("syntax-deletion-fill", Contrast.Text)),
        new("syntax-deletion-fill", SyntaxGroup, "Removed line background", "Behind a removed line in a diff."),

        new("mark-fill", HighlightGroup, "Highlight", "Behind ==highlighted== text.", new ContrastRule(BodyText, Contrast.Text)),

        new("diagram-primary", DiagramsGroup, "Diagram node background", "Diagram node fill."),
        new("diagram-primary-border", DiagramsGroup, "Diagram node border", "Diagram node outline."),
        new("diagram-primary-text", DiagramsGroup, "Diagram text", "Text in a diagram node.", new ContrastRule("diagram-primary", Contrast.Text)),
        new("diagram-secondary", DiagramsGroup, "Second diagram background", "Second node fill, which mermaid uses for alternates and some diagram kinds."),
        new("diagram-tertiary", DiagramsGroup, "Third diagram background", "Third node fill, used for clusters and backgrounds."),
        new("diagram-line", DiagramsGroup, "Diagram line", "Diagram lines and arrows."),
        new("diagram-note", DiagramsGroup, "Diagram note background", "Diagram note fill."),
        new("diagram-note-text", DiagramsGroup, "Diagram note text", "Text in a diagram note.", new ContrastRule("diagram-note", Contrast.Text)),

        .. TextColorNames.Select(name => new ThemeSlot(
            TextColor(name),
            SharedGroup,
            $"Text colored {name}",
            $"Shared, not set by a theme: text an author colored {name} (mq-{name}).",
            OnPage,
            Shared: true)),
        .. TextFillNames.Select(name => new ThemeSlot(
            TextFill(name),
            SharedGroup,
            $"Background colored {name}",
            $"Shared, not set by a theme: behind text an author gave a {name} background (mq-bg-{name}).",
            new ContrastRule(BodyText, Contrast.Text),
            Shared: true)),
    ];

    private static readonly Dictionary<string, ThemeSlot> ById =
        All.ToDictionary(slot => slot.Id, StringComparer.Ordinal);

    /// <summary>True when the id is a slot.</summary>
    public static bool IsSlot(string id) => ById.ContainsKey(id);

    /// <summary>The slot with this id, or null.</summary>
    public static ThemeSlot? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>
    /// The slots a theme must name: all but the shared ones, less the diagrams for a
    /// stock-diagram theme.
    /// </summary>
    public static IEnumerable<ThemeSlot> RequiredFor(bool stockDiagrams) =>
        All.Where(slot => !slot.Shared && !(stockDiagrams && slot.Group == DiagramsGroup));

    /// <summary>The shared slots, which <c>Shared/text-colors.json</c> names and no theme does.</summary>
    public static IEnumerable<ThemeSlot> SharedSlots => All.Where(slot => slot.Shared);

    private static ThemeSlot[] Callout(string kind, string name)
    {
        string fill = $"callout-{kind}-fill";
        string label = $"{string.Concat(kind[..1].ToUpperInvariant(), kind[1..])} callout";

        return
        [
            new($"callout-{kind}-bar", CalloutsGroup, $"{label} bar", $"{name}'s bar down the left edge."),
            new(fill, CalloutsGroup, $"{label} background", $"Behind {LowerFirst(name)}'s text."),
            new($"callout-{kind}-title", CalloutsGroup, $"{label} title", $"{name}'s title and icon.", new ContrastRule(fill, Contrast.Text)),
        ];
    }

    private static string LowerFirst(string text) =>
        string.Concat(text[..1].ToLowerInvariant(), text[1..]);
}
