// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Ui;
using Windows.Graphics;
using Windows.UI;

namespace PaulTechGuy.MQ.App.Views;

/// <summary>
/// The splash screen: the logo, the name, and the facts about the build that someone reporting
/// a problem needs - version, architecture, license and where the project lives - shown while
/// the main window is being built.
///
/// The one window besides <see cref="MainWindow"/> that does not derive from
/// <see cref="PaletteWindow"/>, deliberately. Everything that base owns is wrong for this: it
/// has no owner, because it is up before the main window exists; it remembers no placement,
/// because it always opens in the middle of the display; and it has no caption to theme,
/// because it has no caption. The *Secondary windows* section of docs/Architecture.md records
/// the exception.
///
/// The design is fixed rather than following Light/Dark: a splash is the app's face, and it
/// looks the same every launch. Its colors are Marqora's teal, darkened here rather than
/// written out as new hex values, so changing <see cref="AccentColors"/> changes this too.
///
/// It stays at least <see cref="MinimumShown"/>, and longer only if the main window takes
/// longer than that to come up. A click closes it early. Keys are not taken: the main window
/// has focus underneath it, so someone who starts typing at once types into the app.
/// </summary>
internal sealed class SplashWindow : Window
{
    /// <summary>Long enough to read the version line, short enough not to be in the way.</summary>
    public static readonly TimeSpan MinimumShown = TimeSpan.FromSeconds(2.5);

    private const int LogicalWidth = 600;

    private const int LogicalHeight = 340;

    private const int LogoSize = 128;

    /// <summary>
    /// The most the first frame is waited for. A splash that cannot draw - a missing logo, a
    /// display driver having a bad day - must never hold up the app it is announcing.
    /// </summary>
    private static readonly TimeSpan FirstFrameLimit = TimeSpan.FromMilliseconds(600);

    private readonly Stopwatch _shown = new();
    private readonly Image? _logo;

    private bool _closed;
    private bool _mainWindowReady;
    private bool _clickedBeforeReady;

    public SplashWindow()
    {
        Title = "Marqora";

        _logo = AppImages.Logo(LogoSize) is { } source
            ? new Image { Source = source, Width = LogoSize, Height = LogoSize }
            : null;

        var root = BuildContent(_logo);
        root.PointerPressed += (_, _) => OnClicked();
        Content = root;

        Closed += (_, _) => _closed = true;

        ConfigureWindow();
    }

    /// <summary>
    /// Shows the splash in the middle of the display that holds <paramref name="near"/> - where
    /// the main window is about to open - or of the primary display when there is no such
    /// place. Returns once the splash has drawn, so the work that follows on this thread does
    /// not leave an empty frame on screen while it runs.
    /// </summary>
    public async Task ShowAsync(RectInt32? near)
    {
        Place(near);
        Activate();
        _shown.Start();

        await FirstFrameAsync().ConfigureAwait(true);
    }

    /// <summary>
    /// Called once the main window is up. Closes the splash when it has been shown for
    /// <see cref="MinimumShown"/>, or at once if it already has, or if it was clicked while
    /// the main window was still being built.
    /// </summary>
    public async Task CloseWhenDueAsync()
    {
        _mainWindowReady = true;

        TimeSpan remaining = MinimumShown - _shown.Elapsed;

        if (!_clickedBeforeReady && remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining).ConfigureAwait(true);
        }

