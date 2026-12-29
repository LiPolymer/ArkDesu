using System.Diagnostics;
using ArkDesu.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ArkDesu.Settings;

public sealed partial class ArkDesuSettingsView : UserControl {
    static readonly (string Code, string Label)[] Languages = [
        ("CN", "中文（普通话）"),
        ("JP", "日语"),
        ("EN", "英语"),
        ("KR", "韩语")
    ];

    readonly ArkDesuService? _service;
    bool _initializing = true;
    bool _confirmClearPending;

    public ArkDesuSettingsView() : this(null) { }

    public ArkDesuSettingsView(ArkDesuService? service) {
        _service = service;
        InitializeComponent();

        DefaultLangBox.ItemsSource = Languages.Select(l => l.Label).ToArray();

        if (_service != null) {
            AcFpsBox.Value = _service.Config.AcFps;
            BatteryFpsBox.Value = _service.Config.BatteryFps;
            int langIdx = Array.FindIndex(Languages, l =>
                string.Equals(l.Code, _service.Config.DefaultLanguage, StringComparison.OrdinalIgnoreCase));
            DefaultLangBox.SelectedIndex = langIdx >= 0 ? langIdx : 0;
            CachePathText.Text = $"缓存目录：{_service.CacheRoot}";
            RefreshPowerStatus();
            RefreshCacheStats();
        }

        _initializing = false;
    }

    void OnFpsChanged(object? sender, NumericUpDownValueChangedEventArgs e) {
        if (_initializing || _service == null)
            return;
        SaveCurrentConfig();
    }

    void OnDefaultLangChanged(object? sender, SelectionChangedEventArgs e) {
        if (_initializing || _service == null)
            return;
        SaveCurrentConfig();
    }

    void SaveCurrentConfig() {
        if (_service == null)
            return;
        int langIdx = Math.Clamp(DefaultLangBox.SelectedIndex, 0, Languages.Length - 1);
        _service.UpdateConfig(new ArkDesuConfig {
            AcFps = (int)(AcFpsBox.Value ?? 60),
            BatteryFps = (int)(BatteryFpsBox.Value ?? 30),
            DefaultLanguage = Languages[langIdx].Code
        });
        RefreshPowerStatus();
    }

    void OnStopVoiceClick(object? sender, RoutedEventArgs e) => _service?.StopVoice();

    void OnRefreshCacheClick(object? sender, RoutedEventArgs e) {
        ResetClearConfirm();
        RefreshCacheStats();
    }

    void OnOpenCacheClick(object? sender, RoutedEventArgs e) {
        if (_service == null)
            return;
        Directory.CreateDirectory(_service.CacheRoot);
        Process.Start(new ProcessStartInfo(_service.CacheRoot) { UseShellExecute = true });
    }

    void OnClearCacheClick(object? sender, RoutedEventArgs e) {
        if (_service == null)
            return;
        if (!_confirmClearPending) {
            _confirmClearPending = true;
            ClearCacheButton.Content = "确认清理？";
            return;
        }
        ResetClearConfirm();
        _service.ClearCache();
        RefreshCacheStats();
    }

    void ResetClearConfirm() {
        _confirmClearPending = false;
        ClearCacheButton.Content = "清理缓存";
    }

    void RefreshPowerStatus() {
        if (_service == null)
            return;
        string mode = _service.IsOnBattery ? "使用电池" : "接通电源";
        PowerStatusText.Text = $"当前电源状态：{mode} · 生效帧率 {_service.TargetFps} FPS";
    }

    void RefreshCacheStats() {
        if (_service == null)
            return;
        var (models, voices, bytes) = _service.GetCacheStats();
        double mb = bytes / (1024.0 * 1024.0);
        CacheExpander.Description = $"已缓存 {models} 个干员模型文件 · {voices} 条语音文件 · 共 {mb:F1} MB";
    }
}
