// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>Which shape a Folio takes on disk.</summary>
public enum FolioForm
{
    /// <summary>
    /// A folder of files. The form for somewhere that is going to be worked in - another
    /// machine, a backup, a repository.
    /// </summary>
    Folder = 0,

    /// <summary>One zip. The form for sending sources.</summary>
    Zip = 1,

    /// <summary>
    /// One HTML file: every document rendered into a single page that opens in any browser,
    /// offline, with nothing installed.
    ///
    /// The form for a reader who may not have Marqora, which is most readers - so it is what
    /// the dialog opens on.
    /// </summary>
    SingleFile = 2,
}

/// <summary>
/// What the author settled on in the preflight.
///
/// Only the documents they left ticked, and which shape they asked for. The plan is made again
/// from this, rather than the dialog handing back the one it was showing: unticking a document
/// changes which images travel and which links now point outside, so a plan built from a
/// different selection would describe a Folio nobody asked for.
/// </summary>
public sealed record FolioChoice
{
    /// <summary>The documents to include, by absolute path.</summary>
    public required IReadOnlyList<string> DocumentPaths { get; init; }

    public required FolioForm Form { get; init; }

    /// <summary>
    /// The width past which images are reduced on the way out, or zero to send them as they are.
    ///
    /// Zero is the default and the conservative answer: it is the only setting in this dialog
    /// that loses something, and what a Folio hands back when it is unpacked is whatever went
    /// into it - so a reduced picture is reduced for good.
    /// </summary>
    public int MaxImageWidth { get; init; }

    /// <summary>
    /// Whether to fetch the pictures this Folio references by web address, and carry them inside
    /// it rather than leaving the address for the reader's browser to chase.
    ///
    /// False is the default, and the default is the product: Marqora does not go to the network
    /// unless somebody standing at this dialog, looking at a list of the sites involved, asks it
    /// to. Nothing here is remembered between Folios - like <see cref="MaxImageWidth"/> this is
    /// answered once per share, which is what keeps it a decision rather than a mode.
    ///
    /// Note what the false case does <em>not</em> mean. The addresses still travel, written
    /// exactly as the author wrote them, and whoever opens the Folio has their browser fetch
    /// them. Off moves the network call onto the reader; it does not remove it.
    /// </summary>
    public bool FetchRemoteImages { get; init; }

    /// <summary>
    /// The order to remember for the next Folio, or null when it was not changed. Handed back
    /// rather than saved by the window, because the author can still cancel after it has closed,
    /// when asked where the Folio should go.
    /// </summary>
    public FolioOrderChoice? NewOrder { get; init; }

    /// <summary>
    /// The documents to open unticked next time, by path, including closed ones left out of an
    /// earlier Folio. Handed back to be saved for the same reason as <see cref="NewOrder"/>.
    /// </summary>
    public IReadOnlyList<string> LeftOut { get; init; } = [];
}

/// <summary>What the Folio window's Order box was left at, and the dragged order behind it.</summary>
/// <param name="Order">What puts the documents in order.</param>
/// <param name="Arrangement">The dragged order, by path, or null when there is none to keep.</param>
public sealed record FolioOrderChoice(FolioOrder Order, List<string>? Arrangement);
