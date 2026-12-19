using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using ZOpenStorm.Core;
using ZOpenStorm.Hardware.Windows;

namespace ZOpenStorm.App;

public sealed partial class MainWindow
{
    private sealed record ProfileRow(Guid Id, string Label);
    private sealed record RuleRow(int Index, string Label);
    private ProfileLibrary profiles = ProfileLibrary.Empty;
    private Guid? activeProfile;
    private Guid? automaticTarget;
    private bool automaticEvaluated, syncingProfiles, checkingProfiles, profileFault, profileLoadError, paused;
    private (bool Load, bool Audio) pausedFollowing;
    private bool CanProfile => session != null && (records.Length == 6 || currentTuning.Length > 0 || session.Fans != null);
    private bool HasLightingDraft => drafts.Count > 0 || (records.Length == 6 && ParseColor(HexBox.Text) == null);
    private LightingProfile? SelectedProfile => ProfileList.SelectedItem is ProfileRow selected
        ? profiles.Profiles.FirstOrDefault(profile => profile.Id == selected.Id) : null;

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
            ProfileList.ItemsSource = profiles.Profiles.Select(profile => new ProfileRow(profile.Id,
                profile.Id == profiles.DefaultId ? $"{profile.Name}  ·  默认" : profile.Name)).ToArray();
            ProfileList.SelectedItem = ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(item => item.Id == selected)
                ?? ProfileList.Items.OfType<ProfileRow>().FirstOrDefault();
            RuleList.ItemsSource = profiles.Rules.Select((rule, order) => new RuleRow(order,
                $"{rule.Program}   →   {profiles.Profiles.Single(profile => profile.Id == rule.ProfileId).Name}"
                + (rule.Enabled ? "" : "  ·  已停用"))).ToArray();
            RuleList.SelectedIndex = Math.Min(index, profiles.Rules.Length - 1);
            AutomaticSwitch.IsOn = SettingsAutoSwitch.IsOn = profiles.Automatic;
        }
        finally { syncingProfiles = false; }
        RenderProfileDetails();
        UpdateProfileState();
        EnableProfileControls();
    }

    private void EnableProfileControls()
    {
        bool available = CanProfile && !busy;
        bool enabled = available && !profileLoadError;
        bool hasProfile = SelectedProfile != null;
        ProfileLayout.Visibility = RulesPanel.Visibility = ShowWhen(profiles.Profiles.Length > 0);
        RuleActions.Visibility = RuleList.Visibility = ShowWhen(profiles.Rules.Length > 0);
        SaveProfileButton.IsEnabled = enabled;
        ApplyProfileButton.IsEnabled = ProfileActions.IsEnabled = enabled && hasProfile;
        AddRuleButton.IsEnabled = enabled && profiles.Profiles.Length > 0;
        AutomaticSwitch.IsEnabled = SettingsAutoSwitch.IsEnabled = enabled && profiles.Profiles.Length > 0;
        ResumeAutomaticButton.Visibility = ShowWhen(profiles.ManualId.HasValue || profileFault);
        ResumeAutomaticButton.IsEnabled = enabled;
        RuleActions.IsEnabled = enabled && RuleList.SelectedItem is RuleRow;
        ImportButton.IsEnabled = available;
        ExportProfilesButton.IsEnabled = enabled && profiles.Profiles.Length > 0;
    }

    private void SelectProfile(object sender, SelectionChangedEventArgs args)
    {
        if (syncingProfiles || ProfileTitle == null) return;
        RenderProfileDetails();
        EnableProfileControls();
    }
    private void SelectRule(object sender, SelectionChangedEventArgs args)
    {
        if (!syncingProfiles && RuleActions != null) RuleActions.IsEnabled = !busy && RuleList.SelectedItem is RuleRow;
    }

    private void RenderProfileDetails()
    {
        var profile = SelectedProfile;
        UpdateScene();
        ProfileColors.Children.Clear();
        ProfileTitle.Text = profile?.Name ?? "方案详情";
        if (profile == null) { ProfileDetails.Text = ProfileControls.Text = ""; return; }
        foreach (var zone in profile.Zones)
        {
            var swatch = new Border
            {
                Width = 46, Height = 8, CornerRadius = new CornerRadius(4),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(ParseColor(zone.Style.Color)!.Value),
                Opacity = Math.Max(.12, zone.Style.Brightness / 100d)
            };
            ToolTipService.SetToolTip(swatch, ZoneName(zone.Key));
            ProfileColors.Children.Add(swatch);
        }
        var lines = profile.Zones.Select(zone =>
            $"{(zone.Key.Bank == 0 ? "待机" : "负载")} · {ZoneName(zone.Key)}   {zone.Style.Color}   {zone.Style.Brightness}%   {EffectName(zone.Style.Mode)}");
        if (profile.Power is { } power) lines = new[] { power ? "整卡灯光开" : "整卡灯光关" }.Concat(lines);
        ProfileDetails.Text = string.Join('\n', lines);
        ProfileControls.Text = string.Join('\n', ControlDetails(profile));
        ProfileDetails.Visibility = ShowWhen(profile.HasLighting);
        ProfileControls.Visibility = ShowWhen(profile.HasControls);
        ProfileColors.Visibility = ShowWhen(profile.Zones.Length > 0);
        ArrangeSummary();
    }

    private void LayoutSummary(object sender, SizeChangedEventArgs args) => ArrangeSummary();

    private void ArrangeSummary()
    {
        bool split = ProfileSummary.ActualWidth >= 540 && ProfileDetails.Text.Length > 0 && ProfileControls.Text.Length > 0;
        Grid.SetColumn(ProfileControls, split ? 1 : 0);
        Grid.SetRow(ProfileControls, split ? 0 : 1);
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
    }

    private void UpdateProfileState()
    {
        var active = profiles.Profiles.FirstOrDefault(profile => profile.Id == activeProfile);
        var mode = profileLoadError ? "方案暂不可读" : profileFault ? "自动切换已暂停" : paused ? "后台已暂停" :
            profiles.ManualId.HasValue ? "手动" : profiles.Automatic ? "自动" : "自动切换关闭";
        var name = active == null ? "" : active.Matches(records, currentTuning, currentCooling)
            ? active.Name : $"{active.Name} · 已修改";
        var text = name.Length == 0 ? mode : $"{name}  ·  {mode}";
        HomeProfile.Text = profileFault || paused ? mode : name.Length > 0 ? name : "设备方案";
        ToolTipService.SetToolTip(QuickProfiles, text);
        ProfileState.Text = profiles.Profiles.Length == 0 && !profileLoadError ? "尚未保存设备方案" : text;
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
                if (busy || device != session || !profiles.Profiles.Contains(profile)) return;
                await Work(() => ActivateProfile(profile));
                if (!closed && activeProfile == profile.Id)
                    ProfileList.SelectedItem = ProfileList.Items.OfType<ProfileRow>().FirstOrDefault(row => row.Id == profile.Id);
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
        if (profiles.ManualId.HasValue || profileFault) Command("恢复自动切换", Symbol.Sync, ResumeAutomatic);
        Command("保存已应用的设置…", Symbol.Save, SaveProfile);
        Command("管理方案与规则", Symbol.Setting, OpenProfiles);
    }

    private async Task<string?> AskName(string title, string initial = "", params CheckBox[] options)
    {
        var input = new TextBox { Header = "名称", Text = initial, MaxLength = 64 };
        var content = new StackPanel { Spacing = 6, Children = { input } };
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
        var tuning = new CheckBox { Content = HasTuningDraft ? "性能参数（已应用）" : "性能参数", IsEnabled = currentTuning.Length > 0 };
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
        var schedules = captureCooling ? current.Fans!.Capture() : null;
        if (closed) return;
        var saved = LightingProfile.Capture(name, current.Identity.Key, actual, ranges, schedules);
        if (profiles.Automatic && saved.HasControls &&
            !await Confirm("允许程序规则应用这些设置？", string.Join('\n', ControlDetails(saved)), "保存")) return;
        PersistProfiles(profiles with { Profiles = [.. profiles.Profiles, saved], DefaultId = profiles.DefaultId ?? saved.Id });
        if (captureLighting) { SetRecords(actual); PaintEditor(); }
        if (captureTuning && !HasTuningDraft) ShowTuning(ranges);
        if (schedules != null) { currentCooling = schedules; DisplayCooling(); }
        activeProfile = saved.Id;
        RefreshProfiles(saved.Id);
        Status.Text = "设备方案已保存";
    });

    private async void ApplyProfile(object sender, RoutedEventArgs args)
    {
        if (SelectedProfile is { } selected) await Work(() => ActivateProfile(selected));
    }

    private async Task ActivateProfile(LightingProfile selected)
    {
        if (session == null) return;
        var details = string.Join('\n', ControlDetails(selected));
        if (selected.Tuning.Length > 0 && HasTuningDraft) details += "\n将替换待应用的性能调整。";
        if (selected.HasControls && !await Confirm($"应用「{selected.Name}」？", details, "应用")) return;
        if (selected.HasLighting && HasLightingDraft)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = PageGrid.XamlRoot, Title = "灯光草稿", PrimaryButtonText = "应用后切换",
                SecondaryButtonText = "丢弃后切换", CloseButtonText = "取消",
                IsPrimaryButtonEnabled = drafts.Count > 0 && records[0].Power && ParseColor(HexBox.Text) != null &&
                    ModeBox.SelectedIndex >= 0, DefaultButton = ContentDialogButton.Close
            };
            var decision = await dialog.ShowAsync();
            if (decision == ContentDialogResult.None) return;
            if (decision == ContentDialogResult.Primary)
                await UpdateRecords(() => session.Apply(new Dictionary<ZoneKey, ZoneStyle>(drafts)), "灯光已保存");
        }
        // Pin the intent before touching hardware so a failed manual switch cannot fall through to a competing rule.
        PersistProfiles(profiles with { ManualId = selected.Id });
        await ApplyProfileRecords(selected, $"已应用 · {selected.Name}");
    }

    private async Task ApplyProfileRecords(LightingProfile selected, string message)
    {
        var current = session!;
        try
        {
            if (selected.HasLighting && records.Length != 6) throw new InvalidOperationException("请重新检测灯光控制器。");
            try
            {
                await UpdateRecords(() =>
                {
                    if (!demo && DeviceCatalog.FireStormRunning())
                        throw new InvalidOperationException("FireStorm 正在运行，方案切换已暂停。");
                    return current.ApplyProfile(selected);
                }, message, editLighting: selected.HasLighting);
            }
            finally
            {
                if (selected.Tuning.Length != 0)
                {
                    var ranges = await Task.Run(current.Tuning);
                    if (!closed) ShowTuning(ranges);
                }
                if (!closed && selected.Cooling != null && current.Fans is { } fans)
                {
                    currentCooling = fans.Capture();
                    DisplayCooling();
                }
            }
            profileFault = false;
            activeProfile = selected.Id;
        }
        catch
        {
            profileFault = true;
            throw;
        }
        finally
        {
            if (!closed) UpdateProfileState();
        }
    }

    private async Task CheckAutomaticProfile()
    {
        if (closed || busy || checkingProfiles || paused || profileFault || profileLoadError || HasLightingDraft || HasTuningDraft ||
            !profiles.Automatic || profiles.ManualId.HasValue || !CanProfile || session is not { } current) return;
        checkingProfiles = true;
        try
        {
            var snapshot = profiles;
            var choice = await Task.Run(() => DeviceCatalog.AutomaticTarget(snapshot));
            if (closed || busy || paused || HasLightingDraft || HasTuningDraft || session != current || profiles != snapshot ||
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
            try
            {
                if (enabled && !await ConfirmAutomaticControls()) return;
                PersistProfiles(profiles with { Automatic = enabled, ManualId = enabled ? null : profiles.ManualId });
                automaticEvaluated = false;
                profileFault = false;
            }
            finally { RefreshProfiles(); }
        });
    }

    private async void ResumeAutomatic(object sender, RoutedEventArgs args) => await Work(async () =>
    {
        if (!await ConfirmAutomaticControls()) return;
        PersistProfiles(profiles with { Automatic = true, ManualId = null });
        if (paused) await ToggleBackground();
        automaticEvaluated = profileFault = false;
        RefreshProfiles();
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
            BackgroundButton.Content = paused ? "恢复后台任务" : "暂停后台任务";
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
        var info = rules.Length != profiles.Rules.Length ? "同时移除关联的程序规则。" : null;
        if (!await Confirm($"删除「{selected.Name}」？", info, "删除")) return;
        var remaining = profiles.Profiles.Where(item => item.Id != selected.Id).ToArray();
        PersistProfiles(profiles with
        {
            Profiles = remaining, Rules = rules, Automatic = profiles.Automatic && remaining.Length > 0,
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
        if ((profiles.Profiles.Length > 0 || profileLoadError) &&
            !await Confirm("替换本卡的设备方案？", $"导入 {imported.Profiles.Length} 个方案。", "导入")) return;
        PersistProfiles(imported with { Automatic = false, ManualId = null });
        profileLoadError = profileFault = automaticEvaluated = false;
        activeProfile = null;
        RefreshProfiles();
        Status.Text = "方案已导入";
    });
}
