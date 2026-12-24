// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using PaulTechGuy.MQ.App.Services;
using PaulTechGuy.MQ.Rendering;
using PaulTechGuy.MQ.Repositories;
using PaulTechGuy.MQ.Themes;
using Serilog;
using Serilog.Extensions.Logging;
using Windows.ApplicationModel.Activation;

namespace PaulTechGuy.MQ.ThemeManager;

public static partial class Program
{
    /// <summary>The id of a theme to open on, as Marqora names one it could not use.</summary>
    [GeneratedRegex("--theme[ =]\"?([a-z0-9-]+)")]
    private static partial Regex ThemeArgument();

    [STAThread]
    public static void Main(string[] args)
    {
        var paths = new AppPaths();
        paths.EnsureCreated();

        // A browser folder of its own: Marqora may be running, and two programs that start
        // WebView2 with different options cannot share one.
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(paths.DataDirectory, "WebView2-Themes"));

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(
                Path.Combine(paths.LogDirectory, "theme-manager-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatProvider: CultureInfo.InvariantCulture)
            .CreateLogger();

        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();

            if (HandedOver())
            {
                return;
            }

            Run(paths, ThemeIn(string.Join(' ', args)));
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "The theme manager stopped unexpectedly.");
            throw;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    private static void Run(AppPaths paths, string? openOn)
    {
        using var loggers = new SerilogLoggerFactory(Log.Logger);
        using var drafts = new ThemeDraftStore(paths.ThemeDraftsDirectory, loggers.CreateLogger<ThemeDraftStore>());

        ThemeCatalog builtIn = ThemeCatalog.Load();

        using var desk = new ThemeDesk(
            builtIn,
            new ThemeLibrary(builtIn, paths.ThemesDirectory, loggers.CreateLogger<ThemeLibrary>()),
            drafts,
            new ThemeInstaller(builtIn, paths.ThemesDirectory, loggers.CreateLogger<ThemeInstaller>()));

        ThemesApp? app = null;
        DispatcherQueue? ui = null;

        AppInstance.GetCurrent().Activated += (_, activation) =>
        {
            string? theme = ThemeIn((activation.Data as ILaunchActivatedEventArgs)?.Arguments);

            ui?.TryEnqueue(() => app?.Window?.ComeForward(theme));
        };

        Application.Start(parameters =>
        {
            ui = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(ui));

            app = new ThemesApp(() => new ManagerWindow(
                desk,
                paths,
                new RecycleBin(loggers.CreateLogger<RecycleBin>()),
                new ThemePreview(
                    new WebAssetProvider(paths, loggers.CreateLogger<WebAssetProvider>()),
                    new MarkdigMarkdownRenderer(loggers.CreateLogger<MarkdigMarkdownRenderer>()),
                    loggers.CreateLogger<ThemePreview>()),
                openOn,
                loggers.CreateLogger<ManagerWindow>()));
        });
    }

    /// <summary>
    /// True when the manager is already open, having asked it to come forward. Two would each
    /// hold the same drafts and write over one another.
    /// </summary>
    private static bool HandedOver()
    {
        AppActivationArguments activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        AppInstance first = AppInstance.FindOrRegisterForKey("PaulTechGuy.Marqora.Themes");

        if (first.IsCurrent)
        {
            return false;
        }

        // Only the program somebody last used may put a window in front, and that is this one.
        // The open manager cannot come forward until it has been given the right.
        _ = AllowSetForegroundWindow(first.ProcessId);

        // On a pool thread: this one has no message pump for the call to come back through.
        if (!Task.Run(async () => await first.RedirectActivationToAsync(activation)).Wait(TimeSpan.FromSeconds(10)))
        {
            Log.Warning("The open theme manager did not answer.");
        }

        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    private static string? ThemeIn(string? arguments) =>
        ThemeArgument().Match(arguments ?? string.Empty) is { Success: true } match ? match.Groups[1].Value : null;
}
