using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace WindowScatter
{
    /// <summary>
    /// Once a day (first time a minute after startup) asks GitHub for the latest
    /// release and reports it if it's newer than this build. Only the public
    /// releases API is contacted, with a plain "WindowScatter/x.y.z" user agent;
    /// nothing about the user is sent.
    /// </summary>
    internal sealed class UpdateChecker
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/miguelo96/WindowScatter/releases/latest";

        private readonly DispatcherTimer timer;
        private readonly Func<bool> enabled;
        private readonly Action<string, string> onUpdateAvailable;
        private string? reported;

        // Before the client: static initializers run in order, and the user agent needs the version.
        public static Version CurrentVersion { get; } = typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0);
        private static readonly HttpClient http = CreateClient();

        /// <param name="onUpdateAvailable">Called on the UI thread with (version tag, release page URL), once per version.</param>
        public UpdateChecker(Func<bool> enabled, Action<string, string> onUpdateAvailable)
        {
            this.enabled = enabled;
            this.onUpdateAvailable = onUpdateAvailable;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            timer.Tick += async (_, _) =>
            {
                timer.Interval = TimeSpan.FromHours(24);
                try { await CheckAsync(); }
                catch (Exception ex) { Log.Error("Update check", ex); } // never let a timer tick crash the app
            };
        }

        public void Start() => timer.Start();

        public void Stop() => timer.Stop();

        private async Task CheckAsync()
        {
            if (!enabled()) return;
            try
            {
                using var doc = JsonDocument.Parse(await http.GetStringAsync(LatestReleaseApi));
                var root = doc.RootElement;
                string tag = root.GetProperty("tag_name").GetString() ?? "";
                string url = root.GetProperty("html_url").GetString() ?? "";
                if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return;
                if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return;

                if (tag != reported && IsNewer(tag, CurrentVersion) && url.StartsWith("https://github.com/", StringComparison.Ordinal))
                {
                    reported = tag;
                    Log.Info($"Update available: {tag}");
                    onUpdateAvailable(tag, url);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
            {
                // Offline, rate limited or an unexpected answer: try again tomorrow.
                Log.Info($"Update check failed: {ex.Message}");
            }
        }

        /// <summary>True if a release tag like "v3.2" or "3.1.2" is a later version than <paramref name="current"/>.</summary>
        internal static bool IsNewer(string tag, Version current)
        {
            string text = tag.Trim().TrimStart('v', 'V');
            int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) text = text[..cut];
            if (!Version.TryParse(text.Contains('.') ? text : text + ".0", out var latest)) return false;
            return Normalize(latest) > Normalize(current);
        }

        private static Version Normalize(Version v) =>
            new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"WindowScatter/{CurrentVersion.ToString(3)}");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            return client;
        }
    }
}
