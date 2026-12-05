using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using VkDriver.App.Services;
using VkDriver.Core.Devices;

namespace VkDriver.App.Views;

public sealed partial class MacroPage : Page, IDeviceAware
{
    private sealed record StepView(
        int Index,
        int Order,
        string Type,
        string Value,
        string DelayText);

    private static readonly string[] ActionTypes =
    [
        "键盘按下",
        "键盘松开",
        "组合键",
        "鼠标按下",
        "鼠标松开",
        "鼠标移动",
    ];

    private IDeviceProvider? _device;
    private IReadOnlyList<Macro> _macros = [];
    private Macro? _current;
    private MacroInputRecorder? _recorder;
    private bool _recording;
    private bool _suppressName;
    private bool _syncing;
    private bool _saving;
    private int _selectedStepIndex = -1;

    public MacroPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e) =>
        OnDeviceChanged(App.Devices.Current);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        StopRecording();
        _recorder?.Dispose();
        _recorder = null;
    }

    public async void OnDeviceChanged(IDeviceProvider? device)
    {
        StopRecording();
        _device = device;
        DeviceChip.Text = device?.Model.DisplayName ?? "未连接";
        if (device == null)
        {
            _macros = [];
            _current = null;
            Render();
            return;
        }

        try
        {
            var isProfile = App.ApplicationProfiles.IsApplicationProfileActive(device.Model.Id);
            _macros = isProfile
                ? App.ApplicationProfiles.GetPreferences(device.Model.Id).Macros.ToList()
                : await device.GetMacrosAsync();
            _current = _macros.FirstOrDefault();
            SaveButton.Content = App.ApplicationProfiles.WriteButtonText(device.Model.Id, "保存到设备");
            Render();
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "宏读取失败");
        }
    }

    private void Render()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            MacroList.Items.Clear();
            foreach (var macro in _macros)
            {
                var item = new ListViewItem
                {
                    Content = CreateMacroSummary(macro),
                    Tag = macro.Id,
                };
                MacroList.Items.Add(item);
                if (macro.Id == _current?.Id) MacroList.SelectedItem = item;
            }

            var hasCurrent = _current != null;
            MacroEmptyText.Visibility = _macros.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            MacroList.Visibility = _macros.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            MacroName.IsEnabled = hasCurrent;
            LoopMode.IsEnabled = hasCurrent;
            DelayModeBox.IsEnabled = hasCurrent;
            RecordBtn.IsEnabled = hasCurrent;
            SaveButton.IsEnabled = hasCurrent && !_saving;
            DeleteButton.IsEnabled = hasCurrent;

            _suppressName = true;
            MacroName.Text = _current?.Name ?? "";
            _suppressName = false;

            if (_current == null)
            {
                _selectedStepIndex = -1;
                RefreshSteps();
                ResetStepEditor();
                return;
            }

            LoopMode.SelectedIndex = _current.Loop switch
            {
                "次数" => 1,
                "按住" => 2,
                "切换" => 3,
                _ => 0,
            };
            LoopCountBox.Value = Math.Clamp(_current.LoopCount, 1, 65535);
            LoopIntervalBox.Value = Math.Clamp(_current.LoopIntervalMs, 0, 60000);
            DelayModeBox.SelectedIndex = _current.DelayMode switch
            {
                "统一延时" => 1,
                "没有延时" => 2,
                _ => 0,
            };
            UniformDelayBox.Value = Math.Clamp(_current.UniformDelayMs, 0, 60000);
            UpdateLoopControlState();
            UpdateDelayControlState();
            RefreshSteps(selectIndex: _current.Steps.Count > 0
                ? Math.Clamp(_selectedStepIndex, 0, _current.Steps.Count - 1)
                : -1);
        }
        finally
        {
            _syncing = false;
        }
    }

    private static StackPanel CreateMacroSummary(Macro macro)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(macro.Name) ? "未命名宏" : macro.Name,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"{macro.Steps.Count} 个事件 · {LoopLabel(macro)}",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return panel;
    }

    private static string LoopLabel(Macro macro) => macro.Loop switch
    {
        "次数" => macro.LoopCount > 1 ? $"循环 {macro.LoopCount} 次" : "播放一次",
        "按住" => "按住循环",
        "切换" => "切换循环",
        _ => "播放一次",
    };

    private void UpdateCurrentMacroListItem()
    {
        if (_current == null) return;
        var item = MacroList.Items
            .OfType<ListViewItem>()
            .FirstOrDefault(candidate => candidate.Tag as string == _current.Id);
        if (item != null) item.Content = CreateMacroSummary(_current);
    }

    private void RefreshSteps(int? selectIndex = null)
    {
        var steps = _current?.Steps
            .OrderBy(step => step.Order)
            .Select((step, index) => (Step: step, Index: index))
            .ToList() ?? [];
        StepList.ItemsSource = steps
            .Select(item => new StepView(
                item.Index,
                item.Index + 1,
                item.Step.Type,
                StepValue(item.Step),
                $"{item.Step.DelayMs} ms"))
            .ToList();

        StepEmptyText.Visibility = steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StepList.Visibility = steps.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var target = selectIndex ?? _selectedStepIndex;
        if (target >= 0 && target < steps.Count)
        {
            StepList.SelectedIndex = target;
            _selectedStepIndex = target;
            LoadStepEditor(_current!.Steps.OrderBy(step => step.Order).ElementAt(target));
        }
        else
        {
            _selectedStepIndex = -1;
            StepList.SelectedIndex = -1;
            ResetStepEditor();
        }
        UpdateCurrentMacroListItem();
    }

    private static string StepValue(MacroStep step)
    {
        if (step.Type.Contains("移动", StringComparison.Ordinal))
            return $"ΔX {step.DeltaX:+#;-#;0}   ΔY {step.DeltaY:+#;-#;0}";
        return step.Key;
    }

    private void MacroList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (MacroList.SelectedItem is not ListViewItem { Tag: string id }) return;
        var selected = _macros.FirstOrDefault(macro => macro.Id == id);
        if (selected == null || ReferenceEquals(selected, _current)) return;
        _current = selected;
        _selectedStepIndex = -1;
        Render();
    }

    private void MacroName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressName || _current == null) return;
        _current = _current with { Name = MacroName.Text };
        ReplaceCurrentInList();
        UpdateCurrentMacroListItem();
        PersistDraft();
    }

    private void NewMacro_Click(object sender, RoutedEventArgs e)
    {
        StopRecording();
        var macro = new Macro(
            $"m{Guid.NewGuid():N}",
            $"新宏 {_macros.Count + 1}",
            [],
            "关")
        {
            LoopCount = 1,
            LoopIntervalMs = 0,
            DelayMode = "记录延时",
            UniformDelayMs = 10,
        };
        _macros = _macros.Append(macro).ToList();
        _current = macro;
        _selectedStepIndex = -1;
        PersistDraft();
        Render();
        MacroName.Focus(FocusState.Programmatic);
        MacroName.SelectAll();
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recording)
        {
            StopRecording();
            return;
        }

        if (_current == null)
        {
            NewMacro_Click(sender, e);
            if (_current == null) return;
        }

        try
        {
            _recorder ??= CreateRecorder();
            _recorder.Start();
            _recording = true;
            RecordingBar.Title = "正在录制";
            RecordingBar.Message = "操作键盘或鼠标，按 Esc 停止。";
            RecordingBar.IsOpen = true;
            RecordButtonText.Text = "停止录制";
            RecordBtn.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            StopRecording();
            ShowStatus(ex.Message, InfoBarSeverity.Error, "无法开始录制");
        }
    }

    private MacroInputRecorder CreateRecorder()
    {
        var recorder = new MacroInputRecorder();
        recorder.InputRecorded += (_, input) =>
            DispatcherQueue.TryEnqueue(() => AppendRecordedStep(input));
        recorder.CancelRequested += (_, _) =>
            DispatcherQueue.TryEnqueue(StopRecording);
        return recorder;
    }

    private void AppendRecordedStep(MacroInputEvent input)
    {
        if (!_recording || _current == null) return;
        var steps = _current.Steps
            .OrderBy(step => step.Order)
            .Append(new MacroStep(
                _current.Steps.Count + 1,
                input.Type,
                input.Key,
                Math.Clamp(input.DelayMs, 0, 60000),
                input.DeltaX,
                input.DeltaY))
            .Select((step, index) => step with { Order = index + 1 })
            .ToList();
        _current = _current with { Steps = steps };
        ReplaceCurrentInList();
        _selectedStepIndex = steps.Count - 1;
        RefreshSteps(_selectedStepIndex);
        RecordingBar.Message = $"已记录 {steps.Count} 个事件，按 Esc 停止。";
    }

    private void StopRecording()
    {
        if (!_recording && _recorder?.IsRecording != true) return;
        _recording = false;
        _recorder?.Stop();
        RecordingBar.IsOpen = false;
        RecordButtonText.Text = "开始录制";
        PersistDraft();
    }

    private void StepList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _current == null || StepList.SelectedItem is not StepView step)
            return;
        _selectedStepIndex = step.Index;
        LoadStepEditor(_current.Steps.OrderBy(item => item.Order).ElementAt(step.Index));
    }

    private void LoadStepEditor(MacroStep step)
    {
        _syncing = true;
        try
        {
            ActionTypeBox.SelectedIndex = Math.Max(0, Array.FindIndex(
                ActionTypes,
                type => string.Equals(type, step.Type, StringComparison.Ordinal)));
            EventKeyBox.Text = step.Key ?? "";
            DeltaXBox.Value = Math.Clamp(step.DeltaX, -127, 127);
            DeltaYBox.Value = Math.Clamp(step.DeltaY, -127, 127);
            StepDelayBox.Value = Math.Clamp(step.DelayMs, 0, 60000);
            UpdateActionControlState();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ResetStepEditor()
    {
        _syncing = true;
        try
        {
            ActionTypeBox.SelectedIndex = 0;
            EventKeyBox.Text = "";
            DeltaXBox.Value = 0;
            DeltaYBox.Value = 0;
            StepDelayBox.Value = 0;
            UpdateActionControlState();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void ActionTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing) UpdateActionControlState();
    }

    private void UpdateActionControlState()
    {
        var isMove = SelectedActionType() == "鼠标移动";
        EventKeyBox.IsEnabled = !isMove;
        DeltaXBox.IsEnabled = isMove;
        DeltaYBox.IsEnabled = isMove;
        EventKeyBox.PlaceholderText = SelectedActionType() switch
        {
            "组合键" => "例如 Ctrl+Shift+C",
            "鼠标按下" or "鼠标松开" => "左键、右键、中键、前进或后退",
            "鼠标移动" => "使用左侧水平/垂直位移",
            _ => "例如 A、F5、Space",
        };
    }

    private void InsertStep_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || !TryReadStepEditor(out var step)) return;
        var steps = _current.Steps.OrderBy(item => item.Order).ToList();
        var insertAt = _selectedStepIndex >= 0
            ? Math.Clamp(_selectedStepIndex + 1, 0, steps.Count)
            : steps.Count;
        steps.Insert(insertAt, step);
        _current = _current with
        {
            Steps = steps.Select((item, index) => item with { Order = index + 1 }).ToList(),
        };
        ReplaceCurrentInList();
        _selectedStepIndex = insertAt;
        PersistDraft();
        RefreshSteps(insertAt);
        ShowStatus("已插入宏事件。", InfoBarSeverity.Success, "宏已更新");
    }

    private void UpdateStep_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        if (_selectedStepIndex < 0)
        {
            ShowStatus("请先选择要修改的事件。", InfoBarSeverity.Warning, "未选择事件");
            return;
        }
        if (!TryReadStepEditor(out var edited)) return;

        var steps = _current.Steps.OrderBy(item => item.Order).ToList();
        if (_selectedStepIndex >= steps.Count) return;
        steps[_selectedStepIndex] = edited with { Order = _selectedStepIndex + 1 };
        _current = _current with { Steps = steps };
        ReplaceCurrentInList();
        PersistDraft();
        RefreshSteps(_selectedStepIndex);
        ShowStatus("当前事件已修改。", InfoBarSeverity.Success, "宏已更新");
    }

    private void DeleteStep_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        if (_selectedStepIndex < 0 || _selectedStepIndex >= _current.Steps.Count)
        {
            ShowStatus("请先选择要删除的事件。", InfoBarSeverity.Warning, "未选择事件");
            return;
        }

        var steps = _current.Steps.OrderBy(item => item.Order).ToList();
        steps.RemoveAt(_selectedStepIndex);
        _current = _current with
        {
            Steps = steps.Select((item, index) => item with { Order = index + 1 }).ToList(),
        };
        var nextSelection = Math.Min(_selectedStepIndex, steps.Count - 1);
        _selectedStepIndex = nextSelection;
        ReplaceCurrentInList();
        PersistDraft();
        RefreshSteps(nextSelection);
        ShowStatus("宏事件已删除。", InfoBarSeverity.Success, "宏已更新");
    }

    private bool TryReadStepEditor(out MacroStep step)
    {
        step = new MacroStep(0, "", "", 0, 0, 0);
        var type = SelectedActionType();
        if (string.IsNullOrWhiteSpace(type))
        {
            ShowStatus("请选择事件类型。", InfoBarSeverity.Warning, "事件无效");
            return false;
        }

        var isMove = type == "鼠标移动";
        var key = isMove ? "" : EventKeyBox.Text.Trim();
        if (!isMove && string.IsNullOrWhiteSpace(key))
        {
            ShowStatus("请输入按键、按键组合或鼠标按键。", InfoBarSeverity.Warning, "事件无效");
            EventKeyBox.Focus(FocusState.Programmatic);
            return false;
        }

        step = new MacroStep(
            0,
            type,
            key,
            NormalizeNumber(StepDelayBox.Value, 0, 60000),
            isMove ? NormalizeNumber(DeltaXBox.Value, -127, 127) : 0,
            isMove ? NormalizeNumber(DeltaYBox.Value, -127, 127) : 0);
        if (isMove && step.DeltaX == 0 && step.DeltaY == 0)
        {
            ShowStatus("鼠标移动事件至少需要一个非零位移。", InfoBarSeverity.Warning, "事件无效");
            return false;
        }
        return true;
    }

    private string SelectedActionType() =>
        (ActionTypeBox.SelectedItem as ComboBoxItem)?.Content as string ?? "";

    private void LoopMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _current == null) return;
        _current = _current with
        {
            Loop = LoopMode.SelectedIndex switch
            {
                1 => "次数",
                2 => "按住",
                3 => "切换",
                _ => "关",
            },
        };
        UpdateLoopControlState();
        ReplaceCurrentInList();
        PersistDraft();
    }

    private void LoopCountBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || _current == null) return;
        _current = _current with { LoopCount = NormalizeNumber(args.NewValue, 1, 65535) };
        ReplaceCurrentInList();
        PersistDraft();
    }

    private void LoopIntervalBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || _current == null) return;
        _current = _current with { LoopIntervalMs = NormalizeNumber(args.NewValue, 0, 60000) };
        PersistDraft();
    }

    private void UpdateLoopControlState()
    {
        var mode = LoopMode.SelectedIndex;
        LoopCountBox.IsEnabled = _current != null && mode == 1;
        LoopIntervalBox.IsEnabled = _current != null && mode is 1 or 2 or 3;
    }

    private void DelayModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _current == null) return;
        _current = _current with
        {
            DelayMode = DelayModeBox.SelectedIndex switch
            {
                1 => "统一延时",
                2 => "没有延时",
                _ => "记录延时",
            },
        };
        UpdateDelayControlState();
        PersistDraft();
    }

    private void UniformDelayBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncing || _current == null) return;
        _current = _current with { UniformDelayMs = NormalizeNumber(args.NewValue, 0, 60000) };
        PersistDraft();
    }

    private void UpdateDelayControlState() =>
        UniformDelayBox.Visibility = DelayModeBox.SelectedIndex == 1
            ? Visibility.Visible
            : Visibility.Collapsed;

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _current == null || _saving) return;
        StopRecording();
        _saving = true;
        SaveButton.IsEnabled = false;
        StatusBar.IsOpen = false;
        try
        {
            ReplaceCurrentInList();
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                PersistDraft();
                ShowStatus(
                    $"宏“{_current.Name}”已保存到当前应用配置。",
                    InfoBarSeverity.Success,
                    "已保存到配置");
                return;
            }
            await _device.SaveMacroAsync(_current);
            _macros = await _device.GetMacrosAsync();
            _current = _macros.FirstOrDefault(item => item.Id == _current.Id) ?? _current;
            Render();
            ShowStatus(
                $"宏“{_current.Name}”已写入设备槽位 {_current.Slot + 1}，请在按键页绑定后使用。",
                InfoBarSeverity.Success,
                "宏已保存");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "宏写入失败");
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = _current != null;
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_device == null || _current == null) return;
        try
        {
            var deletingName = _current.Name;
            if (!App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
                await _device.DeleteMacroAsync(_current.Id);
            _macros = _macros.Where(macro => macro.Id != _current.Id).ToList();
            _current = _macros.FirstOrDefault();
            _selectedStepIndex = -1;
            if (App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id))
            {
                var preferences = App.ApplicationProfiles.GetPreferences(_device.Model.Id);
                preferences.Macros = _macros.ToList();
                App.ApplicationProfiles.SavePreferences(_device.Model.Id, preferences);
            }
            Render();
            ShowStatus(
                App.ApplicationProfiles.IsApplicationProfileActive(_device.Model.Id)
                    ? $"宏“{deletingName}”已从当前应用配置中删除。"
                    : $"宏“{deletingName}”已从本地列表删除；设备槽位会在之后保存新宏时复用。",
                InfoBarSeverity.Warning,
                "宏已删除");
        }
        catch (Exception ex)
        {
            ShowStatus(ex.Message, InfoBarSeverity.Error, "删除宏失败");
        }
    }

    private void ReplaceCurrentInList()
    {
        if (_current == null) return;
        var index = _macros.ToList().FindIndex(macro => macro.Id == _current.Id);
        if (index < 0) return;
        var list = _macros.ToList();
        list[index] = _current;
        _macros = list;
        UpdateCurrentMacroListItem();
    }

    private void PersistDraft()
    {
        if (_device == null) return;
        ReplaceCurrentInList();
        var preferences = App.ApplicationProfiles.GetPreferences(_device.Model.Id);
        preferences.Macros = _macros.ToList();
        App.ApplicationProfiles.SavePreferences(_device.Model.Id, preferences);
    }

    private static int NormalizeNumber(double value, int minimum, int maximum) =>
        double.IsNaN(value)
            ? minimum
            : Math.Clamp((int)Math.Round(value), minimum, maximum);

    private void ShowStatus(string message, InfoBarSeverity severity, string title)
    {
        StatusBar.Severity = severity;
        StatusBar.Title = title;
        StatusBar.Message = message;
        StatusBar.IsOpen = true;
    }
}
