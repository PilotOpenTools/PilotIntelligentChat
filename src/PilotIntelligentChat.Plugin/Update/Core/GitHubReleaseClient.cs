// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace PilotIntelligentChat.Update
{
    /// <summary>Ответ о последнем релизе: из сети, из сохранённого ответа или со страницы GitHub.</summary>
    internal sealed class ReleaseCheck
    {
        /// <summary>null - релиза нет или ничего не известно (см. <see cref="Error"/>).</summary>
        public ReleaseInfo Release { get; set; }

        public DateTime FetchedUtc { get; set; }

        /// <summary>Ответ взят из сохранённого (свежего, либо GitHub недоступен).</summary>
        public bool FromCache { get; set; }

        /// <summary>Лимит API исчерпан: прочитаны только тег и имя файла, контрольной суммы нет.</summary>
        public bool FromWebPage { get; set; }

        /// <summary>Почему не удалось спросить GitHub; при этом <see cref="Release"/> может быть из сохранённого ответа.</summary>
        public string Error { get; set; }
    }

    /// <summary>
    /// Последний релиз PilotIntelligentChat на GitHub без токена. Анонимный лимит API - 60 запросов в час на адрес, а в офисе
    /// за одним адресом сидят десятки клиентов Pilot, поэтому: ответ хранится 12 часов, дальше спрашивается с
    /// <c>If-None-Match</c> (ответ 304 лимит не тратит), а когда лимит всё же исчерпан, читается страница релиза
    /// (у неё лимита API нет) - так видно, что версия вышла, но поставить её без контрольной суммы нельзя.
    /// </summary>
    internal sealed class GitHubReleaseClient
    {
        public static readonly TimeSpan FreshFor = TimeSpan.FromHours(12);
        public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

        private readonly HttpClient _http;
        private readonly string _cachePath;
        private readonly string _repo;
        private readonly string _assetName;
        private readonly Uri _api;
        private readonly Uri _web;
        private readonly Func<DateTime> _utcNow;

        public GitHubReleaseClient(HttpClient http, string cachePath, string repo, string assetName,
            Uri api = null, Uri web = null, Func<DateTime> utcNow = null)
        {
            _http = http;
            _cachePath = cachePath;
            _repo = repo;
            _assetName = assetName;
            _api = api ?? new Uri("https://api.github.com/");
            _web = web ?? new Uri("https://github.com/");
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        private sealed class CacheEntry
        {
            public string ETag;
            public DateTime FetchedUtc;
            public string Json;
        }

        /// <param name="force">Спросить GitHub, даже если сохранённый ответ свежий.</param>
        /// <param name="allowNetwork">false - только сохранённый ответ (после неудачи не стучимся при каждом запуске).</param>
        public async Task<ReleaseCheck> GetLatestAsync(bool force, CancellationToken ct, bool allowNetwork = true)
        {
            var cache = ReadCache();
            var cached = TryParse(cache);
            if (!force && cached != null && _utcNow() - cache.FetchedUtc < FreshFor)
                return new ReleaseCheck { Release = cached, FetchedUtc = cache.FetchedUtc, FromCache = true };
            if (!allowNetwork)
                return new ReleaseCheck
                {
                    Release = cached,
                    FetchedUtc = cached != null ? cache.FetchedUtc : default(DateTime),
                    FromCache = cached != null,
                    Error = "проверка отложена после неудачной попытки",
                };

            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    timeout.CancelAfter(RequestTimeout);
                    return await AskApiAsync(cache, cached, timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                (ex is HttpRequestException || ex is OperationCanceledException || ex is InvalidDataException || ex is IOException))
            {
                var error = ex is OperationCanceledException ? "GitHub не ответил за " + (int)RequestTimeout.TotalSeconds + " с" : ex.Message;
                return new ReleaseCheck
                {
                    Release = cached,
                    FetchedUtc = cached != null ? cache.FetchedUtc : default(DateTime),
                    FromCache = cached != null,
                    Error = error,
                };
            }
        }

        private async Task<ReleaseCheck> AskApiAsync(CacheEntry cache, ReleaseInfo cached, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api, $"repos/{_repo}/releases/latest")))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
                if (cached != null && !string.IsNullOrEmpty(cache.ETag))
                    request.Headers.TryAddWithoutValidation("If-None-Match", cache.ETag);

                using (var response = await _http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    if (response.StatusCode == HttpStatusCode.NotModified && cached != null)
                    {
                        var touched = new CacheEntry { ETag = cache.ETag, FetchedUtc = _utcNow(), Json = cache.Json };
                        WriteCache(touched);
                        return new ReleaseCheck { Release = cached, FetchedUtc = touched.FetchedUtc, FromCache = true };
                    }

                    if (response.StatusCode == HttpStatusCode.NotFound)
                        return new ReleaseCheck { FetchedUtc = _utcNow(), Error = "в репозитории нет опубликованных релизов" };

                    if (IsRateLimited(response))
                        return await FromWebPageAsync(ct).ConfigureAwait(false);

                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"GitHub ответил {(int)response.StatusCode} {response.ReasonPhrase}");

                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var release = ReleaseParser.Parse(json, _repo, _assetName);
                    var entry = new CacheEntry
                    {
                        ETag = response.Headers.ETag?.ToString(),
                        FetchedUtc = _utcNow(),
                        Json = json,
                    };
                    WriteCache(entry);
                    return new ReleaseCheck { Release = release, FetchedUtc = entry.FetchedUtc };
                }
            }
        }

        private static bool IsRateLimited(HttpResponseMessage response)
        {
            if (response.StatusCode != HttpStatusCode.Forbidden && (int)response.StatusCode != 429)
                return false;
            if (response.Headers.TryGetValues("X-RateLimit-Remaining", out var left))
                foreach (var value in left)
                    if (value == "0")
                        return true;
            return (int)response.StatusCode == 429 || response.Headers.RetryAfter != null;
        }

        /// <summary>
        /// Без API: github.com/…/releases/latest перенаправляет на страницу тега, а файлы релиза - во фрагменте
        /// expanded_assets. Размера и контрольной суммы здесь нет.
        /// </summary>
        private async Task<ReleaseCheck> FromWebPageAsync(CancellationToken ct)
        {
            using (var latest = await GetPageAsync(new Uri(_web, $"{_repo}/releases/latest"), ct).ConfigureAwait(false))
            {
                var final = latest.RequestMessage?.RequestUri;
                var marker = $"/{_repo}/releases/tag/";
                if (!latest.IsSuccessStatusCode || final == null ||
                    !final.AbsolutePath.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                    throw new HttpRequestException("лимит запросов к GitHub исчерпан, а страница последнего релиза не открылась");

                var tag = Uri.UnescapeDataString(final.AbsolutePath.Substring(marker.Length)).Trim('/');
                if (!ModuleVersion.TryParse(tag, out var version))
                    throw new InvalidDataException($"Тег {tag} не версия.");

                string html;
                using (var assets = await GetPageAsync(new Uri(_web, $"{_repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}"), ct).ConfigureAwait(false))
                {
                    assets.EnsureSuccessStatusCode();
                    html = await assets.Content.ReadAsStringAsync().ConfigureAwait(false);
                }

                var path = $"/{_repo}/releases/download/{tag}/{_assetName}";
                var found = Regex.Match(html, "href=\"([^\"]+)\"", RegexOptions.CultureInvariant);
                string href = null;
                while (found.Success)
                {
                    var candidate = WebUtility.HtmlDecode(found.Groups[1].Value);
                    if (string.Equals(Uri.UnescapeDataString(candidate), path, StringComparison.OrdinalIgnoreCase))
                    {
                        href = candidate;
                        break;
                    }
                    found = found.NextMatch();
                }

                if (href == null)
                    throw new InvalidDataException($"В релизе {tag} нет файла {_assetName}.");

                return new ReleaseCheck
                {
                    FetchedUtc = _utcNow(),
                    FromWebPage = true,
                    Error = "лимит запросов к GitHub исчерпан: версия прочитана со страницы релиза, контрольной суммы нет",
                    Release = new ReleaseInfo
                    {
                        Tag = tag,
                        Version = version,
                        PageUrl = final.ToString(),
                        AssetName = _assetName,
                        AssetUrl = new Uri(_web, href).ToString(),
                    },
                };
            }
        }

        private Task<HttpResponseMessage> GetPageAsync(Uri uri, CancellationToken ct)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
            return _http.SendAsync(request, ct);
        }

        private ReleaseInfo TryParse(CacheEntry cache)
        {
            if (cache == null || string.IsNullOrEmpty(cache.Json))
                return null;
            try
            {
                return ReleaseParser.Parse(cache.Json, _repo, _assetName);
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        private CacheEntry ReadCache()
        {
            try
            {
                if (!File.Exists(_cachePath))
                    return null;
                var root = XDocument.Parse(FileUtil.ReadAllTextShared(_cachePath)).Root;
                if (root == null || (string)root.Element("Repo") != _repo)
                    return null;
                return new CacheEntry
                {
                    ETag = (string)root.Element("ETag"),
                    FetchedUtc = DateTime.Parse((string)root.Element("FetchedUtc"), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    Json = (string)root.Element("Json"),
                };
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is XmlException ||
                                       ex is FormatException || ex is ArgumentNullException)
            {
                return null;
            }
        }

        private void WriteCache(CacheEntry entry)
        {
            try
            {
                var document = new XDocument(new XElement("ReleaseCache",
                    new XElement("Repo", _repo),
                    new XElement("ETag", entry.ETag ?? ""),
                    new XElement("FetchedUtc", entry.FetchedUtc.ToString("o", CultureInfo.InvariantCulture)),
                    new XElement("Json", entry.Json)));
                FileUtil.WriteAllTextAtomic(_cachePath, document.ToString());
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }
    }
}
