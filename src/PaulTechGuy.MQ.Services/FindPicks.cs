// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Services;

/// <summary>One result picked in Find All, on its way to the editor.</summary>
public sealed class FindPick
{
    internal FindPick(object target, bool focusEditor)
    {
        Target = target;
        FocusEditor = focusEditor;
    }

    internal object Target { get; }

    /// <summary>Whether the text is to be given the keyboard.</summary>
    public bool FocusEditor { get; }

    /// <summary>The tab it was shown in, once it has been.</summary>
    public Guid? ShownIn { get; private set; }

    public void Shown(Guid documentId) => ShownIn = documentId;
}

/// <summary>
/// Which picked result is the one that counts.
///
/// Opening a file takes as long as its disk does, and opening always brings the file to the front.
/// Without this, a slow file picked first would come up over the match picked after it, while the
/// list still had the later one selected. The newest pick wins, whether its file was open or not.
///
/// Belongs to the UI thread.
/// </summary>
public sealed class FindPicks
{
    public FindPick? Newest { get; private set; }

    /// <summary>
    /// Records a pick as the newest. Picking the same result again before it has been shown keeps
    /// the keyboard request of either: a double-click is a click and then a double-click, and
    /// whichever arrives last must not undo the other.
    /// </summary>
    public FindPick Begin(object target, bool focusEditor)
    {
        ArgumentNullException.ThrowIfNull(target);

        bool waiting = Newest is { ShownIn: null, FocusEditor: true } newest && newest.Target.Equals(target);

        return Newest = new FindPick(target, focusEditor || waiting);
    }

    public bool IsNewest(FindPick pick) => ReferenceEquals(pick, Newest);
}
