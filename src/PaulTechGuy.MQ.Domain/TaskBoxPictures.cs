// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Domain;

/// <summary>
/// Draws the task boxes in markup going to the clipboard.
///
/// The shell cannot hand over the preview's box: it is an <c>&lt;input&gt;</c> drawn by the
/// stylesheet, and Word drops an input from pasted HTML. So the shell puts a placeholder
/// <c>&lt;img&gt;</c> in its place carrying whether the box is ticked, the color it was drawn in
/// and its size (taskBoxesAsPictures in app.js), and this fills in the picture from
/// <see cref="TaskBoxPicture"/>, the code that draws the Word export's boxes. The box is drawn
/// in one place, and a paste and an export of one list agree.
/// </summary>
public static partial class TaskBoxPictures
{
    /// <summary>Replaces each placeholder with the picture of its box.</summary>
    public static string Substitute(string html)
    {
        ArgumentNullException.ThrowIfNull(html);

        if (!html.Contains("data-mq-task-box", StringComparison.Ordinal))
        {
            return html;
        }

        Dictionary<(bool, string), string> drawn = [];

        return Placeholder().Replace(html, match =>
        {
            bool ticked = match.Groups["state"].Value == "ticked";
            string color = Attribute(match.Value, "data-mq-task-color");

            // A color the shell could not read: the box as a character, which says the same
            // thing without one, rather than a box in a color this would have to make up.
            if (!HexColor().IsMatch(color))
            {
                return ticked ? "☒" : "☐";
            }

            if (!drawn.TryGetValue((ticked, color), out string? source))
            {
                source = "data:image/png;base64," + Convert.ToBase64String(TaskBoxPicture.Png(ticked, color));
                drawn[(ticked, color)] = source;
            }

            int size = int.TryParse(Attribute(match.Value, "width"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)
                && width > 0
                    ? width
                    : 16;

            // Word sizes a picture from its width and height attributes, and sits it on the
            // baseline; the drop lowers it as far as the preview does.
            //
            // Then two spaces, written the way Word writes spaces it must keep: plain ones
            // collapse to one, which Word then drops after a picture, and non-breaking ones stay
            // non-breaking and show as circles to anyone showing formatting marks. Word reads
            // this span as two ordinary spaces; anything else reads what is in it. A tab, which
            // is what the Word export uses, went to the next default stop and was far too wide.
            int drop = (int)Math.Round(size * TaskBoxPicture.BaselineDrop);

            return string.Create(
                CultureInfo.InvariantCulture,
                $"<img src=\"{source}\" alt=\"{TaskBoxPicture.AltText(ticked)}\" width=\"{size}\" height=\"{size}\" style=\"vertical-align:-{drop}px\" />{WordSpace}");
        });
    }

    private const string WordSpace = "<span style='mso-spacerun:yes'>&nbsp; </span>";

    private static string Attribute(string tag, string name)
    {
        Match found = Regex.Match(tag, $@"\b{Regex.Escape(name)}=\x22(?<value>[^\x22]*)\x22", RegexOptions.IgnoreCase);

        return found.Success ? found.Groups["value"].Value : string.Empty;
    }

    [GeneratedRegex(@"<img\b[^>]*\bdata-mq-task-box=\x22(?<state>ticked|open)\x22[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
