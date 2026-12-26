using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using ZOpenStorm.Core;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    // Unfinished text belongs to its zone, never to the last valid hardware color.
    private readonly Dictionary<ZoneKey, string> incompleteColors = [];
    private bool pickingColor;
    private bool invalidHex => incompleteColors.Count != 0;
    private bool HasLightingDraft => drafts.Count > 0 || invalidHex;
    private bool ValidLightingInput => !invalidHex && ModeBox.SelectedIndex >= 0;
    private bool SwitchOnApply => !LoadSwitch.IsOn && outputBank != Key.Bank &&
        (drafts.Count == 0 || drafts.Keys.Any(key => key.Bank == Key.Bank));

    private static string BankName(byte bank) => bank == 0 ? "待机" : "负载";

    private void ClearLightingDrafts()
    {
        drafts.Clear();
        incompleteColors.Clear();
    }

    private void EnableLightingActions()
    {
        if (records.Length != 6) return;
        bool ready = !busy && records[0].Power;
        bool switchBank = SwitchOnApply;
        bool local = drafts.ContainsKey(Key);
        bool apply = drafts.Keys.Any(key => key.Bank == ActiveBank);
        int count = drafts.Count;
        string scope = count > 1 ? $" {count} 区" : "";
        ApplyButton.Content = switchBank
            ? count == 0 ? $"输出{BankName(Key.Bank)}方案" : $"应用{scope}并输出"
            : count > 0 && !apply ? $"保存{scope}" : $"应用{scope}";
        ApplyButton.IsEnabled = ready && ValidLightingInput && (count > 0 || switchBank);
        HomeApplyButton.Content = Key.Bank == ActiveBank ? "应用此区" : "保存此区";
        HomeApplyButton.IsEnabled = ready && local && !incompleteColors.ContainsKey(Key) && ModeBox.SelectedIndex >= 0;
        SaveLightsButton.IsEnabled = ready && ValidLightingInput && count > 0;
        DiscardLightButton.IsEnabled = !busy && HasLightingDraft;

        int idle = drafts.Keys.Count(key => key.Bank == 0);
        string affected = idle == 0 ? $"负载 {count} 区" : idle == count ? $"待机 {idle} 区" : $"待机 {idle} 区 · 负载 {count-idle} 区";
        var invalid = incompleteColors.Keys.FirstOrDefault();
        LightState.Text = invalidHex ? $"{BankName(invalid.Bank)} · {ZoneName(invalid)} 请输入六位 HEX" :
            !records[0].Power ? "开启整卡灯光后可应用" :
            count == 1 && local && drafts[Key].Brightness == 0 ? $"待应用 · 熄灭{ZoneName(Key)}" :
            count > 0 ? $"待应用 · {affected}" :
            switchBank ? $"正在预览{BankName(Key.Bank)}方案" :
            ActiveBank != Key.Bank ? "当前组未输出" : "与设备一致";
        if (HasLightingDraft) LightState.Foreground = Accent;
        else LightState.ClearValue(TextBlock.ForegroundProperty);
    }

    private void SetRecords(ZoneRecord[] updated)
    {
        records = updated;
        outputBank = ZoneRecord.SelectedBank(updated);
        audioLevel = updated.LastOrDefault()?.AudioLevel ?? 0;
    }
    private void SelectActiveBank()
    {
        if (records.Length > 0 && !HasLightingDraft && ActiveBank is byte bank && BankBox.SelectedIndex != bank)
            BankBox.SelectedIndex = bank;
    }
    private void SelectBank(object sender, SelectionChangedEventArgs args)
    {
        if (!syncing && records.Length > 0) PaintEditor();
    }
    private void SelectZone(object sender, SelectionChangedEventArgs args)
    {
        if (syncing || records.Length == 0 || ZoneChoices.SelectedIndex < 0) return;
        zone = (byte)ZoneChoices.SelectedIndex;
        PaintEditor();
    }
    private ZoneStyle StyleFor(ZoneKey key) => drafts.TryGetValue(key, out var style)
        ? style : records.Single(r => r.Key == key).Style;
    private void PaintEditor(bool updateHex = true)
    {
        syncing = true;
        try
        {
            var style = StyleFor(Key);
            ZoneTitle.Text = $"{BankName(Key.Bank)}  /  {ZoneName(Key)}";
            ZoneChoices.SelectedIndex = zone;
            PowerSwitch.IsOn = records[0].Power;
            ModeBox.SelectedIndex = style.Mode < ZoneStyle.Effects.Count ? style.Mode : -1;
            EffectSpeed.Value = style.Speed;
            DirectionBox.SelectedIndex = style.Direction <= 4 ? style.Direction : 0;
            Brightness.Value = Math.Min(100, (int)style.Brightness);
            HexBox.IsEnabled = !style.IsFullColor;
            if (updateHex) HexBox.Text = style.IsFullColor ? "全彩" : incompleteColors.GetValueOrDefault(Key, style.Color);
            HomeColors.ShowSelection(style, activePage == HomePage && Motion);
            ZoneColors.ShowSelection(style, activePage == LightingPage && Motion);
            HomeSwatch.Background = LightColorPicker.Swatch(style);
            PresetBox.SelectedIndex = HomePresetBox.SelectedIndex = -1;
            PaintLightSwatches(style);
        }
        finally { syncing = false; }
        EnableLightingActions();
    }
    private static string ZoneName(ZoneKey key) => key.Bank == 0 ? $"区域 {key.Zone}" : key.Zone == 0 ? "Logo" : "顶部风扇圈";
    private void PaintLightSwatches(ZoneStyle style)
    {
        Brush Lamp(byte index)
        {
            var lamp = StyleFor(new(Key.Bank, index));
            return !records[0].Power || lamp.Brightness == 0
                ? new SolidColorBrush(Color.FromArgb(255, 114, 114, 114)) : LightColorPicker.Swatch(lamp);
        }
        string Label(ZoneKey key) => ZoneName(key) + (incompleteColors.ContainsKey(key) ? "  !" : drafts.ContainsKey(key) ? "  •" : "");
        LogoLabel.Text = Label(new(Key.Bank, 0));
        RingLabel.Text = Label(new(Key.Bank, 1));
        LogoColor.Background = Lamp(0);
        RingColor.Background = Lamp(1);
        AutomationProperties.SetName(LogoButton, LogoLabel.Text);
        AutomationProperties.SetName(RingButton, RingLabel.Text);
        HomeBrightness.Value = Math.Min(100, (int)style.Brightness);
        QuickValue.Text = BrightnessValue.Text = $"{style.Brightness}%";
        EffectSpeed.IsEnabled = style.IsFullColor || style.Mode is not (0 or 5 or 11);
        SpeedValue.Text = EffectSpeed.IsEnabled ? $"{style.Speed}" : "—";
        DirectionBox.IsEnabled = style.Mode is 2 or 8 or 9 or 10 or 11 or 12;
        UpdateScene();
    }
    private void EditDraft()
    {
        if (syncing || busy || records.Length == 0 || ModeBox.SelectedIndex < 0) return;
        var style = StyleFor(Key) with
        {
            Brightness = (byte)Brightness.Value, Mode = (byte)ModeBox.SelectedIndex,
            Speed = (byte)EffectSpeed.Value, Direction = (byte)Math.Max(0, DirectionBox.SelectedIndex)
        };
        StoreDraft(style);
        syncing = true;
        try { PaintLightSwatches(style); }
        finally { syncing = false; }
        EnableLightingActions();
    }
    private void StoreDraft(ZoneStyle style)
    {
        if (style == records.Single(r => r.Key == Key).Style) drafts.Remove(Key);
        else drafts[Key] = style;
        if (Status.Text.Length > 0) Status.Text = "";
    }
    private void SetDraft(ZoneStyle style, bool updateHex = true)
    {
        incompleteColors.Remove(Key);
        StoreDraft(style);
        PaintEditor(updateHex);
    }
    // TextChanged can be delivered after the user switches banks. Capture edits synchronously.
    private void EditHex(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        if (syncing || busy || records.Length == 0 || !HexBox.IsEnabled) return;
        var style = StyleFor(Key);
        if (!incompleteColors.ContainsKey(Key) && HexBox.Text == style.Color) return;
        if (LightColorPicker.ParseRgb(HexBox.Text) is not Color color)
        {
            incompleteColors[Key] = HexBox.Text;
            EnableLightingActions();
            return;
        }
        SetDraft(style.SelectColor(LightPalette.Custom, Hex(color)), updateHex: false);
    }
    private void EditMode(object sender, SelectionChangedEventArgs args) => EditDraft();
    private void EditBrightness(object sender, RangeBaseValueChangedEventArgs args) => EditDraft();
    private void EditHomeBrightness(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!syncing && Brightness != null && records.Length > 0) Brightness.Value = args.NewValue;
    }
    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private async void ChooseColor(byte index)
    {
        if (syncing || busy || pickingColor || records.Length == 0) return;
        var style = StyleFor(Key);
        if (index != LightPalette.Custom)
        {
            SetDraft(style.SelectColor(index));
            return;
        }
        await PickCustomColor(style, ShowColorDialog);
    }

    private async Task PickCustomColor(ZoneStyle style, Func<Color, Task<Color?>> select)
    {
        var key = Key;
        var device = session;
        pickingColor = true;
        try
        {
            var initial = style.IsFullColor || (style.Brightness == 0 && style.Color is "#010101" or "#000000")
                ? Microsoft.UI.Colors.White : LightColorPicker.ParseRgb(style.Color)!.Value;
            if (await select(initial) is Color value && !closed && session == device && Key == key)
                SetDraft(style.SelectColor(LightPalette.Custom, Hex(value)));
        }
        catch (Exception ex) { if (!closed) Warning(ex.Message); }
        finally
        {
            pickingColor = false;
            if (!closed && HomePage.Visibility == Visibility.Visible) SelectActiveBank();
        }
    }

    private async Task<Color?> ShowColorDialog(Color initial)
    {
        var picker = new ColorPicker
        {
            Color = initial, PreviousColor = initial, IsAlphaEnabled = false,
            IsColorSliderVisible = true, IsMoreButtonVisible = false,
            IsColorChannelTextInputVisible = true, IsHexInputVisible = true,
            ColorSpectrumComponents = ColorSpectrumComponents.HueSaturation
        };
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = "自定义颜色", Content = picker,
            PrimaryButtonText = "确定", CloseButtonText = "取消"
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? picker.Color : null;
    }

    private void Darken(object sender, RoutedEventArgs args) => Brightness.Value = 0;
    private void DiscardLights(object sender, RoutedEventArgs args)
    {
        ClearLightingDrafts();
        if (HomePage.Visibility == Visibility.Visible) SelectActiveBank();
        PaintEditor();
        Status.Text = "";
    }

    private async void RetryLights(object sender, RoutedEventArgs args) => await Work(ReloadLights);

    private async Task ReloadLights()
    {
        if (session is not { } current || records.Length != 0 || !reconnect) return;
        Status.Text = "正在重新读取灯光…";
        ZoneRecord[] readback;
        try { readback = await Task.Run(current.ReadRecords); }
        catch
        {
            if (!closed) Status.Text = "灯光回读失败，当前修改已保留";
            throw;
        }
        if (closed || session != current) return;
        SetRecords(readback);
        reconnect = false;
        SelectActiveBank();
        PaintEditor();
        UpdateProfileState();
        Status.Text = current.ControlRecoveryPending ? "请先核对并恢复中断的控制操作" :
            current.RecoveryPending ? "上次写入中断，请先撤销上次灯光写入" :
            HasLightingDraft ? "已重新读取灯光，当前修改已保留" : "已重新读取灯光";
    }

    private async Task UpdateRecords(Func<ZoneRecord[]> operation, string message, bool discardDrafts = true, bool editLighting = true)
    {
        if (session == null) return;
        writingRecords = true;
        try
        {
            var updated = await Task.Run(operation);
            if (editLighting) SetRecords(updated);
        }
        catch
        {
            if (!editLighting) throw;
            try { SetRecords(await Task.Run(session.ReadRecords)); }
            catch
            {
                SetRecords([]);
                reconnect = true;
                if (!closed) UpdateScene();
            }
            if (!closed && records.Length > 0) PaintEditor();
            if (!closed) UpdateProfileState();
            throw;
        }
        finally { writingRecords = false; }
        if (closed) return;
        if (editLighting && discardDrafts) ClearLightingDrafts();
        if (editLighting) PaintEditor();
        Status.Text = message;
        UpdateProfileState();
    }
    private async void Apply(object sender, RoutedEventArgs args) => await Work(() => ApplyLights(sender));

    private async Task ApplyLights(object sender)
    {
        if (session == null || records.Length != 6 || !records[0].Power) return;
        var key = Key;
        bool home = ReferenceEquals(sender, HomeApplyButton);
        if (ModeBox.SelectedIndex < 0 || (home ? incompleteColors.ContainsKey(key) : invalidHex)) return;
        // The shortcut promises only the visible zone. The full editor shows the entire batch.
        var pending = home ? drafts.Where(edit => edit.Key == key).ToDictionary() : new Dictionary<ZoneKey, ZoneStyle>(drafts);
        bool changeOutput = ReferenceEquals(sender, ApplyButton) && SwitchOnApply;
        if (pending.Count > 0)
        {
            var scope = pending.Count == 1 ? $"{BankName(pending.Keys.First().Bank)} · {ZoneName(pending.Keys.First())}" : $"{pending.Count} 个灯区";
            LightState.Text = "正在写入并校验…";
            Status.Text = $"正在写入 · {scope}";
            try
            {
                await UpdateRecords(() => session.Apply(pending), $"已回读确认 · {scope}", discardDrafts: !home);
                if (closed) return;
                if (home)
                {
                    // The controller normalizes the RGB and mode when a zone is dark.
                    drafts.Remove(key);
                    PaintEditor();
                }
            }
            catch
            {
                if (!closed) Status.Text = "未完成灯光写入，请核对设备状态";
                throw;
            }
        }
        if (changeOutput && outputBank != key.Bank && !closed && !closeAfterWrite)
            await SwitchOutput(key.Bank);
        else if (home && !closed) SelectActiveBank();
    }

    private async void Undo(object sender, RoutedEventArgs args) =>
        await Work(() => UpdateRecords(session!.Undo, "已撤销上次灯光写入", discardDrafts: false));
    private async void TogglePower(object sender, RoutedEventArgs args)
    {
        if (syncing || session == null || records.Length == 0) return;
        bool enabled = PowerSwitch.IsOn;
        await Work(() => UpdateRecords(() => session.Power(enabled), enabled ? "整卡灯光已开启" : "整卡灯光已关闭", false));
    }
    private async void Restore(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = "恢复首次修改前的灯光？", Content = session!.Identity.Name + (HasLightingDraft ? "\n未应用的灯光草稿将保留。" : ""),
            PrimaryButtonText = "恢复", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            await UpdateRecords(session.RestoreOriginal, "已恢复初始灯光", discardDrafts: false);
    });
    private void ChoosePreset(object sender, SelectionChangedEventArgs args)
    {
        if (syncing || sender is not ComboBox { SelectedItem: Preset preset } || records.Length == 0) return;
        SetDraft(preset.Style);
    }
    private async void SavePreset(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (!ValidLightingInput) throw new FormatException("请先选择有效的颜色和灯效。");
        var name = new TextBox { Header = "名称", MaxLength = 64 };
        var dialog = new ContentDialog { XamlRoot = PageGrid.XamlRoot, Title = "保存灯光预设", Content = name,
            PrimaryButtonText = "保存", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        session!.Store.SavePreset(name.Text, StyleFor(Key));
        SetPresets(session.Store.Presets());
        Status.Text = "预设已保存";
    });
    private async void SelectOutput(object sender, RoutedEventArgs args) =>
        await Work(() => SwitchOutput((Button)sender == OutputIdleButton ? (byte)0 : (byte)1));

    private async Task SwitchOutput(byte bank)
    {
        writingRecords = true;
        outputBank = null;
        try
        {
            Status.Text = $"正在切换到{BankName(bank)}方案…";
            await Task.Run(() => session!.RequestBank(bank));
            outputBank = bank;
            SelectActiveBank();
            Status.Text = bank == 0 ? "已切换到待机方案" : "已切换到负载方案";
        }
        catch
        {
            if (!closed) Status.Text = "灯光输出待确认";
            throw;
        }
        finally
        {
            writingRecords = false;
            UpdateScene();
        }
    }
}
