using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;

namespace Hotspot
{
    // Uploads a report snapshot to a Hotspot web viewer on demand.
    internal static class Share
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Hotspot", typeof(Share).Assembly.GetName().Version?.ToString(3) ?? "1.0.0"));
            return client;
        }

        public static string NormalizeEndpoint(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl))
                return null;

            string trimmed = baseUrl.Trim().TrimEnd('/');
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri uri))
                return null;

            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
                return null;

            return trimmed.EndsWith("/api/reports", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : trimmed + "/api/reports";
        }

        public static void UploadInBackground(string baseUrl, Action<string, bool> reply = null)
        {
            string endpoint = NormalizeEndpoint(baseUrl);
            if (endpoint == null)
            {
                Outbox.Post("Couldn't share report: share_url isn't a valid http/https URL.", false, reply);
                return;
            }

            Report.Snapshot snapshot = Report.Capture();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    List<string> threads = Threads.Sample(40);
                    string text = Report.Format(snapshot, threads);
                    (string url, string deleteUrl) = Upload(endpoint, text);
                    Outbox.Post("Report shared: " + url, reply: reply);
                    if (!string.IsNullOrEmpty(deleteUrl))
                        Outbox.Post("To take it down again, open this link and press Delete report (keep it to yourself): " + deleteUrl, reply: reply);
                }
                catch (Exception e)
                {
                    string detail = e.InnerException != null && !string.IsNullOrEmpty(e.InnerException.Message)
                        ? e.Message + " (" + e.InnerException.Message + ")"
                        : e.Message;
                    Outbox.Post("Couldn't share report: " + detail, false, reply);
                }
            });
        }

        internal static (string Url, string DeleteUrl) Upload(string endpoint, string text)
        {
            using (StringContent content = new StringContent(text, Encoding.UTF8, "text/plain"))
            using (HttpResponseMessage response = Http.PostAsync(endpoint, content).GetAwaiter().GetResult())
            {
                string body = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                if (!response.IsSuccessStatusCode)
                {
                    string error = ExtractJsonString(body, "error");
                    throw new InvalidOperationException(!string.IsNullOrEmpty(error)
                        ? $"server returned {(int)response.StatusCode}: {error}"
                        : $"server returned {(int)response.StatusCode}");
                }

                string url = ExtractJsonString(body, "url");
                if (string.IsNullOrEmpty(url))
                    throw new InvalidOperationException("server response didn't include a report URL");

                return (url, ExtractJsonString(body, "deleteUrl"));
            }
        }

        // Reads one top-level string field from a small JSON object without pulling in a JSON library.
        internal static string ExtractJsonString(string json, string key)
        {
            if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
                return null;

            string needle = "\"" + key + "\"";
            int index = 0;
            while ((index = json.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
            {
                int pos = index + needle.Length;
                while (pos < json.Length && char.IsWhiteSpace(json[pos]))
                    pos++;

                if (pos >= json.Length || json[pos] != ':')
                {
                    index += needle.Length;
                    continue;
                }

                pos++;
                while (pos < json.Length && char.IsWhiteSpace(json[pos]))
                    pos++;

                if (pos >= json.Length || json[pos] != '"')
                    return null;

                pos++;
                StringBuilder sb = new StringBuilder();
                while (pos < json.Length)
                {
                    char c = json[pos++];
                    if (c == '"')
                        return sb.ToString();

                    if (c == '\\' && pos < json.Length)
                    {
                        char esc = json[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            default: sb.Append(esc); break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }

                return null;
            }

            return null;
        }
    }
}
