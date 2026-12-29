using System.Text.RegularExpressions;
using Spine;

namespace ArkSpine.Core.Playback;

public enum Behavior { Automatic, Idle, Walk, Sit, Sleep, Special, Interact, Lift }

public readonly record struct BehaviorOptions(
    Behavior Mode, int Activity, bool Walk, bool Sit, bool Sleep, bool Special)
{
    public static BehaviorOptions Default => new(Behavior.Automatic, 50, true, true, true, true);

    public bool Allows(Behavior action) => action switch
    {
        Behavior.Walk => Walk,
        Behavior.Sit => Sit,
        Behavior.Sleep => Sleep,
        Behavior.Special => Special,
        Behavior.Idle => true,
        _ => false
    };
}

public sealed record Motion(Behavior Kind, Animation? Begin, Animation Main, Animation? End)
{
    internal string Variant { get; init; } = "";
}

/// <summary>Separate playable behaviors from authored, directional transition clips.</summary>
public sealed partial class AnimationLibrary
{
    private readonly Dictionary<Behavior, Motion[]> _groups;
    private readonly Dictionary<(Behavior From, Behavior To, string Variant), Animation> _links = [];
    public Motion Rest { get; }
    public bool Has(Behavior action) => action == Behavior.Idle || _groups.ContainsKey(action);
    internal IReadOnlyList<Motion> WalkCycles => _groups.GetValueOrDefault(Behavior.Walk) ?? [];