        Dismiss();
    }

    /// <summary>Closes the splash now. Safe to call more than once.</summary>
    public void Dismiss()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        Close();
    }

    /// <summary>
    /// Before the main window is up a click is remembered rather than acted on: closing the
    /// only window the app has would end the process on its way in.
    /// </summary>
    private void OnClicked()
    {
        if (_mainWindowReady)
        {
            Dismiss();
        }
        else
        {
            _clickedBeforeReady = true;
        }
    }

    private void ConfigureWindow()
    {
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;

            // Above the main window as it comes up behind it. Only for these few seconds.
            presenter.IsAlwaysOnTop = true;

            // A border and no title bar: Windows 11 still rounds the corners and draws the
            // shadow, which a window without a border loses.
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }
    }

    private void Place(RectInt32? near)
    {
        DisplayArea display = near is { } rect
            ? DisplayArea.GetFromRect(rect, DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;

        RectInt32 work = display.WorkArea;

        // Sized for the display it will be shown on, not the one the hidden window was made on.
        double scale = DisplayScale.AtPoint(work.X + (work.Width / 2), work.Y + (work.Height / 2));

        int width = Math.Min((int)Math.Round(LogicalWidth * scale), work.Width);
        int height = Math.Min((int)Math.Round(LogicalHeight * scale), work.Height);

        AppWindow.MoveAndResize(new RectInt32(
            work.X + ((work.Width - width) / 2),
            work.Y + ((work.Height - height) / 2),
            width,
            height));
    }

    /// <summary>
    /// Waits for the logo to decode and a frame to be drawn with it, within
    /// <see cref="FirstFrameLimit"/>. The main window is built on this thread straight
    /// afterward, and nothing is drawn while that runs.
    /// </summary>
    private async Task FirstFrameAsync()
    {
        Task limit = Task.Delay(FirstFrameLimit);

        if (_logo is not null)
        {
            var decoded = new TaskCompletionSource();
            _logo.ImageOpened += (_, _) => decoded.TrySetResult();
            _logo.ImageFailed += (_, _) => decoded.TrySetResult();

            await Task.WhenAny(decoded.Task, limit).ConfigureAwait(true);
        }

        var rendered = new TaskCompletionSource();

        void OnRendered(object? sender, RenderedEventArgs args)
        {
            CompositionTarget.Rendered -= OnRendered;
            rendered.TrySetResult();
        }

        CompositionTarget.Rendered += OnRendered;

        await Task.WhenAny(rendered.Task, limit).ConfigureAwait(true);

        CompositionTarget.Rendered -= OnRendered;
    }

    private static Grid BuildContent(Image? logo)
    {
        Color teal = AccentColors.Light;

        var root = new Grid
        {
            RequestedTheme = ElementTheme.Dark,

            // Deep teal at the top left to nearly black at the bottom right. The light teal
            // of the logo's disc stands out against either end.
            Background = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0),
                EndPoint = new Windows.Foundation.Point(1, 1),
                GradientStops =
                {
                    new GradientStop { Color = Darken(teal, 0.42), Offset = 0 },
                    new GradientStop { Color = Darken(teal, 0.16), Offset = 1 },
                },
            },
        };

        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // A hairline of the lifted teal along the top edge.
        var rule = new Border { Height = 3, Background = new SolidColorBrush(AccentColors.Dark) };
        Grid.SetRow(rule, 0);
        root.Children.Add(rule);

        var hero = BuildHero(logo);
        Grid.SetRow(hero, 1);
        root.Children.Add(hero);

        var facts = BuildFacts();
        Grid.SetRow(facts, 2);
        root.Children.Add(facts);

        return root;
    }

    private static StackPanel BuildHero(Image? logo)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(44, 0, 32, 0),
            Spacing = 28,
        };

        if (logo is not null)
        {
            row.Children.Add(logo);
        }

        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };

        words.Children.Add(new TextBlock
        {
            Text = "Marqora",
            FontFamily = new FontFamily("Segoe UI Variable Display"),
            FontSize = 48,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Colors.White),
        });

        words.Children.Add(new TextBlock
        {
            Text = "Markdown viewer and editor for Windows 11",
            FontSize = 16,
            Foreground = new SolidColorBrush(Colors.White),
            Opacity = 0.85,
        });

        words.Children.Add(new TextBlock
        {
            Text = "Private by design · No account · No cloud",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(AccentColors.Dark),
            Margin = new Thickness(0, 10, 0, 0),
        });

        row.Children.Add(words);
        return row;
    }

    /// <summary>
    /// The strip along the bottom. Every fact in it is read from where it is already kept:
    /// the version and architecture from <see cref="AppVersion"/>, the license and copyright
    /// from <see cref="AboutDialog"/>, the address from <see cref="ProjectLinks"/>.
    /// </summary>
    private static Border BuildFacts()
    {
        var grid = new Grid { ColumnSpacing = 24 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 2 };

        left.Children.Add(Fact($"Version {AppVersion.Current} · {AppVersion.Architecture}", 12.5, 0.92));
        left.Children.Add(Fact($"{AboutDialog.Licence} · {AboutDialog.Copyright}", 12, 0.65));

        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var address = Fact(ShortAddress(ProjectLinks.RepositoryUrl), 12, 0.65);
        address.VerticalAlignment = VerticalAlignment.Bottom;
        address.HorizontalAlignment = HorizontalAlignment.Right;

        Grid.SetColumn(address, 1);
        grid.Children.Add(address);

        return new Border
        {
            // Black over the gradient, to set the strip apart without a line. Chrome, not a
            // document color, so the alpha is no trouble to anything that leaves the app.
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)),
            Padding = new Thickness(44, 14, 32, 16),
            Child = grid,
        };
    }

    private static TextBlock Fact(string text, double size, double opacity) => new()
    {
        Text = text,
        FontSize = size,
        Opacity = opacity,
        Foreground = new SolidColorBrush(Colors.White),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    /// <summary>The address without its scheme: it is there to be read, not clicked.</summary>
    private static string ShortAddress(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed)
            ? parsed.Host + parsed.AbsolutePath.TrimEnd('/')
            : url;

    /// <summary>The color scaled toward black, keeping its hue: 1 leaves it, 0 is black.</summary>
    private static Color Darken(Color color, double keep) => Color.FromArgb(
        0xff,
        (byte)Math.Round(color.R * keep),
        (byte)Math.Round(color.G * keep),
        (byte)Math.Round(color.B * keep));
}
