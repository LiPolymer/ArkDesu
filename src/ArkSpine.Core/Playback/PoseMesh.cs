using System.Numerics;
using System.Runtime.InteropServices;
using Spine;

namespace ArkSpine.Core.Playback;

public readonly record struct Extents(float Left, float Bottom, float Right, float Top)
{
    public float Width => Right - Left;
    public float Height => Top - Bottom;
    public float Center => (Left + Right) * .5f;
    public bool Usable => float.IsFinite(Width) && float.IsFinite(Height) && Width > .001f && Height > .001f;
    public static Extents Empty => new(float.PositiveInfinity, float.PositiveInfinity, float.NegativeInfinity, float.NegativeInfinity);
    internal Extents Include(Extents other) => new(Math.Min(Left, other.Left), Math.Min(Bottom, other.Bottom),
        Math.Max(Right, other.Right), Math.Max(Top, other.Top));
    internal Extents Include(Vector2 point) => new(Math.Min(Left, point.X), Math.Min(Bottom, point.Y),
        Math.Max(Right, point.X), Math.Max(Top, point.Y));
}

[StructLayout(LayoutKind.Sequential)]
public struct MeshVertex(Vector2 position, Vector2 uv, Vector4 light, Vector3 dark)
{
    public Vector2 Position = position;
    public Vector2 Uv = uv;
    public Vector4 Light = light;
    public Vector3 Dark = dark;
}

public readonly record struct DrawRange(int Start, int Count, BlendMode Mode, int Page = 0);

/// <summary>Materializes Spine draw order once for both GPU upload and alpha-aware pointer tests.</summary>
public sealed class PoseMesh
{
    private static readonly int[] Quad = [0, 1, 2, 2, 3, 0];
    private readonly SkeletonClipping _clip = new();
    private readonly List<DrawRange> _ranges = [];
    private float[] _points = new float[128];
    private MeshVertex[] _vertices = new MeshVertex[512];
    public Extents Bounds { get; private set; }
    public PoseMesh? Outgoing { get; internal set; }
    public float OutgoingOpacity { get; internal set; }
    public int Revision { get; private set; }
    public int Count { get; private set; }
    public ReadOnlySpan<MeshVertex> Vertices => _vertices.AsSpan(0, Count);
    public ReadOnlySpan<DrawRange> Ranges => CollectionsMarshal.AsSpan(_ranges);

    internal void Build(Skeleton skeleton)
    {
        Count = 0;
        _ranges.Clear();
        Bounds = Extents.Empty;
        var order = skeleton.DrawOrder;
        try
        {
            for (int i = 0; i < order.Count; ++i)
            {
                Slot slot = order.Items[i];
                if (slot.Bone.Active && slot.Attachment is ClippingAttachment mask)
                {
                    _clip.ClipStart(slot, mask);
                    continue;
                }
                if (slot.Bone.Active && slot.A > .001f)
                    AddSlot(slot);
                _clip.ClipEnd(slot);
            }
        }
        finally { _clip.ClipEnd(); }
    }

