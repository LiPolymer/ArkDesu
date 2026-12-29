namespace ArkSpine.Core.Playback;

/// <summary>Accelerated fall and a single positional rebound without deforming the pose.</summary>
internal sealed class Landing(float releaseBottom)
{
    private const float ReboundTime = .15f;
    private readonly float _fallTime = Math.Clamp(MathF.Sqrt(2 * Math.Max(0, .98f - releaseBottom) / 12f), .06f, .18f);
    private readonly float _impact = .008f + Math.Clamp(.98f - releaseBottom, 0, .2f) * .04f;
    private float _elapsed;

    public bool Settled => _elapsed >= _fallTime + ReboundTime;

    public float Sample(float elapsed)
    {
        const float floor = .98f;
        _elapsed += elapsed;
        float t = _elapsed - _fallTime;
        if (t < 0)
        {
            float progress = _elapsed / _fallTime;
            return releaseBottom + (floor - releaseBottom) * progress * progress;
        }
        if (Settled) return floor;
        // One arch with zero velocity at both endpoints. No oscillation tail.
        float lift = MathF.Sin(MathF.PI * t / ReboundTime);
        return floor - .45f * _impact * lift * lift;
    }
}
