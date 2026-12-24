// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// Writes a theme as a theme file. The colors go in the slot list's order whatever order they
/// arrived in, so changing one color changes one line. The shared document colors a loaded
/// theme carries are left out, as every theme file leaves them out.
/// </summary>
public static class ThemeWriter
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",

        // The file is read by a JSON parser and by people, never as part of a page, so a name
        // keeps its own letters rather than becoming a row of \\u escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Write(ColorTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);

        using MemoryStream stream = new();

        using (Utf8JsonWriter json = new(stream, Options))
        {
            json.WriteStartObject();
            json.WriteNumber("schema", ThemeReader.Schema);
            json.WriteNumber("slots", ThemeSlots.Revision);
            json.WriteString("id", theme.Id);
            json.WriteString("name", theme.Name);
            json.WriteString("description", theme.Description);

            if (theme.UsesStockDiagrams)
            {
                json.WriteString("diagrams", ThemeReader.StockDiagrams);
            }

            WritePalette(json, "light", theme.Light, theme.UsesStockDiagrams);
            WritePalette(json, "dark", theme.Dark, theme.UsesStockDiagrams);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static void WritePalette(Utf8JsonWriter json, string mode, ThemePalette palette, bool stock)
    {
        json.WriteStartObject(mode);

        foreach (ThemeSlot slot in ThemeSlots.RequiredFor(stock))
        {
            if (palette.TryGet(slot.Id, out string hex))
            {
                json.WriteString(slot.Id, hex);
            }
        }

        json.WriteEndObject();
    }
}
