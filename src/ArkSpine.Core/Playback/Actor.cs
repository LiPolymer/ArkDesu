using System.Numerics;
using Spine;

namespace ArkSpine.Core.Playback;

/// <summary>One component's animation and pointer state. All methods run on the owning view's thread.</summary>
public sealed class Actor : ISpinePlayer
{
    public const double DefaultScalePercent = 50;
    public static double ClampScale(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, 25, 100) : DefaultScalePercent;

    public double ScalePercent
    {
        get;
        set => field = ClampScale(value);
    } = DefaultScalePercent;

    private enum Phase { Entering, Holding, Leaving }
    private readonly Random _random;
    private readonly TimeProvider _clock;
    private readonly Skeleton _skeleton;
    private readonly MotionTrack _track;
    private PoseMesh? _spare;
    private float _fadeProgress, _fadeDuration;
    private Motion _motion = null!;
    private Phase _phase;
    private Behavior _segmentFrom;
    private Animation? _entrance;
    private Motion? _resume;
    private bool _once;
    private float _remaining;
    private float _reaction;
    private float _center = .5f;
    private float _bottom = .98f;
    private float _drawnBottom = .98f;
    private float _drawnCenter = .5f;
    private float _liftTime;
    private Landing? _landing;
    private float _width, _height, _drawnScale;
    private Vector2 _grabOffset;
    private int _direction = 1;
    private const float TurnDuration = .20f;
    private float _turnRemaining;
    private BehaviorOptions _options;

    public Actor(ModelData data, BehaviorOptions options, Random? random = null, TimeProvider? clock = null)
    {
        Model = data;
        _random = random ?? Random.Shared;
        _clock = clock ?? TimeProvider.System;
        _skeleton = new(data.Skeleton);
        _track = new(data.Skeleton);
        _options = options;
        Start(DefaultBehavior);
    }

    public ModelData Model { get; }
    public PoseMesh Mesh { get; private set; } = new();
    public Behavior Mode => TemporaryMode ?? _options.Mode;
    public Behavior? TemporaryMode { get; private set; }
    public Behavior Current => _motion.Kind;
    public bool IsHeld { get; private set; }
    public bool IsLanding => _landing != null;
    public bool IsTemporaryAction => IsHeld || _once;
    public float Center => _center;
    public string CurrentClip => _track.Current.Animation.Name;
    public bool IsNight => _clock.GetLocalNow().Hour is >= 22 or < 6;
    private bool CanChoose(Behavior action) =>
        _options.Allows(action) && (action != Behavior.Sleep || IsNight);
    private Behavior DefaultBehavior => Mode is >= Behavior.Idle and <= Behavior.Special && Model.Animations.Has(Mode)
        ? Mode : Behavior.Idle;

    public void Configure(BehaviorOptions options)
    {
        bool modeChanged = _options.Mode != options.Mode;
        _options = options;
        if (modeChanged) SetMode(null);
        else if (!IsTemporaryAction && Mode == Behavior.Automatic)
        {
            if (!CanChoose(Current)) Start(Behavior.Idle);
            else if (_phase == Phase.Holding && Current != Behavior.Special) _remaining = HoldTime(Current);
        }
    }

    public void SetMode(Behavior? mode)
    {
        if (mode.HasValue && mode != Behavior.Automatic && !Model.Animations.Has(mode.Value)) return;
        var interrupted = IsTemporaryAction;
        TemporaryMode = mode;
        IsHeld = false;
        _resume = null;
        _landing = null;
        _bottom = .98f;
        _reaction = 0;
        if (interrupted || Current != DefaultBehavior) Start(DefaultBehavior);
        else if (_phase == Phase.Holding)
        {
            // A special selected by auto-play was started as a non-looping track.
            // Pinning it must loop the track itself, not just stop the scheduler.
            _track.Current.Loop = true;
            _remaining = HoldTime(Current);
        }
    }

    public void PlaySpecialOnce()
    {
        if (IsHeld || !Model.Animations.Has(Behavior.Special)) return;
        _landing = null;
        Interrupt(Behavior.Special);
    }

    public void Interact()
    {
        if (IsHeld) return;
        _landing = null;
        if (Model.Animations.Has(Behavior.Interact)) Interrupt(Behavior.Interact);
        else _reaction = .32f; // A short hop also gives feedback for skins with no touch clip.
    }

    private void Interrupt(Behavior action)
    {
        RememberMotion();
        Start(action, true);
    }

    private void RememberMotion()
    {
        if (_once || IsHeld) return;
        // Automatic sleep must be drawn anew after waking. Pinned sleep still resumes.
        _resume = Mode == Behavior.Automatic && Current is Behavior.Sleep or Behavior.Special ? null : _motion;
    }

