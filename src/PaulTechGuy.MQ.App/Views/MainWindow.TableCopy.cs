// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using PaulTechGuy.MQ.Abstractions.Ui;
using PaulTechGuy.MQ.App.ViewModels;
using PaulTechGuy.MQ.Domain;
using Windows.Foundation;
using Windows.System;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// Copy Table As where it is not on the menu bar: the source pane's Table submenu, the preview's
/// right-click on a table, and the list Ctrl+Shift+Alt+C opens at the caret.
///
/// Every item reads and none writes, so none is registered with <c>Writes</c>: a read-only table
/// copies as readily as any other. The list at the caret is a plain menu with the format used last
/// focused, so Enter copies it, and a letter picks any other. WinUI draws no access keys on a menu
/// it did not open from the menu bar, so the letters are handled here and shown where a shortcut
/// would be.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly (TableCopyFormat Format, VirtualKey Key)[] TableCopyFormats =
    [
        (TableCopyFormat.Csv, VirtualKey.C),
        (TableCopyFormat.CsvSemicolon, VirtualKey.S),
        (TableCopyFormat.Tsv, VirtualKey.T),
        (TableCopyFormat.Markdown, VirtualKey.M),
    ];

    /// <summary>Copy Table As in the source pane's Table submenu, for the table at the caret.</summary>
    private MenuFlyoutSubItem? _sourceCopyTableItem;

    /// <summary>Copy Table As on the preview's menu, shown only over a table.</summary>
    private MenuFlyoutSubItem? _previewCopyTableItem;

    /// <summary>The preview table right-clicked, by its header's source line; -1 for none.</summary>
    private int _clickedTableLine = -1;

    /// <summary>The source pane's Copy Table As, for the top of its Table submenu.</summary>
    private MenuFlyoutSubItem BuildSourceCopyTableItem()
    {
        _sourceCopyTableItem = CopyTableSubmenu(
            format => ViewModel.CopyTableCommand.Execute(format.ToString()),
            () => ViewModel.SaveTableAsCsvCommand.Execute(null));

        return _sourceCopyTableItem;
    }

    /// <summary>
    /// The preview's Copy Table As, Save included: saving writes a file, not the document, and in
    /// Preview view this is the only way to it, since the Edit menu's items need a caret.
    /// </summary>
    private MenuFlyoutSubItem BuildPreviewCopyTableItem()
    {
        _previewCopyTableItem = CopyTableSubmenu(
            format => ViewModel.CopyPreviewTable(_clickedTableLine, format),
            () => _ = ViewModel.SavePreviewTableAsync(_clickedTableLine));
        _previewCopyTableItem.Visibility = Visibility.Collapsed;

        return _previewCopyTableItem;
    }

    private static MenuFlyoutSubItem CopyTableSubmenu(Action<TableCopyFormat> copy, Action? save)
    {
        var submenu = new MenuFlyoutSubItem { Text = "Copy Table As" };

        foreach ((TableCopyFormat format, _) in TableCopyFormats)
        {
            var item = new MenuFlyoutItem { Text = MainViewModel.TableCopyFormatName(format), Tag = format };

            item.Click += (_, _) => copy(format);
            submenu.Items.Add(item);
        }

        if (save is not null)
        {
            var saveItem = new MenuFlyoutItem { Text = "Save Table as CSV File..." };

            saveItem.Click += (_, _) => save();
            submenu.Items.Add(new MenuFlyoutSeparator());
            submenu.Items.Add(saveItem);
        }

        return submenu;
    }

    /// <summary>
    /// Brings both copies of the submenu up to date as a right-click opens: the source pane's
    /// title says how many rows a selection covers, and in either the format used last carries
    /// the shortcut that opens the list at the caret, as the color items carry theirs.
    /// </summary>
    private void FitCopyTableItems(PaneContextMenuEventArgs e)
    {
        _clickedTableLine = e.TableLine;

        if (e.Pane == EditorPane.Source && _sourceCopyTableItem is not null)
        {
            _sourceCopyTableItem.Text = ViewModel.CopyTableMenuTitle;
            MarkLastTableFormat(_sourceCopyTableItem);
        }

        if (e.Pane != EditorPane.Source && _previewCopyTableItem is not null)
        {
            Show(_previewCopyTableItem, e.TableLine >= 0);
            MarkLastTableFormat(_previewCopyTableItem);
        }
    }

    private void MarkLastTableFormat(MenuFlyoutSubItem submenu)
    {
        foreach (MenuFlyoutItem item in submenu.Items.OfType<MenuFlyoutItem>())
        {
            if (item.Tag is TableCopyFormat format)
            {
                item.KeyboardAcceleratorTextOverride = MainViewModel.TableCopyShortcut(format.ToString(), ViewModel.LastTableCopyFormat);
            }
        }
    }

    /// <summary>The source pane asked for Copy Table As at the caret.</summary>
    private void OnTableCopyRequested(object? sender, TableCopyRequestedEventArgs e)
    {
        if (!ViewModel.CanCopyTableAtCaret)
        {
            return;
        }

        var menu = new MenuFlyout();
        MenuFlyoutItem? last = null;
        var byKey = new Dictionary<VirtualKey, MenuFlyoutItem>();

        foreach ((TableCopyFormat format, VirtualKey key) in TableCopyFormats)
        {
            var item = new MenuFlyoutItem
            {
                Text = MainViewModel.TableCopyFormatName(format),
                KeyboardAcceleratorTextOverride = key.ToString(),
            };

            item.Click += (_, _) => ViewModel.CopyTableCommand.Execute(format.ToString());
            menu.Items.Add(item);
            byKey[key] = item;

            if (format == ViewModel.LastTableCopyFormat)
            {
                last = item;
            }
        }

        var save = new MenuFlyoutItem { Text = "Save Table as CSV File...", KeyboardAcceleratorTextOverride = "F" };

        save.Click += (_, _) => ViewModel.SaveTableAsCsvCommand.Execute(null);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(save);
        byKey[VirtualKey.F] = save;

        foreach ((VirtualKey key, MenuFlyoutItem item) in byKey)
        {
            item.KeyDown += (_, args) => PickByLetter(menu, byKey, args);
        }

        // The format used last has the keyboard, so Enter copies it as it did last time.
        menu.Opened += (_, _) => DispatcherQueue.TryEnqueue(() => last?.Focus(FocusState.Keyboard));

        // Back to the editor when the list closes, whichever way it closed.
        menu.Closed += (_, _) => _ = ViewModel.FocusEditorAsync();

        DispatcherQueue.TryEnqueue(() => menu.ShowAt(PreviewSurface, new FlyoutShowOptions
        {
            Position = new Point(e.X, e.Y),
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShowMode = FlyoutShowMode.Standard,
        }));
    }

    private static void PickByLetter(MenuFlyout menu, Dictionary<VirtualKey, MenuFlyoutItem> byKey, KeyRoutedEventArgs args)
    {
        if (!byKey.TryGetValue(args.Key, out MenuFlyoutItem? item))
        {
            return;
        }

        args.Handled = true;
        menu.Hide();

        // Run as a click would, through the item's own handler.
        var peer = new Microsoft.UI.Xaml.Automation.Peers.MenuFlyoutItemAutomationPeer(item);
        peer.Invoke();
    }
}
