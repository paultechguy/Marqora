// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using PaulTechGuy.MQ.Domain;
using Windows.UI.Text;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// One heading in the outline panel.
///
/// A flat row rather than a node with children, as the folder panel's are: the tree is an
/// indent and a chevron, and a collapsed section's rows are simply not in the list.
///
/// Updated in place rather than replaced, so a row whose line or number moved, or whose section
/// was collapsed, keeps its container, and with it the selection and the keyboard's place.
/// </summary>
public sealed partial class OutlineRowViewModel : ObservableObject
{
    /// <summary>
    /// How far each heading level is pushed in.
    ///
    /// Small enough that six levels do not consume a panel that opens at 240, which is what
    /// a more generous step does: at 16 the deepest heading starts halfway across.
    /// </summary>
    private const double IndentPerLevel = 13;

    /// <summary>
    /// The gap between a row's number and its words: two non-breaking spaces, which is what
    /// the preview puts there, so the panel and the page are spaced alike.
    ///
    /// Written as a character rather than as ordinary spaces in a literal for two reasons:
    /// XAML's text layout collapses a run of spaces to one, and a gap that cannot be seen in
    /// the source is a gap the next person deletes by accident.
    /// </summary>
    private static readonly string NumberGap = new((char)0x00A0, 2);

    public OutlineRowViewModel(OutlineHeading heading)
    {
        ArgumentNullException.ThrowIfNull(heading);

        Heading = heading;
    }

    public OutlineRowViewModel(OutlineHeading heading, OutlineSectionRow section)
        : this(heading) => Section = section;

    /// <summary>The row's place in the tree, and whether its section can be and is expanded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExpand))]
    [NotifyPropertyChangedFor(nameof(IsExpanded))]
    [NotifyPropertyChangedFor(nameof(ChevronGlyph))]
    public partial OutlineSectionRow Section { get; set; }

    public bool CanExpand => Section.CanExpand;

    public bool IsExpanded => Section.IsExpanded;

    /// <summary>The folder panel's chevrons, or nothing for a section with nothing to show or hide.</summary>
    public string ChevronGlyph => !CanExpand ? string.Empty
        : IsExpanded ? ((char)0xE70D).ToString()
        : ((char)0xE76C).ToString();

    /// <summary>
    /// The heading the row was made from. Insert Reference hands it back to the view model,
    /// which wants the slug and the number together rather than the row's display strings.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Level))]
    [NotifyPropertyChangedFor(nameof(Text))]
    [NotifyPropertyChangedFor(nameof(Number))]
    [NotifyPropertyChangedFor(nameof(NumberLabel))]
    [NotifyPropertyChangedFor(nameof(CopyText))]
    [NotifyPropertyChangedFor(nameof(SourceLine))]
    [NotifyPropertyChangedFor(nameof(Indent))]
    [NotifyPropertyChangedFor(nameof(Weight))]
    [NotifyPropertyChangedFor(nameof(Tooltip))]
    public partial OutlineHeading Heading { get; set; }

    public int Level => Heading.Level;

    public string Text => Heading.Text;

    /// <summary>
    /// The section number, as "1.2.1", or empty when the document is not numbered or the
    /// heading sits above the level the count starts at.
    ///
    /// Apart from <see cref="Text"/> because the two are shown differently and searched
    /// differently: the number is dimmed, and the filter box matches only the words.
    /// </summary>
    public string Number => Heading.Number;

    /// <summary>The number as the row draws it, with the gap that holds it off the words.</summary>
    public string NumberLabel => Number.Length == 0 ? string.Empty : Number + NumberGap;

    /// <summary>
    /// What Copy puts on the clipboard: the row as it reads on screen.
    ///
    /// With an ordinary space rather than the pair the row is drawn with. Somewhere else is
    /// about to receive this, and a non-breaking space pasted into a document is a character
    /// that looks like a space until something wraps.
    /// </summary>
    public string CopyText => Number.Length == 0 ? Text : $"{Number} {Text}";

    /// <summary>Zero-based line in the markdown source, which is what the jump uses.</summary>
    public int SourceLine => Heading.SourceLine;

    /// <summary>Levels are 1-based, so an H1 sits flush against the panel's own padding.</summary>
    public Thickness Indent => new((Level - 1) * IndentPerLevel, 0, 0, 0);

    /// <summary>
    /// Top-level headings carry the document's shape and are what the eye should find first when
    /// the panel is scanned rather than read.
    /// </summary>
    public FontWeight Weight => Level == 1 ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>
    /// What the row says on hover: the level and the line, which the row itself has no room
    /// for and which are the two things that disambiguate two headings with the same words.
    /// </summary>
    public string Tooltip => $"H{Level}  ·  line {SourceLine + 1}";

    /// <summary>
    /// Falls back to the heading's own text if a row is ever shown without a template.
    /// A plain ToString here is a dump of the type name, which is what the results list in
    /// Find All learned to override for the same reason.
    /// </summary>
    public override string ToString() => Text;
}
