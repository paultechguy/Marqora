// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using Microsoft.UI.Xaml;
using PaulTechGuy.MQ.Ui;
using Serilog;

namespace PaulTechGuy.MQ.ThemeManager;

public partial class ThemesApp : Application
{
    private readonly Func<ManagerWindow> _build;

    public ThemesApp(Func<ManagerWindow> build)
    {
        _build = build;

        InitializeComponent();

        UnhandledException += (_, e) => Log.Error(e.Exception, "Unhandled exception in the theme manager.");
    }

    /// <summary>The one window, once there is one. Read by a second launch, which brings it forward.</summary>
    internal ManagerWindow? Window { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MqStyles.Verify();

        Window = _build();
        Window.Open();
    }
}
