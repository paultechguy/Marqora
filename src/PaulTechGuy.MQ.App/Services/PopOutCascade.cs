// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.App.Services;

/// <summary>
/// Where the next pop-out window - a diagram's or a picture's - lands relative to the main
/// window, shared by both kinds so the first picture window does not open exactly on top of
/// the first diagram window.
///
/// Successive windows step down and to the right, wrapping after a handful, which keeps a small
/// pile distinguishable without marching off the screen. Once every pop-out has closed the
/// stack starts again from the first slot.
/// </summary>
public sealed class PopOutCascade
{
    /// <summary>How far each window sits from the one before, in physical pixels.</summary>
    public const int Step = 32;

    private const int Wrap = 8;

    private int _next;
    private int _live;

    /// <summary>Takes the next slot. Pair it with <see cref="Release"/> when that window closes.</summary>
    /// <returns>The offset from the main window's corner, already including one step.</returns>
    public int Take()
    {
        int offset = Step + (Step * (_next % Wrap));

        _next++;
        _live++;

        return offset;
    }

    /// <summary>A pop-out closed; when it was the last, the next one starts the stack again.</summary>
    public void Release()
    {
        _live = Math.Max(0, _live - 1);

        if (_live == 0)
        {
            _next = 0;
        }
    }
}
