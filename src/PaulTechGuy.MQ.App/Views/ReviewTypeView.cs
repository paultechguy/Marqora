// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using PaulTechGuy.MQ.Domain;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// What a comment card's type chip binds to.
///
/// The chip's dot is five dots, one per type, each filled with its type's brush through
/// {ThemeResource} in the card's XAML, and all but one collapsed. That is roundabout on purpose:
/// a brush chosen in code resolves against the application's theme rather than the one the user
/// picked in Marqora (see MqAccentBrushes), while a ThemeResource in the template follows the
/// window - so the choosing is done by visibility, and the coloring is left to XAML.
/// </summary>
internal static class ReviewTypeView
{
    /// <summary>Visible when <paramref name="shown"/> is the type named by <paramref name="dot"/>.</summary>
    public static Visibility Dot(ReviewCommentType shown, string dot) =>
        Enum.TryParse(dot, out ReviewCommentType type) && type == shown ? Visibility.Visible : Visibility.Collapsed;
}