    public AnimationLibrary(IEnumerable<Animation> animations)
    {
        var parts = new List<Part>();
        var candidates = new List<Animation>();
        foreach (var clip in animations)
        {
            if (!float.IsFinite(clip.Duration) || clip.Duration < 0) continue;
            var name = Separators().Replace(clip.Name.ToLowerInvariant(), "_").Trim('_').Replace("pick_up", "pickup");
            if (TryRegisterLink(name, clip)) continue;
            var part = Parse(name, clip);
            if (part != null && (clip.Duration > 0 || part.Phase is Phase.Single or Phase.Loop)) parts.Add(part);
            if (part == null || (part.Action != Behavior.Sleep && part.Phase is Phase.Single or Phase.Loop))
                candidates.Add(clip);
        }
        if (parts.Count == 0 && candidates.Count == 0) throw new InvalidDataException("模型没有可播放的动作。");

        var motions = new List<Motion>();
        foreach (var group in parts.GroupBy(p => (p.Action, p.Family, p.Variant)).OrderBy(g => g.Key.Variant.Length))
        {
            Animation? Find(Phase phase) => group.FirstOrDefault(p => p.Phase == phase)?.Clip;
            var main = Find(Phase.Loop) ?? Find(Phase.Single);
            if (main == null) continue;
            motions.Add(new Motion(group.Key.Action, Find(Phase.Begin), main, Find(Phase.End))
                { Variant = group.Key.Variant });
        }
        _groups = motions.GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.ToArray());
        Rest = _groups.GetValueOrDefault(Behavior.Idle)?.FirstOrDefault()
            ?? new Motion(Behavior.Idle, null,
                candidates.FirstOrDefault(a => a.Name.Equals("Default", StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault() ?? new Animation("Setup", new ExposedList<Timeline>(), 0), null);
    }

    public Motion Choose(Behavior kind, Random random, Motion? source = null)
    {
        if (_groups.TryGetValue(kind, out var choices))
        {
            if (choices.Length > 1 && source != null)
            {
                foreach (var choice in choices)
                    if (choice.Variant == source.Variant && Link(source, choice) != null) return choice;
                // A neutral pose may have a transition to just one of several
                // tagged loops. Keep that pair instead of choosing at random.
                foreach (var choice in choices)
                    if (Link(source, choice) != null) return choice;
                if (source.Variant.Length != 0)
                    foreach (var choice in choices)
                        if (choice.Variant == source.Variant) return choice;
            }
            return choices[random.Next(choices.Length)];
        }
        if (kind == Behavior.Lift && Has(Behavior.Interact)) return Choose(Behavior.Interact, random, source);
        return Rest;
    }

    // Do not attach a C1-specific bridge to a C2 pose. An untagged transition can
    // be used as a common fallback, but never play a directional clip backwards.
    internal Animation? Link(Motion from, Motion to)
    {
        if (from.Kind == to.Kind || _links.Count == 0) return null;
        if (from.Variant.Length != 0 && to.Variant.Length != 0 && from.Variant != to.Variant) return null;
        var variant = from.Variant.Length != 0 ? from.Variant : to.Variant;
        if (variant.Length != 0 && _links.TryGetValue((from.Kind, to.Kind, variant), out var clip)) return clip;
        return _links.GetValueOrDefault((from.Kind, to.Kind, ""));
    }

    internal Animation? ExitToRest(Motion source) => source.End ??
        (source.Kind == Behavior.Idle ? null : Link(source, Rest));

    internal Animation? EnterFromRest(Motion target) => target.Begin ??
        (target.Kind == Behavior.Idle ? null : Link(Rest, target));

    private enum Phase { Single, Begin, Loop, End }
    private sealed record Part(Behavior Action, string Family, string Variant, Phase Phase, Animation Clip);

    private const string Family = "idle|id[a-z]le|relax|stand|sit|sleep|move|walk|special|interact|touch|drag|pickup|lift";

    [GeneratedRegex(@"[\s_/.\\-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();

    // Examples: RelaxToSit, C1_Sit_to_Sleep, Move2Idle, Sleep_Interact.
    [GeneratedRegex(@"(?:^|_)(?<from>" + Family + @")(?:_*(?:to|2|→|>)_*|_+)(?<to>" + Family + @")(?=_|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"(?:^|_)(?<kind>" + Family + @")(?=\d|_|begin|start|loop|end|enter|exit|stop|in|out|up|down|appear|disappear|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex FamilyPattern();

    [GeneratedRegex(@"(?:^|_)(?<phase>begin|start|enter|in|appear|up|loop|end|exit|stop|out|disappear|down)(?=\d|_|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex PhasePattern();

    private static Behavior Kind(string family) => family switch
    {
        "sit" => Behavior.Sit, "sleep" => Behavior.Sleep, "walk" or "move" => Behavior.Walk,
        "special" => Behavior.Special, "interact" or "touch" => Behavior.Interact,
        "drag" or "pickup" or "lift" => Behavior.Lift, _ => Behavior.Idle
    };

    private bool TryRegisterLink(string name, Animation clip)
    {
        if (name is "standup" or "stand_up" or "getup" or "get_up" or "wakeup" or "wake_up" or "sitdown" or "fallasleep")
        {
            var pair = name switch
            {
                "sitdown" => (Behavior.Idle, Behavior.Sit, ""),
                "fallasleep" => (Behavior.Idle, Behavior.Sleep, ""),
                "wakeup" or "wake_up" => (Behavior.Sleep, Behavior.Idle, ""),
                _ => (Behavior.Sit, Behavior.Idle, "")
            };
            if (clip.Duration > 0) _links.TryAdd(pair, clip);
            return true;
        }
        var link = LinkPattern().Match(name);
        if (!link.Success) return false;
        var from = Kind(link.Groups["from"].Value);
        var to = Kind(link.Groups["to"].Value);
        var variant = name.Remove(link.Index, link.Length).Trim('_');
        if (variant is "transition" or "trans") variant = "";
        if (from != to && clip.Duration > 0) _links.TryAdd((from, to, variant), clip);
        return true;
    }

    private static Part? Parse(string name, Animation clip)
    {
        var match = FamilyPattern().Match(name);
        if (!match.Success) return null;
        var family = match.Groups["kind"].Value;
        // Remove the complete family first: "up" inside PickUp isn't a modifier.
        var remainder = Separators().Replace(name.Remove(match.Index, match.Length)
            .Insert(match.Index, "_"), "_").Trim('_');
        var phase = PhasePattern().Match(remainder);
        var part = phase.Groups["phase"].Value switch
        {
            "begin" or "start" or "enter" or "in" or "appear" or "up" => Phase.Begin,
            "loop" => Phase.Loop, "end" or "exit" or "stop" or "out" or "disappear" or "down" => Phase.End,
            _ => Phase.Single
        };
        if (phase.Success) remainder = remainder.Remove(phase.Index, phase.Length).Trim('_');
        return new(Kind(family), family, remainder, part, clip);
    }
}
