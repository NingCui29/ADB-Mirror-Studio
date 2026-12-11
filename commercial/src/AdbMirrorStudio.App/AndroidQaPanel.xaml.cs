using System.ComponentModel;
using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.Application.Adb;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AdbMirrorStudio.App;

public sealed partial class AndroidQaPanel : UserControl
{
    // Bound both lists to the visible workspace so each can scroll independently.
    internal void SetViewport(double width, double height)
    {
        var stacked = width < 720;
        Panels.RowSpacing = stacked ? 12 : 0;
        Panels.RowDefinitions[1].Height = new GridLength(stacked ? 1 : 0, GridUnitType.Star);
        Grid.SetColumnSpan(Inspector, stacked ? 2 : 1);
        Grid.SetColumnSpan(Plan, stacked ? 2 : 1);
        Grid.SetColumn(Plan, stacked ? 0 : 1);
        Grid.SetRow(Plan, stacked ? 1 : 0);
        var panelHeight = Math.Max(460, stacked ? (height - Panels.RowSpacing) / 2 : height);
        Height = stacked ? panelHeight * 2 + Panels.RowSpacing : panelHeight;
        DraftFields.MaxHeight = panelHeight - 350;
    }

    internal void SetGlassSurface(Microsoft.UI.Xaml.Media.Brush? surface)
    {
        if (surface is null)
        {
            Inspector.ClearValue(Border.BackgroundProperty);
            Plan.ClearValue(Border.BackgroundProperty);
        }
        else
        {
            Inspector.Background = surface;
            Plan.Background = surface;
        }
    }
    private readonly List<UiTestStep> _steps = [];
    private IReadOnlyList<UiTestNode> _filteredNodes = [];
    private MainViewModel? _model;
    private string? _pickedSelector;

    public AndroidQaPanel()
    {
        InitializeComponent();
        ActionBox.SelectedIndex = 0;
        Loaded += (_, _) => Attach(DataContext as MainViewModel);
        Unloaded += (_, _) => Attach(null);
        DataContextChanged += (_, args) =>
        {
            if (IsLoaded) Attach(args.NewValue as MainViewModel);
        };
        UpdateAvailability();
    }

    private UiTestAction Action => (ActionBox.SelectedItem as ComboBoxItem)?.Tag is string tag
        ? Enum.Parse<UiTestAction>(tag)
        : UiTestAction.Tap;

    private static bool UsesSelector(UiTestAction action) =>
        action is UiTestAction.Tap or UiTestAction.AssertVisible;

    private void Attach(MainViewModel? model)
    {
        if (ReferenceEquals(_model, model)) return;
        if (_model is not null) _model.PropertyChanged -= Model_Changed;
        _model = model;
        if (model is not null) model.PropertyChanged += Model_Changed;
        FilterNodes();
        UpdateAvailability();
    }

