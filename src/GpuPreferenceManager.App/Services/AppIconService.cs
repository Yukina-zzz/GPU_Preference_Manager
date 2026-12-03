using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GpuPreferenceManager.Windows.Storage;

namespace GpuPreferenceManager.App.Services;

/// <summary>
/// 通过 HICON 无损提取 32-bit Bgra32 真彩透明图标并缓存为无损 PNG，避免 System.Drawing.Icon.Save() 导致的色深降级与 Alpha 损坏。
/// </summary>
public sealed class AppIconService
{
    private readonly string _cacheDirectory;
    private readonly ConcurrentDictionary<string, Lazy<Task<ImageSource?>>> _memoryCache = new(StringComparer.OrdinalIgnoreCase);

    public AppIconService(ApplicationDataPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _cacheDirectory = Path.Combine(paths.Root, "IconCachePng");
    }

    public bool TryGetCached(string executablePath, out ImageSource? icon)
    {
        if (_memoryCache.TryGetValue(executablePath, out Lazy<Task<ImageSource?>>? entry)
            && entry.IsValueCreated
            && entry.Value.IsCompletedSuccessfully)
        {
            icon = entry.Value.Result;
            return true;
        }

        icon = null;
        return false;
    }

    public Task<ImageSource?> GetIconAsync(string executablePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(executablePath)
            || executablePath.StartsWith("<pid:", StringComparison.Ordinal))
        {
            return Task.FromResult<ImageSource?>(null);
        }

        Lazy<Task<ImageSource?>> lazy = _memoryCache.GetOrAdd(
            executablePath,
            path => new Lazy<Task<ImageSource?>>(() => LoadIconCoreAsync(path, cancellationToken)));
        return lazy.Value;
    }

    private async Task<ImageSource?> LoadIconCoreAsync(string executablePath, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(() => ExtractOrLoadPng(executablePath), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private ImageSource? ExtractOrLoadPng(string executablePath)
    {
        if (!File.Exists(executablePath))
        {
            return null;
        }

        DateTime lastWriteUtc = File.GetLastWriteTimeUtc(executablePath);
        byte[] identity = SHA256.HashData(Encoding.UTF8.GetBytes($"v2|{executablePath.ToUpperInvariant()}|{lastWriteUtc.Ticks}"));
        string cachePath = Path.Combine(_cacheDirectory, $"{Convert.ToHexString(identity)}.png");

        if (File.Exists(cachePath))
        {
            return LoadFrozenPng(cachePath);
        }

        using Icon? icon = Icon.ExtractAssociatedIcon(executablePath);
        if (icon is null)
        {
            return null;
        }

        BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();

        SavePngBestEffort(source, cachePath);
        return source;
    }

    private static BitmapImage LoadFrozenPng(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        using MemoryStream stream = new(bytes);
        BitmapImage bitmap = new();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private void SavePngBestEffort(BitmapSource source, string cachePath)
    {
        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            string temporaryPath = $"{cachePath}.{Guid.NewGuid():N}.tmp";
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (FileStream stream = File.Create(temporaryPath))
            {
                encoder.Save(stream);
            }

            File.Move(temporaryPath, cachePath, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
