using System.Runtime.InteropServices;
using ArkDesu.Audio;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using ArkSpine.Core.Storage;
using Desuwa.Framework.Plugins;
using Microsoft.Extensions.Logging;

namespace ArkDesu.Services;

public sealed class ArkDesuConfig {
    public int AcFps { get; set; } = 60;
    public int BatteryFps { get; set; } = 30;
    public string DefaultLanguage { get; set; } = "CN";
}

/// <summary>
/// Shared plugin-wide state for ArkDesu: on-disk AssetStore cache, FPS settings, and voice player.
/// </summary>
public sealed class ArkDesuService : IDisposable {
    static readonly HashSet<string> ValidLanguages = new(StringComparer.OrdinalIgnoreCase) { "CN", "JP", "EN", "KR" };

    readonly PluginEnvironment _environment;
    readonly ILogger _log;
    readonly WaveOutVoicePlayer _voicePlayer = new();
    readonly Dictionary<string, WeakReference<ModelData>> _modelCache = new(StringComparer.Ordinal);
    readonly Lock _cacheGate = new();
    ArkDesuConfig _config;
    DateTime _powerCheckUtc;
    bool _onBattery;

    public ArkDesuService(PluginEnvironment environment) {
        _environment = environment;
        _log = environment.Logger;
        CacheRoot = Path.Combine(environment.DataDirectory, "cache");
        Assets = new AssetStore(CacheRoot);
        _config = Normalize(environment.LoadConfig<ArkDesuConfig>());
    }

    public string CacheRoot { get; }
    public AssetStore Assets { get; }
    public ILogger Logger => _log;
    public ArkDesuConfig Config => _config;

    public event Action? ConfigChanged;

    public bool IsOnBattery {
        get {
            RefreshPowerState();
            return _onBattery;
        }
    }

    public int TargetFps {
        get {
            RefreshPowerState();
            return _onBattery ? _config.BatteryFps : _config.AcFps;
        }
    }

    public void UpdateConfig(ArkDesuConfig next) {
        _config = Normalize(next);
        _environment.SaveConfig(_config);
        ConfigChanged?.Invoke();
    }

    public void StopVoice() => _voicePlayer.Stop();

    public async Task<(Costume Costume, ModelData Data)?> LoadModelByKeyAsync(
        string? modelKey,
        bool portrait,
        IProgress<FetchProgress>? progress = null,
        CancellationToken token = default) {
        var catalogResult = await Assets.ModelsAsync(refresh: false, token, portraits: portrait).ConfigureAwait(false);
        var catalog = catalogResult.Catalog;
        Costume? costume = null;
        if (!string.IsNullOrWhiteSpace(modelKey) && catalog.Entries.TryGetValue(modelKey, out var found))
            costume = found;
        costume ??= PickDefaultCostume(catalog, portrait);
        if (costume == null)
            return null;

        lock (_cacheGate) {
            if (_modelCache.TryGetValue(costume.Key, out var weak) && weak.TryGetTarget(out var cached))
                return (costume, cached);
        }

        var data = await Assets.ModelAsync(costume.Key, token, progress).ConfigureAwait(false);
        lock (_cacheGate) {
            _modelCache[costume.Key] = new WeakReference<ModelData>(data);
        }
        return (costume, data);
    }

    public async Task PlayOperatorVoiceAsync(Costume costume, string? language, double volumePercent, CancellationToken token = default) {
        if (volumePercent <= 0.5)
            return;
        string effectiveLang = string.IsNullOrWhiteSpace(language) ? _config.DefaultLanguage : language;
        try {
            var voicesResult = await Assets.VoicesAsync(refresh: false, token).ConfigureAwait(false);
            var track = voicesResult.Catalog.Find(costume, effectiveLang)
                ?? voicesResult.Catalog.Find(costume, _config.DefaultLanguage)
                ?? voicesResult.Catalog.Find(costume, "CN")
                ?? voicesResult.Catalog.Find(costume, "JP");
            if (track == null || track.Clips.Length == 0)
                return;

            var clip = track.Clips[Random.Shared.Next(track.Clips.Length)];
            var ogg = await Assets.VoiceAsync(track, token).ConfigureAwait(false);
            var wav = await Task.Run(() => VoiceDecoder.DecodeOgg(ogg, clip, token), token).ConfigureAwait(false);
            _voicePlayer.PlayWav(wav, volumePercent);
        } catch (OperationCanceledException) {
            // Normal cancellation
        } catch (Exception ex) {
            _log.LogWarning(ex, "Failed to play voice for operator '{OperatorKey}' ({Language}).", costume.OperatorKey, effectiveLang);
        }
    }

    public (int ModelCount, int VoiceCount, long TotalBytes) GetCacheStats() {
        if (!Directory.Exists(CacheRoot))
            return (0, 0, 0);
        int models = 0, voices = 0;
        long bytes = 0;
        foreach (var file in Directory.EnumerateFiles(CacheRoot, "*", SearchOption.AllDirectories)) {
            try {
                var fi = new FileInfo(file);
                bytes += fi.Length;
                var rel = Path.GetRelativePath(CacheRoot, file);
                if (rel.StartsWith("models", StringComparison.OrdinalIgnoreCase)) models++;
                else if (rel.StartsWith("voices", StringComparison.OrdinalIgnoreCase)) voices++;
            } catch (IOException) { }
        }
        return (models, voices, bytes);
    }

    public void ClearCache() {
        lock (_cacheGate) _modelCache.Clear();
        if (!Directory.Exists(CacheRoot))
            return;
        foreach (var entry in Directory.EnumerateFileSystemEntries(CacheRoot)) {
            try {
                if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
                else File.Delete(entry);
            } catch (IOException ex) {
                _log.LogWarning(ex, "Could not delete cache entry '{Path}'.", entry);
            }
        }
    }

    void RefreshPowerState() {
        var now = DateTime.UtcNow;
        if ((now - _powerCheckUtc).TotalSeconds >= 5) {
            _powerCheckUtc = now;
            _onBattery = IsRunningOnBattery();
        }
    }

    static Costume? PickDefaultCostume(ModelCatalog catalog, bool portrait) {
        var amiya = catalog.Entries.Values.FirstOrDefault(c =>
            c.OperatorKey.Contains("amiya", StringComparison.OrdinalIgnoreCase) && c.IsDefault)
            ?? catalog.Entries.Values.FirstOrDefault(c =>
                c.OperatorKey.Contains("amiya", StringComparison.OrdinalIgnoreCase));
        if (amiya != null)
            return amiya;
        return catalog.Entries.Values.FirstOrDefault(c => c.IsDefault) ?? catalog.Entries.Values.FirstOrDefault();
    }

    static ArkDesuConfig Normalize(ArkDesuConfig? cfg) {
        string lang = cfg?.DefaultLanguage?.Trim().ToUpperInvariant() ?? "CN";
        if (!ValidLanguages.Contains(lang))
            lang = "CN";
        return new() {
            AcFps = Math.Clamp(cfg?.AcFps ?? 60, 10, 120),
            BatteryFps = Math.Clamp(cfg?.BatteryFps ?? 30, 10, 60),
            DefaultLanguage = lang
        };
    }

    static bool IsRunningOnBattery() {
        if (!OperatingSystem.IsWindows())
            return false;
        return GetSystemPowerStatus(out var status) && status.ACLineStatus == 0;
    }

    public void Dispose() => _voicePlayer.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
