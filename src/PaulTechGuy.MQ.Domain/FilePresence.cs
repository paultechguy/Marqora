// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Whether a remembered file can be found (docs/Bookmarks-Plan.md, D11).
///
/// Two kinds of missing, because they deserve different answers. A file whose drive answers and
/// which is not there has gone; one on a drive or share that does not answer may only be away for
/// now, and dropping what was remembered about it would lose it for good the first time Marqora
/// opened away from the network.
/// </summary>
public enum FilePresence
{
    /// <summary>The file is there, or nobody has looked yet.</summary>
    Present,

    /// <summary>The drive or share answers, and the file is not on it.</summary>
    NotFound,

    /// <summary>The drive or share does not answer, so nobody can tell.</summary>
    NotReachable,
}
