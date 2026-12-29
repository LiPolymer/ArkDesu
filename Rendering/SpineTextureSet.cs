using ArkSpine.Core.Playback;
using SkiaSharp;

namespace ArkDesu.Rendering;

/// <summary>
/// Holds decoded premultiplied <see cref="SKImage"/> and <see cref="SKShader"/> pages for a loaded <see cref="ModelData"/>.
/// </summary>
internal sealed class SpineTextureSet : IDisposable {
    readonly SKImage[] _images;
    readonly SKShader[] _shaders;
    readonly int[] _widths;
    readonly int[] _heights;
    bool _disposed;

    public SpineTextureSet(ModelData model) {
        int count = model.Textures.Count;
        _images = new SKImage[count];
        _shaders = new SKShader[count];
        _widths = new int[count];
        _heights = new int[count];
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        for (int i = 0; i < count; i++) {
            var tex = model.Textures[i];
            _widths[i] = tex.Width;
            _heights[i] = tex.Height;

            var info = new SKImageInfo(tex.Width, tex.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var data = SKData.CreateCopy(tex.Rgba);
            var image = SKImage.FromPixels(info, data, tex.Width * 4)
                ?? throw new InvalidOperationException($"Failed to create Skia image for atlas page {i}.");
            _images[i] = image;
            _shaders[i] = image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);
        }
    }

    public int PageCount => _shaders.Length;
    public SKShader GetShader(int page) => _shaders[Math.Clamp(page, 0, _shaders.Length - 1)];
    public int GetWidth(int page) => _widths[Math.Clamp(page, 0, _widths.Length - 1)];
    public int GetHeight(int page) => _heights[Math.Clamp(page, 0, _heights.Length - 1)];

    public void Dispose() {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var s in _shaders) s?.Dispose();
        foreach (var img in _images) img?.Dispose();
    }
}
