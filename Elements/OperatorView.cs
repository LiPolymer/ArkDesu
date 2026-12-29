using System.ComponentModel;
using System.Numerics;
using ArkDesu.Rendering;
using ArkDesu.Services;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Runtime;
using Microsoft.Extensions.Logging;

namespace ArkDesu.Elements;

/// <summary>
/// Shared GPU-accelerated SkiaSharp Spine view for both <see cref="ChibiOperatorElement"/>
/// and <see cref="PortraitOperatorElement"/>.
/// </summary>
public sealed class OperatorView : Control,
    IElementView<ChibiOperatorElement>,
    IElementView<PortraitOperatorElement>,
    IFrameReadiness {

    static readonly Size ChibiDefaultSize = new(320, 320);
    static readonly Size PortraitDefaultSize = new(560, 720);
    static readonly IBrush PillBackground = new SolidColorBrush(Color.FromArgb(196, 18, 22, 30));
    static readonly IPen PillBorder = new Pen(new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)), 1);

    readonly ArkDesuService _service;
    ChibiOperatorElement? _chibi;
    PortraitOperatorElement? _portrait;
    ElementContext? _context;
    IDriverValues? _drivers;

    CancellationTokenSource? _loadCts;
    Costume? _costume;
    SpineTextureSet? _textures;
    ISpinePlayer? _player;
    string? _loadedKey;
    string? _pendingKey;
    string? _statusText;
    double _accumulator;

    bool _pointerDown;
    bool _dragging;
    Point _pressPoint;

    public OperatorView(ArkDesuService service) {
        _service = service;
        ClipToBounds = false;
    }

    public bool HasFrame => _player != null && _textures != null;

    bool IsPortrait => _portrait != null;

    string EffectiveModelKey => _chibi != null
        ? (_drivers?.Get(ChibiOperatorElement.ModelKeyField) ?? _chibi.ModelKey)
        : _portrait != null
            ? (_drivers?.Get(PortraitOperatorElement.ModelKeyField) ?? _portrait.ModelKey)
            : "";

    bool InteractionEnabled => _chibi != null
        ? (_drivers?.Get(ChibiOperatorElement.InteractionEnabledField) ?? _chibi.InteractionEnabled)
        : _portrait != null && (_drivers?.Get(PortraitOperatorElement.InteractionEnabledField) ?? _portrait.InteractionEnabled);

    bool VoiceEnabled => _chibi != null
        ? (_drivers?.Get(ChibiOperatorElement.VoiceEnabledField) ?? _chibi.VoiceEnabled)
        : _portrait != null && (_drivers?.Get(PortraitOperatorElement.VoiceEnabledField) ?? _portrait.VoiceEnabled);

    string? VoiceLang {
        get {
            var lang = _chibi?.Language ?? _portrait?.Language ?? VoiceLanguage.Auto;
            return lang == VoiceLanguage.Auto ? null : lang.ToString();
        }
    }

    double EffectiveVolume => _chibi != null
        ? (_drivers?.Get(ChibiOperatorElement.VolumeField) ?? _chibi.Volume)
        : _portrait != null
            ? (_drivers?.Get(PortraitOperatorElement.VolumeField) ?? _portrait.Volume)
            : 65;

    BehaviorOptions ResolveBehaviorOptions() {
        var c = _chibi!;
        return ChibiOperatorElement.BuildBehaviorOptions(
            automatic: _drivers?.Get(ChibiOperatorElement.AutomaticField) ?? c.Automatic,
            fixedAction: c.FixedAction,
            activityLevel: _drivers?.Get(ChibiOperatorElement.ActivityLevelField) ?? c.ActivityLevel,
            allowWalk: _drivers?.Get(ChibiOperatorElement.AllowWalkField) ?? c.AllowWalk,
            allowSit: _drivers?.Get(ChibiOperatorElement.AllowSitField) ?? c.AllowSit,
            allowSleep: _drivers?.Get(ChibiOperatorElement.AllowSleepField) ?? c.AllowSleep,
            allowSpecial: _drivers?.Get(ChibiOperatorElement.AllowSpecialField) ?? c.AllowSpecial);
    }

    PortraitFrame ResolvePortraitFrame() {
        var p = _portrait!;
        return PortraitOperatorElement.BuildPortraitFrame(
            cover: _drivers?.Get(PortraitOperatorElement.CoverField) ?? p.Cover,
            zoom: _drivers?.Get(PortraitOperatorElement.ZoomField) ?? p.Zoom,
            panX: _drivers?.Get(PortraitOperatorElement.PanXField) ?? p.PanX,
            panY: _drivers?.Get(PortraitOperatorElement.PanYField) ?? p.PanY);
    }

    public void Mount(ChibiOperatorElement element, ElementContext context) {
        _chibi = element;
        _portrait = null;
        MountCommon(element, context);
    }

    public void Mount(PortraitOperatorElement element, ElementContext context) {
        _portrait = element;
        _chibi = null;
        MountCommon(element, context);
    }

    void MountCommon(INotifyPropertyChanged model, ElementContext context) {
        _context = context;
        _drivers = context.BindDrivers(OnDriversUpdated);
        model.PropertyChanged += OnModelPropertyChanged;
        context.FrameTick += OnFrameTick;
        StartLoadModel(EffectiveModelKey);
    }

    public void Unmount() {
        if (_context != null)
            _context.FrameTick -= OnFrameTick;
        if (_chibi != null)
            _chibi.PropertyChanged -= OnModelPropertyChanged;
        if (_portrait != null)
            _portrait.PropertyChanged -= OnModelPropertyChanged;

        CancelLoad();
        ReleasePlayer();
        _drivers = null;
        _context = null;
        _chibi = null;
        _portrait = null;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var fallback = IsPortrait ? PortraitDefaultSize : ChibiDefaultSize;
        double w = double.IsFinite(availableSize.Width) ? availableSize.Width : fallback.Width;
        double h = double.IsFinite(availableSize.Height) ? availableSize.Height : fallback.Height;
        return new Size(w, h);
    }

    void OnDriversUpdated(IDriverValues values) {
        _drivers = values;
        var key = EffectiveModelKey;
        if (!string.Equals(key, _pendingKey ?? _loadedKey, StringComparison.Ordinal))
            StartLoadModel(key);
        ApplyLiveParameters();
        InvalidateVisual();
    }

    void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(ChibiOperatorElement.ModelKey)) {
            StartLoadModel(EffectiveModelKey);
            return;
        }
        ApplyLiveParameters();
        InvalidateVisual();
    }

    void ApplyLiveParameters() {
        if (_player is Actor actor && _chibi != null) {
            actor.ScalePercent = _drivers?.Get(ChibiOperatorElement.ScalePercentField) ?? _chibi.ScalePercent;
            actor.Configure(ResolveBehaviorOptions());
        } else if (_player is Portrait portrait && _portrait != null) {
            portrait.Frame = ResolvePortraitFrame();
        }
    }

    void StartLoadModel(string key) {
        if (_player != null && string.Equals(_loadedKey, key, StringComparison.Ordinal) && _pendingKey == null)
            return;
        if (string.Equals(_pendingKey, key, StringComparison.Ordinal))
            return;

        CancelLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _pendingKey = key;
        if (_player == null)
            _statusText = "正在加载干员模型…";
        InvalidateVisual();

        bool portrait = IsPortrait;
        _ = Task.Run(async () => {
            try {
                var loaded = await _service.LoadModelByKeyAsync(key, portrait, progress: null, cts.Token).ConfigureAwait(false);
                if (cts.IsCancellationRequested || loaded == null)
                    return;

                var (costume, data) = loaded.Value;
                var textures = new SpineTextureSet(data);
                await Dispatcher.UIThread.InvokeAsync(() => {
                    if (cts.IsCancellationRequested || _context == null) {
                        textures.Dispose();
                        return;
                    }
                    ReleasePlayer();
                    _costume = costume;
                    _textures = textures;
                    _loadedKey = key;
                    _pendingKey = null;
                    _statusText = null;
                    _player = CreatePlayer(data);
                    ApplyLiveParameters();
                    StepPlayer(0f);
                    InvalidateVisual();
                    _context.InvalidatePresentation();
                });
            } catch (OperationCanceledException) {
                // Normal cancellation
            } catch (Exception ex) {
                _service.Logger.LogWarning(ex, "Failed to load ArkDesu model '{ModelKey}' (portrait={Portrait}).", key, portrait);
                await Dispatcher.UIThread.InvokeAsync(() => {
                    if (cts.IsCancellationRequested)
                        return;
                    _pendingKey = null;
                    _statusText = $"模型加载失败：{ex.Message}";
                    InvalidateVisual();
                });
            }
        }, CancellationToken.None);
    }

    ISpinePlayer CreatePlayer(ModelData data) {
        if (_chibi != null) {
            return new Actor(data, ResolveBehaviorOptions()) {
                ScalePercent = _drivers?.Get(ChibiOperatorElement.ScalePercentField) ?? _chibi.ScalePercent
            };
        }

        var frame = _portrait != null ? ResolvePortraitFrame() : new PortraitFrame();
        return new Portrait(data, frame);
    }

    void OnFrameTick(TimeSpan delta) {
        if (_player == null)
            return;

        double targetInterval = 1.0 / Math.Clamp(_service.TargetFps, 10, 120);
        _accumulator += Math.Clamp(delta.TotalSeconds, 0, 0.1);
        if (_accumulator < targetInterval * 0.85)
            return;

        float dt = (float)_accumulator;
        _accumulator = 0;
        StepPlayer(dt);
        InvalidateVisual();
    }

    void StepPlayer(float elapsed) {
        if (_player == null)
            return;
        float w = (float)Math.Max(Bounds.Width, 1);
        float h = (float)Math.Max(Bounds.Height, 1);
        _player.Update(elapsed, w, h);
    }

    public override void Render(DrawingContext context) {
        base.Render(context);
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (_player != null && _textures != null && _player.Mesh.Count > 0) {
            context.Custom(new SpineSkiaDrawOperation(bounds, _textures, _player.Mesh));
            return;
        }

        if (!string.IsNullOrEmpty(_statusText)) {
            var formatted = new FormattedText(
                _statusText,
                System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                12.5,
                Brushes.White) {
                MaxTextWidth = Math.Max(80, bounds.Width - 40)
            };
            const double padX = 14, padY = 8;
            double boxW = formatted.Width + padX * 2;
            double boxH = formatted.Height + padY * 2;
            var rect = new Rect(
                Math.Max(8, (bounds.Width - boxW) * 0.5),
                Math.Max(8, (bounds.Height - boxH) * 0.5),
                boxW,
                boxH);
            context.DrawRectangle(PillBackground, PillBorder, rect, 10, 10);
            context.DrawText(formatted, new Point(rect.X + padX, rect.Y + padY));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) {
        base.OnPointerPressed(e);
        if (!InteractionEnabled || _player == null)
            return;

        var pos = e.GetPosition(this);
        var hit = new Vector2((float)pos.X, (float)pos.Y);
        if (!_player.HitTest(hit))
            return;

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed) {
            if (_player is Actor actor)
                ShowChibiContextMenu(actor);
            else if (_player is Portrait)
                ShowPortraitContextMenu();
            e.Handled = true;
            return;
        }

        if (props.IsLeftButtonPressed) {
            _pointerDown = true;
            _dragging = false;
            _pressPoint = pos;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (!_pointerDown || _player is not Actor actor)
            return;

        var pos = e.GetPosition(this);
        if (!_dragging) {
            var dx = pos.X - _pressPoint.X;
            var dy = pos.Y - _pressPoint.Y;
            if (dx * dx + dy * dy >= 36) {
                _dragging = true;
                actor.BeginDrag(new Vector2((float)pos.X, (float)pos.Y));
            }
        }
        if (_dragging) {
            actor.MoveDrag(new Vector2((float)pos.X, (float)pos.Y));
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (!_pointerDown)
            return;

        _pointerDown = false;
        e.Pointer.Capture(null);

        if (_dragging && _player is Actor actor) {
            _dragging = false;
            actor.EndDrag();
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        _dragging = false;
        TriggerInteraction(playVoice: VoiceEnabled);
        e.Handled = true;
    }

    void TriggerInteraction(bool playVoice) {
        if (_player == null)
            return;
        _player.Interact();
        InvalidateVisual();

        if (playVoice && _costume != null)
            _ = _service.PlayOperatorVoiceAsync(_costume, VoiceLang, EffectiveVolume);
    }

    void ShowChibiContextMenu(Actor actor) {
        var menu = new ContextMenu();
        var items = new List<object>();

        AddInteractionItems(items);
        items.Add(new Separator());

        void AddBehavior(string label, Behavior? behavior) {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => {
                actor.SetMode(behavior);
                InvalidateVisual();
            };
            items.Add(item);
        }

        AddBehavior("恢复自动活动", null);
        items.Add(new Separator());
        if (actor.Model.Animations.Has(Behavior.Idle)) AddBehavior("待机", Behavior.Idle);
        if (actor.Model.Animations.Has(Behavior.Walk)) AddBehavior("游走", Behavior.Walk);
        if (actor.Model.Animations.Has(Behavior.Sit)) AddBehavior("坐下", Behavior.Sit);
        if (actor.Model.Animations.Has(Behavior.Sleep)) AddBehavior("睡眠", Behavior.Sleep);
        if (actor.Model.Animations.Has(Behavior.Special)) AddBehavior("特殊动作", Behavior.Special);

        menu.ItemsSource = items;
        menu.Open(this);
    }

    void ShowPortraitContextMenu() {
        var menu = new ContextMenu();
        var items = new List<object>();

        AddInteractionItems(items);
        if (_portrait != null) {
            items.Add(new Separator());
            var reset = new MenuItem { Header = "重置取景（居中 1×）" };
            reset.Click += (_, _) => {
                _portrait.Zoom = 1.0;
                _portrait.PanX = 0.5;
                _portrait.PanY = 0.5;
            };
            items.Add(reset);
        }

        menu.ItemsSource = items;
        menu.Open(this);
    }

    void AddInteractionItems(List<object> items) {
        var interact = new MenuItem { Header = "触发互动" };
        interact.Click += (_, _) => TriggerInteraction(playVoice: VoiceEnabled);
        items.Add(interact);

        if (_costume != null) {
            var voice = new MenuItem { Header = "播放语音" };
            voice.Click += (_, _) => _ = _service.PlayOperatorVoiceAsync(_costume, VoiceLang, Math.Max(EffectiveVolume, 20));
            items.Add(voice);
        }

        var stopVoice = new MenuItem { Header = "停止语音" };
        stopVoice.Click += (_, _) => _service.StopVoice();
        items.Add(stopVoice);
    }

    void CancelLoad() {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        _pendingKey = null;
    }

    void ReleasePlayer() {
        _player = null;
        _costume = null;
        _loadedKey = null;
        _textures?.Dispose();
        _textures = null;
    }
}