    public void BeginDrag(Vector2 position)
    {
        if (IsHeld || _width <= 0 || _height <= 0) return;
        RememberMotion();
        IsHeld = true;
        _landing = null;
        _reaction = 0;
        _liftTime = 0;
        _grabOffset = new Vector2(_drawnCenter * _width, _drawnBottom * _height) - position;
        Start(Behavior.Lift);
        MoveDrag(position);
    }

    public void MoveDrag(Vector2 position)
    {
        if (!IsHeld || _width <= 0 || _height <= 0) return;
        var anchor = position + _grabOffset;
        _center = Math.Clamp(anchor.X / _width, 0f, 1f);
        _bottom = Math.Clamp(anchor.Y / _height, 0f, 1.04f);
    }

    public void EndDrag()
    {
        if (!IsHeld) return;
        _landing = new Landing(_drawnBottom);
        Release();
    }

    public void CancelDrag()
    {
        _landing = null;
        if (IsHeld) Release();
    }

    private void Release()
    {
        IsHeld = false;
        _bottom = .98f;
        Resume();
    }

    private void Resume()
    {
        var saved = _resume;
        _resume = null;
        if (saved != null && (Mode == Behavior.Automatic ? CanChoose(saved.Kind) : saved.Kind == DefaultBehavior))
            SwitchTo(saved, false);
        else Start(DefaultBehavior);
    }

    private void Start(Behavior action, bool once = false) =>
        SwitchTo(Model.Animations.Choose(action, _random, _motion), once);

    private void SwitchTo(Motion target, bool once)
    {
        var previous = _motion;
        _motion = target;
        _once = once;
        var library = Model.Animations;
        _entrance = library.EnterFromRest(target);
        if (previous == null)
        {
            Enter(0);
            return;
        }

        // A return command part-way through sitting down should not make the
        // actor finish sitting first. Seek the complementary *forward* clip.
        float reverseStart = _phase == Phase.Holding ? 0 :
            Math.Clamp(_remaining / _track.Current.Animation.Duration, 0, 1);
        if (_phase != Phase.Holding && target.Kind == _segmentFrom)
        {
            var origin = _phase == Phase.Leaving ? library.Rest : previous;
            _entrance = library.Link(origin, target) ?? (origin.Kind == Behavior.Idle
                ? library.EnterFromRest(target) : target.Kind == Behavior.Idle ? library.ExitToRest(origin) : null);
            if (_entrance == null || reverseStart == 1) Hold(.10f);
            else Enter(.045f, origin.Kind, reverseStart);
            return;
        }

        // While returning to neutral, replace only the destination. Never
        // replay the exit or enqueue a backlog of old inputs.
        if (_phase == Phase.Leaving) return;

        bool interrupted = _phase == Phase.Entering;
        if (interrupted && previous == target) return;
        if (library.Link(previous, target) is { } bridge)
        {
            // A dedicated A -> B clip already contains both halves of the motion.
            _entrance = bridge;
            Enter(interrupted ? .12f : .045f, previous.Kind);
        }
        else if (previous.Kind != target.Kind && library.ExitToRest(previous) is { } exit)
        {
            float progress = interrupted && _segmentFrom == Behavior.Idle ? reverseStart : 0;
            if (progress == 1) Enter(.10f);
            else Segment(exit, Phase.Leaving, previous.Kind, interrupted ? .12f : .045f, progress);
        }
        else
        {
            float fade = MotionTrack.MixSeconds(previous.Kind, target.Kind);
            Enter(_entrance != null && previous.Kind == Behavior.Idle ? .045f : fade);
        }
    }

    private void Segment(Animation clip, Phase phase, Behavior from, float mix, float progress)
    {
        _phase = phase;
        _segmentFrom = from;
        float start = clip.Duration * progress;
        _track.Play(clip, false, mix, phase == Phase.Entering && Current == Behavior.Walk, authored: true, start: start);
        _remaining = clip.Duration - start;
    }

    private void Enter(float mix, Behavior from = Behavior.Idle, float progress = 0)
    {
        if (_entrance is { } enter)
        {
            _entrance = null;
            Segment(enter, Phase.Entering, from, mix, progress);
        }
        else Hold(mix);
    }

    private void Hold(float mix)
    {
        _entrance = null;
        _phase = Phase.Holding;
        bool single = _once || Current == Behavior.Special && Mode == Behavior.Automatic;
        _track.Play(_motion.Main, !single, mix, Current == Behavior.Walk);
        _remaining = single ? Math.Max(.04f, _motion.Main.Duration) : HoldTime(Current);
    }

