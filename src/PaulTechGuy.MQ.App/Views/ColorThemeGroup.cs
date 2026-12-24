// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.App.Views;

/// <summary>A heading in the color theme gallery and the cards under it.</summary>
public sealed partial class ColorThemeGroup(string title, IEnumerable<object> cards) : List<object>(cards)
{
    public string Title { get; } = title;
}
