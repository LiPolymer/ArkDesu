using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;

namespace ArkSpine.Core.Storage;

public sealed record CatalogResult<T>(T Catalog, bool Stale);
public readonly record struct FetchProgress(long Read, long? Total, int Step, int Steps)
{
    public double? Percent => Total > 0 ? 100d * (Step + Math.Clamp((double)Read / Total.Value, 0, 1)) / Steps : null;
}

/// <summary>Shared on-disk cache. Network requests happen only for the catalog or a selected item.
/// Store each complete, verified model in one atomically published file.</summary>
public sealed class AssetStore
{
    private const int MaxManifest = 24 * 1024 * 1024;
    private const int MaxAtlas = 2 * 1024 * 1024;
    private const int MaxSkeleton = 16 * 1024 * 1024;
    private const int MaxTexture = 32 * 1024 * 1024;
    public const int MaxAudio = 16 * 1024 * 1024;
    private readonly string _root;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 37).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly SemaphoreSlim _modelsGate = new(1, 1);
    private readonly SemaphoreSlim _voiceGate = new(1, 1);
    private CatalogResult<ModelCatalog>? _models;
    private CatalogResult<ModelCatalog>? _portraits;
    private DateTime _portraitsRefresh;
    private CatalogResult<VoiceCatalog>? _voices;
    private DateTime _modelsRefresh;
    private DateTime _voicesRefresh;
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(35) };

    public AssetStore(string cacheRoot, HttpClient? http = null)
    {
        _root = cacheRoot;
        _http = http ?? Client;
    }

    public async Task<CatalogResult<ModelCatalog>> ModelsAsync(bool refresh, CancellationToken token, bool portraits = false)
    {
        await _modelsGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (portraits)
            {
                if (!refresh && _portraits != null && DateTime.UtcNow < _portraitsRefresh) return _portraits;
                _portraits = await IndexAsync("models.json", ModelCatalog.Index, ModelCatalog.ParsePortraits, refresh, token).ConfigureAwait(false);
                _portraitsRefresh = DateTime.UtcNow.AddMinutes(_portraits.Stale ? 2 : 30);
                return _portraits;
            }
            if (!refresh && _models != null && DateTime.UtcNow < _modelsRefresh) return _models;
            _models = await IndexAsync("models.json", ModelCatalog.Index, ModelCatalog.Parse, refresh, token).ConfigureAwait(false);
            _modelsRefresh = DateTime.UtcNow.AddMinutes(_models.Stale ? 2 : 30);
            return _models;
        }
        finally { _modelsGate.Release(); }
    }

    public async Task<CatalogResult<VoiceCatalog>> VoicesAsync(bool refresh, CancellationToken token)
    {
        await _voiceGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!refresh && _voices != null && DateTime.UtcNow < _voicesRefresh) return _voices;
            _voices = await IndexAsync("voices.json", VoiceCatalog.Index, VoiceCatalog.Parse, refresh, token).ConfigureAwait(false);
            _voicesRefresh = DateTime.UtcNow.AddMinutes(_voices.Stale ? 2 : 30);
            return _voices;
        }
        finally { _voiceGate.Release(); }
    }

    private async Task<CatalogResult<T>> IndexAsync<T>(string name, Uri uri, Func<ReadOnlyMemory<byte>, T> parse,
        bool refresh, CancellationToken token) where T : class
    {
        string path = Path.Combine(_root, name);
        T? cached = null;
        if (File.Exists(path))
        {
            try
            {
                var bytes = await ReadLimitedAsync(path, MaxManifest, token).ConfigureAwait(false);
                cached = await Task.Run(() => parse(bytes), token).ConfigureAwait(false);
                if (!refresh && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddDays(-1))
                    return new(cached, false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
            {
                // Leave a broken index untouched until the replacement has been validated.
            }
        }
        try
        {
            var bytes = await DownloadAsync(uri, MaxManifest, token).ConfigureAwait(false);
            var fresh = await Task.Run(() => parse(bytes), token).ConfigureAwait(false);
            await WriteAtomicAsync(path, bytes, token).ConfigureAwait(false);
            return new(fresh, false);
        }
        catch (Exception ex) when (cached != null && !token.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            return new(cached, true);
        }
    }

    private string CachePath(string kind, string key) =>
        Path.Combine(_root, kind, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".data");

    public bool IsCached(string key) => File.Exists(CachePath("models", key));

    // List previews never make a network request, even if a previously listed file has gone away.
    public Task<ModelData?> CachedModelAsync(string key, CancellationToken token) =>
        Task.Run(() =>
        {
            string path = CachePath("models", key);
            return File.Exists(path) ? ReadBundle(path) : null;
        }, token);

    public async Task<ModelData> ModelAsync(string key, CancellationToken token,
        IProgress<FetchProgress>? progress = null)
    {
        if (!CatalogText.IsToken(key)) throw new InvalidDataException("无效的模型标识。");
        var path = CachePath("models", key);
        var gate = Gate(path);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(path))
            {
                try { return await Task.Run(() => ReadBundle(path), token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException)
                {
                    // A stale or damaged entry is replaced only after all parts load.
                }
            }
            var listing = (await ModelsAsync(false, token, Costume.IsPortraitKey(key)).ConfigureAwait(false)).Catalog;
            if (!listing.Entries.TryGetValue(key, out var model))
            {
                listing = (await ModelsAsync(true, token, Costume.IsPortraitKey(key)).ConfigureAwait(false)).Catalog;
                if (!listing.Entries.TryGetValue(key, out model))
                    throw new InvalidDataException("清单中已找不到这套装扮。");
            }

            async Task<byte[]> Part(string file, int max, int step)
            {
                try { return await DownloadAsync(model.FileUri(file), max, token, progress, step, 2 + model.Textures.Length).ConfigureAwait(false); }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound &&
                                                       model.AlternateUri(file) is { } alternative)
                {
                    return await DownloadAsync(alternative, max, token, progress, step, 2 + model.Textures.Length).ConfigureAwait(false);
                }
            }
            var atlas = await Part(model.Atlas, MaxAtlas, 0).ConfigureAwait(false);
            var rig = await Part(model.Skeleton, MaxSkeleton, 1).ConfigureAwait(false);
            var pages = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in model.Textures)
                pages.Add(name, await Part(name, MaxTexture, 2 + pages.Count).ConfigureAwait(false));
            var result = await Task.Run(() => ModelData.Load(atlas, rig, pages), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            await Task.Run(() => SaveBundle(path, atlas, rig, pages, token), token).ConfigureAwait(false);
            return result;
        }
        finally { gate.Release(); }
    }

    public async Task<byte[]> VoiceAsync(VoiceTrack track, CancellationToken token)
    {
        if (!CatalogText.IsToken(track.Id) || !CatalogText.IsToken(track.DirectoryName))
            throw new InvalidDataException("无效的语音标识。");
        string path = CachePath("voices", $"{track.Language}/{track.Id}/{track.FileSize}");
        var gate = Gate(path);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length <= MaxAudio)
            {
                var cached = await ReadLimitedAsync(path, MaxAudio, token).ConfigureAwait(false);
                if (IsTrack(cached, track)) return cached;
            }
            var data = await DownloadAsync(track.FileUri, MaxAudio, token).ConfigureAwait(false);
            if (!IsTrack(data, track)) throw new InvalidDataException("语音文件不完整。");
            await WriteAtomicAsync(path, data, token).ConfigureAwait(false);
            return data;
        }
        finally { gate.Release(); }
    }

    private static bool IsTrack(byte[] bytes, VoiceTrack track)
    {
        // Catalog sizes are estimates for some languages. Check the actual response length
        // during transfer, then require the last Ogg page and usable Vorbis time offsets.
        if (bytes.Length < 58 || !bytes.AsSpan().StartsWith("OggS"u8)) return false;
        bool ended = false;
        int cursor = 0;
        while (cursor < bytes.Length)
        {
            var page = bytes.AsSpan(cursor);
            if (page.Length < 27 || !page.StartsWith("OggS"u8) || page[4] != 0) return false;
            int segments = page[26];
            if (27 + segments > page.Length) return false;
            ended = (page[5] & 4) != 0;
            cursor += 27 + segments;
            for (int i = 0; i < segments; i++) cursor += page[27 + i];
        }
        if (!ended || cursor != bytes.Length) return false;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var decoder = new NVorbis.VorbisReader(stream, false);
            double duration = decoder.TotalTime.TotalSeconds;
            return decoder.Channels is 1 or 2 && track.Clips.All(clip => clip.Start < duration);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
    }

    private SemaphoreSlim Gate(string path) =>
        _locks[(int)((uint)StringComparer.Ordinal.GetHashCode(path) % _locks.Length)];

    private static ModelData ReadBundle(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count is < 3 or > 6) throw new InvalidDataException("缓存不完整。");
        var pages = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName is "atlas" or "rig") continue;
            if (!CatalogText.IsToken(entry.FullName)) throw new InvalidDataException("无效的纹理名称。");
            pages.Add(entry.FullName, Read(entry.FullName, MaxTexture));
        }
        return ModelData.Load(Read("atlas", MaxAtlas), Read("rig", MaxSkeleton), pages);

        byte[] Read(string entry, int max)
        {
            var item = zip.GetEntry(entry);
            if (item == null || item.Length <= 0 || item.Length > max) throw new InvalidDataException();
            using var input = item.Open();
            var buffer = new byte[item.Length];
            input.ReadExactly(buffer);
            return buffer;
        }
    }

    private static void SaveBundle(string path, byte[] atlas, byte[] rig, Dictionary<string, byte[]> pages, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                Add("atlas", atlas);
                Add("rig", rig);
                if (pages.Count == 1) Add("image", pages.Values.Single());
                else foreach (var (name, bytes) in pages) Add(name, bytes);
                void Add(string key, byte[] bytes)
                {
                    using var output = zip.CreateEntry(key, CompressionLevel.NoCompression).Open();
                    output.Write(bytes);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public static async Task WriteAtomicAsync(string path, byte[] data, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await File.WriteAllBytesAsync(temporary, data, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    private static async Task<byte[]> ReadLimitedAsync(string path, int max, CancellationToken token)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length > max) throw new InvalidDataException("缓存文件过大。");
        byte[] data = new byte[input.Length];
        await input.ReadExactlyAsync(data, token).ConfigureAwait(false);
        return data;
    }

    private async Task<byte[]> DownloadAsync(Uri uri, int limit, CancellationToken token,
        IProgress<FetchProgress>? progress = null, int step = 0, int steps = 1)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("ArkSpine/1.0 (OMLS)");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var size = response.Content.Headers.ContentLength;
            if (size > limit) throw new InvalidDataException("资源超过大小限制。");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream((int)(size ?? 0));
            byte[] chunk = new byte[65536];
            int bytes;
            while ((bytes = await input.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + bytes > limit) throw new InvalidDataException("资源超过大小限制。");
                buffer.Write(chunk, 0, bytes);
                progress?.Report(new(buffer.Length, size, step, steps));
            }
            if (buffer.Length == 0 || size.HasValue && size != buffer.Length)
                throw new InvalidDataException("下载未完成。");
            return buffer.ToArray();
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("连接超时。", ex);
        }
    }
}