    private void AddSlot(Slot slot)
    {
        int length;
        int[] triangles;
        float[] uvs;
        Vector4 light;
        object renderer;
        switch (slot.Attachment)
        {
            case RegionAttachment region:
                renderer = region.RendererObject;
                length = 8;
                region.ComputeWorldVertices(slot.Bone, _points, 0);
                uvs = region.UVs;
                triangles = Quad;
                light = new(region.R, region.G, region.B, region.A);
                break;
            case MeshAttachment mesh:
                renderer = mesh.RendererObject;
                length = mesh.WorldVerticesLength;
                if (_points.Length < length) Array.Resize(ref _points, length);
                mesh.ComputeWorldVertices(slot, _points);
                uvs = mesh.UVs;
                triangles = mesh.Triangles;
                light = new(mesh.R, mesh.G, mesh.B, mesh.A);
                break;
            default: return;
        }

        var skeleton = slot.Skeleton;
        light *= new Vector4(slot.R, slot.G, slot.B, slot.A) * new Vector4(skeleton.R, skeleton.G, skeleton.B, skeleton.A);
        if (light.W < .001f) return;
        Vector3 dark = slot.HasSecondColor ? new(slot.R2, slot.G2, slot.B2) : Vector3.Zero;

        float[] points = _points;
        int count = triangles.Length;
        // A degenerate constraint can produce non-finite coordinates on a few
        // bones. Keep them out of the clipper and the global framing bounds.
        if (_clip.IsClipping)
        {
            for (int i = 0; i < length; i++)
                if (!float.IsFinite(points[i])) return;
            _clip.ClipTriangles(points, length, triangles, count, uvs);
            points = _clip.ClippedVertices.Items;
            triangles = _clip.ClippedTriangles.Items;
            count = _clip.ClippedTriangles.Count;
            uvs = _clip.ClippedUVs.Items;
        }
        if (count == 0) return;
        if (count % 3 != 0 || count > 1_500_000 - Count) throw new InvalidDataException("模型网格无效。");
        if (_vertices.Length < Count + count)
            Array.Resize(ref _vertices, Math.Max(Count + count, _vertices.Length * 2));
        int start = Count;
        var bounds = Bounds;
        for (int i = 0; i < count; i += 3)
        {
            var before = bounds;
            int first = Count;
            for (int j = i; j < i + 3; j++)
            {
                int k = triangles[j] * 2;
                var position = new Vector2(points[k], points[k + 1]);
                if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
                {
                    Count = first;
                    bounds = before;
                    break;
                }
                bounds = bounds.Include(position);
                _vertices[Count++] = new(position, new(uvs[k], uvs[k+1]), light, dark);
            }
        }
        count = Count - start;
        if (count == 0) return;
        Bounds = bounds;
        var mode = slot.Data.BlendMode;
        int page = renderer is AtlasRegion { page.rendererObject: int index } ? index : 0;
        if (_ranges.Count > 0 && _ranges[^1].Mode == mode && _ranges[^1].Page == page)
        {
            var previous = _ranges[^1];
            _ranges[^1] = previous with { Count = previous.Count + count };
        }
        else _ranges.Add(new(start, count, mode, page));
    }

    // Project from the Y-up pose to Direct3D clip space. Bounds stay in the original coordinate system.
    internal void Project(Vector2 origin, Vector2 scale)
    {
        for (int i = 0; i < Count; i++) _vertices[i].Position = _vertices[i].Position * scale + origin;
        Revision++;
    }

    internal void Translate(Vector2 delta)
    {
        if (delta == Vector2.Zero) return;
        for (int i = 0; i < Count; ++i) _vertices[i].Position += delta;
        Revision++;
    }

    internal bool Contains(Vector2 point, IReadOnlyList<TexturePixels> textures)
    {
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
        int range = _ranges.Count - 1;
        for (int i = Count - 3; i >= 0; i -= 3)
        {
            ref var a = ref _vertices[i];
            ref var b = ref _vertices[i + 1];
            ref var c = ref _vertices[i + 2];
            var ab = b.Position - a.Position;
            var ac = c.Position - a.Position;
            var delta = point - a.Position;
            float denominator = Cross(ab, ac);
            if (Math.Abs(denominator) < 1e-10f) continue;
            float u = Cross(delta, ac) / denominator;
            float v = Cross(ab, delta) / denominator;
            if (u < 0 || v < 0 || u + v > 1) continue;
            var uv = a.Uv * (1 - u - v) + b.Uv * u + c.Uv * v;
            while (i < _ranges[range].Start) range--;
            var texture = textures[_ranges[range].Page];
            int x = Math.Clamp((int)(uv.X * texture.Width), 0, texture.Width - 1);
            int y = Math.Clamp((int)(uv.Y * texture.Height), 0, texture.Height - 1);
            if (texture.Rgba[(y * texture.Width + x) * 4 + 3] * a.Light.W >= 24) return true;
        }
        return false;
    }
}
