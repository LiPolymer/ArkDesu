using Spine;

namespace ArkSpine.Core.Playback;

/// <summary>Spine owns the pose and crossfades. The same timing eases locomotion and its pivot.</summary>
internal sealed class MotionTrack(SkeletonData data)
{
    private readonly AnimationState _state = new(new AnimationStateData(data));
    private readonly int[] _visibleSlots = new int[data.Bones.Count];
    private readonly byte[] _signs = new byte[data.Bones.Count];
    private bool _checkReflection;
    private float _handover;
    private float _mixElapsed;
    private float _walkFrom, _walkTo, _walkDuration, _walkElapsed;

    internal TrackEntry Current => _state.GetCurrent(0);
    internal float WalkWeight { get; private set; }

    // A flip in a large subtree mirrors a silhouette instantly in Spine 3.8.
    // Ignore small details (eyes, fingers, particles) that flip as part of a clip.
    private int InspectPose(Skeleton skeleton)
    {
        Array.Clear(_visibleSlots);
        int total = 0;
        foreach (var slot in skeleton.Slots)
        {
            if (!slot.Bone.Active || slot.A <= .05f || slot.Attachment is not
                (RegionAttachment { A: > .05f } or MeshAttachment { A: > .05f })) continue;
            _visibleSlots[slot.Bone.Data.Index]++;
            total++;
        }
        for (int i = _visibleSlots.Length - 1; i >= 0; i--)
        {
            var bone = skeleton.Bones.Items[i];
            _signs[i] = Orientation(bone);
            if (bone.Parent is { } parent) _visibleSlots[parent.Data.Index] += _visibleSlots[i];
        }
        return total;
    }

    private static byte Orientation(Bone bone) =>
        (byte)((bone.ScaleX < 0 ? 1 : 0) | (bone.ScaleY < 0 ? 2 : 0));

    internal float TakeHandover()
    {
        float duration = _handover;
        _handover = 0;
        return duration;
    }

    internal static float MixSeconds(Behavior from, Behavior to) => (from, to) switch
    {
        (Behavior.Lift, _) or (_, Behavior.Lift) => .11f,
        (Behavior.Interact, _) or (_, Behavior.Interact) => .14f,
        (Behavior.Sleep, _) or (_, Behavior.Sleep) => .36f,
        (Behavior.Sit, _) or (_, Behavior.Sit) => .30f,
        (Behavior.Special, _) or (_, Behavior.Special) => .23f,
        _ => .20f
    };

    internal void Play(Animation clip, bool loop, float mix, bool walking, bool authored = false, float start = 0)
    {
        bool cold = Current == null;
        var entry = _state.SetAnimation(0, clip, loop);
        entry.TrackTime = start;
        float remaining = clip.Duration - start;
        // A non-looping clip must have time to show its own key poses, even if it is very short.
        if (!loop && remaining > 0) mix = Math.Min(mix, remaining * .35f);
        entry.MixDuration = entry.MixingFrom == null ? 0 : mix;
        _checkReflection = !authored && entry.MixDuration >= .1f;
        if (entry.MixingFrom is { } previous)
        {
            if (start > 0) previous.TimeScale = 0; // The cancelled segment must not continue moving away.
            previous.AttachmentThreshold = .5f;
            previous.DrawOrderThreshold = .5f;
        }
        _mixElapsed = 0;
        float speed = walking ? 1 : 0;
        if (cold && !authored)
        {
            WalkWeight = _walkFrom = _walkTo = speed;
            _walkDuration = 0;
        }
        else if (speed != _walkTo)
        {
            _walkFrom = WalkWeight;
            _walkTo = speed;
            _walkElapsed = 0;
            _walkDuration = authored ? Math.Clamp(remaining, .06f, .35f) : Math.Max(.1f, mix);
        }
    }

    internal void Step(Skeleton skeleton, float elapsed)
    {
        _state.Update(elapsed);
        var entry = Current;
        if (entry.MixingFrom != null && _mixElapsed < entry.MixDuration)
        {
            // Advance the real track clock at normal speed; ease only the blend weight.
            _mixElapsed += elapsed;
            entry.MixTime = entry.MixDuration * Smooth(_mixElapsed / entry.MixDuration);
        }
        if (_walkElapsed < _walkDuration)
        {
            _walkElapsed += elapsed;
            WalkWeight = float.Lerp(_walkFrom, _walkTo, Smooth(_walkElapsed / _walkDuration));
        }
        int total = _checkReflection ? InspectPose(skeleton) : 0;
        // A segment can end exactly on a frame boundary. On an unkeyed axis
        // Spine restores the setup sign only once the blend actually advances.
        _checkReflection &= entry.MixTime == 0;
        _state.Apply(skeleton);
        if (total > 0)
        {
            for (int i = 0; i < _visibleSlots.Length; ++i)
            {
                if (_visibleSlots[i] * 4 < total || _signs[i] == Orientation(skeleton.Bones.Items[i])) continue;
                // Interpolating through zero would flatten the character. Hand the
                // two intact poses to the renderer instead of deforming the skeleton.
                _handover = Math.Min(.22f, entry.MixDuration);
                _checkReflection = false;
                _mixElapsed = entry.MixTime = entry.MixDuration;
                _state.Apply(skeleton);
                break;
            }
        }
        skeleton.Update(elapsed);
    }

    internal void Reset()
    {
        _state.ClearTracks();
        _handover = 0;
        _checkReflection = false;
        _mixElapsed = _walkDuration = _walkElapsed = _walkFrom = _walkTo = WalkWeight = 0;
    }

    private static float Smooth(float t) => t >= 1 ? 1 : t * t * (3 - 2 * t);
}
