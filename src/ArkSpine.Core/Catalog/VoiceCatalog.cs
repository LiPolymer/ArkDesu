using System.Text.Json;

namespace ArkSpine.Core.Catalog;

public sealed record ClipRange(string Id, double Start, double Duration);

public sealed record VoiceTrack(string Id, string Language, string DirectoryName, long FileSize, ClipRange[] Clips)
{
    public Uri FileUri => new($"https://raw.githubusercontent.com/isHarryh/Ark-Voice/main/{DirectoryName}/{Uri.EscapeDataString(Id)}.ogg");
}

public sealed class VoiceCatalog
{
    public static readonly Uri Index = new("https://raw.githubusercontent.com/isHarryh/Ark-Voice/main/voice_data.json");
    private static readonly Dictionary<string, string> Folders = new()
    {
        ["CN"] = "voice_cn", ["JP"] = "voice", ["EN"] = "voice_en",
        ["KR"] = "voice_kr", ["CUSTOM"] = "voice_custom"
    };
    private readonly Dictionary<(string Id, string Language), VoiceTrack> _tracks = [];

    public static VoiceCatalog Parse(ReadOnlyMemory<byte> json)
    {
        var catalog = new VoiceCatalog();
        using var document = JsonDocument.Parse(json);
        foreach (var row in document.RootElement.GetProperty("data").EnumerateObject())
        {
            if (!CatalogText.IsToken(row.Name) || row.Value.ValueKind != JsonValueKind.Object ||
                !row.Value.TryGetProperty("variations", out var variants) || variants.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var pair in variants.EnumerateObject())
            {
                var value = pair.Value;
                if (!Folders.TryGetValue(pair.Name, out var directory) || value.ValueKind != JsonValueKind.Object ||
                    !value.TryGetProperty("clips", out var clips) || clips.ValueKind != JsonValueKind.Array ||
                    !Number(value, "duration", out double total) || total is <= 0 or > 3600) continue;

                var list = new List<ClipRange>();
                for (int i = 0; i < clips.GetArrayLength(); i++)
                {
                    var id = clips[i].Text("name");
                    if (id is not ("CN_034" or "CN_036") || !Number(clips[i], "start", out double start))
                        continue;
                    double end = total;
                    if (i + 1 < clips.GetArrayLength() && !Number(clips[i+1], "start", out end)) continue;
                    if (start >= 0 && end <= total && end - start is > 0 and <= 30)
                        list.Add(new(id, start, end - start));
                }
                if (list.Count == 0) continue;
                Number(value, "size", out var size);
                catalog._tracks[(row.Name, pair.Name)] = new(row.Name, pair.Name, directory,
                    size is > 0 and <= 16_777_216 ? (long)size : 0, list.ToArray());
            }
        }
        if (catalog._tracks.Count == 0) throw new InvalidDataException("语音清单缺少互动片段。");
        return catalog;
    }

    public VoiceTrack? Find(Costume model, string language) =>
        Find(model.Key, model.OperatorKey, language);

    public VoiceTrack? Find(string costume, string owner, string language) =>
        _tracks.GetValueOrDefault(("char_" + (Costume.IsPortraitKey(costume) ? costume["dyn_illust_".Length..] : costume), language)) ??
        _tracks.GetValueOrDefault(("char_" + owner, language));

    private static bool Number(JsonElement item, string property, out double number)
    {
        number = 0;
        return item.ValueKind == JsonValueKind.Object && item.TryGetProperty(property, out var value) &&
               value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out number) && double.IsFinite(number);
    }
}
