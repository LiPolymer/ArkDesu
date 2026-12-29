using ArkSpine.Core.Playback;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;

namespace ArkDesu.Elements;

[Element("portrait", "干员动态立绘", "ArkDesu")]
public sealed partial class PortraitOperatorElement : Element {
    [ModelProperty("modelKey", "干员与时装", Drivable = true)]
    public partial string ModelKey { get; set; } = "";

    [ModelProperty("cover", "等比铺满", Drivable = true)]
    public partial bool Cover { get; set; } = false;

    [ModelProperty("zoom", "缩放倍率", PropertyKind.Number, Min = 0.25, Max = 4.0, Step = 0.05, Drivable = true)]
    public partial double Zoom { get; set; } = 1.0;

    [ModelProperty("panX", "水平取景", PropertyKind.Number, Min = 0.0, Max = 1.0, Step = 0.01, Drivable = true)]
    public partial double PanX { get; set; } = 0.5;

    [ModelProperty("panY", "垂直取景", PropertyKind.Number, Min = 0.0, Max = 1.0, Step = 0.01, Drivable = true)]
    public partial double PanY { get; set; } = 0.5;

    [ModelProperty("interactionEnabled", "点击互动", Drivable = true)]
    public partial bool InteractionEnabled { get; set; } = true;

    [ModelProperty("voiceEnabled", "互动语音", Visible = nameof(InteractionEnabled), Drivable = true)]
    public partial bool VoiceEnabled { get; set; } = true;

    [ModelProperty("language", "语音语种", Visible = nameof(IsVoiceActive))]
    public partial VoiceLanguage Language { get; set; } = VoiceLanguage.Auto;

    [ModelProperty("volume", "语音音量 (%)", PropertyKind.Number, Min = 0, Max = 100, Step = 5, Visible = nameof(IsVoiceActive), Drivable = true)]
    public partial double Volume { get; set; } = 65;

    bool IsVoiceActive => InteractionEnabled && VoiceEnabled;

    internal static PortraitFrame BuildPortraitFrame(bool cover, double zoom, double panX, double panY) =>
        new PortraitFrame(cover, (float)zoom, (float)panX, (float)panY).Validated();
}
