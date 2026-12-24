// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using PaulTechGuy.MQ.Ui;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The list rows App.xaml draws, for the lists built in code. Apart from <see cref="MqStyles"/>
/// because they wear Marqora's teal, whose brushes only the app has.
/// </summary>
internal static class MqRowStyles
{
    /// <summary>
    /// A row in a list that is navigated rather than edited, selected plainly enough to be
    /// found while the keyboard is somewhere else.
    /// </summary>
    public static Style ListRow => MqStyles.Style("MqListRowStyle");

    /// <summary>
    /// The folder panel's row: the list row's plate, with the teal bar on the active document
    /// (the "Active" state) rather than on selection.
    /// </summary>
    public static Style TreeRow => MqStyles.Style("MqTreeRowStyle");

    /// <summary>As <see cref="MqStyles.Verify"/>, for these.</summary>
    public static void Verify()
    {
        _ = ListRow;
        _ = TreeRow;
    }
}
