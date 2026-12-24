// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Abstractions;
using PaulTechGuy.MQ.Abstractions.Services;
using PaulTechGuy.MQ.App;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;
using PaulTechGuy.MQ.Ui;
using Windows.Graphics;
using Windows.System;

namespace PaulTechGuy.MQ.ThemeManager;

/// <summary>
/// The theme manager: the themes, one theme's colors, and a document drawn in them.
///
/// The window decides nothing about themes. <see cref="ThemeDesk"/> does the work and
/// <see cref="ThemeRules"/> judges it; this shows what they say and passes on what was asked.
/// </summary>
public sealed partial class ManagerWindow : Window
{
    private const int DesignWidth = 1320;
    private const int DesignHeight = 860;
    private const int MinimumWidth = 980;
    private const int MinimumHeight = 620;

    private const string PlacementFile = "theme-manager.json";

    private static readonly Guid ImportFolder = new("0d3d4b8e-6a55-4c3e-9f0b-6d6f1c9a2e71");
    private static readonly Guid ExportFolder = new("7f2a1c94-3b0d-4d8a-8a4e-52c1e07b9d36");

    private readonly ThemeDesk _desk;
    private readonly IAppPaths _paths;
    private readonly IRecycleBin _recycleBin;
    private readonly ThemePreview _preview;
    private readonly ILogger _logger;

    private readonly Grid _root = new();
    private readonly ListView _themes = Parts.List("Themes");
    private readonly ListView _colors = Parts.List("Colors");

    private readonly Button _new;
    private readonly Button _edit;
    private readonly Button _rename;
    private readonly Button _import;
    private readonly Button _export;
    private readonly Button _showInFolder;
    private readonly Button _delete;

    private readonly TextBlock _name = new() { FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _description = Parts.Caption();
    private readonly ToggleButton _light = new() { Style = MqStyles.Style("MqSegmentStyle") };
    private readonly ToggleButton _dark = new() { Style = MqStyles.Style("MqSegmentStyle") };
    private readonly CheckBox _onlyFailing = new() { Content = "Only what needs fixing", MinWidth = 0, IsChecked = false };

    private readonly TextBox _filter = new() { PlaceholderText = "Filter colors" };

    private readonly TextBlock _slotName = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
    private readonly TextBlock _slotMeaning = Parts.Caption();
    private readonly TextBox _hex = new() { Width = 104, MaxLength = 9 };
    private readonly DropDownButton _choose = new() { Content = "Choose", Style = MqStyles.CommandDropDown };
    private readonly ColorPicker _picker = new()
    {
        IsAlphaEnabled = false,
        IsColorChannelTextInputVisible = false,
        IsHexInputVisible = false,

        // Brightness in the box and hue on the slider. The other way round, which is how the
        // control comes, the box keeps the brightness it was given: from black, all of it is black.
        ColorSpectrumShape = ColorSpectrumShape.Box,
        ColorSpectrumComponents = ColorSpectrumComponents.SaturationValue,
    };
    private readonly Flyout _pickerFlyout = new() { Placement = FlyoutPlacementMode.Top };
    private readonly Button _suggest = new() { Content = "Use Suggested", Style = MqStyles.CommandButton };
    private readonly Button _reset = new() { Content = "Reset", Style = MqStyles.CommandButton };
    private readonly TextBlock _slotProblems = new() { Style = MqStyles.ErrorText, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _slotControls = new() { Orientation = Orientation.Horizontal, Spacing = MqStyles.ButtonGroupSpacing };

    // In place of the controls when the theme is not a draft: grayed ones look broken.
    private readonly StackPanel _readOnly = new() { Spacing = 10 };
    private readonly TextBlock _readOnlyText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _startEditing = new() { Style = MqStyles.CommandButton };
    private readonly StackPanel _slotPane = new() { Spacing = 8, Padding = new Thickness(12, 10, 12, 12) };

    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _install = new() { Content = "Install" };
    private readonly Button _fixAll = new() { Content = "Fix All Suggested" };
    private readonly Button _undoFix = new() { Content = "Undo Fix All" };

    private ThemeEntry? _entry;
    private ThemeDraft? _beforeFix;

    /// <summary>The draft, and the Fix All that could be undone, as the color picker opened on them.</summary>
    private (ThemeDraft Draft, ThemeDraft? Fix)? _beforePick;
    private PaletteMode _mode = PaletteMode.Light;
    private string? _slot;
    private string? _openOn;

    /// <summary>What the footer says after a command, until the next change. Empty for how the theme is doing.</summary>
    private string _said = string.Empty;

    /// <summary>Whether <see cref="_said"/> is about something that went wrong.</summary>
    private bool _saidProblem;

    /// <summary>True while controls are being filled, whose events are then nobody's doing.</summary>
    private bool _filling;

    /// <summary>True while a command runs, dialogs included. One at a time.</summary>
    private bool _busy;

    private bool _closing;

    public ManagerWindow(
        ThemeDesk desk,
        IAppPaths paths,
        IRecycleBin recycleBin,
        ThemePreview preview,
        string? openOn,
        ILogger<ManagerWindow> logger)
    {
        _desk = desk;
        _paths = paths;
        _recycleBin = recycleBin;
        _preview = preview;
        _openOn = openOn;
        _logger = logger;

        _new = Parts.Tool("New from This...", () => Run(NewAsync));
        _edit = Parts.Tool("Edit", () => Run(EditAsync));
        _rename = Parts.Tool("Rename...", () => Run(RenameAsync));
        _import = Parts.Tool("Import...", () => Run(ImportAsync));
        _export = Parts.Tool("Export...", () => Run(ExportAsync));
        _showInFolder = Parts.Tool("Show in Folder", ShowInFolder);
        _delete = Parts.Tool("Delete...", () => Run(DeleteAsync));

        Title = "Marqora Theme Manager";
        Content = _root;

        Build();
        Wire();
        DressWindow();
    }

    // ------------------------------------------------------------------- layout

    private void Build()
    {
        Parts.Rows(_root, GridLength.Auto, Parts.Star, GridLength.Auto);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Padding = new Thickness(8, 7, 8, 7) };

        foreach (Button tool in new[] { _new, _edit, _rename, _import, _export, _showInFolder, _delete })
        {
            tools.Children.Add(tool);
        }

        Parts.Put(_root, tools);

        var panes = new Grid();
        Parts.Columns(panes, new GridLength(220), new GridLength(484), Parts.Star);
        Parts.Put(panes, _themes, column: 0);
        Parts.Put(panes, BuildColors(), column: 1);
        Parts.Put(panes, _preview.View, column: 2);
        Parts.Put(_root, panes, row: 1);

        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);

        var footer = new Grid { Padding = new Thickness(14, 10, 14, 10), ColumnSpacing = 16 };
        Parts.Columns(footer, Parts.Star, GridLength.Auto);
        Parts.Put(footer, _status, column: 0);
        Parts.Put(footer, CommandFooter.Commit(_install, _fixAll, _undoFix), column: 1);
        Parts.Put(_root, footer, row: 2);
    }

