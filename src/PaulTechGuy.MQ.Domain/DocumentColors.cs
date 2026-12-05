// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// The shared document colors one stretch of text wears: a text color and a background, by
/// palette name (<c>red</c>, <c>yellow</c>), either of which may be missing. What the format
/// painter copies and paints (docs/TextColor-Plan.md, section 8).
/// </summary>
public sealed record DocumentColors(string? Text, string? Fill)
{
    /// <summary>Neither kind: plain text.</summary>
    public bool IsEmpty => Text is null && Fill is null;
}

/// <summary>
/// What reading the colors at the cursor found: the colors, or the reason there are none to
/// read. Exactly one of the two is set.
/// </summary>
public sealed record ColorReading(DocumentColors? Colors, string? Refusal)
{
    public static ColorReading Of(DocumentColors colors) => new(colors, null);

    public static ColorReading Refused(string reason) => new(null, reason);
}
