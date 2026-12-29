using System.ComponentModel.DataAnnotations;
using ArkSpine.Core.Playback;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace ArkDesu.Elements;

public enum ChibiAction {
    [Display(Name = "待机")] Idle,
    [Display(Name = "游走")] Walk,
    [Display(Name = "坐下")] Sit,
    [Display(Name = "睡眠")] Sleep,
    [Display(Name = "特殊动作")] Special
}

public enum VoiceLanguage {
    [Display(Name = "跟随插件设置")] Auto,
    [Display(Name = "中文（普通话）")] CN,
    [Display(Name = "日语")] JP,
    [Display(Name = "英语")] EN,
    [Display(Name = "韩语")] KR
}

[Element("chibi", "干员基建小人", "ArkDesu")]
public sealed partial class ChibiOperatorElement : Element {
    [ModelProperty("modelKey", "干员与时装", Drivable = true)]
    public partial string ModelKey { get; set; } = "";

    [ModelProperty("scalePercent", "干员缩放 (%)", PropertyKind.Number, Min = 25, Max = 100, Step = 5, Drivable = true)]
    public partial double ScalePercent { get; set; } = Actor.DefaultScalePercent;

    [ModelProperty("automatic", "自动活动", Drivable = true)]
    public partial bool Automatic { get; set; } = true;

    [ModelProperty("fixedAction", "固定动作", Visible = nameof(IsFixedMode))]
    public partial ChibiAction FixedAction { get; set; } = ChibiAction.Idle;

    [ModelProperty("activity", "活跃度", PropertyKind.Number, Min = 0, Max = 100, Step = 5, Visible = nameof(Automatic), Drivable = true)]
    public partial double ActivityLevel { get; set; } = 50;

    [ModelProperty("allowWalk", "游走", Visible = nameof(Automatic), Drivable = true)]
    public partial bool AllowWalk { get; set; } = true;

    [ModelProperty("allowSit", "坐下", Visible = nameof(Automatic), Drivable = true)]
    public partial bool AllowSit { get; set; } = true;

    [ModelProperty("allowSleep", "夜间睡眠", Visible = nameof(Automatic), Drivable = true)]
    public partial bool AllowSleep { get; set; } = true;

    [ModelProperty("allowSpecial", "特殊动作", Visible = nameof(Automatic), Drivable = true)]
    public partial bool AllowSpecial { get; set; } = true;

    [ModelProperty("interactionEnabled", "点击/拖动互动", Drivable = true)]
    public partial bool InteractionEnabled { get; set; } = true;

    [ModelProperty("voiceEnabled", "互动语音", Visible = nameof(InteractionEnabled), Drivable = true)]
    public partial bool VoiceEnabled { get; set; } = true;

    [ModelProperty("language", "语音语种", Visible = nameof(IsVoiceActive))]
    public partial VoiceLanguage Language { get; set; } = VoiceLanguage.Auto;

    [ModelProperty("volume", "语音音量 (%)", PropertyKind.Number, Min = 0, Max = 100, Step = 5, Visible = nameof(IsVoiceActive), Drivable = true)]
    public partial double Volume { get; set; } = 65;

    bool IsFixedMode => !Automatic;
    bool IsVoiceActive => InteractionEnabled && VoiceEnabled;

    internal static BehaviorOptions BuildBehaviorOptions(
        bool automatic,
        ChibiAction fixedAction,
        double activityLevel,
        bool allowWalk,
        bool allowSit,
        bool allowSleep,
        bool allowSpecial) => new(
        automatic ? Behavior.Automatic : ToBehavior(fixedAction),
        (int)Math.Clamp(activityLevel, 0, 100),
        allowWalk,
        allowSit,
        allowSleep,
        allowSpecial);

    internal static Behavior ToBehavior(ChibiAction action) => action switch {
        ChibiAction.Walk => Behavior.Walk,
        ChibiAction.Sit => Behavior.Sit,
        ChibiAction.Sleep => Behavior.Sleep,
        ChibiAction.Special => Behavior.Special,
        _ => Behavior.Idle
    };
}