    private void Model_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UiTestNodes)) FilterNodes();
        if (e.PropertyName == nameof(MainViewModel.UiTestStatus)) UpdatePlanStatus();
        if (e.PropertyName is nameof(MainViewModel.CanUseSelectedDevice) or nameof(MainViewModel.IsUiTestRunning))
            UpdateAvailability();
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => FilterNodes();

    private void FilterNodes()
    {
        if (NodeList is null) return;
        var query = NodeFilter.Text.Trim();
        var nodes = _model?.UiTestNodes ?? [];
        EmptyTree.Visibility = nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TreeContent.Visibility = nodes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        NodeCountBadge.Visibility = TreeContent.Visibility;
        InspectButton.Content = nodes.Count == 0 ? "读取控件树" : "重新读取";
        if (_pickedSelector is not null) ValueBox.Text = string.Empty;
        _filteredNodes = nodes.Where(node =>
            node.ResourceId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            node.Text.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            node.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            node.ClassName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        NodeCount.Text = query.Length == 0 ? nodes.Count.ToString() : $"{_filteredNodes.Count} / {nodes.Count}";
        NodeList.ItemsSource = _filteredNodes.Select(node =>
            (query.Length == 0 ? new string('　', Math.Min(node.Depth, 8)) : string.Empty) +
            string.Join(" · ", new[] { node.Text, node.Description, node.ClassName.Split('.').Last(), node.ResourceId }
                .Where(value => value.Length > 0).Distinct())).ToArray();
        UpdateAvailability();
        NodeDetails.Text = nodes.Count > 0 && _filteredNodes.Count == 0
            ? "没有匹配的控件，请修改关键词或手动定位。" : "未选择控件";
    }

    private void Node_Changed(object sender, SelectionChangedEventArgs e)
    {
        var index = NodeList.SelectedIndex;
        if (_model is null || index < 0 || index >= _filteredNodes.Count) return;
        var node = _filteredNodes[index];
        var selector = UiTestSelector.ForNode(_model.UiTestNodes, node);
        var name = node.Text.Length > 0 ? node.Text : node.Description;
        var details = (name.Length > 0 ? $"已选 · {name}\n" : string.Empty) + $"{node.ClassName}  {node.Bounds}";
        if (node.ResourceId.Length > 0)
        {
            var separator = node.ResourceId.IndexOf(':');
            if (separator > 0) details += $"\n资源包  {node.ResourceId[..separator]}";
            details += $"\n资源 ID  {node.ResourceId}";
        }
        if (node.Scrollable) details += "  ·  可滚动";
        if (node.Clickable) details += "  ·  可点击";
        if (!node.Enabled) details += "  ·  已禁用";
        if (selector is null)
        {
            if (UsesSelector(Action)) ValueBox.Text = string.Empty;
            NodeDetails.Text = details + (UiTestBounds.Parse(node.Bounds) is null
                ? "  ·  此节点没有有效的屏幕区域。"
                : "  ·  此节点缺少可唯一匹配的文本、资源 ID 或描述。");
            return;
        }
        NodeDetails.Text = details;
        if (!UsesSelector(Action)) ActionBox.SelectedIndex = 0;
        _pickedSelector = selector;
        ValueBox.Text = selector;
    }

    private void Action_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ValueBox is null || ScrollRetry is null) return;
        var selector = UsesSelector(Action);
        // Keep the selected node when switching between tap and assertion.
        if (!selector || e.RemovedItems.FirstOrDefault() is not ComboBoxItem { Tag: "Tap" or "AssertVisible" })
            ValueBox.Text = string.Empty;
        ValueBox.Header = Action switch
        {
            UiTestAction.Launch => "应用包名",
            UiTestAction.InputText => "要输入的文本",
            _ => "目标控件"
        };
        ValueBox.PlaceholderText = Action switch
        {
            UiTestAction.Launch => "例如 com.android.settings",
            UiTestAction.InputText => "可打印的 ASCII 文本",
            _ => "选择控件树节点，或填写精确文本、资源 ID 或描述"
        };
        UpdateAvailability();
    }

    private void Value_Changed(object sender, TextChangedEventArgs e)
    {
        if (((TextBox)sender).Text != _pickedSelector) _pickedSelector = null;
        UpdateAvailability();
    }

    private UiTestStep CreateDraft() =>
        UiTestStep.CreateDraft(Action, ValueBox.Text, _pickedSelector, ScrollRetry.IsChecked == true);

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var step = CreateDraft();
        if (step.ValueError is not null) return;
        _steps.Add(step);
        RefreshPlan(_steps.Count - 1);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var index = PlanList.SelectedIndex;
        if (index < 0) return;
        _steps.RemoveAt(index);
        RefreshPlan(Math.Min(index, _steps.Count - 1));
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveStep(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveStep(1);

    private void MoveStep(int offset)
    {
        var index = PlanList.SelectedIndex;
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _steps.Count) return;
        (_steps[index], _steps[target]) = (_steps[target], _steps[index]);
        RefreshPlan(target);
    }

    private void RefreshPlan(int selected)
    {
        PlanList.ItemsSource = _steps.Select((step, index) =>
            $"{index + 1}. {step.ActionLabel}  {step.Value}{(step.ScrollIfMissing ? "（滚动重试）" : string.Empty)}".TrimEnd()).ToArray();
        PlanList.SelectedIndex = selected;
        if (selected >= 0) PlanList.ScrollIntoView(PlanList.SelectedItem);
        UpdateAvailability();
    }

    private void Plan_Changed(object sender, SelectionChangedEventArgs e) => UpdateAvailability();

    private void UpdatePlanStatus()
    {
        PlanStatus.Text = _model?.UiTestStatus is { Length: > 0 } status
            ? status : _steps.Count == 0 ? "等待添加步骤" : $"共 {_steps.Count} 步";
    }

    private void UpdateAvailability()
    {
        if (CancelButton is null) return;
        var running = _model?.IsUiTestRunning == true;
        var ready = _model?.CanUseSelectedDevice == true && !running;
        var index = PlanList.SelectedIndex;
        InspectButton.IsEnabled = ready;
        Editor.IsEnabled = !running;
        NodeList.IsEnabled = !running && _filteredNodes.Count > 0;
        var showSelector = UsesSelector(Action) && (ReferenceEquals(ActionBox.SelectedItem, ManualTap) || ReferenceEquals(ActionBox.SelectedItem, ManualAssert) || _filteredNodes.Count > 0 || ValueBox.Text.Length > 0);
        ValueBox.Visibility = showSelector || Action is UiTestAction.Launch or UiTestAction.InputText
            ? Visibility.Visible : Visibility.Collapsed;
        ScrollRetry.Visibility = showSelector ? Visibility.Visible : Visibility.Collapsed;
        var error = CreateDraft().ValueError;
        AddButton.IsEnabled = error is null;
        StepCount.Text = _steps.Count.ToString();
        StepHint.Text = error is null ? "点击“添加步骤”加入当前操作"
            : UsesSelector(Action) && !showSelector ? "选择控件后，在此添加操作" : "填写操作信息后即可添加步骤";
        UpdatePlanStatus();
        ValueErrorText.Text = error ?? string.Empty;
        ValueErrorText.Visibility = error is not null && ValueBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Remove.IsEnabled = index >= 0;
        MoveUp.IsEnabled = index > 0;
        MoveDown.IsEnabled = index >= 0 && index < _steps.Count - 1;
        RunButton.IsEnabled = ready && _steps.Count > 0 && !_choosingFolder;
        CancelButton.IsEnabled = running;
        CancelButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        RunButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        EmptySteps.Visibility = _steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ResultOptions.Visibility = OutputFolder.Text.Length > 0 && _steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var hasInput = ValueBox.Visibility == Visibility.Visible;
        Grid.SetRow(EmptySteps, hasInput ? 2 : 0);
        Grid.SetRowSpan(EmptySteps, hasInput ? 1 : 3);
        PlanList.Visibility = StepActions.Visibility = _steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _choosingFolder;
    private async void ChooseFolder_Click(object sender, RoutedEventArgs e) => await ChooseFolderAsync();

    private async Task ChooseFolderAsync()
    {
        if (_choosingFolder || Microsoft.UI.Xaml.Application.Current is not App { MainWindow: not null } app) return;
        _choosingFolder = true;
        UpdateAvailability();
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(app.MainWindow));
            var folder = await picker.PickSingleFolderAsync();
            if (!IsLoaded || folder is null) return;
            OutputFolder.Text = folder.Path;
            PanelError.Visibility = Visibility.Collapsed;
            UpdateAvailability();
        }
        catch (Exception exception)
        {
            PanelError.Text = $"无法选择结果目录：{exception.Message}";
            PanelError.Visibility = Visibility.Visible;
        }
        finally
        {
            _choosingFolder = false;
            UpdateAvailability();
        }
    }

    private async void Inspect_Click(object sender, RoutedEventArgs e)
    {
        if (_model is { CanUseSelectedDevice: true } model) await model.InspectUiTestAsync();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_model is not { CanUseSelectedDevice: true } model || !RunButton.IsEnabled) return;
        var serial = model.SelectedDeviceSerial;
        if (OutputFolder.Text.Length == 0) await ChooseFolderAsync();
        if (!IsLoaded || !ReferenceEquals(model, _model) || serial != model.SelectedDeviceSerial ||
            !RunButton.IsEnabled || OutputFolder.Text.Length == 0) return;
        await model.RunUiTestAsync(_steps.ToArray(), OutputFolder.Text);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _model?.CancelUiTest();
}
