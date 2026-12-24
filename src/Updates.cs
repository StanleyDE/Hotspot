using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;

namespace Hotspot
{
    // Asks GitHub in the background whether a newer stable release is out. It only tells, it never
    // downloads anything.
    internal static class Updates
    {
        // The web page's redirect names the newest stable tag without a body and, unlike the API, isn't
        // limited to 60 requests an hour per IP, which servers of one host share.
        private const string LatestUrl = "https://github.com/StanleyDE/Hotspot/releases/latest";
        private const string TagPath = "/releases/tag/";

        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        private static readonly Regex Pattern = new Regex(@"^v?(\d{1,6})\.(\d{1,6})\.(\d{1,6})(-[0-9A-Za-z.-]+)?(\+.*)?$");

        // Created on the background thread, the first HttpClient takes Mono a moment.
        private static readonly Lazy<HttpClient> Http = new Lazy<HttpClient>(CreateClient);
        private static readonly ConcurrentQueue<string> Finished = new ConcurrentQueue<string>();
        private static readonly HashSet<string> Told = new HashSet<string>();

        private static DateTime _lastCheck;
        private static volatile bool _upToDate;

        public static bool UpToDate => _upToDate;

        public static string Installed { get; } = Clean(typeof(Updates).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

        public static bool TryTakeMessage(out string message) => Finished.TryDequeue(out message);

        // Main thread only.
        public static void CheckIfDue()
        {
            if (_lastCheck != default && DateTime.UtcNow - _lastCheck < Interval)
                return;

            _lastCheck = DateTime.UtcNow;
            ThreadPool.QueueUserWorkItem(_ => Check(LatestUrl, Installed));
        }

        internal static void Check(string url, string installed)
        {
            string latest = null;
            try
            {
                latest = Latest(url);
            }
            catch (Exception)
            {
                // Plenty of servers can't reach GitHub, and that's nothing an admin has to act on.
            }

            _upToDate = latest != null && latest == installed;
            if (!IsNewer(latest, installed))
                return;

            lock (Told)
            {
                if (!Told.Add(latest))
                    return;
            }

            Finished.Enqueue($"Hotspot {latest} is out, you have {installed}: https://github.com/StanleyDE/Hotspot{TagPath}v{latest}");
        }

        internal static string Latest(string url)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Head, url))
            using (HttpResponseMessage response = Http.Value.SendAsync(request).GetAwaiter().GetResult())
                return FromLocation(response.Headers.Location?.OriginalString);
        }

        internal static string FromLocation(string location)
        {
            int at = location?.LastIndexOf(TagPath, StringComparison.Ordinal) ?? -1;
            return at < 0 ? null : Clean(location.Substring(at + TagPath.Length));
        }

        // "v1.5.0+3f2a" -> "1.5.0", null for anything that isn't a version.
        internal static string Clean(string text)
        {
            Match match = Pattern.Match(text ?? string.Empty);
            return match.Success ? $"{Number(match, 1)}.{Number(match, 2)}.{Number(match, 3)}{match.Groups[4].Value}" : null;
        }

        internal static bool IsNewer(string latest, string installed)
        {
            Match a = Pattern.Match(latest ?? string.Empty);
            Match b = Pattern.Match(installed ?? string.Empty);
            if (!a.Success || !b.Success || a.Groups[4].Success)
                return false;

            for (int i = 1; i <= 3; i++)
            {
                if (Number(a, i) != Number(b, i))
                    return Number(a, i) > Number(b, i);
            }

            // Same numbers: the finished release is newer than its own beta.
            return b.Groups[4].Success;
        }

        private static int Number(Match match, int group) => int.Parse(match.Groups[group].Value);

        private static HttpClient CreateClient()
        {
            HttpClient client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Hotspot");
            return client;
        }
    }
}
