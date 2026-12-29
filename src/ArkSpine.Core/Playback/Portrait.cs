using System.Numerics;
using Spine;

namespace ArkSpine.Core.Playback;

public interface ISpinePlayer
{
    ModelData Model { get; }
    PoseMesh Mesh { get; }
    void Update(float elapsed, float width, float height);
    void PrepareThumbnail();
    void Interact();
    bool HitTest(Vector2 position);
}

// Center is relative to the component. The interaction rectangle is relative to the
// sampled rest pose, with its origin at the top left, independent of screen DPI.
public sealed record PortraitFrame(bool Cover = false, float Zoom = 1, float X = .5f, float Y = .5f,
    float Left = .25f, float Top = .15f, float Right = .75f, float Bottom = .85f)
{
    public PortraitFrame Reset(bool cover = false) => this with { Cover = cover, Zoom = 1, X = .5f, Y = .5f };

    public PortraitFrame Validated()
    {
        static float Limit(float value, float min, float max, float fallback) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : Math.Clamp(fallback, min, max);
        float left = Limit(Left, 0, .98f, .25f), top = Limit(Top, 0, .98f, .15f);
        return this with
        {
            Zoom = Limit(Zoom, .1f, 12, 1), X = Limit(X, -12, 13, .5f), Y = Limit(Y, -12, 13, .5f),
            Left = left, Top = top, Right = Limit(Right, left + .02f, 1, .75f),
            Bottom = Limit(Bottom, top + .02f, 1, .85f)
        };
    }

    // Handles run clockwise from top left, with the move handle last.
    public PortraitFrame Adjust(Extents rest, Vector2 viewport, bool region, int handle, Vector2 delta)
    {
        var map = Map(rest, viewport);
        bool left = handle is 0 or 3, top = handle < 2;
        if (!region)
        {
            var center = map.ToView(new Vector2(.5f));
            if (handle == 4)
            {
                var pos = (center + delta) / viewport;
                return (this with { X = pos.X, Y = pos.Y }).Validated();
            }
            var diagonal = Vector2.Min(map.Size, viewport) * new Vector2(left ? -.5f : .5f, top ? -.5f : .5f);
            float factor = 1 + Vector2.Dot(delta, diagonal) / diagonal.LengthSquared();
            return (this with { Zoom = Zoom * factor }).Validated();
        }
        var shift = delta / map.Size;
        if (handle == 4)
        {
            float dx = Math.Clamp(shift.X, -Left, 1 - Right);
            float dy = Math.Clamp(shift.Y, -Top, 1 - Bottom);
            return this with { Left = Left + dx, Top = Top + dy, Right = Right + dx, Bottom = Bottom + dy };
        }
        return (this with
        {
            Left = left ? Math.Min(Left + shift.X, Right - .02f) : Left,
            Top = top ? Math.Min(Top + shift.Y, Bottom - .02f) : Top,
            Right = left ? Right : Right + shift.X, Bottom = top ? Bottom : Bottom + shift.Y
        }).Validated();
    }

    public Framing Map(Extents rest, Vector2 viewport)
    {
        var size = new Vector2(rest.Width, rest.Height);
        var factors = viewport / size;
        float scale = Zoom * (Cover ? Math.Max(factors.X, factors.Y) : Math.Min(factors.X, factors.Y));
        var extent = size * scale;
        var center = viewport * new Vector2(X, Y);
        var reach = extent * .45f;
        center = Vector2.Clamp(center, -reach, viewport + reach);
        return new(center - extent / 2, extent);
    }
}

public readonly record struct Framing(Vector2 Origin, Vector2 Size)
{
    public Vector2 ToView(Vector2 point) => Origin + point * Size;
    public Vector2 ToImage(Vector2 point) => (point - Origin) / Size;
}

public sealed class Portrait : ISpinePlayer
{
    public ModelData Model { get; }
    public PoseMesh Mesh { get; } = new();
    public PortraitFrame Frame { get; set; }
    public bool CanInteract => Model.Animations.Has(Behavior.Interact);
    public bool Reacting => _state.GetCurrent(0) is { Loop: false };
    private readonly Skeleton _pose;
    private readonly AnimationState _state;
    private Vector2 _viewport;
    private Framing _mapping;
    private PortraitFrame _drawn;

    public Portrait(ModelData model, PortraitFrame frame)
    {
        Model = model;
        _drawn = Frame = frame.Validated();
        _pose = new(model.Skeleton);
        _state = new(new AnimationStateData(model.Skeleton) { DefaultMix = .14f });
        PrepareThumbnail();
    }

    public void PrepareThumbnail()
    {
        _state.ClearTracks();
        _pose.SetToSetupPose();
        _state.SetAnimation(0, Model.Animations.Rest.Main, true);
    }

    public void Interact()
    {
        if (!CanInteract || Reacting) return;
        var action = Model.Animations.Choose(Behavior.Interact, Random.Shared);
        _state.SetAnimation(0, action.Main, false);
        _state.AddAnimation(0, Model.Animations.Rest.Main, true, 0);
    }

    public void Update(float elapsed, float width, float height)
    {
        if (!(width > 0 && height > 0)) return;
        _viewport = new(width, height);
        _drawn = Frame;
        var rest = Model.Standing;
        _mapping = Frame.Map(rest, _viewport);
        _state.Update(elapsed);
        _state.Apply(_pose);
        _pose.UpdateWorldTransform();
        Mesh.Build(_pose);
        var scale = 2 * _mapping.Size / new Vector2(rest.Width, rest.Height) / _viewport;
        var topLeft = (2 * _mapping.Origin / _viewport - Vector2.One) * new Vector2(1, -1);
        Mesh.Project(topLeft - new Vector2(rest.Left, rest.Top) * scale, scale);
    }

    public bool HitTest(Vector2 position)
    {
        if (position.X < 0 || position.Y < 0 || position.X >= _viewport.X || position.Y >= _viewport.Y) return false;
        var uv = _mapping.ToImage(position);
        if (uv.X < _drawn.Left || uv.X > _drawn.Right || uv.Y < _drawn.Top || uv.Y > _drawn.Bottom) return false;
        return Mesh.Contains((2 * position / _viewport - Vector2.One) * new Vector2(1, -1), Model.Textures);
    }
}
