using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using BlueStar.Core.Helpers;

namespace BlueStar.App.Helpers;

/// <summary>
/// Extracts and caches PNG icons from game executables for display in platform import lists and instance cards.
/// </summary>
public static class ExeIconExtractor
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string szFileName, int nIconIndex, int cxIcon, int cyIcon,
        IntPtr[] phicon, uint[] piconid, uint nIcons, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static string CacheDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BlueStar", "cache", "platform_icons");

    /// <summary>
    /// Resolves a local icon PNG path for the given executable or install directory, extracting and caching it if needed.
    /// </summary>
    public static string? TryExtractCachedIconPng(string? exePath, string? installDir = null, string? gameName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                if (!string.IsNullOrWhiteSpace(installDir) && Directory.Exists(installDir))
                {
                    var candidates = ShortcutHelper.FindGameExecutables(installDir, gameName);
                    exePath = candidates.Count > 0 ? candidates[0] : null;
                }
            }

            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return null;

            var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(exePath.ToLowerInvariant()));
            var key = Convert.ToHexString(hashBytes[..12]).ToLowerInvariant();
            Directory.CreateDirectory(CacheDir);
            var cachedPng = Path.Combine(CacheDir, $"{key}.png");
            if (File.Exists(cachedPng))
                return cachedPng;

            var hIcons = new IntPtr[1];
            var iconIds = new uint[1];
            uint count = PrivateExtractIcons(exePath, 0, 256, 256, hIcons, iconIds, 1, 0);
            if (count == 0 || hIcons[0] == IntPtr.Zero)
            {
                count = PrivateExtractIcons(exePath, 0, 48, 48, hIcons, iconIds, 1, 0);
            }

            if (count == 0 || hIcons[0] == IntPtr.Zero)
                return null;

            try
            {
                var bs = Imaging.CreateBitmapSourceFromHIcon(
                    hIcons[0],
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                if (bs.CanFreeze) bs.Freeze();

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bs));
                using var fs = File.Create(cachedPng);
                encoder.Save(fs);
                return cachedPng;
            }
            finally
            {
                DestroyIcon(hIcons[0]);
            }
        }
        catch
        {
            return null;
        }
    }
}
