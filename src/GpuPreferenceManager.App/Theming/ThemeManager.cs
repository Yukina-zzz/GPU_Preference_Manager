using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace GpuPreferenceManager.App.Theming;

/// <summary>
/// 统一协调 WPF-UI 主题、语义色彩令牌字典与 Win11 窗口暗色框架。
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private const string DarkTokensUri = "pack://application:,,,/GpuPreferenceManager;component/Themes/DarkTokens.xaml";
    private const string LightTokensUri = "pack://application:,,,/GpuPreferenceManager;component/Themes/LightTokens.xaml";

    private string _currentMode = "System";
    private bool _isWatchingSystem;
    private bool _disposed;

    public ApplicationTheme EffectiveTheme { get; private set; } = ApplicationTheme.Dark;

    public bool IsDarkTheme => EffectiveTheme == ApplicationTheme.Dark;

    public event EventHandler<ApplicationTheme>? ThemeChanged;

    public void ApplyMode(string? mode, Window? window = null)
    {
        _currentMode = NormalizeMode(mode);
        ApplicationTheme resolved = ResolveTheme(_currentMode);
        ApplyResolvedTheme(resolved, window);
        EnsureSystemWatcher();
    }

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ApplyWindowChrome(window, EffectiveTheme);
    }

    public static string NormalizeMode(string? mode) => mode?.Trim().ToUpperInvariant() switch
    {
        "DARK" => "Dark",
        "LIGHT" => "Light",
        _ => "System",
    };

    private static ApplicationTheme ResolveTheme(string mode) => mode.ToUpperInvariant() switch
    {
        "DARK" => ApplicationTheme.Dark,
        "LIGHT" => ApplicationTheme.Light,
        _ => ApplicationThemeManager.GetSystemTheme() switch
        {
            SystemTheme.Dark or SystemTheme.HCBlack or SystemTheme.HC1 or SystemTheme.HC2 => ApplicationTheme.Dark,
            _ => ApplicationTheme.Light,
        },
    };

    private void ApplyResolvedTheme(ApplicationTheme theme, Window? window)
    {
        EffectiveTheme = theme;
        ApplicationThemeManager.Apply(theme, WindowBackdropType.None, updateAccent: true);
        SwapTokenDictionary(theme);

        Window? targetWindow = window ?? Application.Current?.MainWindow;
        if (targetWindow is not null)
        {
            ApplyWindowChrome(targetWindow, theme);
        }

        ThemeChanged?.Invoke(this, theme);
    }

    private static void SwapTokenDictionary(ApplicationTheme theme)
    {
        if (Application.Current is null)
        {
            return;
        }

        Collection<ResourceDictionary> merged = Application.Current.Resources.MergedDictionaries;
        Uri targetUri = new(theme == ApplicationTheme.Dark ? DarkTokensUri : LightTokensUri, UriKind.Absolute);
        ResourceDictionary nextDictionary = new() { Source = targetUri };

        int existingIndex = -1;
        for (int index = 0; index < merged.Count; index++)
        {
            string? source = merged[index].Source?.OriginalString;
            if (source is not null
                && (source.Contains("DarkTokens.xaml", StringComparison.OrdinalIgnoreCase)
                    || source.Contains("LightTokens.xaml", StringComparison.OrdinalIgnoreCase)))
            {
                existingIndex = index;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            merged[existingIndex] = nextDictionary;
        }
        else
        {
            merged.Add(nextDictionary);
        }
    }

    private static void ApplyWindowChrome(Window window, ApplicationTheme theme)
    {
        if (theme == ApplicationTheme.Dark)
        {
            WindowBackgroundManager.ApplyDarkThemeToWindow(window);
        }
        else
        {
            WindowBackgroundManager.RemoveDarkThemeFromWindow(window);
        }
    }

    private void EnsureSystemWatcher()
    {
        if (_isWatchingSystem || _disposed)
        {
            return;
        }

        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        _isWatchingSystem = true;
    }

    private void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs eventArgs)
    {
        if (!string.Equals(_currentMode, "System", StringComparison.OrdinalIgnoreCase)
            || eventArgs.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed || !string.Equals(_currentMode, "System", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ApplicationTheme next = ResolveTheme(_currentMode);
            if (next != EffectiveTheme)
            {
                ApplyResolvedTheme(next, Application.Current.MainWindow);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_isWatchingSystem)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
            _isWatchingSystem = false;
        }
    }
}