    private float HoldTime(Behavior action)
    {
        if (Mode != Behavior.Automatic || IsHeld || action == Behavior.Sleep) return float.PositiveInfinity;
        var baseTime = action switch
        {
            Behavior.Walk => 3f, Behavior.Sit => 9f, _ => 6f
        };
        float factor = 1.95f - Math.Clamp(_options.Activity, 0, 100) * .015f;
        return Math.Max(_motion.Main.Duration, baseTime * factor * (.75f + .6f * _random.NextSingle()));
    }

    private void Advance(bool canWalk)
    {
        switch (_phase)
        {
            case Phase.Leaving:
                Enter(_entrance != null || Current == Behavior.Idle
                    ? .045f : MotionTrack.MixSeconds(Behavior.Idle, Current));
                return;
            case Phase.Entering:
                Hold(.035f);
                return;
        }
        if (_once) { Resume(); return; }
        if (IsHeld || Mode != Behavior.Automatic)
        {
            _remaining = float.PositiveInfinity;
            return;
        }
        if (Current != Behavior.Idle)
        {
            Start(Behavior.Idle);
            return;
        }
        // Two tickets for walking, one for each other eligible action.
        Span<Behavior> choices = stackalloc Behavior[5];
        int count = 0;
        if (canWalk && CanChoose(Behavior.Walk) && Model.Animations.Has(Behavior.Walk))
        {
            choices[count++] = Behavior.Walk;
            choices[count++] = Behavior.Walk;
        }
        for (Behavior kind = Behavior.Sit; kind <= Behavior.Special; kind++)
            if (CanChoose(kind) && Model.Animations.Has(kind)) choices[count++] = kind;
        // Don't start a new activity in the middle of a fallback interaction.
        if (count > 0 && _reaction == 0) Start(choices[_random.Next(count)]);
        else _remaining = HoldTime(Behavior.Idle);
    }

    /// <summary>Sample the steady pose, not the first frame of a transition into it.</summary>
    public void PrepareThumbnail()
    {
        _landing = null;
        _turnRemaining = 0;
        Mesh.Outgoing = null;
        Mesh.OutgoingOpacity = 0;
        _entrance = null;
        _track.Reset();
        _skeleton.SetToSetupPose();
        Hold(0);
        var current = _track.Current;
        current.TrackTime = _motion.Main.Duration * .35f;
    }

    public void Update(float elapsed, float width, float height)
    {
        if (width <= 0 || height <= 0 || !float.IsFinite(width + height + elapsed)) return;
        bool changedSize = _width != width || _height != height;
        _width = width;
        _height = height;
        elapsed = Math.Clamp(elapsed, 0, .1f);
        var stand = Model.Standing;
        // A fixed projection for this component size and user percentage. The
        // current pose, its attachments and the animation phase never change it.
        var walk = Model.Walking;
        float scale = Math.Min(height * .96f / stand.Height, width * .98f / Math.Max(stand.Width, walk.Width))
                      * (float)(ScalePercent / 100);
        // A narrow slot can leave only one or two pixels of free space. Avoid
        // vibrating between both edges every frame when a step barely fits.
        bool canWalk = width - walk.Width * scale > Math.Max(1, stand.Height * scale * .08f);
        // A skin without an interaction clip wakes after its feedback hop.
        bool hopFinished = _reaction > 0 && _reaction <= elapsed;
        _reaction = Math.Max(0, _reaction - elapsed);
        if (Mode == Behavior.Automatic && !IsTemporaryAction)
        {
            if (Current == Behavior.Sleep && (hopFinished || !CanChoose(Current))) Start(Behavior.Idle);
            else if (Current == Behavior.Walk && !canWalk) Start(Behavior.Idle);
        }

        // Apply a segment's final pose. Only the remainder of this rendering
        // interval belongs to the next clip, even when frames are infrequent.
        float rest = elapsed;
        while (_remaining <= rest)
        {
            _track.Step(_skeleton, _remaining);
            rest -= _remaining;
            Advance(canWalk);
        }
        _remaining -= rest;
        _track.Step(_skeleton, rest);
        _skeleton.UpdateWorldTransform();
        AdvanceHandover(elapsed, changedSize || scale != _drawnScale);
        _drawnScale = scale;
        Mesh.Build(_skeleton);
        if (!Mesh.Bounds.Usable) return;

        Project(elapsed, width, height, scale, canWalk);
    }

    private void AdvanceHandover(float elapsed, bool changedSize)
    {
        float duration = _track.TakeHandover();
        if (changedSize)
        {
            Mesh.Outgoing = null;
            Mesh.OutgoingOpacity = 0;
            return;
        }
        if (duration > 0 && Mesh.Count > 0)
        {
            // Preserve the last projected triangles. If the direction changes again
            // mid-fade, swap the weights rather than restarting at full opacity.
            _fadeProgress = Mesh.Outgoing == null ? 0 : 1 - _fadeProgress;
            _fadeDuration = duration;
            Mesh.Outgoing = null;
            Mesh.OutgoingOpacity = 0;
            (_spare, Mesh) = (Mesh, _spare ?? new PoseMesh());
            Mesh.Outgoing = _spare;
        }
        if (Mesh.Outgoing == null) return;
        _fadeProgress = Math.Min(1, _fadeProgress + elapsed / _fadeDuration);
        float t = _fadeProgress;
        Mesh.OutgoingOpacity = 1 - t * t * (3 - 2 * t);
        if (t == 1) Mesh.Outgoing = null;
    }

