using System.Text.Json;

namespace ArkSpine.Core.Catalog;

public sealed record Costume(
    string Key, string OperatorKey, string Name, string Alias, string Outfit, int Rarity,
    bool IsDefault, string Atlas, string Skeleton, string Texture)
{
    public string[] Textures { get; init; } = [Texture];
    public bool IsPortrait => IsPortraitKey(Key);
    public static bool IsPortraitKey(string key) => key.StartsWith("dyn_illust_", StringComparison.Ordinal);
    public string Label => $"{Name} · {Outfit}";

    public Uri FileUri(string file)
    {
        if (!CatalogText.IsToken(Key) || !CatalogText.IsToken(file))
            throw new InvalidDataException("无效的模型文件名。");
        return new Uri($"https://raw.githubusercontent.com/isHarryh/Ark-Models/main/{(IsPortrait ? "models_illust" : "models")}/{Uri.EscapeDataString(Key)}/{Uri.EscapeDataString(file)}");
    }

    // Some entries report different casing from Git. Other entries really ARE mixed-case.
    // Always preserve the listed name first, and only retry in lower case after a 404.
    public Uri? AlternateUri(string file)
    {
        var lower = file.ToLowerInvariant();
        return lower == file ? null : FileUri(lower);
    }
}

public sealed record OperatorGroup(string Name, string Alias, int Rarity, Costume[] Outfits)
{
    public bool Matches(string query) =>
        Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Alias.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Outfits.Any(x => x.Outfit.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         x.Key.Contains(query, StringComparison.OrdinalIgnoreCase));
}

public sealed class ModelCatalog
{
    public static readonly Uri Index = new("https://raw.githubusercontent.com/isHarryh/Ark-Models/main/models_data.json");
    public IReadOnlyDictionary<string, Costume> Entries { get; }
    public IReadOnlyList<OperatorGroup> Operators { get; }

    private ModelCatalog(Costume[] entries)
    {
        if (entries.Length == 0) throw new InvalidDataException("清单内没有可用的模型。");
        Entries = entries.ToDictionary(c => c.Key, StringComparer.Ordinal);
        // Group alternate forms in one picker row, retaining the exact voice owner on each outfit.
        Operators = entries.GroupBy(c => c.IsPortrait ? c.Name : c.OperatorKey).Select(group =>
        {
            var first = group.First();
            return new OperatorGroup(first.Name, first.Alias, first.Rarity, group.ToArray());
        }).ToArray();
    }

    public static ModelCatalog Parse(ReadOnlyMemory<byte> json) => Parse(json, false);
    public static ModelCatalog ParsePortraits(ReadOnlyMemory<byte> json) => Parse(json, true);

    private static ModelCatalog Parse(ReadOnlyMemory<byte> json, bool portraits)
    {
        using var document = JsonDocument.Parse(json);
        var raw = new Dictionary<string, Costume>(StringComparer.Ordinal);
        foreach (var row in document.RootElement.GetProperty("data").EnumerateObject())
        {
            var item = row.Value;
            string style = item.Text("style");
            bool supported = portraits ? item.Text("type") == "DynIllust" :
                item.Text("type") == "Operator" && style is "BuildingDefault" or "BuildingSkin";
            if (!supported
                || Costume.IsPortraitKey(row.Name) != portraits
                || !CatalogText.IsToken(row.Name) || !item.TryGetProperty("assetList", out var files)) continue;
            var atlas = files.Text(".atlas");
            if (files.ValueKind != JsonValueKind.Object || !files.TryGetProperty(".png", out var png)) continue;
            string[] textures = portraits && png.ValueKind == JsonValueKind.Array && png.GetArrayLength() is > 0 and <= 4
                ? png.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.String ? p.GetString()! : "").ToArray()
                : [files.Text(".png")];
            var skeleton = files.Text(".skel");
            if (skeleton.Length == 0) skeleton = files.Text(".json");
            string name = item.Text("name");
            if (name.Length == 0 || !CatalogText.IsToken(atlas) || textures.Any(t => !CatalogText.IsToken(t)) ||
                textures.Distinct(StringComparer.OrdinalIgnoreCase).Count() != textures.Length ||
                !CatalogText.IsToken(skeleton)) continue;

            int rarity = 0;
            if (item.TryGetProperty("sortTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
                foreach (var tag in tags.EnumerateArray())
                    if (tag.ValueKind == JsonValueKind.String && tag.GetString() is { } value &&
                        value.StartsWith("Rarity_", StringComparison.Ordinal) &&
                        int.TryParse(value.AsSpan(7), out int stars))
                        rarity = Math.Clamp(stars, 0, 6);

            bool standard = portraits ? item.Text("skinGroupId") == "DEFAULT" : style == "BuildingDefault";
            string outfit = standard ? "默认服装" : item.Text("skinGroupName");
            if (outfit.Length == 0) outfit = "其他装扮";
            var owner = row.Name;
            if (portraits)
            {
                var parts = row.Name["dyn_illust_".Length..].Split('_', 3);
                if (parts.Length < 2 || !int.TryParse(parts[0], out _) || parts[1].Length == 0) continue;
                owner = parts[0] + "_" + parts[1];
            }
            raw.TryAdd(row.Name, new Costume(row.Name, owner, name, item.Text("appellation"), outfit,
                rarity, standard, atlas, skeleton, textures[0]) { Textures = textures });
        }

        var result = new List<Costume>();
        // The index also has costume-only variants without the default model's ID prefix.
        // Group only unambiguous names, and keep the full key for files and voice matching.
        foreach (var group in raw.Values.GroupBy(c => c.Name))
        {
            var defaults = group.Where(c => c.IsDefault).ToArray();
            var seen = new Dictionary<string, int>();
            foreach (var entry in group.OrderByDescending(c => c.IsDefault))
            {
                var owner = defaults.Length == 1 ? defaults[0] :
                    defaults.FirstOrDefault(d => entry.Key.StartsWith(d.Key + "_", StringComparison.Ordinal));
                int number = seen[entry.Outfit] = seen.GetValueOrDefault(entry.Outfit) + 1;
                result.Add(entry with
                {
                    OperatorKey = portraits ? entry.OperatorKey : owner?.Key ?? entry.Key,
                    Outfit = number == 1 ? entry.Outfit : $"{entry.Outfit}（{number}）"
                });
            }
        }
        return new ModelCatalog(result.ToArray());
    }
}

internal static class CatalogText
{
    internal static bool IsToken(string? token) => token is { Length: > 0 and <= 180 } &&
        char.IsAsciiLetterOrDigit(token[0]) && !token.EndsWith('.') &&
        token.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or '#' or '@');

    internal static string Text(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= 256 } text
            ? text.Trim() : string.Empty;
}
