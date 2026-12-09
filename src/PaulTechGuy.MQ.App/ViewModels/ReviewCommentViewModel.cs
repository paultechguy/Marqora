// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using CommunityToolkit.Mvvm.ComponentModel;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.ViewModels;

/// <summary>
/// One card in the comments sidebar.
///
/// A draft is a comment being written for the first time: it has a place in the preview and a
/// card with its box open, but the session does not hold it until Save, so a draft abandoned
/// with Cancel leaves nothing behind - not even a revision that would count as unshared.
/// </summary>
public sealed partial class ReviewCommentViewModel : ObservableObject
{
    public ReviewCommentViewModel(Guid id, ReviewAnchor anchor, string note, bool isDraft, ReviewCommentType type = ReviewCommentType.Info)
    {
        Id = id;
        Anchor = anchor;
        Note = note;
        EditText = note;
        Type = type;
        EditType = type;
        IsDraft = isDraft;
        IsEditing = isDraft;
    }

    public Guid Id { get; }

    public ReviewAnchor Anchor { get; }

    /// <summary>The passage, on one line, as the card quotes it; a diagram is named by its type instead.</summary>
    public string Quote => Anchor.IsDiagram
        ? $"Diagram ({Anchor.Quote})"
        : string.Join(' ', Anchor.Quote.Split((char[])['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));

    [ObservableProperty]
    public partial int Number { get; set; }

    [ObservableProperty]
    public partial string Note { get; set; }

    /// <summary>What the edit box holds, apart from <see cref="Note"/> until Save.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    public partial string EditText { get; set; }

    /// <summary>The type as saved. For a draft, the type it will be saved with.</summary>
    [ObservableProperty]
    public partial ReviewCommentType Type { get; set; }

    /// <summary>
    /// The type the card shows: <see cref="Type"/> while it is read, and the type being chosen while
    /// its box is open, apart from <see cref="Type"/> until Save, as <see cref="EditText"/> is
    /// from <see cref="Note"/>. Cancel puts it back.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TypeLabel))]
    [NotifyPropertyChangedFor(nameof(TypeName))]
    public partial ReviewCommentType EditType { get; set; }

    /// <summary>The chip's words.</summary>
    public string TypeLabel => ReviewCommentTypes.Label(EditType);

    /// <summary>The chip's name for a screen reader, and its tooltip.</summary>
    public string TypeName => $"Comment type: {TypeLabel}";

    /// <summary>Whether the chip is changed by typing a type in the box, so the flyout shows its shortcuts.</summary>
    public bool ShowsTypeShortcuts => IsEditing;

    [ObservableProperty]
    public partial bool IsDraft { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing))]
    [NotifyPropertyChangedFor(nameof(ShowsTypeShortcuts))]
    [NotifyPropertyChangedFor(nameof(ShowsMoreLink))]
    public partial bool IsEditing { get; set; }

    /// <summary>How many lines a card being read shows before "Show more".</summary>
    public const int ShortNoteLines = 6;

    /// <summary>
    /// Whether the reader chose Show more on this card. Kept for as long as the card is, so a
    /// long note opened once stays open while the review goes on.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoteMaxLines))]
    [NotifyPropertyChangedFor(nameof(MoreLabel))]
    [NotifyPropertyChangedFor(nameof(MoreGlyph))]
    [NotifyPropertyChangedFor(nameof(ShowsMoreLink))]
    public partial bool IsNoteExpanded { get; set; }

    /// <summary>
    /// Whether the note runs past <see cref="ShortNoteLines"/> on the card, as the card last
    /// measured it. Only the view can tell, by laying the note out; it says so here.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMoreLink))]
    public partial bool IsNoteLong { get; set; }

    /// <summary>The reading face's line limit; 0 is none.</summary>
    public int NoteMaxLines => IsNoteExpanded ? 0 : ShortNoteLines;

    public string MoreLabel => IsNoteExpanded ? "Show less" : "Show more";

    /// <summary>The link's chevron: down to open the card, up to close it (Segoe Fluent ChevronDown, ChevronUp).</summary>
    public string MoreGlyph => IsNoteExpanded ? ((char)0xE70E).ToString() : ((char)0xE70D).ToString();

    /// <summary>The link shows on a card being read whose note is cut, or was opened.</summary>
    public bool ShowsMoreLink => IsViewing && (IsNoteLong || IsNoteExpanded);

    /// <summary>
    /// A card coming back from its box, by Save or Cancel, shows its note short again, however it
    /// was showing when Edit was chosen, and is measured again: a long note is cut at six lines
    /// with Show more under it, and one that now fits has no link.
    /// </summary>
    partial void OnIsEditingChanged(bool value)
    {
        if (!value)
        {
            IsNoteExpanded = false;
        }
    }

    /// <summary>
    /// Whether Save has something to save: the box holds more than whitespace. A comment of
    /// nothing is not one, so Save stays grayed rather than accepting it and quietly doing nothing.
    /// </summary>
    public bool CanSave => !string.IsNullOrWhiteSpace(EditText);

    /// <summary>The other half of <see cref="IsEditing"/>, for the card's reading face.</summary>
    public bool IsViewing => !IsEditing;

    /// <summary>
    /// Whether the preview could not find this comment's passage when it last drew the review.
    /// The comment is kept; it only has nowhere on the page to show.
    /// </summary>
    [ObservableProperty]
    public partial bool IsMissing { get; set; }

    /// <summary>Whether the pointer is over this comment in the preview, or over its card.</summary>
    [ObservableProperty]
    public partial bool IsHighlighted { get; set; }
}