    private Grid BuildColors()
    {
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        modes.Children.Add(_light);
        modes.Children.Add(_dark);

        var bar = new Grid();
        Parts.Columns(bar, Parts.Star, GridLength.Auto);
        Parts.Put(bar, modes, column: 0);
        Parts.Put(bar, _onlyFailing, column: 1);

        var heading = new StackPanel { Spacing = 6, Padding = new Thickness(12, 6, 12, 8) };
        _description.TextWrapping = TextWrapping.Wrap;
        heading.Children.Add(_name);
        heading.Children.Add(_description);
        heading.Children.Add(bar);
        heading.Children.Add(_filter);

        AutomationProperties.SetName(_filter, "Filter the colors");
        AutomationProperties.SetName(_hex, "Color as #rrggbb");

        var use = new Button { Content = "Use This Color" };
        use.Click += (_, _) => _pickerFlyout.Hide();
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => CancelPick();

        var picking = new StackPanel { Spacing = 12 };
        picking.Children.Add(_picker);
        picking.Children.Add(CommandFooter.Commit(use, cancel));
        CommandFooter.WireKeys(picking, onEnter: _pickerFlyout.Hide, onEscape: CancelPick);

        _pickerFlyout.Content = picking;
        _pickerFlyout.Opening += (_, _) => _beforePick = _entry?.Draft is { } draft ? (draft, _beforeFix) : null;
        _choose.Flyout = _pickerFlyout;

        _slotControls.Children.Add(_hex);
        _slotControls.Children.Add(_choose);
        _slotControls.Children.Add(_suggest);
        _slotControls.Children.Add(_reset);

        _readOnly.Children.Add(_readOnlyText);
        _readOnly.Children.Add(_startEditing);

        _slotMeaning.TextWrapping = TextWrapping.Wrap;
        _slotPane.Children.Add(_slotName);
        _slotPane.Children.Add(_slotMeaning);
        _slotPane.Children.Add(_slotControls);
        _slotPane.Children.Add(_slotProblems);
        _slotPane.Children.Add(_readOnly);

        var pane = new Grid();
        Parts.Rows(pane, GridLength.Auto, Parts.Star, GridLength.Auto);
        Parts.Put(pane, heading, row: 0);
        Parts.Put(pane, _colors, row: 1);
        Parts.Put(pane, _slotPane, row: 2);

        return pane;
    }

