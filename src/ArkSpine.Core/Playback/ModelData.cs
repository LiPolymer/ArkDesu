using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spine;
using StbImageSharp;

namespace ArkSpine.Core.Playback;

/// <summary>Immutable source data. Instance state (including skeletons) is never shared between views.</summary>
public sealed class ModelData
{
    public SkeletonData Skeleton { get; }
    public AnimationLibrary Animations { get; }
    public TexturePixels Texture => Textures[0];
    public IReadOnlyList<TexturePixels> Textures { get; }
    public Extents Standing { get; }
    public Extents Walking { get; }

    private ModelData(SkeletonData skeleton, IReadOnlyList<TexturePixels> textures)
    {
        if (skeleton.Bones.Count == 0 || skeleton.Slots.Count == 0)
            throw new InvalidDataException("模型缺少骨骼或插槽。");
        Skeleton = skeleton;
        Animations = new(skeleton.Animations);
        Textures = textures;
        var pose = new Skeleton(Skeleton);
        var mesh = new PoseMesh();
        Standing = Measure(Animations.Rest.Main, pose, mesh);
        if (!Standing.Usable) throw new InvalidDataException("待机动作没有可见的画面。");
        var walking = Extents.Empty;
        foreach (var motion in Animations.WalkCycles)
            walking = walking.Include(Measure(motion.Main, pose, mesh));
        Walking = walking.Usable ? walking : Standing;
    }

    public static ModelData Load(byte[] atlasText, byte[] rig, byte[] png) =>
        Load(atlasText, rig, new Dictionary<string, byte[]> { ["image"] = png });

    public static ModelData Load(byte[] atlasText, byte[] rig, IReadOnlyDictionary<string, byte[]> images)
    {
        if (images.Count is < 1 or > 4) throw new InvalidDataException("纹理页数无效。");
        using var reader = new StreamReader(new MemoryStream(atlasText, writable: false), Encoding.UTF8, true);
        var loader = new AtlasTexture(images);
        var atlas = new Atlas(reader, string.Empty, loader);
        if (atlas.Pages.Count != images.Count) throw new InvalidDataException("图集与纹理页数不符。");

        var data = rig.AsSpan();
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        while (!data.IsEmpty && data[0] is 9 or 10 or 13 or 32) data = data[1..];
        SkeletonData skeleton;
        if (data.StartsWith("{"u8))
        {
            var json = Encoding.UTF8.GetString(data);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("skeleton", out var meta))
            {
                if (meta.TryGetProperty("spine", out var version)) CheckVersion(version.GetString());
                // The 3.8 JSON reader indexes both metadata keys directly, even though
                // exporters sometimes omit the optional hash.
                if (!meta.TryGetProperty("hash", out _) || version.ValueKind == JsonValueKind.Undefined)
                {
                    var root = JsonNode.Parse(json)!.AsObject();
                    var header = root["skeleton"]!.AsObject();
                    header["hash"] ??= "";
                    header["spine"] ??= "";
                    json = root.ToJsonString();
                }
            }
            using var text = new StringReader(json);
            skeleton = new SkeletonJson(atlas).ReadSkeletonData(text);
        }
        else
        {
            // 3.8 starts with the length-prefixed hash and version. Reject error pages and bad lengths
            // before handing the stream to the runtime, which assumes a complete file.
            if (rig.Length < 24 || rig[0] is 0 or > 100 || rig[0] >= rig.Length ||
                rig[rig[0]] is < 2 or > 40 || rig[0] + rig[rig[0]] > rig.Length)
                throw new InvalidDataException("骨骼文件头无效。");
            using var stream = new RigStream(rig);
            CheckVersion(SkeletonBinary.GetVersionString(stream));
            stream.Position = 0;
            skeleton = new SkeletonBinary(atlas).ReadSkeletonData(stream);
        }
        return new(skeleton, loader.Pages);
    }

    private static void CheckVersion(string? version)
    {
        if (version is { Length: > 0 } && !version.StartsWith("3.8.", StringComparison.Ordinal))
            throw new InvalidDataException("当前播放器支持 Spine 3.8 模型。");
    }

    private static Extents Measure(Animation motion, Skeleton pose, PoseMesh mesh)
    {
        var bounds = Extents.Empty;
        // Sample once per cycle. A moving hand should not change the turnaround point every frame.
        const int intervals = 12;
        for (int i = 0; i <= intervals; i++)
        {
            pose.SetToSetupPose();
            motion.Apply(pose, -1, motion.Duration * i / intervals, false, null, 1, MixBlend.Setup, MixDirection.In);
            pose.UpdateWorldTransform();
            mesh.Build(pose);
            bounds = bounds.Include(mesh.Bounds);
        }
        return bounds;
    }

    private sealed class AtlasTexture(IReadOnlyDictionary<string, byte[]> images) : TextureLoader
    {
        public readonly List<TexturePixels> Pages = [];
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        public void Load(AtlasPage page, string path)
        {
            // Never read paths from a remote atlas. Resolve only the manifest's in-memory pages.
            if (Pages.Count >= images.Count || !_names.Add(page.name))
                throw new InvalidDataException("图集纹理页重复或缺失。");
            var png = images.Count == 1 ? images.Values.Single() :
                images.TryGetValue(page.name, out var bytes) ? bytes : throw new InvalidDataException("找不到图集纹理页。");
            var pixels = TexturePixels.Decode(png);
            page.width = pixels.Width;
            page.height = pixels.Height;
            page.rendererObject = Pages.Count;
            Pages.Add(pixels);
        }
        public void Unload(object texture) { }
    }

    private sealed class RigStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override int ReadByte() => base.ReadByte() is >= 0 and var result ? result : throw new EndOfStreamException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int read = base.Read(buffer, offset, count);
            return count == read ? read : throw new EndOfStreamException();
        }
    }
}

public sealed record TexturePixels(int Width, int Height, byte[] Rgba)
{
    public static TexturePixels Decode(byte[] png)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("纹理不是 PNG 文件。");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
        if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height > 16_777_216)
            throw new InvalidDataException("纹理尺寸超出范围。");
        var image = ImageResult.FromMemory(png, ColorComponents.RedGreenBlueAlpha);
        if (image.Width != width || image.Height != height) throw new InvalidDataException("纹理尺寸不一致。");
        return new(width, height, image.Data);
    }
}
