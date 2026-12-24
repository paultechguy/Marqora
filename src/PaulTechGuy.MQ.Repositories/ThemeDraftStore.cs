// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using PaulTechGuy.MQ.Domain;
using PaulTechGuy.MQ.Themes;

namespace PaulTechGuy.MQ.Repositories;

/// <summary>The drafts there are, and the files among them that are not drafts.</summary>
public sealed record ThemeDraftList(IReadOnlyList<ThemeDraft> Drafts, IReadOnlyList<string> Unreadable);

/// <summary>
/// The drafts folder: one file per draft, written as it is edited, so closing the window never
/// loses anything and never has to ask.
/// </summary>
public sealed class ThemeDraftStore(string folder, ILogger logger) : IDisposable
{
    private const string Extension = ".json";
    private const string Light = "light";
    private const string Dark = "dark";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>One write at a time: a color dragged in a picker saves faster than a disk answers.</summary>
    private readonly SemaphoreSlim _writing = new(1, 1);

    public string Folder { get; } = folder;

    public string PathFor(ThemeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        return Path.Combine(Folder, draft.DraftId + Extension);
    }

    /// <summary>Every draft, by name.</summary>
    public ThemeDraftList List()
    {
        List<ThemeDraft> drafts = [];
        List<string> unreadable = [];

        if (Directory.Exists(Folder))
        {
            foreach (string path in Directory.EnumerateFiles(Folder, "*" + Extension))
            {
                try
                {
                    drafts.Add(Read(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path)));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
                {
                    logger.LogWarning(ex, "The theme draft {Path} could not be read.", path);
                    unreadable.Add(path);
                }
            }
        }

        return new ThemeDraftList(
            [.. drafts.OrderBy(draft => draft.Current.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(draft => draft.DraftId, StringComparer.Ordinal)],
            unreadable);
    }

    public async Task SaveAsync(ThemeDraft draft, CancellationToken cancellationToken = default)
    {
        string path = PathFor(draft);
        string temporary = path + ".new";

        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(temporary, Write(draft), cancellationToken).ConfigureAwait(false);
            await FileSwap.ReplaceAsync(temporary, path, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Removes a draft that has been installed. One the user deletes goes to the Recycle Bin instead.</summary>
    public async Task RemoveAsync(ThemeDraft draft)
    {
        await _writing.WaitAsync().ConfigureAwait(false);

        try
        {
            File.Delete(PathFor(draft));
        }
        finally
        {
            _writing.Release();
        }
    }

    public void Dispose() => _writing.Dispose();

    internal static string Write(ThemeDraft draft) => new JsonObject
    {
        ["draft"] = 1,
        ["replaces"] = draft.Replaces,
        ["chosen"] = new JsonObject { [Light] = Slots(draft, PaletteMode.Light), [Dark] = Slots(draft, PaletteMode.Dark) },
        ["current"] = JsonNode.Parse(ThemeWriter.Write(draft.Current)),
        ["start"] = JsonNode.Parse(ThemeWriter.Write(draft.Start)),
    }.ToJsonString(Indented);

    private static JsonArray Slots(ThemeDraft draft, PaletteMode mode) =>
        [.. draft.Chosen.Where(color => color.Mode == mode).Select(color => (JsonNode)color.Slot).OrderBy(slot => slot.GetValue<string>(), StringComparer.Ordinal)];

    internal static ThemeDraft Read(string json, string draftId)
    {
        JsonObject draft = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("The draft is not a JSON object.");

        return new ThemeDraft(
            draftId,
            draft["replaces"]?.GetValue<string>(),
            Theme("start"),
            Theme("current"),
            new HashSet<(PaletteMode Mode, string Slot)>([.. Chosen(PaletteMode.Light, Light), .. Chosen(PaletteMode.Dark, Dark)]));

        ColorTheme Theme(string part) =>
            draft[part] is JsonObject theme && ThemeReader.Read(theme.ToJsonString(), expectedId: null).Theme is { } read
                ? ThemeCatalog.WithSharedColors(read)
                : throw new FormatException($"The draft has no \"{part}\" theme.");

        IEnumerable<(PaletteMode, string)> Chosen(PaletteMode mode, string name) =>
            (draft["chosen"]?[name] as JsonArray ?? []).Select(slot => (mode, slot!.GetValue<string>())).Where(color => ThemeSlots.IsSlot(color.Item2));
    }
}
