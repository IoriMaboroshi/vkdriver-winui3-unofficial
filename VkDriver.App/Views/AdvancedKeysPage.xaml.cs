using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Controls;
using VkDriver.Core.Devices;
using VkDriver.Core.Protocols;
using Windows.System;
using Windows.UI.Core;

namespace VkDriver.App.Views;

public sealed partial class AdvancedKeysPage : Page, IDeviceAware
{
    private sealed record BindingView(
        string KeyId,
        string Key,
        string Type,
        string Behavior,
        AdvancedKeyDefinition Definition);

    private readonly List<BindingView> _bindings = [];
    private IDeviceProvider? _device;
    private DeviceState? _state;
    private BindingView? _selectedBinding;
    private string? _selectedKeyId = "k32";
    private string _selectedType = "DKS";

    public AdvancedKeysPage()
    {
        InitializeComponent();
        PopulateTargetSelectors();
        AdvancedTypeList.SelectedIndex = 0;
        UpdateEditorLabels();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e) => OnDeviceChanged(App.Devices.Current);

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        _device = device;
        if (device == null) return;
        _state = await device.ReadStateAsync();
        DeviceChip.Text = $"{device.Model.DisplayName} · 最多 40 个高级键";
        KeyboardBoard.VisualMode = MagKeyboardVisualMode.Assignment;
        KeyboardBoard.SetSelection(_selectedKeyId);
        SelectedKeyText.Text = KeyDisplayName(_selectedKeyId);
        EditorSelectedKeyText.Text = KeyDisplayName(_selectedKeyId);
        SelectedBindingText.Text = $"默认按键 {KeyDisplayName(_selectedKeyId)}";
        var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id);
        ApplyAllButton.Content = App.ApplicationProfiles.WriteButtonText(
            device.Model.Id,
            "写入全部绑定");
        if (device is IKeyboardProvider keyboard)
        {
            try
            {
                var definitions = profileMode
                    ? App.ApplicationProfiles.GetAdvancedBindings(device.Model.Id)
                    : await keyboard.ReadAdvancedKeysAsync(_state.Keyboard.CurrentLayer);
                LoadAdvancedBindings(definitions);
            }
            catch (Exception ex)
            {
                _bindings.Clear();
                ShowStatus($"高级键读取失败：{ex.Message}", InfoBarSeverity.Warning, "读取未完成");
            }
        }
        RefreshBindings();
    }

    private void AdvancedTypeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AdvancedTypeList.SelectedItem is RadioButton { Tag: string type })
        {
            _selectedType = type;
            UpdateEditorLabels();
        }
    }

    private void UpdateEditorLabels()
    {
        if (EditorTitle == null) return;
        (EditorTitle.Text, EditorDescription.Text, EditorCounter.Text) = _selectedType switch
        {
            "MT" => ("按住 / 单击 MT", "按住时触发一个功能，快速单击时触发另一个功能。", "2 个动作"),
            "TGL" => ("切换开关 TGL", "按一次开启目标功能，再按一次关闭。", "1 个开关"),
            "SnapKey" => ("SnapKey 快速轻触", "快速反向轻触时自动释放两个绑定按键。", "2 个目标"),
            _ => ("动态键程 DKS", "根据按压力度依次触发不同按键功能，最多可设置 4 段。", "0 / 4 段"),
        };
        DksEditor.Visibility = _selectedType == "DKS" ? Visibility.Visible : Visibility.Collapsed;
        MtEditor.Visibility = _selectedType == "MT" ? Visibility.Visible : Visibility.Collapsed;
        TglEditor.Visibility = _selectedType == "TGL" ? Visibility.Visible : Visibility.Collapsed;
        SnapEditor.Visibility = _selectedType == "SnapKey" ? Visibility.Visible : Visibility.Collapsed;
        var isSnap = _selectedType == "SnapKey";
        KeyboardSelectionGrid.Visibility = Visibility.Visible;
        KeyboardBoard.IsEnabled = !isSnap;
        EditorBindingKeyPanel.Visibility = isSnap ? Visibility.Collapsed : Visibility.Visible;
        SaveBindingButton.Content = isSnap ? "保存 SnapKey 配对" : "保存当前高级键";
    }

    private void KeyboardBoard_KeyClicked(object? sender, string keyId)
    {
        _selectedKeyId = keyId;
        SelectedKeyText.Text = KeyDisplayName(keyId);
        EditorSelectedKeyText.Text = KeyDisplayName(keyId);
        var existing = _bindings.FirstOrDefault(item => item.KeyId == keyId);
        SelectedBindingText.Text = existing == null ? $"默认按键 {KeyDisplayName(keyId)}" : $"{existing.Type} · {existing.Behavior}";
        BindingResultText.Text = existing?.Behavior ?? KeyDisplayName(keyId);
    }

    private string KeyDisplayName(string? keyId)
        => KeyboardBoard.GetKeyDisplayName(keyId);

    private void PopulateTargetSelectors()
    {
        string[] targets =
        [
            "未设置", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
            "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
            "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "Esc", "Tab", "Space",
            "Enter", "Backspace", "Delete", "↑", "↓", "←", "→", "鼠左", "鼠右", "鼠中",
            "音量+", "音量-", "静音", "播放/暂停", "上一曲", "下一曲",
        ];
        foreach (var box in new[]
        {
            DksStage1Box, DksStage2Box, DksStage3Box, DksStage4Box,
            MtShortBox, MtLongBox, TglTargetBox, SnapFirstBox, SnapSecondBox,
        })
        {
            box.ItemsSource = targets;
            box.SelectedIndex = 0;
        }
    }

    private async void AddBinding_Click(object sender, RoutedEventArgs e)
    {
        var isSnapMode = _selectedType == "SnapKey";
        if (!isSnapMode && _selectedKeyId == null)
        {
            ShowStatus("请先在键盘上选择一个按键。", InfoBarSeverity.Warning);
            return;
        }
        var currentKeyId = _selectedKeyId!;
        var layer = _state?.Keyboard.CurrentLayer ?? 0;
        var configuredTargets = _selectedType switch
        {
            "DKS" => new[] { DksStage1Box, DksStage2Box, DksStage3Box, DksStage4Box }
                .Select(Selected)
                .ToArray(),
            "MT" => [Selected(MtShortBox), Selected(MtLongBox)],
            "TGL" => [Selected(TglTargetBox)],
            "SnapKey" => [Selected(SnapFirstBox), Selected(SnapSecondBox)],
            _ => [],
        };
        if (configuredTargets.All(value => value == "未设置"))
        {
            if (isSnapMode)
            {
                ShowStatus("SnapKey 需要选择两个不同的实体按键。", InfoBarSeverity.Warning);
                return;
            }
            await ResetAdvancedBindingAsync(layer, "已恢复默认按键");
            return;
        }

        AdvancedKeyDefinition definition;
        string behavior;
        switch (_selectedType)
        {
            case "DKS":
                definition = new AdvancedKeyDefinition(
                    currentKeyId,
                    layer,
                    AdvancedKeyMode.Dks,
                    new[] { Selected(DksStage1Box), Selected(DksStage2Box), Selected(DksStage3Box), Selected(DksStage4Box) }
                        .Select(NormalizeTarget)
                        .ToArray());
                behavior = $"1 {DisplayTarget(Selected(DksStage1Box))} · 2 {DisplayTarget(Selected(DksStage2Box))} · 3 {DisplayTarget(Selected(DksStage3Box))} · 4 {DisplayTarget(Selected(DksStage4Box))}";
                break;
            case "MT":
                definition = new AdvancedKeyDefinition(
                    currentKeyId,
                    layer,
                    AdvancedKeyMode.Mt,
                    [NormalizeTarget(Selected(MtShortBox)), NormalizeTarget(Selected(MtLongBox))],
                    (int)MtHoldTimeBox.Value);
                behavior = $"短按 {Selected(MtShortBox)} · 长按 {Selected(MtLongBox)} · {MtHoldTimeBox.Value:0} ms";
                break;
            case "TGL":
                definition = new AdvancedKeyDefinition(
                    currentKeyId,
                    layer,
                    Selected(TglModeBox) == "连点" ? AdvancedKeyMode.TglToggle : AdvancedKeyMode.TglHold,
                    [NormalizeTarget(Selected(TglTargetBox))]);
                behavior = $"{Selected(TglModeBox)} → {Selected(TglTargetBox)}";
                break;
            default:
                var first = FindPhysicalKeyId(Selected(SnapFirstBox));
                var second = FindPhysicalKeyId(Selected(SnapSecondBox));
                if (first == null || second == null || first == second)
                {
                    ShowStatus("SnapKey 需要选择两个不同的实体按键。", InfoBarSeverity.Warning);
                    return;
                }
                definition = new AdvancedKeyDefinition(
                    first,
                    layer,
                    AdvancedKeyMode.Snap,
                    [],
                    SecondKeyId: second);
                behavior = $"{Selected(SnapFirstBox)} ↔ {Selected(SnapSecondBox)}";
                break;
        }
        var affectedKeys = definition.Mode == AdvancedKeyMode.Snap
            ? new[] { definition.KeyId, definition.SecondKeyId }.Where(id => id != null).Cast<string>().ToArray()
            : new[] { definition.KeyId };
        _bindings.RemoveAll(binding =>
            affectedKeys.Contains(binding.KeyId, StringComparer.Ordinal) ||
            affectedKeys.Contains(binding.Definition.SecondKeyId, StringComparer.Ordinal));
        _bindings.Add(new BindingView(
            definition.KeyId,
            KeyDisplayName(definition.KeyId),
            _selectedType,
            behavior,
            definition));
        foreach (var keyId in affectedKeys) KeyboardBoard.MarkChanged(keyId);
        RefreshBindings();
        var bindingName = definition.Mode == AdvancedKeyMode.Snap
            ? $"{KeyDisplayName(definition.KeyId)} ↔ {KeyDisplayName(definition.SecondKeyId)}"
            : KeyDisplayName(definition.KeyId);
        ShowStatus(
            App.ApplicationProfiles.IsApplicationProfileActive(_device!.Model.Id)
                ? $"{bindingName} 已加入待保存列表。点击“保存到配置”后保存。"
                : $"{bindingName} 已加入待写入列表。点击“写入全部绑定”后写入键盘。",
            InfoBarSeverity.Success,
            "绑定已添加");
    }

    private static string Selected(ComboBox box) => box.SelectedItem switch
    {
        ComboBoxItem item => item.Content?.ToString() ?? "未设置",
        null => "未设置",
        var value => value.ToString() ?? "未设置",
    };

    private static string NormalizeTarget(string target) =>
        target == "未设置" ? Ry5088KeyCodec.Disabled : target;

    private string? FindPhysicalKeyId(string display) =>
        KeyboardBoard.KeyIds.FirstOrDefault(keyId =>
            string.Equals(KeyDisplayName(keyId), display, StringComparison.OrdinalIgnoreCase));

    private void RefreshBindings()
    {
        BindingsList.ItemsSource = null;
        BindingsList.ItemsSource = _bindings.ToList();
        BindingCountText.Text = $"{_bindings.Count} / 40";
        HeaderBindingCountText.Text = $"已绑定 {_bindings.Count} / 40";
        BindingProgress.Value = _bindings.Count;
        EmptyBindingsPanel.Visibility = _bindings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BindingsList.Visibility = _bindings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_selectedBinding == null || !_bindings.Contains(_selectedBinding))
        {
            _selectedBinding = null;
            DeleteBindingButton.IsEnabled = false;
        }
    }

    private void BindingsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedBinding = BindingsList.SelectedItem as BindingView;
        DeleteBindingButton.IsEnabled = _selectedBinding != null;
    }

    private async void DeleteBinding_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedBinding == null)
        {
            ShowStatus("请先在当前绑定列表中选择要删除的项目。", InfoBarSeverity.Warning);
            return;
        }
        if (_device is not IKeyboardProvider keyboard) return;

        var definition = _selectedBinding.Definition;
        var affected = definition.Mode == AdvancedKeyMode.Snap
            ? new[] { definition.KeyId, definition.SecondKeyId }
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToArray()
            : [definition.KeyId];
        try
        {
            var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id);
            if (!profileMode)
            {
                foreach (var keyId in affected)
                    await keyboard.ResetKeyBindingAsync(keyId, definition.Layer);
            }

            _bindings.RemoveAll(binding =>
                affected.Contains(binding.KeyId, StringComparer.Ordinal) ||
                affected.Contains(binding.Definition.SecondKeyId, StringComparer.Ordinal));
            foreach (var keyId in affected) KeyboardBoard.MarkChanged(keyId, false);
            string? readError = null;
            if (profileMode)
            {
                App.ApplicationProfiles.CaptureAdvancedBindings(
                    _device.Model.Id,
                    _bindings.Select(binding => binding.Definition).ToList());
            }
            else
            {
                readError = await TryReloadAdvancedBindingsAsync(keyboard, definition.Layer);
            }
            _selectedBinding = null;
            RefreshBindings();
            ShowStatus(
                profileMode
                    ? "选中的高级按键绑定已从应用配置删除。"
                    : readError == null
                        ? "选中的高级按键绑定已删除。"
                        : $"绑定已删除；暂时无法回读：{readError}",
                readError == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                "绑定已删除");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "删除绑定失败");
        }
    }

    private async void RestoreKey_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedKeyId == null) return;
        await ResetAdvancedBindingAsync(_state?.Keyboard.CurrentLayer ?? 0, "当前按键的高级功能已恢复默认");
    }

    private async void ApplyAll_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowStatus("当前设备没有高级键协议。", InfoBarSeverity.Error);
            return;
        }
        try
        {
            var snapshot = _bindings.ToList();
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                App.ApplicationProfiles.CaptureAdvancedBindings(
                    _device.Model.Id,
                    snapshot.Select(binding => binding.Definition).ToList());
                ShowStatus(
                    $"已保存 {snapshot.Count} 个高级按键绑定到当前应用配置。",
                    InfoBarSeverity.Success,
                    "已保存到配置");
                return;
            }
            foreach (var binding in snapshot)
                await keyboard.SetAdvancedKeyAsync(binding.Definition);
            var readError = await TryReloadAdvancedBindingsAsync(
                keyboard,
                _state?.Keyboard.CurrentLayer ?? 0);
            ShowStatus(
                readError == null
                    ? $"已写入 {snapshot.Count} 个高级按键绑定，并已回读设备模式。"
                    : $"已写入 {snapshot.Count} 个高级按键绑定。设备暂时无法回读：{readError}",
                readError == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                "高级键已写入");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "高级键写入失败");
        }
    }

    private async Task ResetAdvancedBindingAsync(int layer, string successMessage)
    {
        if (_selectedKeyId == null) return;
        if (_device is not IKeyboardProvider keyboard)
        {
            ShowStatus("当前设备没有高级键协议。", InfoBarSeverity.Error);
            return;
        }

        try
        {
            var profileMode = App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id);
            if (!profileMode)
                await keyboard.ResetKeyBindingAsync(_selectedKeyId, layer);
            var removed = _bindings.Where(item =>
                    item.KeyId == _selectedKeyId ||
                    item.Definition.Mode == AdvancedKeyMode.Snap &&
                    item.Definition.SecondKeyId == _selectedKeyId)
                .ToList();
            foreach (var item in removed)
            {
                _bindings.Remove(item);
                KeyboardBoard.MarkChanged(item.KeyId, false);
            }
            string? readError = null;
            if (profileMode)
            {
                App.ApplicationProfiles.CaptureAdvancedBindings(
                    _device.Model.Id,
                    _bindings.Select(binding => binding.Definition).ToList());
            }
            else
            {
                readError = await TryReloadAdvancedBindingsAsync(keyboard, layer);
            }
            var existing = _bindings.FirstOrDefault(item => item.KeyId == _selectedKeyId);
            KeyboardBoard.MarkChanged(_selectedKeyId, existing != null);
            SelectedBindingText.Text = existing == null
                ? $"默认按键 {KeyDisplayName(_selectedKeyId)}"
                : $"{existing.Type} · {existing.Behavior}";
            RefreshBindings();
            ShowStatus(
                readError == null ? successMessage : $"{successMessage}；暂时无法回读：{readError}",
                readError == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                "已恢复默认");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "恢复默认失败");
        }
    }

    private async Task<string?> TryReloadAdvancedBindingsAsync(
        IKeyboardProvider keyboard,
        int layer)
    {
        try
        {
            LoadAdvancedBindings(await keyboard.ReadAdvancedKeysAsync(layer));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private void LoadAdvancedBindings(IReadOnlyList<AdvancedKeyDefinition> definitions)
    {
        _selectedBinding = null;
        foreach (var binding in _bindings)
            KeyboardBoard.MarkChanged(binding.KeyId, false);
        _bindings.Clear();
        var seenSnapPairs = new HashSet<string>(StringComparer.Ordinal);
        var usedSnapKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            if (!Ry5088KeyCodec.TryGetKey(definition.KeyId, out _)) continue;
            if (definition.Mode == AdvancedKeyMode.Snap)
            {
                if (usedSnapKeys.Contains(definition.KeyId) ||
                    definition.SecondKeyId != null && usedSnapKeys.Contains(definition.SecondKeyId))
                    continue;
                var pair = new[] { definition.KeyId, definition.SecondKeyId ?? "" }
                    .OrderBy(id => id, StringComparer.Ordinal);
                if (!seenSnapPairs.Add(string.Join("|", pair))) continue;
                usedSnapKeys.Add(definition.KeyId);
                if (definition.SecondKeyId != null) usedSnapKeys.Add(definition.SecondKeyId);
            }
            var type = TypeLabel(definition.Mode);
            _bindings.Add(new BindingView(
                definition.KeyId,
                KeyDisplayName(definition.KeyId),
                type,
                Describe(definition),
                definition));
            KeyboardBoard.MarkChanged(definition.KeyId);
        }
    }

    private static string TypeLabel(AdvancedKeyMode mode) => mode switch
    {
        AdvancedKeyMode.Dks => "DKS",
        AdvancedKeyMode.Mt => "MT",
        AdvancedKeyMode.TglHold => "TGL",
        AdvancedKeyMode.TglToggle => "TGL",
        AdvancedKeyMode.Snap => "SnapKey",
        _ => mode.ToString(),
    };

    private string Describe(AdvancedKeyDefinition definition) => definition.Mode switch
    {
        AdvancedKeyMode.Dks => string.Join(" · ", definition.Targets.Select((target, index) => $"{index + 1} {DisplayTarget(target)}")),
        AdvancedKeyMode.Mt when definition.Targets.Count >= 2 =>
            $"短按 {DisplayTarget(definition.Targets[0])} · 长按 {DisplayTarget(definition.Targets[1])} · {definition.HoldMilliseconds} ms",
        AdvancedKeyMode.TglHold or AdvancedKeyMode.TglToggle =>
            $"{DisplayTarget(definition.Targets.FirstOrDefault() ?? Ry5088KeyCodec.Disabled)}",
        AdvancedKeyMode.Snap =>
            $"{KeyDisplayName(definition.KeyId)} ↔ {KeyDisplayName(definition.SecondKeyId)}",
        _ => TypeLabel(definition.Mode),
    };

    private static string DisplayTarget(string target) =>
        target == Ry5088KeyCodec.Disabled || target == "未设置" ? "未设置" : target;

    private void TestCapture_Click(object sender, RoutedEventArgs e)
    {
        TestCaptureButton.Content = "请按任意按键…";
        TestCaptureButton.Focus(FocusState.Programmatic);
    }

    private void TestCaptureButton_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.KeyStatus.WasKeyDown) return;
        if (IsModifier(e.Key))
        {
            PressedKeyText.Text = BuildModifierPreview();
            e.Handled = true;
            return;
        }

        var parts = new List<string>();
        if (IsDown(VirtualKey.Control)) parts.Add("Ctrl");
        if (IsDown(VirtualKey.Shift)) parts.Add("Shift");
        if (IsDown(VirtualKey.Menu)) parts.Add("Alt");
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) parts.Add("Win");
        parts.Add(KeyName(e.Key));

        var source = string.Join("+", parts);
        PressedKeyText.Text = source;
        var match = _bindings.FirstOrDefault(binding => string.Equals(binding.Key, source, StringComparison.OrdinalIgnoreCase));
        BindingResultText.Text = match?.Behavior ?? source;
        TestCaptureButton.Content = "点击后按下按键";
        e.Handled = true;
    }

    private static bool IsModifier(VirtualKey key) =>
        key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows;

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

    private static string BuildModifierPreview()
    {
        var parts = new List<string>();
        if (IsDown(VirtualKey.Control)) parts.Add("Ctrl");
        if (IsDown(VirtualKey.Shift)) parts.Add("Shift");
        if (IsDown(VirtualKey.Menu)) parts.Add("Alt");
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) parts.Add("Win");
        return parts.Count == 0 ? "等待按键…" : $"{string.Join(" + ", parts)} + …";
    }

    private static string KeyName(VirtualKey key) => key switch
    {
        >= VirtualKey.A and <= VirtualKey.Z => key.ToString(),
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
        >= VirtualKey.F1 and <= VirtualKey.F24 => key.ToString(),
        VirtualKey.Space => "Space",
        VirtualKey.Enter => "Enter",
        VirtualKey.Tab => "Tab",
        VirtualKey.Back => "Backspace",
        VirtualKey.Delete => "Delete",
        VirtualKey.Left => "Left",
        VirtualKey.Right => "Right",
        VirtualKey.Up => "Up",
        VirtualKey.Down => "Down",
        VirtualKey.CapitalLock => "CapsLock",
        _ => key.ToString(),
    };

    private void ShowStatus(string message, InfoBarSeverity severity, string title = "高级按键")
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
        StatusBar.StartBringIntoView();
    }
}
