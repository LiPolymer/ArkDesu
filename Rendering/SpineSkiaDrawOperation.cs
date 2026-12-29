using ArkSpine.Core.Playback;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;
using Spine;

namespace ArkDesu.Rendering;

/// <summary>
/// Immutable per-frame snapshot of a <see cref="PoseMesh"/> rendered directly onto Avalonia's Skia GPU canvas.
/// </summary>
internal sealed class SpineSkiaDrawOperation : ICustomDrawOperation {
    readonly record struct PassSnapshot(SKPoint[] Positions, SKPoint[] TexCoords, SKColor[] Colors, DrawRange[] Ranges, float Opacity);

    readonly SpineTextureSet _textures;
    readonly PassSnapshot? _outgoing;
    readonly PassSnapshot _current;

    public Rect Bounds { get; }

    public SpineSkiaDrawOperation(Rect bounds, SpineTextureSet textures, PoseMesh mesh) {
        Bounds = bounds;
        _textures = textures;
        float w = (float)bounds.Width;
        float h = (float)bounds.Height;

        if (mesh.Outgoing is { Count: > 0 } outgoing && mesh.OutgoingOpacity > 0.001f)
            _outgoing = Snapshot(outgoing, textures, w, h, mesh.OutgoingOpacity);
        _current = Snapshot(mesh, textures, w, h, 1f);
    }

    public void Dispose() { }
    public bool Equals(ICustomDrawOperation? other) => false;
    public bool HitTest(Point p) => Bounds.Contains(p);

    public void Render(ImmediateDrawingContext context) {
        var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (leaseFeature == null)
            return;

        using var lease = leaseFeature.Lease();
        var canvas = lease.SkCanvas;
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));

        if (_outgoing is { } outgoing)
            DrawPass(canvas, outgoing);
        DrawPass(canvas, _current);

        canvas.Restore();
    }

    void DrawPass(SKCanvas canvas, PassSnapshot pass) {
        if (pass.Positions.Length == 0 || pass.Ranges.Length == 0)
            return;

        using var paint = new SKPaint { IsAntialias = true };
        foreach (var range in pass.Ranges) {
            if (range.Count <= 0 || range.Start + range.Count > pass.Positions.Length)
                continue;

            paint.Shader = _textures.GetShader(range.Page);
            paint.BlendMode = ToSkBlendMode(range.Mode);

            var posSlice = new SKPoint[range.Count];
            var uvSlice = new SKPoint[range.Count];
            var colSlice = new SKColor[range.Count];
            Array.Copy(pass.Positions, range.Start, posSlice, 0, range.Count);
            Array.Copy(pass.TexCoords, range.Start, uvSlice, 0, range.Count);
            Array.Copy(pass.Colors, range.Start, colSlice, 0, range.Count);

            using var verts = SKVertices.CreateCopy(SKVertexMode.Triangles, posSlice, uvSlice, colSlice);
            canvas.DrawVertices(verts, SKBlendMode.Modulate, paint);
        }
    }

    static PassSnapshot Snapshot(PoseMesh mesh, SpineTextureSet textures, float width, float height, float opacity) {
        var src = mesh.Vertices;
        var ranges = mesh.Ranges.ToArray();
        int count = src.Length;
        var positions = new SKPoint[count];
        var texCoords = new SKPoint[count];
        var colors = new SKColor[count];

        int rangeIdx = 0;
        for (int i = 0; i < count; i++) {
            while (rangeIdx + 1 < ranges.Length && i >= ranges[rangeIdx].Start + ranges[rangeIdx].Count)
                rangeIdx++;

            int page = rangeIdx < ranges.Length ? ranges[rangeIdx].Page : 0;
            float texW = textures.GetWidth(page);
            float texH = textures.GetHeight(page);

            ref readonly var v = ref src[i];
            positions[i] = new SKPoint(
                (v.Position.X * 0.5f + 0.5f) * width,
                (0.5f - v.Position.Y * 0.5f) * height);
            texCoords[i] = new SKPoint(v.Uv.X * texW, v.Uv.Y * texH);

            float a = Math.Clamp(v.Light.W * opacity, 0f, 1f);
            byte r = (byte)Math.Clamp(MathF.Round(v.Light.X * 255f), 0f, 255f);
            byte g = (byte)Math.Clamp(MathF.Round(v.Light.Y * 255f), 0f, 255f);
            byte b = (byte)Math.Clamp(MathF.Round(v.Light.Z * 255f), 0f, 255f);
            byte alpha = (byte)Math.Clamp(MathF.Round(a * 255f), 0f, 255f);
            colors[i] = new SKColor(r, g, b, alpha);
        }

        return new PassSnapshot(positions, texCoords, colors, ranges, opacity);
    }

    static SKBlendMode ToSkBlendMode(BlendMode mode) => mode switch {
        BlendMode.Additive => SKBlendMode.Plus,
        BlendMode.Multiply => SKBlendMode.Modulate,
        BlendMode.Screen => SKBlendMode.Screen,
        _ => SKBlendMode.SrcOver
    };
}
