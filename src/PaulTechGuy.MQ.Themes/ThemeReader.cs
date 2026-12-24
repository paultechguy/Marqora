// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.RegularExpressions;

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// What reading one theme file produced: the theme, if the file was readable as one at all,
/// and everything wrong with it.
///
/// The tests require <see cref="Problems"/> to be empty for every theme that ships. The app is
/// more forgiving, because a theme with one bad color is still worth showing: the catalog fills
/// the gaps from Default and logs the problems rather than dropping the theme.
/// </summary>
public sealed record ThemeReadResult(ColorTheme? Theme, IReadOnlyList<ThemeFinding> Findings)
{
    /// <summary>The id the file goes by in <see cref="Problems"/>.</summary>
    public required string Name { get; init; }

    /// <summary>The findings as lines for the log, each saying which file and which palette.</summary>
    public IReadOnlyList<string> Problems => [.. Findings.Select(finding => ThemeReader.Line(Name, finding))];
}

/// <summary>
/// What reading the shared document colors produced: the two palettes, holding whatever was
/// good, and everything wrong with the file. The tests require the problems to be empty.
/// </summary>
public sealed record SharedColorsReadResult(ThemePalette Light, ThemePalette Dark, IReadOnlyList<string> Problems);

/// <summary>
/// Reads a theme file. Strict about what it reports and lenient about what it builds.
///
/// A file whose JSON does not parse, or that has no id or name, is no theme, and comes back
/// with a null <see cref="ThemeReadResult.Theme"/>. Anything less - a missing slot, a color
/// that is not six hex digits, a slot nobody has heard of - is reported, and the theme is built
/// from whatever was good. Hex is read in either case and kept lowercase, because a theme
/// drafted by an AI will sometimes answer in capitals and that is not worth a rejection.
///
/// Whether a theme may be used is not decided here: <see cref="ThemeRules"/> decides that.
/// </summary>
public static partial class ThemeReader
{
    /// <summary>The only schema there is. A file naming another is reported, and read anyway.</summary>
    public const int Schema = 1;

    /// <summary>The value of <c>"diagrams"</c> that keeps mermaid's own themes.</summary>
    public const string StockDiagrams = "stock";

    /// <param name="json">The file's text.</param>
    /// <param name="expectedId">
    /// The id its file name gives it, which the id inside must match, or null when the file is
    /// not in a place where its name means anything.
    /// </param>
    public static ThemeReadResult Read(string json, string? expectedId)
    {
        ArgumentNullException.ThrowIfNull(json);

        List<ThemeFinding> findings = [];
        ColorTheme? theme;

        try
        {
            theme = Read(json, expectedId, findings);
        }
        catch (InvalidOperationException)
        {
            // Half of a surrogate pair written as an escape: legal to the parser, and not text.
            theme = null;
            findings.Add(new(ThemeRule.File, "The file holds text that is not valid."));
        }

        return new ThemeReadResult(theme, findings) { Name = expectedId ?? theme?.Id ?? "theme" };
    }

    /// <summary>A finding as a line for the log.</summary>
    internal static string Line(string name, ThemeFinding finding) => finding.Mode switch
    {
        PaletteMode.Light => $"{name}.light: {finding.Message}",
        PaletteMode.Dark => $"{name}.dark: {finding.Message}",
        _ => $"{name}: {finding.Message}",
    };

