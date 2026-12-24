// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.App.Views;
using PaulTechGuy.MQ.Ui;
using Serilog;

namespace PaulTechGuy.MQ.App;

/// <summary>
/// Application object. Owns the DI host for the process lifetime and opens the main window.
/// </summary>
public partial class App : Application
{
    private readonly IHost _host;
    private readonly ActivationRouter _router;
    private readonly IReadOnlyList<string> _startupFiles;

    private MainWindow? _window;

    public App(IHost host, ActivationRouter router, IReadOnlyList<string> startupFiles)
    {
        _host = host;
        _router = router;
        _startupFiles = startupFiles;

        Services = host.Services;

        InitializeComponent();

        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>
    /// Resolved services. XAML-constructed types cannot take constructor injection, so a
    /// small number of them reach the container through here; everything else is injected.
    /// </summary>
    public static IServiceProvider Services { get; private set; } = null!;

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Before the window is shown, so it can open where it was left. Activated first and
        // placed later, it flashed at Windows' default spot on the primary display before moving
        // to the one it belongs on. The view model's own load waits for this one rather than
        // reading the file again; a failure is left for it to meet, as it always has.
        bool settingsLoaded;

        try
        {
            await Services.GetRequiredService<PaulTechGuy.MQ.Abstractions.Services.ISettingsService>().InitializeAsync();
            settingsLoaded = true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Settings could not be read before the window was shown.");
            settingsLoaded = false;
        }

        // Before any window is built, and before MqRowStyles.Verify below, which resolves the style
        // that uses these: Marqora's teal is stated in C# because the webshell is posted it too,
        // so the brushes XAML paints a selected list row with are put into the theme dictionaries
        // here rather than written out a second time in App.xaml.
        MqAccentBrushes.Install();

        // Also before any window is built. The shared styles are looked up by name from code,
        // and a name that no longer resolves would otherwise surface as a control quietly wearing
        // the stock style in whichever flyout happened to be opened first. This turns that into a
        // failure at launch, naming the key.
        MqStyles.Verify();
        MqRowStyles.Verify();

        // Up before the main window is built, which is the part of a launch worth covering,
        // and after the settings, which say whether to show it and on which display.
        SplashWindow? splash = await ShowSplashAsync();

        MainWindow window = Services.GetRequiredService<MainWindow>();

        _window = window;
        _window.Closed += OnWindowClosed;

        if (settingsLoaded)
        {
            _window.RestoreWindowPlacement();
        }

        _window.Activate();

        // The spell service is COM, and building the checker is the expensive part of using it.
        // Warming it here puts that cost on a pool thread just after the window appears rather
        // than inside the first render - and keeps the object on a pool thread, which is where
        // every later call to it comes from. Deliberately not awaited: nothing waits on spelling.
        _ = Services.GetRequiredService<WindowsSpellingEngine>().WarmUpAsync();

        // What a Folio share left in the temp folder when the process stopped before it could
        // clear up - pictures from a review page among it. Once, off the UI thread; a folder a
        // share in another window is still using is locked, and left alone.
        Microsoft.Extensions.Logging.ILogger scratchLogger = Services
            .GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>()
            .CreateLogger(typeof(PaulTechGuy.MQ.Services.FolioScratch).FullName!);
        _ = Task.Run(() => PaulTechGuy.MQ.Services.FolioScratch.SweepStale(scratchLogger));

        if (_startupFiles.Count > 0)
        {
            Log.Information("Opening {Count} file(s) from the command line.", _startupFiles.Count);
            window.OpenAtStartup(_startupFiles);
        }

        // Files from later launches arrive here. Anything that queued while the window was
        // being built is delivered as soon as this hands over a destination.
        _router.Attach(window.OpenFromActivation);

        if (splash is not null)
        {
            // Closed with the main window too, should that go first: left behind, it would
            // keep the process alive for the rest of its few seconds.
            window.Closed += (_, _) => splash.Dismiss();
            _ = splash.CloseWhenDueAsync();
        }
    }

    /// <summary>
    /// Shows the splash screen unless Preferences turned it off, centered on the display the
    /// main window is about to open on. Returns null when there is none, and when showing it
    /// failed: a splash is never a reason for the app not to start.
    /// </summary>
    private static async Task<SplashWindow?> ShowSplashAsync()
    {
        PaulTechGuy.MQ.Domain.AppSettings settings = Services
            .GetRequiredService<PaulTechGuy.MQ.Abstractions.Services.ISettingsService>()
            .Current;

        if (!settings.ShowSplashScreen)
        {
            return null;
        }

        PaulTechGuy.MQ.Domain.WindowPlacement placement = settings.Window;

        Windows.Graphics.RectInt32? near = placement.HasPosition
            ? new Windows.Graphics.RectInt32(placement.X, placement.Y, placement.Width, placement.Height)
            : null;

        SplashWindow? splash = null;

        try
        {
            splash = new SplashWindow();
            await splash.ShowAsync(near);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The splash screen could not be shown.");
        }

        // One that failed part way is still handed back rather than closed here: before the
        // main window exists it is the app's only window, and closing that ends the process.
        // It goes with the others, once the main window is up.
        return splash;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        // Give the debounced settings writer a chance to land before the process ends.
        try
        {
            _host.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            _host.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Shutdown did not complete cleanly.");
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception: {Message}", e.Message);

        // Keeping the window alive is nearly always better than losing the open document.
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e) =>
        Log.Fatal(e.ExceptionObject as Exception, "Unhandled exception on a background thread.");

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unobserved task exception.");
        e.SetObserved();
    }
}
