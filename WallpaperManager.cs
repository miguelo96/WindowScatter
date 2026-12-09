using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WindowScatter
{
    /// <summary>
    /// Fallback background when the desktop can't be captured: the wallpaper
    /// image, decoded at screen size and cached until the file changes. (The old
    /// version polled the registry every 2 seconds forever and re-decoded the
    /// full-resolution image on every open.)
    /// </summary>
    internal sealed class WallpaperManager
    {
        private readonly Image target;
        private string? cachedPath;
        private DateTime cachedStamp;
        private int cachedWidth;
        private BitmapSource? cached;

        public WallpaperManager(Image target)
        {
            this.target = target;
        }

        /// <summary>Fills the background for a monitor of the given size (DIPs / physical px).</summary>
        public void Apply(double widthDip, double heightDip, int pixelWidth)
        {
            var bitmap = Load(pixelWidth);
            if (bitmap == null)
            {
                target.Source = null;
                return;
            }

            // Uniform-to-fill, centered.
            double scale = Math.Max(widthDip / bitmap.PixelWidth, heightDip / bitmap.PixelHeight);
            double w = bitmap.PixelWidth * scale, h = bitmap.PixelHeight * scale;
            target.Stretch = Stretch.Fill;
            target.Width = w;
            target.Height = h;
            target.Source = bitmap;
            Canvas.SetLeft(target, (widthDip - w) / 2);
            Canvas.SetTop(target, (heightDip - h) / 2);
        }

        public void Clear() => target.Source = null;

        private BitmapSource? Load(int pixelWidth)
        {
            try
            {
                string? path = GetWallpaperPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    return null;

                DateTime stamp = File.GetLastWriteTimeUtc(path);
                if (cached != null && path == cachedPath && stamp == cachedStamp && pixelWidth <= cachedWidth)
                    return cached;

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bmp.DecodePixelWidth = Math.Max(1, pixelWidth);
                bmp.EndInit();
                bmp.Freeze();

                cached = bmp;
                cachedPath = path;
                cachedStamp = stamp;
                cachedWidth = pixelWidth;
                return bmp;
            }
            catch (Exception ex)
            {
                Log.Error("Loading wallpaper", ex);
                return null;
            }
        }

        private static string? GetWallpaperPath()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    if (key?.GetValue("WallPaper") is string path && !string.IsNullOrEmpty(path) && File.Exists(path))
                        return path;
                }

                string themes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes");
                string transcoded = Path.Combine(themes, "TranscodedWallpaper");
                if (File.Exists(transcoded))
                    return transcoded;

                string cachedFiles = Path.Combine(themes, "CachedFiles");
                if (Directory.Exists(cachedFiles))
                {
                    var files = Directory.GetFiles(cachedFiles);
                    if (files.Length > 0) return files[0];
                }
            }
            catch (Exception ex)
            {
                Log.Error("Finding the cached wallpaper", ex);
            }
            return null;
        }
    }
}
