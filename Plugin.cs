using ArkDesu.Elements;
using ArkDesu.Services;
using ArkDesu.Settings;
using ArkDesu.UI;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;
using Microsoft.Extensions.Logging;
using FluentGlyph = FluentIcons.Common.Icon;

namespace ArkDesu;

public sealed class Plugin : IPlugin {
    public string Id => "arkdesu";

    public void Register(PluginBuilder builder) {
        var service = new ArkDesuService(builder.Environment);
        builder.ServiceInstance(service);

        builder.Environment.Logger.LogInformation(
            "Registering ArkDesu (API v{ApiVersion}, Cache={CacheRoot}).",
            builder.Environment.ApiVersion,
            service.CacheRoot);

        builder.Element<ChibiOperatorElement>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.Person, FontSize = 16 })
            .View((_, _) => new OperatorView(service))
            .Editor(ChibiOperatorElement.ModelKeyField, (binding, _) => ModelKeyEditor.Create(service, portrait: false, binding))
            .Inspector("干员小人设置", static ui => {
                ui.Field(ChibiOperatorElement.ModelKeyField);
                ui.Field(ChibiOperatorElement.ScalePercentField);
                ui.Field(ChibiOperatorElement.AutomaticField);
                ui.Field(ChibiOperatorElement.FixedActionField);
                ui.Field(ChibiOperatorElement.ActivityLevelField);
                ui.Row(static r => {
                    r.Field(ChibiOperatorElement.AllowWalkField);
                    r.Field(ChibiOperatorElement.AllowSitField);
                });
                ui.Row(static r => {
                    r.Field(ChibiOperatorElement.AllowSleepField);
                    r.Field(ChibiOperatorElement.AllowSpecialField);
                });
                ui.Field(ChibiOperatorElement.InteractionEnabledField);
                ui.Field(ChibiOperatorElement.VoiceEnabledField);
                ui.Row(static r => {
                    r.Field(ChibiOperatorElement.LanguageField);
                    r.Field(ChibiOperatorElement.VolumeField);
                });
            });

        builder.Element<PortraitOperatorElement>()
            .Icon(static () => new FluentIcon { Icon = FluentGlyph.PersonSquare, FontSize = 16 })
            .View((_, _) => new OperatorView(service))
            .Editor(PortraitOperatorElement.ModelKeyField, (binding, _) => ModelKeyEditor.Create(service, portrait: true, binding))
            .Inspector("动态立绘设置", static ui => {
                ui.Field(PortraitOperatorElement.ModelKeyField);
                ui.Field(PortraitOperatorElement.CoverField);
                ui.Field(PortraitOperatorElement.ZoomField);
                ui.Row(static r => {
                    r.Field(PortraitOperatorElement.PanXField);
                    r.Field(PortraitOperatorElement.PanYField);
                });
                ui.Field(PortraitOperatorElement.InteractionEnabledField);
                ui.Field(PortraitOperatorElement.VoiceEnabledField);
                ui.Row(static r => {
                    r.Field(PortraitOperatorElement.LanguageField);
                    r.Field(PortraitOperatorElement.VolumeField);
                });
            });

        builder.SettingsPage("settings", "ArkDesu")
            .Placement(SettingsPagePlacement.Plugin)
            .Icon(static selected => new FluentIcon {
                Icon = FluentGlyph.Sparkle,
                IconVariant = selected ? IconVariant.Filled : IconVariant.Regular,
                FontSize = 16
            })
            .Content(_ => new ArkDesuSettingsView(service));
    }
}