    private void Wire()
    {
        _themes.SelectionChanged += (_, _) =>
        {
            if (!_filling && _themes.SelectedItem is ListViewItem { Tag: ThemeEntry entry })
            {
                Open(entry);
            }
        };

        _themes.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.F2 && _rename.IsEnabled)
            {
                e.Handled = true;
                Run(RenameAsync);
            }
            else if (e.Key == VirtualKey.Delete && _delete.IsEnabled)
            {
                e.Handled = true;
                Run(DeleteAsync);
            }
        };

        _colors.SelectionChanged += (_, _) =>
        {
            if (!_filling && _colors.SelectedItem is ColorRowView view)
            {
                _slot = view.Row.Slot.Id;
                ShowSlot();
            }
        };

        _light.Click += (_, _) => SetMode(PaletteMode.Light);
        _dark.Click += (_, _) => SetMode(PaletteMode.Dark);
        _onlyFailing.Click += (_, _) => FillColors();
        _filter.TextChanged += (_, _) => FillColors();
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape && _filter.Text.Length > 0)
            {
                e.Handled = true;
                _filter.Text = string.Empty;
            }
        };

        _picker.ColorChanged += (_, e) =>
        {
            if (!_filling)
            {
                SetColor($"#{e.NewColor.R:x2}{e.NewColor.G:x2}{e.NewColor.B:x2}");
            }
        };

        // As it is typed, once it is a whole color. Three digits only count when the typing is
        // done: they are also the first half of six.
        _hex.TextChanged += (_, _) =>
        {
            if (!_filling && _hex.Text.Trim().TrimStart('#').Length == 6 && ColorRow.ReadHex(_hex.Text) is { } hex)
            {
                SetColor(hex, typed: true);
            }
        };
        _hex.LostFocus += (_, _) => FinishTyping();
        _hex.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                FinishTyping();
            }
        };

        _startEditing.Click += (_, _) => Run(_entry?.CanEdit == true ? EditAsync : NewAsync);

        // A longer message leaves the list less room, and the color it is about could go out of
        // view. Queued, because the list is in the middle of being laid out here.
        _slotPane.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height > e.PreviousSize.Height)
            {
                DispatcherQueue.TryEnqueue(() => ScrollTo(_colors, _colors.SelectedItem));
            }
        };

        _suggest.Click += (_, _) => UseSuggestion();
        _reset.Click += (_, _) => ResetColor();

        _install.Click += (_, _) => Run(InstallAsync);
        _fixAll.Click += (_, _) => Run(FixAllAsync);
        _undoFix.Click += (_, _) =>
        {
            if (_beforeFix is { } before && _entry?.Draft is not null)
            {
                Change(before, "The colors are back as they were before Fix All.");
            }
        };

        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated && !_busy && _entry is not null)
            {
                _ = RefreshAsync();
            }
        };

        AppWindow.Closing += OnClosing;
    }

    // ------------------------------------------------------------------- window

    private void DressWindow()
    {
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "ThemeManagerLogo.ico");

        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        // Marqora's own Light or Dark, read and never written: the file is Marqora's.
        _root.RequestedTheme = SettingsFile.ReadOrDefault(_paths.SettingsFilePath).Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

        _root.ActualThemeChanged += (_, _) => Paint();
        Paint();

        _mode = _root.ActualTheme == ElementTheme.Dark ? PaletteMode.Dark : PaletteMode.Light;

        void Paint()
        {
            AppTheme theme = _root.ActualTheme == ElementTheme.Dark ? AppTheme.Dark : AppTheme.Light;

            _root.Background = WindowChrome.SurfaceBrush(theme);
            WindowChrome.ApplyTitleBarTheme(AppWindow.TitleBar, theme);
        }
    }

    /// <summary>Shows the window, then reads the themes and starts the preview.</summary>
    public async void Open()
    {
        RestorePlacement();
        Activate();

        // Again now it is up: activating a window for the first time drops its caption colors.
        WindowChrome.ApplyTitleBarTheme(AppWindow.TitleBar, _root.ActualTheme == ElementTheme.Dark ? AppTheme.Dark : AppTheme.Light);

        try
        {
            _status.Text = "Reading the themes...";
            await Task.Run(_desk.Refresh);

            FillThemes(EntryFor(_openOn) ?? _desk.Entries[0]);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The themes could not be read.");
            Tell($"The themes could not be read. {ex.Message}", problem: true);
        }

        await _preview.StartAsync();
    }

    /// <summary>A second launch: this window instead of another one.</summary>
    /// <param name="themeId">A theme to show, when the launch named one.</param>
    public async void ComeForward(string? themeId)
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }

        Activate();

        // Activate alone does not raise a window that another process asked for. The second
        // launch passed its right to the foreground on, so this is allowed.
        _ = SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));

        if (themeId is not null && !_busy)
        {
            _openOn = themeId;
            await RefreshAsync();
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void RestorePlacement()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = MinimumWidth;
            presenter.PreferredMinimumHeight = MinimumHeight;
        }

        WindowPlacement? saved = null;

        try
        {
            string path = Path.Combine(_paths.DataDirectory, PlacementFile);
            saved = File.Exists(path) ? JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "The window's last position could not be read.");
        }

        if (saved is { HasPosition: true, Width: >= MinimumWidth, Height: >= MinimumHeight })
        {
            RectInt32 work = DisplayArea.GetFromRect(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height), DisplayAreaFallback.Nearest).WorkArea;

            AppWindow.MoveAndResize(new RectInt32(
                WindowSizing.KeepInside(saved.X, saved.Width, work.X, work.Width),
                WindowSizing.KeepInside(saved.Y, saved.Height, work.Y, work.Height),
                saved.Width,
                saved.Height));
        }
        else
        {
            RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = DisplayScale.Of(WinRT.Interop.WindowNative.GetWindowHandle(this));
            (int width, int height) = WindowSizing.FirstOpen(DesignWidth, DesignHeight, MinimumWidth, MinimumHeight, scale, work.Width, work.Height);

            AppWindow.MoveAndResize(new RectInt32(work.X + ((work.Width - width) / 2), work.Y + ((work.Height - height) / 2), width, height));
        }

        if (saved?.IsMaximized == true)
        {
            (AppWindow.Presenter as OverlappedPresenter)?.Maximize();
        }
    }

    private void SavePlacement()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized)
        {
            return;
        }

        var placement = new WindowPlacement
        {
            X = AppWindow.Position.X,
            Y = AppWindow.Position.Y,
            Width = AppWindow.Size.Width,
            Height = AppWindow.Size.Height,
            IsMaximized = presenter.State == OverlappedPresenterState.Maximized,
        };

        try
        {
            File.WriteAllText(Path.Combine(_paths.DataDirectory, PlacementFile), JsonSerializer.Serialize(placement));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "The window's position could not be saved.");
        }
    }

    /// <summary>
    /// Waits for the last edit to reach the disk. If it cannot, the window stays and says so,
    /// once: closing it again closes it.
    /// </summary>
    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closing)
        {
            return;
        }

        args.Cancel = true;
        _closing = true;
        SavePlacement();

        try
        {
            await _desk.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A draft could not be saved on the way out.");
            SayProblem($"Your last change could not be saved. {ex.Message} Close the window again to close it anyway.");
            return;
        }

        _preview.Close();
        Close();
    }

    // --------------------------------------------------------------- theme list

    private ThemeEntry? EntryFor(string? themeId) => themeId is null
        ? null
        : _desk.Entries.FirstOrDefault(entry => entry.Kind == ThemeEntryKind.Yours
            && (entry.Theme?.Id == themeId || Path.GetFileNameWithoutExtension(entry.Path) == themeId))
            ?? _desk.Entries.FirstOrDefault(entry => entry.Kind == ThemeEntryKind.BuiltIn && entry.Theme?.Id == themeId);

    /// <summary>Reads the folders again, for a change made outside this window, and shows it if there was one.</summary>
    private async Task RefreshAsync()
    {
        try
        {
            string before = Fingerprint();
            await Task.Run(_desk.Refresh);

            ThemeEntry? wanted = EntryFor(_openOn);

            if (!_busy && (wanted is not null || Fingerprint() != before))
            {
                FillThemes(wanted ?? Same(_entry) ?? _desk.Entries[0]);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The themes could not be read again.");
        }
    }

    private string Fingerprint() => string.Join('\n', _desk.Entries
        .Where(entry => entry.IsYours)
        .Select(entry => $"{entry.Key}|{entry.Note}|{(entry.Theme is { } theme ? ThemeWriter.Write(theme) : string.Empty)}"));

    private ThemeEntry? Same(ThemeEntry? entry) => _desk.Entries.FirstOrDefault(other => other.Key == entry?.Key);

    private void FillThemes(ThemeEntry select)
    {
        _filling = true;
        _openOn = null;
        _themes.Items.Clear();

        ThemeEntryKind? heading = null;

        foreach (ThemeEntry entry in _desk.Entries)
        {
            if (entry.Kind != heading)
            {
                heading = entry.Kind;
                _themes.Items.Add(Parts.Heading(entry.Kind switch
                {
                    ThemeEntryKind.Draft => "Drafts",
                    ThemeEntryKind.Yours => "Your themes",
                    _ => "Built-in",
                }));
            }

            var item = new ListViewItem { MinHeight = 34, Padding = new Thickness(10, 4, 10, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Label(item, entry);
            _themes.Items.Add(item);

            if (entry.Key == select.Key)
            {
                _themes.SelectedItem = item;
            }
        }

        _filling = false;

        ScrollTo(_themes, _themes.SelectedItem);
        Open(select);
    }

    /// <summary>
    /// Scrolls a list that has just been filled. Laid out first: until then it has no idea
    /// where its items are, and asking does nothing.
    /// </summary>
    private static void ScrollTo(ListView list, object? item)
    {
        if (item is not null)
        {
            list.UpdateLayout();
            list.ScrollIntoView(item);
        }
    }

    private static void Label(ListViewItem item, ThemeEntry entry)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = entry.Name, TextTrimming = TextTrimming.CharacterEllipsis });

        if (entry.Note.Length > 0)
        {
            TextBlock note = Parts.Caption(entry.Note);

            if (entry.Problems.Count > 0)
            {
                note.Style = MqStyles.ErrorCaptionText;
            }

            text.Children.Add(note);
        }

        item.Content = text;
        item.Tag = entry;
        AutomationProperties.SetName(item, entry.Note.Length > 0 ? $"{entry.Name}, {entry.Note}" : entry.Name);
    }

    // ------------------------------------------------------------- the one open

    private void Open(ThemeEntry entry)
    {
        bool another = entry.Key != _entry?.Key;

        _entry = entry;

        if (another)
        {
            _beforeFix = null;
            Note(string.Empty);
        }

        _name.Text = entry.Name;
        _description.Text = entry.Theme?.Description ?? string.Empty;

        FillColors();
        ShowState();
        ShowPreview();
    }

    private void SetMode(PaletteMode mode)
    {
        _mode = mode;
        FillColors();
        ShowState();
        ShowPreview();
    }

    private void ShowPreview()
    {
        if (_entry?.Theme is { } theme)
        {
            _preview.Show(theme, _mode);
        }
    }

    private void FillColors()
    {
        _filling = true;
        _colors.Items.Clear();

        ColorRowView? selected = null;

        if (_entry is { Theme: { } theme } entry)
        {
            string? group = null;

            foreach (ColorRow row in ColorRow.For(theme, _mode, entry.Problems))
            {
                if ((_onlyFailing.IsChecked == true && row.Problems.Count == 0) || !row.Matches(_filter.Text))
                {
                    continue;
                }

                if (row.Slot.Group != group)
                {
                    group = row.Slot.Group;
                    _colors.Items.Add(Parts.Heading(group));
                }

                var view = new ColorRowView(row);
                _colors.Items.Add(view);

                if (row.Slot.Id == _slot || selected is null)
                {
                    selected = view;
                }
            }

            if (theme.UsesStockDiagrams && _onlyFailing.IsChecked != true
                && ThemeSlots.DiagramsGroup.Contains(_filter.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                _colors.Items.Add(Parts.Heading(ThemeSlots.DiagramsGroup));
                _colors.Items.Add(Parts.Remark("This theme leaves diagrams in their standard colors."));
            }

            if (_colors.Items.Count == 0)
            {
                string mode = _mode == PaletteMode.Dark ? "Dark" : "Light";

                _colors.Items.Add(Parts.Remark(_filter.Text.Trim() switch
                {
                    "" => $"Nothing needs fixing in {mode}.",
                    var filter when _onlyFailing.IsChecked == true => $"Nothing that needs fixing in {mode} matches \"{filter}\".",
                    var filter => $"No color matches \"{filter}\".",
                }));
            }
        }

        _colors.SelectedItem = selected;

        // Kept when a filter finds nothing, to come back to when it is cleared.
        _slot = selected?.Row.Slot.Id ?? _slot;
        _filling = false;

        ShowSlot();
        ScrollTo(_colors, selected);
    }

    /// <summary>The selected color, its rules, and what can be done about it.</summary>
    /// <param name="typed">Leaves the box alone, because the change came from someone typing in it.</param>
    private void ShowSlot(bool typed = false)
    {
        ColorRow? row = (_colors.SelectedItem as ColorRowView)?.Row;

        _slotPane.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;

        if (row is null || _entry?.Theme is not { } theme)
        {
            return;
        }

        ThemeDraft? draft = _entry.Draft;

        _filling = true;
        _slotName.Text = row.Slot.Label;
        _slotMeaning.Text = row.Slot.Meaning;

        // For the plainest colors the two are the same words, which once is enough of.
        _slotMeaning.Visibility = row.Slot.Meaning.TrimEnd('.') == row.Slot.Label ? Visibility.Collapsed : Visibility.Visible;
        _slotProblems.Text = string.Join("\n", row.Problems.Select(finding => finding.Message));
        _slotProblems.Visibility = row.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (!typed)
        {
            _hex.Text = row.Hex ?? string.Empty;
        }

        if (row.Hex is { } hex)
        {
            _picker.Color = HexColor.Parse(hex, nameof(ColorRow));
        }

        _filling = false;

        _hex.IsReadOnly = draft is null;
        _slotControls.Visibility = draft is null ? Visibility.Collapsed : Visibility.Visible;
        _readOnly.Visibility = draft is null ? Visibility.Visible : Visibility.Collapsed;

        if (draft is null)
        {
            _readOnlyText.Text = _entry.CanEdit
                ? "To change this theme's colors, edit a copy. Marqora keeps using the installed one until you install the changes."
                : "Built-in themes can't be changed.";
            _startEditing.Content = _entry.CanEdit ? "Edit This Theme" : "New from This...";
        }

        _suggest.IsEnabled = draft is not null && row.Problems.Count > 0 && ThemeSuggestions.For(theme, _mode, row.Slot.Id) is not null;
        _reset.IsEnabled = draft is not null
            && draft.Start.PaletteFor(_mode).TryGet(row.Slot.Id, out string start)
            && start != row.Hex;
    }

    /// <summary>The counts, the footer and which commands apply.</summary>
    private void ShowState()
    {
        if (_entry is not { } entry)
        {
            return;
        }

        int light = ColorRow.Failing(entry.Problems, PaletteMode.Light);
        int dark = ColorRow.Failing(entry.Problems, PaletteMode.Dark);

        _light.Content = light > 0 ? $"Light ({light})" : "Light";
        _dark.Content = dark > 0 ? $"Dark ({dark})" : "Dark";
        AutomationProperties.SetName(_light, light > 0 ? $"Light, {light} to fix" : "Light");
        AutomationProperties.SetName(_dark, dark > 0 ? $"Dark, {dark} to fix" : "Dark");
        _light.IsChecked = _mode == PaletteMode.Light;
        _dark.IsChecked = _mode == PaletteMode.Dark;

        bool open = !_busy;
        ThemeDraft? draft = entry.Draft;

        _new.IsEnabled = open && entry.Theme is not null;
        _edit.IsEnabled = open && entry.CanEdit;
        _startEditing.IsEnabled = open;
        _rename.IsEnabled = open && (draft is not null || entry.CanEdit);
        _import.IsEnabled = open;
        _export.IsEnabled = open && entry.IsYours && entry.Theme is not null;
        _showInFolder.IsEnabled = open && entry.Path is not null;
        _delete.IsEnabled = open && entry.IsYours;

        _install.IsEnabled = open && draft is not null && entry.Problems.Count == 0;
        _fixAll.IsEnabled = open && draft is not null && light + dark > 0;
        _undoFix.Visibility = draft is not null && _beforeFix is not null ? Visibility.Visible : Visibility.Collapsed;

        if (_said.Length > 0)
        {
            Tell(_said, _saidProblem);
        }
        else
        {
            Tell(Describe(entry, light, dark), entry.Problems.Count > 0);
        }
    }

    private static string Describe(ThemeEntry entry, int light, int dark)
    {
        // The ones about the file or the name. A color's own are told on its row.
        string others = string.Join(" ", entry.Problems.Where(finding => finding.Slot is null).Select(finding => finding.Message));

        string colors = (light, dark) switch
        {
            (0, 0) => string.Empty,
            _ => $"{light + dark} {(light + dark == 1 ? "color" : "colors")} to fix: {light} in Light, {dark} in Dark. ",
        };

        return entry switch
        {
            { Theme: null } => $"This file can't be opened. {others}".TrimEnd(),
            { Kind: ThemeEntryKind.BuiltIn } => "Built-in themes can't be changed. Choose New from This to start one of your own.",
            { Kind: ThemeEntryKind.Yours, Problems.Count: 0 } => "Installed. Choose Edit to change it.",
            { Kind: ThemeEntryKind.Yours } => $"Marqora can't use this theme as it is. {colors}{others} Choose Edit to fix it.".Replace("  ", " ", StringComparison.Ordinal),
            { Problems.Count: 0 } => "Every color passes. Your changes are saved in this draft. Choose Install to use them in Marqora.",
            _ => $"{colors}{others}".TrimEnd(),
        };
    }

    /// <summary>Puts a line in the footer, and has a screen reader say it when it is a new one.</summary>
    private void Tell(string text, bool problem)
    {
        _status.Style = problem ? MqStyles.ErrorText : null;

        if (_status.Text == text)
        {
            return;
        }

        _status.Text = text;
        FrameworkElementAutomationPeer.CreatePeerForElement(_status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>What the footer says next time it is filled.</summary>
    private void Note(string text, bool problem = false)
    {
        _said = text;
        _saidProblem = problem;
    }

    private void SayProblem(string text)
    {
        Note(text, problem: true);
        ShowState();
    }

    // ------------------------------------------------------------------ editing

    /// <summary>Takes a changed draft in, everywhere it shows, and writes it.</summary>
    private async void Change(ThemeDraft draft, string said = "", ThemeDraft? undo = null, bool typed = false)
    {
        try
        {
            Task saved = _desk.ChangeAsync(draft);

            Note(said);
            _beforeFix = undo;
            _entry = _desk.Entries.First(entry => entry.Draft?.DraftId == draft.DraftId);

            if (_themes.SelectedItem is ListViewItem item)
            {
                Label(item, _entry);
            }

            // In place: the row stays selected, and one just put right stays in the filtered
            // list until it is filled again, rather than vanishing from under the pointer.
            Dictionary<string, ColorRow> rows = ColorRow.For(_entry.Theme!, _mode, _entry.Problems).ToDictionary(row => row.Slot.Id, StringComparer.Ordinal);

            foreach (ColorRowView view in _colors.Items.OfType<ColorRowView>())
            {
                view.Show(rows[view.Row.Slot.Id]);
            }

            ShowSlot(typed);
            ShowState();
            ShowPreview();

            await saved;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A draft could not be saved.");
            SayProblem($"This change could not be saved. {ex.Message}");
        }
    }

    private void SetColor(string hex, bool typed = false)
    {
        if (_entry?.Draft is { } draft && _slot is { } slot
            && !(draft.Current.PaletteFor(_mode).TryGet(slot, out string now) && now == hex))
        {
            Change(draft.WithChosen(_mode, slot, hex), typed: typed);
        }
    }

    /// <summary>Closes the picker and puts back the color it opened on.</summary>
    private void CancelPick()
    {
        _pickerFlyout.Hide();

        if (_beforePick is var (draft, fix) && _entry?.Draft is { } now && now.DraftId == draft.DraftId && now != draft)
        {
            Change(draft, undo: fix);
        }
    }

    private void FinishTyping()
    {
        if (!_hex.IsReadOnly && ColorRow.ReadHex(_hex.Text) is { } hex)
        {
            SetColor(hex);
        }

        // Puts back what the color is, whether that was taken or was no color at all.
        ShowSlot();
    }

    private void UseSuggestion()
    {
        // Not marked as chosen by hand: Fix All may move it again if its background changes.
        if (_entry?.Draft is { } draft && _slot is { } slot && ThemeSuggestions.For(draft.Current, _mode, slot) is { } hex)
        {
            Change(draft with { Current = draft.Current.WithColor(_mode, slot, hex) });
        }
    }

    private void ResetColor()
    {
        if (_entry?.Draft is { } draft && _slot is { } slot)
        {
            Change(draft.WithReset(_mode, slot));
        }
    }

    // ----------------------------------------------------------------- commands

    /// <summary>Runs a command, one at a time, and says what stopped it if something did.</summary>
    private async void Run(Func<Task> command)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        ShowState();

        try
        {
            await command();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A command failed.");
            Note($"That did not work. {ex.Message}", problem: true);
        }
        finally
        {
            _busy = false;
            ShowState();
        }
    }

    private void Show(ThemeDraft draft, string said = "")
    {
        FillThemes(_desk.Entries.First(entry => entry.Draft?.DraftId == draft.DraftId));
        Note(said);
    }

    private async Task NewAsync()
    {
        ColorTheme theme = _entry!.Theme!;

        if (await ManagerDialogs.AskNameAsync(
                _root,
                $"New theme from \"{theme.Name}\"",
                "Create",
                _desk.NameForCopy(theme),
                theme.Description,
                (name, description) => _desk.CheckText(name, description, null)) is { } answer)
        {
            Show(await _desk.NewFromAsync(theme, answer.Name, answer.Description));
        }
    }

    private async Task EditAsync() => Show(await _desk.EditAsync(_entry!));

    private async Task RenameAsync()
    {
        ThemeEntry entry = _entry!;
        string? replaces = entry.Draft is { } draft ? draft.Replaces : entry.Theme!.Id;

        if (await ManagerDialogs.AskNameAsync(
                _root,
                $"Rename \"{entry.Name}\"",
                "Rename",
                entry.Name,
                entry.Theme!.Description,
                (name, description) => _desk.CheckText(name, description, replaces)) is { } answer)
        {
            Show(
                await _desk.RenameAsync(entry, answer.Name, answer.Description),
                entry.Draft is null ? "Renamed in a draft. Install it to change the theme in Marqora." : string.Empty);
        }
    }

    private async Task ImportAsync()
    {
        if (Win32Dialogs.OpenFile(WinRT.Interop.WindowNative.GetWindowHandle(this), "Import a theme", [".json"], "Marqora themes", ImportFolder) is not { } path)
        {
            return;
        }

        ThemeImport import = await _desk.ReadImportAsync(path);

        if (import.Theme is not { } theme)
        {
            await ManagerDialogs.TellAsync(_root, "This file can't be imported", Path.GetFileName(path), import.Problems.Select(finding => finding.Message));
            return;
        }

        bool? update = import.Installed is { } installed
            ? await ManagerDialogs.AskImportAsync(_root, installed.Name, _desk.DraftFor(installed.Id) is not null)
            : false;

        if (update is { } asUpdate)
        {
            Show(asUpdate ? await _desk.ImportAsUpdateAsync(theme, import.Installed!) : await _desk.ImportAsNewAsync(theme));
        }
    }

    private async Task ExportAsync()
    {
        ColorTheme theme = _entry!.Theme!;

        if (Win32Dialogs.SaveFile(
                WinRT.Interop.WindowNative.GetWindowHandle(this),
                "Export the theme",
                theme.Id + ".json",
                [".json"],
                "Marqora themes",
                ExportFolder) is { } path)
        {
            await ThemeDesk.ExportAsync(theme, path);
            Note($"Saved a copy as {path}.");
        }
    }

    private async Task DeleteAsync()
    {
        ThemeEntry entry = _entry!;
        AppSettings marqora = SettingsFile.ReadOrDefault(_paths.SettingsFilePath);
        string? id = entry.Kind == ThemeEntryKind.Yours ? entry.Theme?.Id : null;

        string text = entry.Draft is { Replaces: not null }
            ? "This deletes the draft. The installed theme stays as it is."
            : entry.Kind == ThemeEntryKind.Draft
                ? "This draft has not been installed anywhere."
                : id is not null && marqora.ColorTheme == id
                    ? "Marqora is using this theme now. Your documents will go back to the Default theme."
                    : id is not null && marqora.ExportColorTheme == id
                        ? "Marqora uses this theme for exports. They will go back to the theme on the screen."
                        : "Marqora will no longer offer it.";

        string where = _recycleBin.Forecast(entry.Path!).WillRecycle
            ? "It goes to the Recycle Bin."
            : "This drive has no Recycle Bin, so it can't be brought back.";

        if (!await ManagerDialogs.ConfirmLossAsync(_root, $"Delete \"{entry.Name}\"?", $"{text} {where}", "Delete"))
        {
            return;
        }

        string? failed = await _desk.DeleteAsync(entry, _recycleBin);

        FillThemes(Same(entry) ?? _desk.Entries[0]);
        Note(failed ?? $"Deleted \"{entry.Name}\".", problem: failed is not null);
    }

    private void ShowInFolder()
    {
        if (_entry?.Path is { } path)
        {
            try
            {
                using Process? explorer = Process.Start("explorer.exe", $"/select,\"{path}\"");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                _logger.LogWarning(ex, "The folder could not be opened.");
                SayProblem("The folder could not be opened.");
            }
        }
    }

    private async Task FixAllAsync()
    {
        ThemeDraft draft = _entry!.Draft!;
        ThemeFix fix = await Task.Run(() => ThemeSuggestions.FixAll(draft.Current, draft.Chosen));
        int left = fix.Remaining.Where(finding => finding.Slot is not null).Select(finding => (finding.Mode, finding.Slot)).Distinct().Count();

        if (fix.Changes.Count == 0)
        {
            await ManagerDialogs.TellAsync(
                _root,
                "Nothing was changed",
                "The colors left to fix are ones you set yourself, or have no suggestion. Select each one to see what it needs.");
            return;
        }

        string rest = left == 0
            ? "Every color will then pass."
            : $"{left} {(left == 1 ? "color" : "colors")} will be left for you: ones you set yourself, or with no suggestion.";

        if (await ManagerDialogs.ConfirmAsync(
                _root,
                "Fix All Suggested",
                $"These colors change to the nearest ones that pass. {rest}",
                fix.Changes.Select(change => $"{ThemeSlots.Find(change.Slot)!.Label} ({change.Mode}): {change.From} to {change.To}"),
                fix.Changes.Count == 1 ? "Change 1 Color" : $"Change {fix.Changes.Count} Colors"))
        {
            Change(draft with { Current = fix.Theme }, undo: draft);
        }
    }

    private async Task InstallAsync()
    {
        ThemeDraft draft = _entry!.Draft!;
        ThemeInstallResult result = await _desk.InstallAsync(draft);

        if (result.ChangedSince
            && await ManagerDialogs.ConfirmLossAsync(
                _root,
                $"Replace \"{draft.Start.Name}\"?",
                "The installed theme has changed since this draft was started. Installing the draft replaces those changes.",
                "Replace"))
        {
            result = await _desk.InstallAsync(draft, replaceChanged: true);
        }

        if (result.Theme is { } theme)
        {
            FillThemes(EntryFor(theme.Id)!);
            Note($"Installed \"{theme.Name}\". Marqora has it now, under View > Color Theme.");
        }
        else if (result.Findings.Count > 0)
        {
            await ManagerDialogs.TellAsync(_root, "The theme was not installed", "It does not pass every check.", result.Findings.Select(finding => finding.Message));
        }
    }
}
