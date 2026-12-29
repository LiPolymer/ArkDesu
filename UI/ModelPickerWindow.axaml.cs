using ArkDesu.Services;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Storage;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desuwa.Framework.Editing;

namespace ArkDesu.UI;

public sealed record OperatorListItem(OperatorGroup Group, string Name, int Rarity, int OutfitCount) {
    public bool HasRarity => Rarity > 0;
    public string RarityText => $"{Rarity}★";
    public string OutfitCountText => $"{OutfitCount} 套";
}

public sealed record OutfitListItem(Costume Costume, string Name, bool IsCached, bool IsCurrent);

public sealed partial class ModelPickerWindow : FloatingToolWindow {
    readonly ArkDesuService? _service;
    readonly bool _portrait;
    readonly string? _initialKey;
    readonly Action<Costume>? _onSelected;
    readonly CancellationTokenSource _cts = new();

    ModelCatalog? _catalog;
    List<OperatorListItem> _filteredOperators = [];
    List<OutfitListItem> _currentOutfits = [];
    bool _busy;

    public Costume? SelectedCostume { get; private set; }

    public ModelPickerWindow() : this(null, false, null) { }

    public ModelPickerWindow(ArkDesuService? service, bool portrait, string? initialKey, Action<Costume>? onSelected = null) {
        _service = service;
        _portrait = portrait;
        _initialKey = initialKey;
        _onSelected = onSelected;
        InitializeComponent();

        Heading = portrait ? "选择干员动态立绘" : "选择干员基建小人";
        RarityBox.ItemsSource = new[] { "全部星级", "6★", "5★", "4★", "3★", "2★", "1★" };
        RarityBox.SelectedIndex = 0;

        Opened += (_, _) => {
            SearchBox.Focus();
            if (_service != null)
                _ = LoadCatalogAsync(refresh: false);
        };
        Closed += (_, _) => {
            _cts.Cancel();
            _cts.Dispose();
        };
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Enter && ConfirmButton.IsEnabled) {
            e.Handled = true;
            _ = ConfirmSelectionAsync();
        }
    }

    async Task LoadCatalogAsync(bool refresh) {
        if (_service == null) return;
        SetBusy(true, refresh ? "正在刷新在线索引…" : "正在加载干员目录…");
        try {
            var result = await _service.Assets.ModelsAsync(refresh, _cts.Token, portraits: _portrait);
            _catalog = result.Catalog;
            HeaderSummary.Text = $"{_catalog.Operators.Count} 名干员 · {_catalog.Entries.Count} 套时装";
            StatusText.Text = result.Stale
                ? "已加载离线缓存目录（可点击右上角刷新）"
                : "双击时装或按 Enter 立即应用";
            ApplyFilter(selectInitial: !refresh);
        } catch (OperationCanceledException) {
            // Window closed
        } catch (Exception ex) {
            StatusText.Text = $"加载目录失败：{ex.Message}";
        } finally {
            SetBusy(false);
        }
    }

    void ApplyFilter(bool selectInitial = false) {
        if (_catalog == null)
            return;

        string query = SearchBox.Text?.Trim() ?? "";
        int rarity = RarityBox.SelectedIndex switch {
            1 => 6,
            2 => 5,
            3 => 4,
            4 => 3,
            5 => 2,
            6 => 1,
            _ => 0
        };
        bool cachedOnly = CachedOnlyBox.IsChecked == true;

        _filteredOperators = _catalog.Operators
            .Where(op => rarity == 0 || op.Rarity == rarity)
            .Where(op => string.IsNullOrEmpty(query) || op.Matches(query))
            .Where(op => !cachedOnly || (_service != null && op.Outfits.Any(o => _service.Assets.IsCached(o.Key))))
            .Select(op => new OperatorListItem(op, op.Name, op.Rarity, op.Outfits.Length))
            .ToList();

        OperatorList.ItemsSource = _filteredOperators;

        if (selectInitial && !string.IsNullOrWhiteSpace(_initialKey)) {
            int opIdx = _filteredOperators.FindIndex(item => item.Group.Outfits.Any(o => o.Key == _initialKey));
            if (opIdx >= 0) {
                OperatorList.SelectedIndex = opIdx;
                int outfitIdx = _currentOutfits.FindIndex(item => item.Costume.Key == _initialKey);
                if (outfitIdx >= 0)
                    OutfitList.SelectedIndex = outfitIdx;
                return;
            }
        }

        if (_filteredOperators.Count > 0)
            OperatorList.SelectedIndex = 0;
        else {
            _currentOutfits = [];
            OutfitList.ItemsSource = Array.Empty<OutfitListItem>();
            ConfirmButton.IsEnabled = false;
        }
    }

    void OnFilterChanged(object? sender, TextChangedEventArgs e) => ApplyFilter();
    void OnRarityChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilter();
    void OnCachedOnlyChanged(object? sender, RoutedEventArgs e) => ApplyFilter();
    void OnRefreshClick(object? sender, RoutedEventArgs e) => _ = LoadCatalogAsync(refresh: true);

    void OnOperatorSelectionChanged(object? sender, SelectionChangedEventArgs e) {
        int idx = OperatorList.SelectedIndex;
        if (idx < 0 || idx >= _filteredOperators.Count) {
            _currentOutfits = [];
            OutfitList.ItemsSource = Array.Empty<OutfitListItem>();
            ConfirmButton.IsEnabled = false;
            return;
        }

        bool cachedOnly = CachedOnlyBox.IsChecked == true;
        _currentOutfits = _filteredOperators[idx].Group.Outfits
            .Where(o => !cachedOnly || (_service != null && _service.Assets.IsCached(o.Key)))
            .Select(o => new OutfitListItem(
                o,
                o.Outfit,
                IsCached: _service?.Assets.IsCached(o.Key) == true,
                IsCurrent: !string.IsNullOrWhiteSpace(_initialKey) && string.Equals(o.Key, _initialKey, StringComparison.Ordinal)))
            .ToList();

        OutfitList.ItemsSource = _currentOutfits;

        if (_currentOutfits.Count > 0)
            OutfitList.SelectedIndex = 0;
        else
            ConfirmButton.IsEnabled = false;
    }

    void OnOutfitSelectionChanged(object? sender, SelectionChangedEventArgs e) {
        ConfirmButton.IsEnabled = !_busy && OutfitList.SelectedIndex >= 0 && OutfitList.SelectedIndex < _currentOutfits.Count;
    }

    void OnOutfitDoubleTapped(object? sender, TappedEventArgs e) {
        if (ConfirmButton.IsEnabled)
            _ = ConfirmSelectionAsync();
    }

    void OnConfirmClick(object? sender, RoutedEventArgs e) => _ = ConfirmSelectionAsync();
    void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    async Task ConfirmSelectionAsync() {
        int idx = OutfitList.SelectedIndex;
        if (_service == null || _busy || idx < 0 || idx >= _currentOutfits.Count)
            return;

        var costume = _currentOutfits[idx].Costume;
        SetBusy(true, $"正在下载并校验「{costume.Label}」…");
        DownloadProgress.IsVisible = true;
        DownloadProgress.Value = 0;

        var progress = new Progress<FetchProgress>(p => {
            Dispatcher.UIThread.Post(() => {
                if (p.Percent is { } pct)
                    DownloadProgress.Value = pct;
            });
        });

        try {
            await _service.LoadModelByKeyAsync(costume.Key, _portrait, progress, _cts.Token);
            SelectedCostume = costume;
            _onSelected?.Invoke(costume);
            Close();
        } catch (OperationCanceledException) {
            // Cancelled
        } catch (Exception ex) {
            StatusText.Text = $"下载模型失败：{ex.Message}";
        } finally {
            DownloadProgress.IsVisible = false;
            SetBusy(false);
        }
    }

    void SetBusy(bool busy, string? message = null) {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        ConfirmButton.IsEnabled = !busy && OutfitList.SelectedIndex >= 0 && OutfitList.SelectedIndex < _currentOutfits.Count;
        if (message != null)
            StatusText.Text = message;
    }
}