    private static ColorTheme? Read(string json, string? expectedId, List<ThemeFinding> problems)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            problems.Add(new(ThemeRule.File, $"The file is not valid JSON ({ex.Message})"));
            return null;
        }

        using (document)
        {
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new(ThemeRule.File, "The file is not a JSON object."));
                return null;
            }

            if (!TryGetInt(root, "schema", out int schema) || schema != Schema)
            {
                problems.Add(new(ThemeRule.File, $"\"schema\" should be {Schema}."));
            }

            int slots = ThemeSlots.Revision;

            if (root.TryGetProperty("slots", out _) && (!TryGetInt(root, "slots", out slots) || slots < 1))
            {
                problems.Add(new(ThemeRule.File, "\"slots\" should be a whole number, 1 or more."));
                slots = ThemeSlots.Revision;
            }

            bool newer = slots > ThemeSlots.Revision;

            string? id = GetString(root, "id");
            string? name = GetString(root, "name");

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
            {
                problems.Add(new(ThemeRule.File, "A theme needs an \"id\" and a \"name\"."));
                return null;
            }

            CheckRepeats(root, null, problems);

            if (expectedId is not null && !string.Equals(id, expectedId, StringComparison.Ordinal))
            {
                problems.Add(new(ThemeRule.File, $"The id inside is \"{id}\"; it must match the file name."));
            }

            string? diagrams = GetString(root, "diagrams");
            bool stock = string.Equals(diagrams, StockDiagrams, StringComparison.Ordinal);

            if (!stock && root.TryGetProperty("diagrams", out _))
            {
                problems.Add(new(ThemeRule.File, $"\"diagrams\" may only be \"{StockDiagrams}\", or left out."));
            }

            Func<ThemeSlot, string?> refusal = slot =>
                slot.Shared
                    ? "is a shared document color. It is set once, in text-colors.json, and no theme names it."
                    : stock && slot.Group == ThemeSlots.DiagramsGroup
                        ? "is a diagram slot, and this theme keeps stock diagrams."
                        : null;

            IReadOnlyList<ThemeSlot> required = [.. ThemeSlots.RequiredFor(stock)];

            ThemePalette light = ReadPalette(root, "light", refusal, required, newer, problems);
            ThemePalette dark = ReadPalette(root, "dark", refusal, required, newer, problems);

            return new ColorTheme(expectedId ?? id, name, GetString(root, "description") ?? string.Empty, stock, light, dark);
        }
    }

    /// <summary>The name the shared document colors' file goes by in a problem.</summary>
    public const string SharedColorsName = "text-colors";

    /// <summary>
    /// Reads the shared document colors' file: a <c>light</c> and a <c>dark</c> palette naming
    /// every shared slot and nothing else. As forgiving as <see cref="Read"/>: a bad value or a
    /// missing slot is reported and the rest is kept, and a file that is not JSON gives two
    /// empty palettes.
    /// </summary>
    public static SharedColorsReadResult ReadShared(string json)
    {
        ArgumentNullException.ThrowIfNull(json);

        List<string> problems = [];
        List<ThemeFinding> findings = [];

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            problems.Add($"{SharedColorsName}: not valid JSON ({ex.Message})");
            return new SharedColorsReadResult(Empty, Empty, problems);
        }

        using (document)
        {
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                problems.Add($"{SharedColorsName}: the file is not a JSON object.");
                return new SharedColorsReadResult(Empty, Empty, problems);
            }

            if (!TryGetInt(root, "schema", out int schema) || schema != Schema)
            {
                problems.Add($"{SharedColorsName}: \"schema\" should be {Schema}.");
            }

            Func<ThemeSlot, string?> refusal = slot =>
                slot.Shared ? null : "is a theme's slot. Each theme names its own; this file holds only the shared colors.";

            IReadOnlyList<ThemeSlot> required = [.. ThemeSlots.SharedSlots];

            ThemePalette light = ReadPalette(root, "light", refusal, required, newer: false, findings);
            ThemePalette dark = ReadPalette(root, "dark", refusal, required, newer: false, findings);

            problems.AddRange(findings.Select(finding => Line(SharedColorsName, finding)));

            return new SharedColorsReadResult(light, dark, problems);
        }
    }

    private static readonly ThemePalette Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <param name="refusal">Why a known slot may not be named here, or null when it may.</param>
    /// <param name="required">The slots the palette has to name.</param>
    private static ThemePalette ReadPalette(
        JsonElement root,
        string name,
        Func<ThemeSlot, string?> refusal,
        IReadOnlyList<ThemeSlot> required,
        bool newer,
        List<ThemeFinding> problems)
    {
        PaletteMode mode = name == "dark" ? PaletteMode.Dark : PaletteMode.Light;
        Dictionary<string, string> colors = new(StringComparer.Ordinal);

        if (!root.TryGetProperty(name, out JsonElement palette) || palette.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(ThemeRule.File, $"There is no \"{name}\" palette."));
            return new ThemePalette(colors);
        }

        CheckRepeats(palette, mode, problems);

        foreach (JsonProperty entry in palette.EnumerateObject())
        {
            ThemeSlot? slot = ThemeSlots.Find(entry.Name);

            if (slot is null)
            {
                // From a later Marqora it is a color this one does not draw. Otherwise it is a typo.
                if (!newer)
                {
                    problems.Add(Bad(ThemeRule.Color, entry.Name, "is not a slot."));
                }

                continue;
            }

            if (refusal(slot) is { } reason)
            {
                problems.Add(Bad(ThemeRule.Color, entry.Name, reason));
                continue;
            }

            string? value = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;

            if (value is null || !HexColor().IsMatch(value))
            {
                problems.Add(Bad(ThemeRule.Color, entry.Name, $"is \"{value}\", which is not #rrggbb."));
                continue;
            }

            colors[entry.Name] = value.ToLowerInvariant();
        }

        foreach (ThemeSlot slot in required)
        {
            if (!colors.ContainsKey(slot.Id))
            {
                problems.Add(Bad(ThemeRule.Missing, slot.Id, "is missing."));
            }
        }

        return new ThemePalette(colors);

        ThemeFinding Bad(ThemeRule rule, string slot, string what) =>
            new(rule, $"\"{slot}\" {what}") { Mode = mode, Slot = slot };
    }

    /// <summary>
    /// Reports a name written twice in one object. JSON allows it and the last one wins, so a
    /// color changed in the wrong one of two lines would look like an edit that did nothing.
    /// </summary>
    private static void CheckRepeats(JsonElement element, PaletteMode? mode, List<ThemeFinding> problems) =>
        problems.AddRange(element.EnumerateObject()
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Where(entries => entries.Count() > 1)
            .Select(entries => new ThemeFinding(ThemeRule.File, $"\"{entries.Key}\" is there more than once.") { Mode = mode }));

    private static string? GetString(JsonElement root, string property) =>
        root.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool TryGetInt(JsonElement root, string property, out int value)
    {
        value = 0;

        return root.TryGetProperty(property, out JsonElement element)
            && element.ValueKind == JsonValueKind.Number
            && element.TryGetInt32(out value);
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColor();
}
