// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Which of the two shared document colors a color command sets: the text's own color
/// (<c>mq-red</c>) or the color behind it (<c>mq-bg-yellow</c>). A span carries at most one of
/// each, so picking one kind never disturbs the other.
/// </summary>
public enum ColorKind
{
    /// <summary>The color of the letters.</summary>
    Text,

    /// <summary>The color behind the letters.</summary>
    Fill,
}
