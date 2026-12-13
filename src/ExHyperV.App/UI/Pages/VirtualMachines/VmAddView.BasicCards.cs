using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmAddView
{
    private readonly HashSet<SettingsEnergySlider> invalidAmounts = [];
    private Button? configurationNext;

    private void SetAmountValidity(SettingsEnergySlider slider, bool valid)
    {
        bool changed = valid ? invalidAmounts.Remove(slider) : invalidAmounts.Add(slider);
        if (!changed || step != 2) return;
        if (configurationNext != null) configurationNext.IsEnabled = !loadingOptions && invalidAmounts.Count == 0;
        if (invalidAmounts.Count > 0) Warn(T("Slider_InvalidInteger"));
        else notice.Hide();
    }

    private Grid BuildBasicCards()
    {
        ConfigureOsPicker();
        SetOs(osType);
        nameBox.PlaceholderText = T("VmAdd_NamePlaceholder");
        AutomationProperties.SetName(nameBox, T("VmAdd_FieldVmName"));
        var basic = Tiles(BasicCard("VmAdd_FieldVmName", osPicker, nameBox),
            Energy("Wizard_CpuCount", cpu, "Wizard_CoreUnit"),
            Energy("Wizard_MemorySize", memory, "Wizard_GbUnit"),
            Energy("Wizard_DiskSize", disk, "Wizard_GbUnit"));
        basic.ColumnSpacing = basic.RowSpacing = 12;
        nameBox.MinHeight = nameBox.Height = 36;
        nameBox.FontSize = 13.5;
        return basic;
    }

    private OsPickerFlyout? osPickerFlyout;

    private void ConfigureOsPicker()
    {
        osPickerFlyout ??= new OsPickerFlyout(BrushFor, () => osType, name => SetOs(name, syncTemplate: true));
        osPicker.Flyout = osPickerFlyout.Flyout;
        osPicker.MinHeight = osPicker.Height = 26;
        osPicker.CornerRadius = new CornerRadius(5);
        osPicker.Padding = new Thickness(9, 0, 9, 0);
    }

    private static StackPanel OsLabel(string name)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new Image { Source = OsIconSource.Get(name), Width = 15, Height = 15 });
        content.Children.Add(Label(name, 12));
        return content;
    }

    private void SetOs(string name, bool syncTemplate = false)
    {
        osType = name;
        var content = OsLabel(name);
        content.Children.Add(new FontIcon { Glyph = "\uE70D", FontSize = 9 });
        osPicker.Content = content;
        ToolTipService.SetToolTip(osPicker, T("Wizard_OsIcon"));
        AutomationProperties.SetName(osPicker, T("Wizard_OsIcon") + " " + name);
        if (syncTemplate) SyncSecureBootTemplate(force: true);
    }

    private Border BasicCard(string key, FrameworkElement value, FrameworkElement editor)
    {
        var title = Label(T(key), 14);
        title.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        var panel = new Grid { RowSpacing = 10 };
        panel.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        panel.Children.Add(Columns(title, value));
        Grid.SetRow(editor, 1);
        editor.VerticalAlignment = VerticalAlignment.Center;
        panel.Children.Add(editor);
        var card = Card(panel, 0);
        card.Padding = new Thickness(16, 13, 16, 14);
        card.MinHeight = 104;
        return card;
    }

    private Border Energy(string key, SettingsEnergySlider slider, string unitKey)
    {
        string unit = slider == disk ? "GiB" : T(unitKey);
        slider.CustomHintFormatter = value => L10n.Format("Wizard_Amount", value, unit);
        AutomationProperties.SetName(slider, T(key));
        var number = new TextBox
        {
            FontSize = 22, MinWidth = 28, MinHeight = 28, Height = 28, MaxLength = 9, TextAlignment = TextAlignment.Right,
            Padding = new Thickness(2, 0, 2, 0), BorderThickness = new Thickness(0),
            Background = BrushFor("SubtleFillColorTransparentBrush")
        };
        AutomationProperties.SetName(number, L10n.Format("Wizard_Amount", T(key), unit));
        bool syncing = false;
        number.TextChanged += (_, _) =>
        {
            if (syncing) return;
            number.Width = Math.Max(26, number.Text.Length * 13 + 10);
            bool valid = int.TryParse(number.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int value) && slider.InRange(value);
            SetAmountValidity(slider, valid);
            if (!valid) return;
            if (slider == memory && !populating) memoryEdited = true;
            slider.Value = value;
        };
        void ReadSlider()
        {
            syncing = true;
            try { number.Text = slider.Value.ToString(); }
            finally { syncing = false; }
            number.Width = Math.Max(26, number.Text.Length * 13 + 10);
            SetAmountValidity(slider, true);
        }
        number.GotFocus += (_, _) => number.SelectAll();
        number.LostFocus += (_, _) => { if (!invalidAmounts.Contains(slider)) ReadSlider(); };
        number.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { slider.Focus(FocusState.Keyboard); e.Handled = true; }
        };
        slider.ValueChanged += _ => ReadSlider();
        var unitLabel = Label(unit, 14);
        unitLabel.Margin = new Thickness(0, 3, 0, 0);
        refreshTheme.Add(() => unitLabel.Foreground = BrushFor("TextFillColorSecondaryBrush"));
        unitLabel.Foreground = BrushFor("TextFillColorSecondaryBrush");
        var amount = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        amount.Children.Add(number);
        amount.Children.Add(unitLabel);
        var header = new Grid();
        header.Children.Add(amount);
        var tag = Label("", 12);
        var badge = Card(tag, 0);
        badge.Padding = new Thickness(7, 2, 7, 2);
        badge.CornerRadius = new CornerRadius(4);
        badge.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(badge);
        void Refresh()
        {
            bool readOnly = slider == disk && DiskMode != 0;
            if (readOnly || (number.FocusState == FocusState.Unfocused && !invalidAmounts.Contains(slider))) ReadSlider();
            badge.Visibility = Show(readOnly);
            amount.Visibility = Show(!readOnly);
            if (readOnly) tag.Text = T(HasDisk ? "Wizard_ExistingDisk" : "Wizard_EmptyDisk");
            slider.Opacity = readOnly ? 0.4 : 1;
        }
        refreshReadouts.Add(Refresh);
        Refresh();
        return BasicCard(key, header, slider);
    }
}
