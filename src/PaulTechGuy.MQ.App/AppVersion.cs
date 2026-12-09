// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using PaulTechGuy.MQ.Services;

namespace PaulTechGuy.MQ.App;

/// <summary>
/// The version of the running build, in one place.
///
/// Read once: it comes from an attribute baked into the assembly, and both the About box and
/// the first-run check would otherwise reach for it their own way and be free to disagree. How it
/// is read lives in <see cref="ProductVersion"/>, which marqora-cli reads its own version through
/// too, so the two executables of one build cannot report different versions.
/// </summary>
internal static class AppVersion
{
    public static string Current { get; } = ProductVersion.Of(typeof(AppVersion).Assembly);

    /// <summary>
    /// What this process is running as, not what the zip was called, so the x64 build on an ARM
    /// PC says x64. The About box and the splash screen both show it, and nothing else in the app
    /// says which of the two is installed.
    /// </summary>
    public static string Architecture { get; } =
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            System.Runtime.InteropServices.Architecture.Arm64 => "ARM64",
            var other => other.ToString(),
        };
}
