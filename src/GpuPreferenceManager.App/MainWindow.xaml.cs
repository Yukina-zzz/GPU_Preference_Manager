using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using GpuPreferenceManager.App.Theming;
using GpuPreferenceManager.App.ViewModels;
using Wpf.Ui.Controls;

namespace GpuPreferenceManager.App;

public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _viewModel;
    private readonly ThemeManager? _themeManager;
    private bool _shutdownCompleted;

    public MainWindow(MainViewModel viewModel, ThemeManager? themeManager = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _themeManager = themeManager;
        DataContext = viewModel;
        Width = viewModel.Settings.WindowWidth;
        Height = viewModel.Settings.WindowHeight;
        if (viewModel.Settings.WindowLeft is double left && viewModel.Settings.WindowTop is double top)
        {
            Left = left;
            Top = top;
        }

        SourceInitialized += (_, _) => _themeManager?.AttachWindow(this);
        Loaded += (_, _) => _viewModel.Start();
        Closing += OnClosing;
    }

    private void OnBrandHeaderMouseDown(object sender, MouseButtonEventArgs eventArgs)
    {
        if (eventArgs.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (eventArgs.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            return;
        }

        DragMove();
    }

    private async void OnClosing(object? sender, CancelEventArgs eventArgs)
    {
        if (_shutdownCompleted)
        {
            return;
        }

        eventArgs.Cancel = true;
        await _viewModel.SaveWindowSettingsAsync(Width, Height, Left, Top);
        await _viewModel.DisposeAsync();
        _shutdownCompleted = true;
        Close();
    }
}
