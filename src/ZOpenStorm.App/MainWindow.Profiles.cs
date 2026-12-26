using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private sealed record ProfileRow(LightingProfile Profile, string Label);
    private sealed record RuleRow(int Index, string Label);
    private readonly record struct ProfileView(LightingProfile? Selected, ZoneRecord[] Lights, TuningRange[] Tuning,
        FanSchedule[] Cooling, int FanCount, bool Unconfirmed);
    private ProfileView? renderedProfile;
    private (ProfileLibrary? Library, Guid? Active, string? Mode, bool Paused) renderedMode;
    private bool switchingProfile;
    private int matchingItems;
    private ProfileLibrary profiles = ProfileLibrary.Empty;
    private Guid? activeProfile;
    private Guid? automaticTarget;
    private bool automaticEvaluated, syncingProfiles, checkingProfiles, profileFault, profileLoadError, paused;
    private (bool Load, bool Audio) pausedFollowing;
    private bool CanProfile => session != null && (records.Length == 6 || currentTuning.Length > 0 || session.Fans != null);
    private LightingProfile? SelectedProfile => (ProfileList.SelectedItem as ProfileRow)?.Profile;
    private bool CanResumeAutomatic => profiles.Automatic && (profiles.ManualId.HasValue || profileFault || paused);

    private static string EffectName(byte mode) => mode < ZoneStyle.Effects.Count ? ZoneStyle.Effects[mode] : "—";

    private void LoadProfiles()
    {
        profiles = ProfileLibrary.Empty;
        profileFault = profileLoadError = false;
        automaticEvaluated = false;
        automaticTarget = activeProfile = null;
        if (CanProfile && session != null)
        {
            try
            {
                profiles = session.Store.ReadProfiles(session.Identity.Key);
                activeProfile = profiles.Profiles.OrderByDescending(item => item.Id == profiles.ManualId)
                    .FirstOrDefault(item => item.Matches(records, currentTuning, currentCooling))?.Id;
            }
            catch (Exception ex)
            {
                profileLoadError = true;
                Warning($"方案暂不可读 · {ex.GetBaseException().Message}");
            }
        }
        RefreshProfiles(activeProfile);
    }

    private void PersistProfiles(ProfileLibrary value)
    {
        var current = session ?? throw new InvalidOperationException("请先连接显卡。");
        current.Store.SaveProfiles(current.Identity.Key, value);
        profiles = value;
    }

    private void RefreshProfiles(Guid? selection = null, int? ruleSelection = null)
    {
        var selected = selection ?? SelectedProfile?.Id;
        var index = ruleSelection ?? RuleList.SelectedIndex;
        syncingProfiles = true;
        try
        {
            ProfileList.ItemsSource = profiles.Profiles.Select(profile => new ProfileRow(profile,
                profile.Id == profiles.DefaultId ? $"{profile.Name}  ·  默认" : profile.Name)).ToArray();
            ProfileList.SelectedItem = ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(item => item.Profile.Id == selected)
                ?? ProfileList.Items.OfType<ProfileRow>().FirstOrDefault();
            RuleList.ItemsSource = profiles.Rules.Select((rule, order) => new RuleRow(order,
                $"{rule.Program}   →   {profiles.Profiles.Single(profile => profile.Id == rule.ProfileId).Name}"
                + (rule.Enabled ? "" : "  ·  已停用"))).ToArray();
            RuleList.SelectedIndex = Math.Min(index, profiles.Rules.Length - 1);
            RuleHint.Text = (profiles.Rules.Length == 0 ? "尚未添加程序。" : "优先使用最上方匹配的规则。") +
                (profiles.DefaultId.HasValue ? "无匹配时使用默认方案。" : "无匹配时保留当前设置。");
        }
        finally { syncingProfiles = false; }
        UpdateProfileState();
        EnableProfileControls();
    }

    private void LayoutProfileBar(object sender, SizeChangedEventArgs args)
    {
        bool compact = args.NewSize.Width < 540;
        Grid.SetRow(ProfileFiles, compact ? 1 : 0);
        Grid.SetColumn(ProfileFiles, compact ? 0 : 2);
        Grid.SetColumnSpan(ProfileFiles, compact ? 3 : 1);
        ProfileList.MaxHeight = args.NewSize.Width < 640 ? 144 : 300;
    }

    private void EnableProfileControls()
    {
        bool available = CanProfile && !busy && !pickingColor;
        bool enabled = available && !profileLoadError;
        bool hasProfile = SelectedProfile != null;
        ProfileLayout.Visibility = RulesPanel.Visibility = ShowWhen(profiles.Profiles.Length > 0);
        RuleActions.Visibility = RuleList.Visibility = ShowWhen(profiles.Rules.Length > 0);
        ProfileList.IsEnabled = RuleList.IsEnabled = enabled;
        SaveProfileButton.IsEnabled = enabled;
        ApplyProfileButton.IsEnabled = ProfileActions.IsEnabled = enabled && hasProfile;
        AddRuleButton.IsEnabled = enabled && profiles.Profiles.Length > 0;
        AutomaticSwitch.IsEnabled = SettingsAutoSwitch.IsEnabled = enabled && !paused && profiles.Profiles.Length > 0;
        ResumeAutomaticButton.IsEnabled = enabled;
        UpdateRuleActions();
        ImportProfileFile.IsEnabled = ImportButton.IsEnabled = available;
        ExportProfileFile.IsEnabled = ExportProfilesButton.IsEnabled = enabled && profiles.Profiles.Length > 0;
    }

    private void SelectProfile(object sender, SelectionChangedEventArgs args)
    {
        if (syncingProfiles || ProfileTitle == null) return;
        UpdateProfileState();
        EnableProfileControls();
    }
    private void SelectRule(object sender, SelectionChangedEventArgs args)
    {
        if (!syncingProfiles && RuleActions != null) UpdateRuleActions();
    }

    private void UpdateRuleActions()
    {
        int index = RuleList.SelectedIndex;
        RuleActions.IsEnabled = RuleList.IsEnabled && index >= 0;
        RaiseRuleButton.IsEnabled = index > 0;
        LowerRuleButton.IsEnabled = index >= 0 && index + 1 < profiles.Rules.Length;
    }

    private FrameworkElement ProfileCell(string text, ZoneStyle? lamp = null, bool highlight = false)
    {
        var label = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        if (highlight) label.Foreground = Accent;
        if (lamp == null) return label;
        var swatch = new Border
        {
            Width = 10, Height = 10, CornerRadius = new CornerRadius(3),
            Background = LightColorPicker.Swatch(lamp), Opacity = Math.Max(.2, lamp.Brightness / 100d)
        };
        var cell = new Grid { ColumnSpacing = 6, Children = { swatch, label } };
        cell.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        cell.ColumnDefinitions.Add(new());
        Grid.SetColumn(label, 1);
        return cell;
    }

    private string ProfileLight(ZoneStyle lamp, ZoneStyle? other)
    {
        string color = lamp.IsFullColor ? "全彩" : lamp.Color;
        if (other != null && other.Color == lamp.Color && other.ColorIndex != lamp.ColorIndex && !lamp.IsFullColor)
            color += lamp.ColorIndex == LightPalette.Custom ? " 自定义" : $" 色号 {lamp.ColorIndex}";
        string text = $"{color}  {lamp.Brightness}%  {EffectName(lamp.Mode)}";
        if (other != null && lamp.Speed != other.Speed) text += $"  速度 {lamp.Speed}";
        if (other != null && lamp.Direction != other.Direction)
            text += lamp.Direction < DirectionBox.Items.Count && DirectionBox.Items[lamp.Direction] is ComboBoxItem item
                ? $"  {item.Content}" : $"  方向 {lamp.Direction}";
        return text;
    }

    private void RenderProfileDetails(ProfileView view)
    {
        ProfileChanges.Children.Clear();
        ProfileChanges.RowDefinitions.Clear();
        ProfileDetails.Children.Clear();
        ProfileControls.Children.Clear();
        if (ProfilesPage.Visibility == Visibility.Visible) UpdateScene();
        if (view.Selected is not { } profile)
        {
            ProfileTitle.Text = "请选择方案";
            ShowMatching.Visibility = ProfileChanges.Visibility = ProfileSummary.Visibility = Visibility.Collapsed;
            return;
        }

        void Row(FrameworkElement title, FrameworkElement current, FrameworkElement target)
        {
            int row = ProfileChanges.RowDefinitions.Count;
            ProfileChanges.RowDefinitions.Add(new() { Height = GridLength.Auto });
            void Cell(FrameworkElement element, int column)
            {
                Grid.SetRow(element, row);
                Grid.SetColumn(element, column);
                ProfileChanges.Children.Add(element);
            }
            Cell(title, 0);
            Cell(current, 1);
            Cell(target, 2);
        }

        int changes = 0;
        bool unknown = false;
        void Add(string name, string? current, string target, bool lighting = false,
            ZoneStyle? before = null, ZoneStyle? after = null)
        {
            if (current == target && before == after)
            {
                var group = lighting ? ProfileDetails : ProfileControls;
                group.Children.Add(ProfileCell($"{name}   {target}", after));
                return;
            }
            unknown |= current == null;
            if (changes++ == 0)
                Row(ProfileCell("项目"), ProfileCell(view.Unconfirmed ? "上次读取" : "当前已应用"), ProfileCell("所选预览", highlight: true));
            Row(ProfileCell(name), ProfileCell(current ?? "未读取", before), ProfileCell(target, after, true));
        }

        static string Power(bool enabled) => enabled ? "开启" : "关闭";
        if (profile.Power is { } power)
            Add("整卡灯光", view.Lights.Length == 6 ? Power(view.Lights[0].Power) : null, Power(power), true);
        foreach (var zone in profile.Zones)
        {
            var record = view.Lights.FirstOrDefault(item => item.Key == zone.Key);
            var before = record?.Style;
            // Compare the actual wire representation, including firmware normalization of dark zones.
            var after = record == null || before == zone.Style ? zone.Style : record.WithStyle(zone.Style).Style;
            Add($"{BankName(zone.Key.Bank)} · {ZoneName(zone.Key)}", before == null ? null : ProfileLight(before, after),
                ProfileLight(after, before), true, before, after);
        }
        foreach (var item in profile.Tuning)
        {
            var (title, unit, scale) = TuningLabel(item.Parameter);
            string Value(int raw) => $"{raw / (double)scale:0.###} {unit}";
            var range = view.Tuning.FirstOrDefault(entry => entry.Parameter == item.Parameter);
            Add(title, range == null ? null : Value(range.Current), Value(item.Value));
        }
        if (profile.Cooling is { } cooling)
        {
            // A profile replaces the complete schedule. An omitted active channel returns to driver control.
            if (cooling.Length == 0 && view.Cooling.Length == 0)
                Add("全部风扇", view.FanCount > 0 ? "驱动自动" : null, "驱动自动");
            foreach (uint channel in view.Cooling.Concat(cooling).Select(fan => fan.Channel).Distinct().Order())
            {
                string Schedule(FanSchedule[] fans) => CoolingSummary(fans.FirstOrDefault(fan => fan.Channel == channel)?.Points ?? []);
                Add($"风扇 {channel + 1}", channel < view.FanCount ? Schedule(view.Cooling) : null, Schedule(cooling));
            }
        }
        matchingItems = ProfileDetails.Children.Count + ProfileControls.Children.Count;
        ProfileTitle.Text = changes == 0 ? (view.Unconfirmed ? "预览与上次读取一致" : "预览与已应用设置一致") :
            unknown ? $"预览 · {changes} 项待核对" : $"预览 · {changes} 项变化";
        AutomationProperties.SetName(ApplyProfileButton, $"手动应用「{profile.Name}」");
        ToolTipService.SetToolTip(ApplyProfileButton, $"手动应用「{profile.Name}」");
        ProfileChanges.Visibility = ShowWhen(changes > 0);
        ShowMatching.Visibility = ShowWhen(changes > 0 && matchingItems > 0);
        ShowMatching.Content = $"查看其余 {matchingItems} 项相同设置";
        ProfileSummary.Visibility = ShowWhen(changes == 0);
        ArrangeSummary();
    }

    private void ToggleMatching(object sender, RoutedEventArgs args)
    {
        bool show = ProfileSummary.Visibility != Visibility.Visible;
        ProfileSummary.Visibility = ShowWhen(show);
        ShowMatching.Content = show ? "收起相同设置" : $"查看其余 {matchingItems} 项相同设置";
        ArrangeSummary();
    }

    private void LayoutSummary(object sender, SizeChangedEventArgs args) => ArrangeSummary();

    private void ArrangeSummary()
    {
        bool lights = ProfileDetails.Children.Count > 0;
        bool split = ProfileSummary.ActualWidth >= 540 && lights && ProfileControls.Children.Count > 0;
        Grid.SetColumn(ProfileControls, split ? 1 : 0);
        Grid.SetRow(ProfileControls, split || !lights ? 0 : 1);
        Grid.SetColumnSpan(ProfileControls, split ? 1 : 2);
        Grid.SetColumnSpan(ProfileDetails, split ? 1 : 2);
    }

    private static IEnumerable<string> ControlDetails(LightingProfile profile)
    {
        foreach (var item in profile.Tuning)
        {
            var (title, unit, scale) = TuningLabel(item.Parameter);
            yield return $"{title}   {item.Value / (double)scale} {unit}";
        }
        if (profile.Cooling == null) yield break;
        if (profile.Cooling.Length == 0) yield return "散热   驱动自动";
        foreach (var schedule in profile.Cooling)
            yield return $"风扇 {schedule.Channel + 1}   {CoolingText(schedule.Points)}";
        if (profile.Cooling.Length > 0) yield return "未指定的风扇通道恢复驱动自动。";
    }

    private string ProfileModeText()
    {
        if (profileLoadError) return "方案暂不可读";
        if (profileFault) return profiles.Automatic ? "切换未确认 · 自动已暂停" : "切换未确认";
        if (reconnect) return "等待重新连接";
        if (paused) return "跟随与自动切换已暂停";
        if (!profiles.Automatic) return "手动控制";
        if (profiles.ManualId.HasValue) return "手动覆盖 · 规则已暂停";
        return pickingColor || HasPendingEdits ? "自动切换 · 等待编辑完成" : "自动运行";
    }

    private void UpdateProfileState()
    {
        if (closed || switchingProfile || syncingProfiles || ProfileState == null) return;
        var view = new ProfileView(SelectedProfile, records, currentTuning, currentCooling,
            CoolingPanel.Visibility == Visibility.Visible ? CoolingChannel.Items.Count : 0, profileFault || reconnect);
        string mode = ProfileModeText();
        // Snapshots are replaced on readback. A mode change alone never rebuilds the comparison grid.
        if (renderedProfile == view && renderedMode == (profiles, activeProfile, mode, paused)) return;
        if (renderedProfile != view)
        {
            RenderProfileDetails(view);
            renderedProfile = view;
        }
        renderedMode = (profiles, activeProfile, mode, paused);
        var active = profiles.Profiles.FirstOrDefault(profile => profile.Id == activeProfile);
        var name = active == null ? "" : active.Matches(records, currentTuning, currentCooling)
            ? active.Name : $"{active.Name} · 已修改";
        HomeProfile.Text = name.Length > 0 ? name : "设备方案";
        ProfileMode.Text = mode;
        ProfileState.Text = profileLoadError ? "可导入方案文件恢复" : profiles.Profiles.Length == 0 ? "尚未保存设备方案" :
            view.Unconfirmed ? (name.Length == 0 ? "设备状态待核对" : $"上次读取 · {name}") :
            name.Length == 0 ? "当前使用设备设置" : $"当前 · {name}";
        ToolTipService.SetToolTip(QuickProfiles, $"{ProfileState.Text}  ·  {mode}");
        ResumeAutomaticButton.Visibility = ShowWhen(CanResumeAutomatic);
        ResumeAutomaticButton.Content = paused ? "恢复跟随与自动切换" : "恢复自动";
        AutomaticSwitch.Visibility = ShowWhen(!CanResumeAutomatic && profiles.Profiles.Length > 0);
        SyncAutomaticSwitches();
    }

    private void SyncAutomaticSwitches()
    {
        syncingProfiles = true;
        try { AutomaticSwitch.IsOn = SettingsAutoSwitch.IsOn = profiles.Automatic && !CanResumeAutomatic; }
        finally { syncingProfiles = false; }
    }

    private void BuildProfileMenu(object sender, object args)
    {
        ProfileMenu.Items.Clear();
        var device = session;
        foreach (var profile in profiles.Profiles)
        {
            var item = new MenuFlyoutItem { Text = profile.Name };
            if (activeProfile == profile.Id && profile.Matches(records, currentTuning, currentCooling))
                item.Icon = new SymbolIcon(Symbol.Accept);
            item.Click += async (_, _) =>
            {
                if (busy || pickingColor || device != session || !profiles.Profiles.Contains(profile)) return;
                await Work(() => ActivateProfile(profile));
            };
            ProfileMenu.Items.Add(item);
        }
        if (profiles.Profiles.Length > 0) ProfileMenu.Items.Add(new MenuFlyoutSeparator());
        void Command(string text, Symbol icon, RoutedEventHandler handler)
        {
            var option = new MenuFlyoutItem { Text = text, Icon = new SymbolIcon(icon) };
            option.Click += handler;
            ProfileMenu.Items.Add(option);
        }
        if (CanResumeAutomatic) Command(paused ? "恢复跟随与自动切换" : "恢复自动切换", Symbol.Sync, ResumeAutomatic);
        Command("保存已应用的设置…", Symbol.Save, SaveProfile);
        Command("管理方案与规则", Symbol.Setting, OpenProfiles);
    }

    private async Task<string?> AskName(string title, string initial = "", params CheckBox[] options)
    {
        var input = new TextBox { Header = "名称", Text = initial, MaxLength = 64 };
        var content = new StackPanel { Spacing = 6, Children = { input } };
        if (options.Length > 0 && HasPendingEdits)
            content.Children.Add(new TextBlock { Text = "未应用的修改将保留，不写入此方案。", TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = title, Content = content, PrimaryButtonText = "保存",
            CloseButtonText = "取消", IsPrimaryButtonEnabled = initial.Trim().Length > 0
        };
        void ValidateName() => dialog.IsPrimaryButtonEnabled = input.Text.Trim().Length > 0 &&
            (options.Length == 0 || options.Any(option => option.IsChecked == true));
        foreach (var option in options.Where(item => item.IsEnabled))
        {
            content.Children.Add(option);
            option.Click += (_, _) => ValidateName();
        }
        input.TextChanged += (_, _) => ValidateName();
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async void SaveProfile(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var lighting = new CheckBox { Content = "灯光", IsEnabled = records.Length == 6, IsChecked = records.Length == 6 };
        var tuning = new CheckBox { Content = "性能参数", IsEnabled = currentTuning.Length > 0 };
        var cooling = new CheckBox { Content = "散热策略", IsEnabled = session?.Fans != null };
        var name = await AskName("保存已应用的设置", "", lighting, tuning, cooling);
        if (name == null || session is not { } current) return;
        if (profiles.Profiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("方案名称已存在。");
        var captureLighting = lighting.IsChecked == true;
        var captureTuning = tuning.IsChecked == true;
        var captureCooling = cooling.IsChecked == true;
        var actual = captureLighting ? await Task.Run(current.ReadRecords) : [];
        var ranges = captureTuning ? await Task.Run(current.Tuning) : [];
        if (captureTuning && !ranges.Select(item => item.Parameter).SequenceEqual(currentTuning.Select(item => item.Parameter)))
            throw new InvalidOperationException("驱动可用参数已变化，请重新检测。");
        var schedules = captureCooling ? await Task.Run(current.CaptureCooling) : null;
        if (closed) return;
        var saved = LightingProfile.Capture(name, current.Identity.Key, actual, ranges, schedules);
        if (profiles.Automatic && saved.HasControls &&
            !await Confirm("允许程序规则应用这些设置？", string.Join('\n', ControlDetails(saved)), "保存")) return;
        if (captureLighting) { SetRecords(actual); PaintEditor(); }
        if (captureTuning) ShowTuning(ranges, preserveDrafts: true);
        if (schedules != null) { currentCooling = schedules; DisplayCooling(); }
        PersistProfiles(profiles with { Profiles = [.. profiles.Profiles, saved], DefaultId = profiles.DefaultId ?? saved.Id });
        RefreshProfiles(saved.Id);
        Status.Text = $"已保存「{saved.Name}」 · 未切换方案";
    });

    private async void ApplyProfile(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is { } selected) await Work(() => ActivateProfile(selected));
    }

    private IEnumerable<string> ConflictingDrafts(LightingProfile selected)
    {
        foreach (var zone in selected.Zones)
            if (incompleteColors.ContainsKey(zone.Key) || drafts.TryGetValue(zone.Key, out var draft) && draft != zone.Style)
                yield return $"{BankName(zone.Key.Bank)} · {ZoneName(zone.Key)}";
        foreach (var item in selected.Tuning)
        {
            var range = currentTuning.FirstOrDefault(entry => entry.Parameter == item.Parameter);
            if (range == null) continue;
            if (!double.IsFinite(tuningInputs[item.Parameter].Value) ||
                ProposedValue(range) != range.Current && ProposedValue(range) != item.Value)
                yield return TuningLabel(item.Parameter).Title;
        }
        if (selected.Cooling == null || !HasCoolingDraft) yield break;
        foreach (var (channel, edit) in coolingDrafts.OrderBy(pair => pair.Key))
            if (!edit.Matches(selected.Cooling.FirstOrDefault(fan => fan.Channel == channel)?.Points ?? []))
                yield return $"风扇 {channel + 1}";
    }

    private async Task ActivateProfile(LightingProfile selected)
    {
        if (session == null || pickingColor) return;
        var conflicts = ConflictingDrafts(selected).ToArray();
        var details = ControlDetails(selected).ToList();
        if (profiles.Automatic && !profiles.ManualId.HasValue)
            details.Add("手动应用会暂停程序规则，直到恢复自动切换。");
        if (conflicts.Length > 0)
            details.Add($"应用成功后将丢弃{string.Join("、", conflicts)}的草稿，其余修改保留。");
        if (details.Count > 0 && !await Confirm($"手动应用「{selected.Name}」？", string.Join('\n', details),
            conflicts.Length > 0 ? "丢弃并应用" : "应用")) return;
        if (closed) return;
        // Pin the intent before touching hardware so a failed manual switch cannot fall through to a competing rule.
        PersistProfiles(profiles with { ManualId = selected.Id });
        await ApplyProfileRecords(selected, $"已应用 · {selected.Name}");
    }

    private async Task ApplyProfileRecords(LightingProfile selected, string message)
    {
        var current = session!;
        switchingProfile = true;
        try
        {
            if (selected.HasLighting && records.Length != 6) throw new InvalidOperationException("请重新检测灯光控制器。");
            var errors = new List<string>();
            Status.Text = $"正在应用并核对「{selected.Name}」…";
            try
            {
                await UpdateRecords(() =>
                {
                    if (!demo && DeviceCatalog.FireStormRunning())
                        throw new InvalidOperationException("FireStorm 正在运行，方案切换已暂停。");
                    return current.ApplyProfile(selected);
                }, Status.Text, discardDrafts: false, editLighting: selected.HasLighting);
            }
            catch (Exception error) { errors.Add(error.Message); }
            if (closed) return;

            // A failed transaction can still change device state. Keep drafts through every readback.
            writingRecords = true;
            if (selected.Tuning.Length > 0)
            {
                try
                {
                    var ranges = await Task.Run(current.Tuning);
                    if (!closed) ShowTuning(ranges, preserveDrafts: true);
                }
                catch (Exception error) { errors.Add($"性能回读未确认 · {error.Message}"); }
            }
            if (!closed && selected.Cooling != null && current.Fans is { } fans)
            {
                try
                {
                    if (fans is IFanStateSource source)
                        SetCoolingStates(await Task.Run(source.ReadStates));
                    currentCooling = await Task.Run(current.CaptureCooling);
                    if (!closed) DisplayCooling();
                }
                catch (Exception error) { errors.Add($"散热策略未确认 · {error.Message}"); }
            }
            if (closed) return;
            if (errors.Count > 0) throw new IOException(string.Join('\n', errors));
            if (!selected.Matches(records, currentTuning, currentCooling))
                throw new IOException("方案与设备回读不一致，请核对当前设置。");

            // Only a manual switch has consent to discard conflicts. Never reset an editor
            // that received new input while an automatic transaction was awaiting readback.
            if (profiles.ManualId == selected.Id)
            {
                bool repaint = false;
                foreach (var zone in selected.Zones)
                {
                    repaint |= drafts.Remove(zone.Key);
                    repaint |= incompleteColors.Remove(zone.Key);
                }
                if (repaint) PaintEditor();
                foreach (var item in selected.Tuning)
                    tuningInputs[item.Parameter].Value = item.Value / (double)TuningLabel(item.Parameter).Scale;
                if (selected.Cooling != null && HasCoolingDraft) DiscardCoolingDrafts();
                if (SelectedProfile?.Id != selected.Id)
                    ProfileList.SelectedItem = ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(row => row.Profile.Id == selected.Id);
            }
            profileFault = false;
            activeProfile = selected.Id;
            Status.Text = message;
        }
        catch
        {
            profileFault = true;
            if (!closed) Status.Text = $"「{selected.Name}」未确认，请核对当前设置";
            throw;
        }
        finally
        {
            writingRecords = switchingProfile = false;
            if (!closed) UpdateProfileState();
        }
    }

    private async void RecoverControlOperation(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session is not { ControlRecoveryPending: true } current ||
            !await Confirm("核对并恢复中断的操作？",
                $"{current.Identity.Name}\n检查本次操作涉及的风扇、性能和灯光。已交还驱动的风扇将保留自动模式，不重新接管。保留外部修改和当前草稿。", "核对并恢复")) return;
        if (closed || current != session) return;
        writingRecords = true;
        try
        {
            Status.Text = "正在核对中断的操作…";
            await Task.Run(() => current.RecoverControls(keepDriverAutomatic: true));
            var report = await Task.Run(() => DeviceReport.Read(current, []));
            if (closed || current != session) return;
            ShowTuning(report.Tuning, preserveDrafts: true);
            SetRecords(report.Records);
            reconnect = current.Identity.HasLighting && report.Records.Length != 6;
            if (report.Records.Length > 0) PaintEditor();
            if (current.Fans is IFanStateSource source)
            {
                SetCoolingStates(await Task.Run(source.ReadStates));
                if (!closed) DisplayCooling();
            }
            UpdateProfileState();
            if (report.Issues.Length > 0) Warning(string.Join("\n", report.Issues));
            Status.Text = "已完成恢复核对，已交还的风扇保持自动模式";
        }
        finally { writingRecords = false; }
    });

    private async Task CheckAutomaticProfile()
    {
        if (closed || busy || checkingProfiles || paused || profileFault || profileLoadError ||
            !profiles.Automatic || profiles.ManualId.HasValue || !CanProfile || session is not { } current) return;
        UpdateProfileState();
        if (pickingColor || reconnect || HasPendingEdits) return;
        checkingProfiles = true;
        try
        {
            var snapshot = profiles;
            var choice = await Task.Run(() => DeviceCatalog.AutomaticTarget(snapshot));
            if (closed || busy || paused || profileFault || profileLoadError || pickingColor || reconnect || HasPendingEdits ||
                session != current || profiles != snapshot ||
                (automaticEvaluated && automaticTarget == choice)) return;
            if (choice is not { } id) { automaticEvaluated = true; automaticTarget = null; return; }
            if (current.RecoveryPending)
            {
                profileFault = true;
                UpdateProfileState();
                EnableProfileControls();
                return;
            }
            var profile = snapshot.Profiles.Single(item => item.Id == id);
            // Read the hardware in the transaction, even when the last displayed state appeared to match.
            await Work(async () =>
            {
                await ApplyProfileRecords(profile, $"已自动应用 · {profile.Name}");
                automaticTarget = choice;
                automaticEvaluated = true;
            });
        }
        catch (Exception ex)
        {
            profileFault = true;
            if (!closed) { UpdateProfileState(); EnableProfileControls(); Warning(ex.GetBaseException().Message); }
        }
        finally { checkingProfiles = false; }
    }

    private async Task<bool> ConfirmAutomaticControls()
    {
        var settings = profiles.Profiles.Where(profile => profile.HasControls)
            .Select(profile => $"{profile.Name}\n{string.Join('\n', ControlDetails(profile))}").ToArray();
        return settings.Length == 0 || await Confirm("允许程序规则自动调整性能和散热？",
            string.Join("\n\n", settings), "启用");
    }

    private async void ChangeAutomatic(object sender, RoutedEventArgs args)
    {
        if (syncingProfiles || syncing || profiles.Profiles.Length == 0 || sender is not ToggleSwitch toggle) return;
        bool enabled = toggle.IsOn;
        await Work(async () =>
        {
            if (enabled && !await ConfirmAutomaticControls()) return;
            PersistProfiles(profiles with { Automatic = enabled, ManualId = null });
            automaticEvaluated = profileFault = false;
            UpdateProfileState();
        });
        if (!closed) SyncAutomaticSwitches();
    }

    private async void ResumeAutomatic(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (!CanResumeAutomatic || !await ConfirmAutomaticControls()) return;
        PersistProfiles(profiles with { Automatic = true, ManualId = null });
        if (paused) await ToggleBackground();
        automaticEvaluated = profileFault = false;
        UpdateProfileState();
    });

    private async Task ToggleBackground()
    {
        if (!paused)
        {
            pausedFollowing = (LoadSwitch.IsOn, MusicSwitch.IsOn);
            paused = true;
            await StopFollowing();
        }
        else
        {
            paused = false;
            automaticEvaluated = false;
            if (session != null && records.Length == 6 && (pausedFollowing.Load || pausedFollowing.Audio))
                StartFollowing(pausedFollowing.Load, pausedFollowing.Audio);
            pausedFollowing = default;
        }
        if (!closed)
        {
            BackgroundButton.Content = paused ? "恢复跟随与自动切换" : "暂停跟随与自动切换";
            UpdateProfileState();
            UpdateScene();
        }
    }

    private async void SetDefaultProfile(object sender, RoutedEventArgs args) => await Work(() =>
    {
        PersistProfiles(profiles with { DefaultId = SelectedProfile!.Id });
        automaticEvaluated = false;
        RefreshProfiles();
        return Task.CompletedTask;
    });

    private void RenameProfile(object sender, RoutedEventArgs args) => NameProfile(copy: false);
    private void CopyProfile(object sender, RoutedEventArgs args) => NameProfile(copy: true);

    private async void NameProfile(bool copy) => await Work(async () =>
    {
        if (SelectedProfile is not { } selected) return;
        var name = await AskName(copy ? "复制设备方案" : "重命名设备方案", copy ? "" : selected.Name);
        if (name == null) return;
        var changed = selected with { Id = copy ? Guid.NewGuid() : selected.Id, Name = name };
        var items = copy ? [.. profiles.Profiles, changed] :
            profiles.Profiles.Select(profile => profile.Id == selected.Id ? changed : profile).ToArray();
        PersistProfiles(profiles with { Profiles = items });
        RefreshProfiles(changed.Id);
    });

    private async void DeleteProfile(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (SelectedProfile is not { } selected) return;
        var rules = profiles.Rules.Where(rule => rule.ProfileId != selected.Id).ToArray();
        bool endOverride = profiles.ManualId == selected.Id && profiles.Automatic;
        var info = new List<string>();
        if (rules.Length != profiles.Rules.Length) info.Add("同时移除关联的程序规则。");
        if (endOverride) info.Add("该方案正在手动覆盖，删除后将关闭自动切换。");
        if (!await Confirm($"删除「{selected.Name}」？", string.Join('\n', info), "删除")) return;
        var remaining = profiles.Profiles.Where(item => item.Id != selected.Id).ToArray();
        PersistProfiles(profiles with
        {
            Profiles = remaining, Rules = rules, Automatic = profiles.Automatic && !endOverride && remaining.Length > 0,
            DefaultId = profiles.DefaultId == selected.Id ? remaining.FirstOrDefault()?.Id : profiles.DefaultId,
            ManualId = profiles.ManualId == selected.Id ? null : profiles.ManualId
        });
        if (activeProfile == selected.Id) activeProfile = null;
        automaticEvaluated = false;
        RefreshProfiles();
    });

    private async void AddProgramRule(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file != null && !closed) await ShowProgramRule(Path.GetFullPath(file.Path), -1);
    });

    private async void EditProgramRule(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (RuleList.SelectedItem is RuleRow row) await ShowProgramRule(profiles.Rules[row.Index].Path, row.Index);
    });

    private async Task ShowProgramRule(string path, int index)
    {
        var current = index >= 0 ? profiles.Rules[index] : null;
        var choices = new ComboBox { Header = "设备方案", ItemsSource = profiles.Profiles, DisplayMemberPath = "Name" };
        choices.SelectedItem = profiles.Profiles.FirstOrDefault(item => item.Id == current?.ProfileId) ??
            SelectedProfile ?? profiles.Profiles[0];
        var enabled = new ToggleSwitch { Header = "启用规则", IsOn = current?.Enabled ?? true };
        var dialog = new ContentDialog
        {
            XamlRoot = PageGrid.XamlRoot, Title = Path.GetFileName(path), PrimaryButtonText = "保存",
            CloseButtonText = "取消", Content = new StackPanel { Spacing = 10, Children =
            {
                new TextBlock { Text = path, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }, choices, enabled
            } }
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || choices.SelectedItem is not LightingProfile selected) return;
        var rule = new ProgramRule(path, selected.Id, enabled.IsOn);
        var changes = profiles.Rules.ToList();
        if (index < 0) { index = changes.Count; changes.Add(rule); }
        else changes[index] = rule;
        PersistProfiles(profiles with { Rules = changes.ToArray() });
        automaticEvaluated = false;
        RefreshProfiles(ruleSelection: index);
    }

    private void RaiseRule(object sender, RoutedEventArgs args) => MoveRule(-1);
    private void LowerRule(object sender, RoutedEventArgs args) => MoveRule(1);
    private void RemoveRule(object sender, RoutedEventArgs args) => MoveRule(0);

    private async void MoveRule(int offset) => await Work(() =>
    {
        if (RuleList.SelectedItem is not RuleRow row) return Task.CompletedTask;
        int target = row.Index + offset;
        var rules = profiles.Rules.ToList();
        if (target < 0 || target >= rules.Count) return Task.CompletedTask;
        var selected = rules[row.Index];
        rules.RemoveAt(row.Index);
        if (offset != 0) rules.Insert(target, selected);
        PersistProfiles(profiles with { Rules = rules.ToArray() });
        automaticEvaluated = false;
        RefreshProfiles(ruleSelection: Math.Min(target, rules.Count - 1));
        return Task.CompletedTask;
    });

    private async void ExportProfiles(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        var picker = new FileSavePicker { SuggestedFileName = "Z-OpenStorm-profiles" };
        picker.FileTypeChoices.Add("JSON", new List<string> { ".json" });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSaveFileAsync();
        if (file == null || closed) return;
        JsonFile.Save(file.Path, profiles);
        Status.Text = "方案已导出";
    });

    private async void ImportProfiles(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (session == null) return;
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".json");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file == null || closed) return;
        var imported = JsonFile.Load<ProfileLibrary>(file.Path) ?? throw new IOException("无法读取方案文件。");
        imported.Validate(session.Identity.Key);
        string summary = $"{imported.Profiles.Length} 个方案和 {imported.Rules.Length} 条规则";
        if ((profiles.Profiles.Length > 0 || profileLoadError) &&
            !await Confirm("替换本卡的方案与规则？", $"将导入 {summary}，自动切换将关闭。", "导入")) return;
        PersistProfiles(imported with { Automatic = false, ManualId = null });
        profileLoadError = profileFault = automaticEvaluated = false;
        activeProfile = null;
        RefreshProfiles();
        Status.Text = $"已导入 {summary} · 自动切换已关闭";
    });
}
