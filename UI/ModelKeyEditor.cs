using ArkDesu.Services;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Plugins;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace ArkDesu.UI;

internal static class ModelKeyEditor {
    public static Control Create(ArkDesuService service, bool portrait, IPropertyBinding<string> binding) {
        var label = new TextBlock {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var buttonContent = new StackPanel {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = {
                new FluentIcon { Icon = portrait ? FluentGlyph.PersonSquare : FluentGlyph.Person, FontSize = 14, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = "选择…", VerticalAlignment = VerticalAlignment.Center }
            }
        };

        var button = new Button {
            Content = buttonContent,
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        grid.Children.Add(label);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);

        ModelPickerWindow? activePicker = null;
        string? latestKey = null;

        void Sync() {
            button.IsEnabled = !binding.IsReadOnly;
            if (binding.IsMixed) {
                latestKey = null;
                label.Text = "— 混合值 —";
                return;
            }
            var key = binding.Value;
            latestKey = key;
            label.Text = string.IsNullOrWhiteSpace(key) ? "默认（阿米娅）" : key;
            _ = ResolveDisplayNameAsync(service, portrait, key, label, () => !binding.IsMixed && string.Equals(latestKey, key, StringComparison.Ordinal));
        }

        button.Click += (_, _) => {
            if (binding.IsReadOnly)
                return;
            if (activePicker != null) {
                activePicker.Activate();
                return;
            }

            var owner = TopLevel.GetTopLevel(button) as Window;
            var picker = new ModelPickerWindow(
                service,
                portrait,
                binding.IsMixed ? null : binding.Value,
                chosen => binding.Set(chosen.Key));
            activePicker = picker;
            picker.Closed += (_, _) => {
                if (ReferenceEquals(activePicker, picker))
                    activePicker = null;
            };

            if (owner != null)
                picker.ShowBeside(owner);
            else
                picker.Show();
        };

        grid.DetachedFromVisualTree += (_, _) => {
            activePicker?.Close();
            activePicker = null;
        };

        binding.Changed += Sync;
        Sync();
        return grid;
    }

    static async Task ResolveDisplayNameAsync(
        ArkDesuService service,
        bool portrait,
        string? key,
        TextBlock target,
        Func<bool> isStillCurrent) {
        if (string.IsNullOrWhiteSpace(key))
            return;
        try {
            var result = await service.Assets.ModelsAsync(refresh: false, CancellationToken.None, portraits: portrait);
            if (isStillCurrent() && result.Catalog.Entries.TryGetValue(key, out var costume))
                target.Text = costume.Label;
        } catch {
            // Keep raw key if offline and catalog not yet cached
        }
    }
}
