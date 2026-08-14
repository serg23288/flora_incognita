using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Configuration;

namespace Menu_14
{
    public class WebSearcher
    {
        private readonly HttpClient _http = new HttpClient();
        public string? LastLogPath { get; private set; }
        public string? LastReason { get; private set; }

        public async Task<List<string>> SearchTopLinksAsync(string query, int maxLinks = 3)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<string>();

            // Use DuckDuckGo HTML interface as free option
            try
            {
                string url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query + " article")}";
                _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/115.0.0.0 Safari/537.36");
                _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");

                string html;
                System.Net.Http.HttpResponseMessage resp = null;
                try
                {
                    // First try GET
                    resp = await _http.GetAsync(url);
                    html = await resp.Content.ReadAsStringAsync();
                }
                catch
                {
                    // fallback to POST (some DuckDuckGo frontends expect form POST)
                    var postUrl = "https://html.duckduckgo.com/html/";
                    var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", query + " article") });
                    var req = new HttpRequestMessage(HttpMethod.Post, postUrl)
                    {
                        Content = content
                    };
                    req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/115.0.0.0 Safari/537.36");
                    req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
                    req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                    resp = await _http.SendAsync(req);
                    html = await resp.Content.ReadAsStringAsync();
                }

                var statusCode = resp?.StatusCode;

                // Find links in HTML
                var matches = Regex.Matches(html, "<a[^>]+href\\s*=\\s*[\"'](?<href>[^\"'#>]+)[\"']", RegexOptions.IgnoreCase);
                var urls = new List<string>();
                foreach (Match m in matches)
                {
                    var href = m.Groups["href"].Value;

                    // Direct links
                    if (href.StartsWith("http://") || href.StartsWith("https://"))
                    {
                        // Ignore internal duckduckgo links
                        if (href.Contains("duckduckgo.com") && !href.Contains("/l/")) continue;
                        urls.Add(href);
                        continue;
                    }

                    // DuckDuckGo uses redirect links like /l/?kh=-1&uddg=https%3A%2F%2Fexample.com%2F...
                    // Extract uddg parameter and decode
                    try
                    {
                        string lower = href.ToLowerInvariant();
                        int idx = lower.IndexOf("uddg=");
                        if (idx >= 0)
                        {
                            string part = href.Substring(idx + 5);
                            int amp = part.IndexOf('&');
                            if (amp >= 0) part = part.Substring(0, amp);
                            string decoded = Uri.UnescapeDataString(part);
                            if (decoded.StartsWith("http://") || decoded.StartsWith("https://"))
                            {
                                urls.Add(decoded);
                            }
                        }
                    }
                    catch
                    {
                        // ignore parsing errors
                    }
                }

                // Filter and prioritize likely article links
                var filtered = urls
                    .Where(u => u.IndexOf("article", StringComparison.OrdinalIgnoreCase) >= 0
                             || u.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                             || u.IndexOf("journal", StringComparison.OrdinalIgnoreCase) >= 0
                             || u.IndexOf("flora", StringComparison.OrdinalIgnoreCase) >= 0
                             || u.IndexOf("botany", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Distinct()
                    .ToList();

                var finalCandidates = (filtered.Count >= maxLinks ? filtered : urls.Distinct().ToList())
                    .Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
                var result = finalCandidates.Take(maxLinks).ToList();

                // Log diagnostic information
                try
                {
                    string safeName = string.Concat(query.Split(Path.GetInvalidFileNameChars()));
                    string folder = ConfigurationManager.AppSettings["LinksOutputFolder"] ?? AppDomain.CurrentDomain.BaseDirectory;
                    Directory.CreateDirectory(folder);
                    string filePath = Path.Combine(folder, $"searchlog_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                    var sb = new StringBuilder();
                    sb.AppendLine($"Search query: {query}");
                    sb.AppendLine($"Request URL: {url}");
                    sb.AppendLine($"Raw HTML length: {html?.Length ?? 0}");
                    sb.AppendLine($"Response status: {statusCode}");
                    sb.AppendLine();
                    sb.AppendLine("--- HTML snippet (first 50000 chars) ---");
                    if (!string.IsNullOrEmpty(html))
                        sb.AppendLine(html.Length > 50000 ? html.Substring(0, 50000) : html);
                    sb.AppendLine();
                    sb.AppendLine("--- Extracted URLs ---");
                    foreach (var u in urls)
                        sb.AppendLine(u);
                    sb.AppendLine();
                    sb.AppendLine("--- Filtered URLs (candidates) ---");
                    foreach (var u in filtered)
                        sb.AppendLine(u);
                    sb.AppendLine();
                    sb.AppendLine("--- Final result ---");
                    foreach (var u in result)
                        sb.AppendLine(u);

                    File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
                    LastLogPath = filePath;

                    if (result.Count == 0)
                    {
                        if (string.IsNullOrWhiteSpace(html))
                        {
                            LastReason = "Нет ответа от DuckDuckGo (пустой HTML) — возможные причины: отсутствие соединения, блокировка или недоступность сервиса.";
                        }
                        else if (urls.Count == 0)
                        {
                            LastReason = "В HTML-ответе не найдено явных гиперссылок — возможно, изменилась разметка DuckDuckGo или сайт блокирует роботов.";
                        }
                        else if (filtered.Count == 0)
                        {
                            LastReason = "Найдены ссылки, но ни одна не соответствует применённым фильтрам (article, .pdf, journal, flora, botany). Попробуйте расширить фильтр.";
                        }
                        else
                        {
                            LastReason = "Ссылки найдены, но после удаления дубликатов и ограничений ни одна не оставлена.";
                        }
                    }
                    else
                    {
                        LastReason = null;
                    }
                }
                catch
                {
                    // ignore logging errors
                }

                return result;
            }
            catch
            {
                LastLogPath = null;
                LastReason = "Ошибка выполнения запроса (исключение при обращении в интернет).";
                return new List<string>();
            }
        }

        public void SaveLinksToFile(string name, List<string> links)
        {
            try
            {
                string safeName = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
                string folder = ConfigurationManager.AppSettings["LinksOutputFolder"] ?? AppDomain.CurrentDomain.BaseDirectory;
                Directory.CreateDirectory(folder);
                string filePath = Path.Combine(folder, $"links_{safeName}_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
                File.WriteAllLines(filePath, links, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Ошибка при сохранении файла ссылок: {ex.Message}");
            }
        }
    }
}