    private void Project(float elapsed, float width, float height, float scale, bool canWalk)
    {
        var stand = Model.Standing;
        var walk = Model.Walking;
        var bounds = Mesh.Bounds;
        float walkWeight = _track.WalkWeight;
        if (walkWeight > 0 && !IsHeld && !IsLanding)
        {
            if (canWalk) Walk(elapsed, walkWeight, width, scale);
            else _center = .5f;
        }

        float bottom = .98f * height;
        if (IsHeld)
        {
            _liftTime = Math.Min(1, _liftTime + elapsed / .10f);
            float lift = _liftTime * _liftTime * (3 - 2 * _liftTime);
            bottom = Math.Min(.98f, _bottom - .06f * lift) * height;
        }
        else if (_landing != null)
        {
            bottom = _landing.Sample(elapsed) * height;
            if (_landing.Settled) _landing = null;
        }
        if (_reaction > 0)
            bottom -= stand.Height * scale * .025f * MathF.Sin(_reaction * MathF.PI / .32f);

        bottom = ClampAnchor(bottom, (bounds.Top - stand.Bottom) * scale,
            height + (bounds.Bottom - stand.Bottom) * scale);
        float sx = TurnScale(elapsed) * scale;
        float pivot = float.Lerp(stand.Center, walk.Center, walkWeight);
        float left = (pivot - bounds.Left) * Math.Abs(sx);
        float right = (bounds.Right - pivot) * Math.Abs(sx);
        if (sx < 0) (left, right) = (right, left);
        float x = ClampAnchor(_center * width, left, width - right);
        if (Mesh.Outgoing != null && (IsHeld || IsLanding || walkWeight > 0))
            Mesh.Outgoing.Translate(new Vector2(2 * (x / width - _drawnCenter), 2 * (_drawnBottom - bottom / height)));
        _drawnCenter = x / width;
        _drawnBottom = bottom / height;
        // Never feed rounded, pose-clamped pixel coordinates back into the walk
        // integrator: it can end up one ULP short of the boundary indefinitely.
        if (IsHeld || IsLanding) _center = Math.Clamp(x / width, 0, 1);

        var origin = new Vector2((x - pivot * sx) * 2 / width - 1,
            1 - (bottom + stand.Bottom * scale) * 2 / height);
        Mesh.Project(origin, new Vector2(2 * sx / width, 2 * scale / height));
    }

    private void Walk(float elapsed, float weight, float width, float scale)
    {
        float edge = .5f * Model.Walking.Width * scale / width;
        _center = Math.Clamp(_center, edge, 1 - edge);
        if (_turnRemaining == 0 && (_direction > 0 ? _center >= 1 - edge : _center <= edge))
        {
            _direction = -_direction;
            _turnRemaining = TurnDuration;
        }
        // Stay on the edge until the turn finishes, even at low frame rates.
        float travel = Math.Max(0, elapsed - _turnRemaining);
        float step = travel * weight * Model.Standing.Height * scale * .38f / width;
        _center = Math.Clamp(_center + _direction * step, edge, 1 - edge);
    }

    private float TurnScale(float elapsed)
    {
        // Finish the flip even if a tap or drag interrupts walking.
        _turnRemaining = Math.Max(0, _turnRemaining - elapsed);
        if (_turnRemaining == 0) return _direction;
        float phase = _turnRemaining / TurnDuration;
        // Keep the edge-on pose visible and hittable at the midpoint.
        float cosine = MathF.Cos(MathF.PI * phase);
        float width = MathF.Sqrt(float.Lerp(.02f, 1, cosine * cosine));
        return phase > .5f ? -_direction * width : _direction * width;
    }

    private static float ClampAnchor(float value, float min, float max) =>
        min > max ? value : Math.Clamp(value, min, max);

    public bool HitTest(Vector2 position)
    {
        if (position.X < 0 || position.X >= _width || position.Y < 0 || position.Y >= _height) return false;
        var visible = Mesh.OutgoingOpacity > .5f && Mesh.Outgoing != null ? Mesh.Outgoing : Mesh;
        return visible.Bounds.Usable && visible.Contains(
            new Vector2(position.X * 2 / _width - 1, 1 - position.Y * 2 / _height), Model.Textures);
    }
}
