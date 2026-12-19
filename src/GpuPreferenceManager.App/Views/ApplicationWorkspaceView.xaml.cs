using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using GpuPreferenceManager.App.ViewModels;
using GpuPreferenceManager.Core.Applications;

namespace GpuPreferenceManager.App.Views;

public partial class ApplicationWorkspaceView : UserControl
{
    public ApplicationWorkspaceView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnPreferenceMenuClick(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnApplicationGridLoadingRow(object sender, DataGridRowEventArgs eventArgs)
    {
        eventArgs.Row.ContextMenu ??= new ContextMenu();
        eventArgs.Row.ContextMenu.Opened -= OnApplicationRowContextMenuOpened;
        eventArgs.Row.ContextMenu.Opened += OnApplicationRowContextMenuOpened;
        eventArgs.Row.ContextMenu.Closed -= OnApplicationRowContextMenuClosed;
        eventArgs.Row.ContextMenu.Closed += OnApplicationRowContextMenuClosed;
        eventArgs.Row.PreviewMouseRightButtonDown -= OnApplicationRowRightClick;
        eventArgs.Row.PreviewMouseRightButtonDown += OnApplicationRowRightClick;
    }

    private void OnApplicationRowRightClick(object sender, MouseButtonEventArgs eventArgs)
    {
        if (sender is DataGridRow { DataContext: ApplicationRowViewModel row } gridRow && ViewModel is { } vm)
        {
            gridRow.IsSelected = true;
            vm.SelectedItem = row;
        }
    }

    private void OnApplicationRowContextMenuOpened(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is not ContextMenu { PlacementTarget: DataGridRow { DataContext: ApplicationRowViewModel row } } menu
            || ViewModel is not { } vm)
        {
            return;
        }

        vm.SetRowContextMenuOpen(true);
        menu.Items.Clear();
        MenuItem preference = new() { Header = "设置 GPU 偏好" };
        if (row.PreferenceTargets.Count <= 1)
        {
            string target = row.PreferenceTargets.Count == 1
                ? row.PreferenceTargets[0].ExecutablePath
                : row.ExecutablePath;
            AddPreferenceActions(preference, vm, row, target);
        }
        else
        {
            foreach (PreferenceTargetViewModel target in row.PreferenceTargets)
            {
                MenuItem targetMenu = new()
                {
                    Header = target.Label,
                    ToolTip = target.ExecutablePath,
                };
                AddPreferenceActions(targetMenu, vm, row, target.ExecutablePath);
                preference.Items.Add(targetMenu);
            }
        }

        menu.Items.Add(preference);
        menu.Items.Add(new Separator());
        bool ignored = row.Category == ApplicationCategory.Ignored;
        menu.Items.Add(new MenuItem
        {
            Header = ignored ? "取消忽略" : "忽略此应用",
            ToolTip = "忽略仅影响本工具中的列表分类，不修改 Windows GPU 偏好。",
            Command = vm.SetSingleIgnoredCommand,
            CommandParameter = new SingleIgnoreRequest(row, !ignored),
        });

        if (row.HasReadablePath)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = "打开文件所在位置",
                Command = vm.OpenContainingFolderCommand,
                CommandParameter = row.EffectivePreferencePath,
            });
            menu.Items.Add(new MenuItem
            {
                Header = "复制可执行文件路径",
                Command = vm.CopyTextCommand,
                CommandParameter = row.EffectivePreferencePath,
            });
        }
    }

    private void OnApplicationRowContextMenuClosed(object sender, RoutedEventArgs eventArgs) =>
        ViewModel?.SetRowContextMenuOpen(false);

    private static void AddPreferenceActions(ItemsControl parent, MainViewModel vm, ApplicationRowViewModel row, string executablePath)
    {
        AddPreferenceAction(parent, vm, row, executablePath, "指定高性能独显", SinglePreferenceAction.SpecificHighPerformance,
            "需要一张身份唯一且可分配的高性能 GPU。");
        AddPreferenceAction(parent, vm, row, executablePath, "指定节能核显", SinglePreferenceAction.SpecificPowerSaving,
            "需要一张身份唯一且可分配的节能 GPU。");
        parent.Items.Add(new Separator());
        AddPreferenceAction(parent, vm, row, executablePath, "通用高性能", SinglePreferenceAction.GenericHighPerformance);
        AddPreferenceAction(parent, vm, row, executablePath, "通用节能", SinglePreferenceAction.GenericPowerSaving);
        parent.Items.Add(new Separator());
        AddPreferenceAction(parent, vm, row, executablePath, "清除偏好（Windows 决定）", SinglePreferenceAction.WindowsDecides);
    }

    private static void AddPreferenceAction(
        ItemsControl parent,
        MainViewModel vm,
        ApplicationRowViewModel row,
        string executablePath,
        string header,
        SinglePreferenceAction action,
        string? toolTip = null)
    {
        MenuItem item = new()
        {
            Header = header,
            ToolTip = executablePath.StartsWith("<pid:", StringComparison.Ordinal)
                ? "Windows 未提供完整 EXE 路径，不能安全写入偏好。"
                : toolTip ?? executablePath,
            Command = vm.ApplySinglePreferenceCommand,
            CommandParameter = new SinglePreferenceRequest(row, executablePath, action),
        };
        ToolTipService.SetShowOnDisabled(item, true);
        parent.Items.Add(item);
    }

    private void OnApplicationGridSizeChanged(object sender, SizeChangedEventArgs eventArgs)
    {
        if (!eventArgs.WidthChanged || sender is not DataGrid { Columns.Count: 6 } grid || grid.ActualWidth < 1)
        {
            return;
        }

        const double selectionWidth = 44;
        double usableWidth = Math.Max(560, grid.ActualWidth - SystemParameters.VerticalScrollBarWidth - selectionWidth - 6);
        double[] minimumWidths = [160, 150, 114, 108, 138];
        double minimumTotal = minimumWidths.Sum();
        double[] weights = [0.30, 0.28, 0.13, 0.13, 0.16];

        grid.Columns[0].Width = new DataGridLength(selectionWidth, DataGridLengthUnitType.Pixel);
        if (usableWidth <= minimumTotal)
        {
            double scale = usableWidth / minimumTotal;
            for (int index = 0; index < minimumWidths.Length; index++)
            {
                grid.Columns[index + 1].Width = new DataGridLength(
                    minimumWidths[index] * scale,
                    DataGridLengthUnitType.Pixel);
            }

            return;
        }

        double extraWidth = usableWidth - minimumTotal;
        for (int index = 0; index < minimumWidths.Length; index++)
        {
            grid.Columns[index + 1].Width = new DataGridLength(
                minimumWidths[index] + extraWidth * weights[index],
                DataGridLengthUnitType.Pixel);
        }
    }
}
