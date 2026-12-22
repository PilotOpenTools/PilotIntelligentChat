// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace PilotIntelligentChat.Update
{
    /// <summary>Релиз PilotIntelligentChat на GitHub и файл модуля в нём.</summary>
    internal sealed class ReleaseInfo
    {
        public string Tag { get; set; }
        public Version Version { get; set; }
        public string PageUrl { get; set; }
        public string AssetName { get; set; }
        public string AssetUrl { get; set; }

        /// <summary>0 - размер неизвестен (релиз прочитан со страницы GitHub, а не из API).</summary>
        public long AssetSize { get; set; }

        /// <summary>SHA-256 файла (строчными, 64 символа) из поля digest API; null - GitHub её не сообщил.</summary>
        public string Sha256 { get; set; }

        public DateTime? PublishedUtc { get; set; }
        public string Notes { get; set; }

        /// <summary>Файл можно ставить только с известной контрольной суммой и размером: модуль исполняется в клиентах Pilot.</summary>
        public bool CanInstall => Sha256 != null && AssetSize > 0;
    }

    /// <summary>Разбор ответа <c>GET /repos/{repo}/releases/latest</c>. Всё, что выглядит не так, как обещает GitHub, - ошибка, а не «как-нибудь».</summary>
    internal static class ReleaseParser
    {
        public const long MaxAssetBytes = 64L * 1024 * 1024;

        public static ReleaseInfo Parse(string json, string repo, string assetName)
        {
            GitHubRelease release;
            try
            {
                var serializer = new DataContractJsonSerializer(typeof(GitHubRelease));
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json ?? "")))
                    release = (GitHubRelease)serializer.ReadObject(stream);
            }
            catch (Exception ex) when (ex is SerializationException || ex is ArgumentException || ex is InvalidOperationException)
            {
                throw new InvalidDataException("Ответ GitHub не разобран: " + ex.Message, ex);
            }

            if (release == null || string.IsNullOrWhiteSpace(release.TagName))
                throw new InvalidDataException("В ответе GitHub нет tag_name.");
            if (release.Draft || release.Prerelease)
                throw new InvalidDataException($"Релиз {release.TagName} помечен как черновик или предварительный.");
            if (!ModuleVersion.TryParse(release.TagName, out var version))
                throw new InvalidDataException($"Тег {release.TagName} не версия (ожидается вид 2.8.1.0).");

            var asset = (release.Assets ?? new List<GitHubAsset>())
                .FirstOrDefault(a => string.Equals(a?.Name, assetName, StringComparison.OrdinalIgnoreCase));
            if (release.Assets?.Count(a => string.Equals(a?.Name, assetName, StringComparison.OrdinalIgnoreCase)) > 1)
                throw new InvalidDataException("В релизе несколько файлов с одинаковым именем.");
            if (asset == null)
                throw new InvalidDataException($"В релизе {release.TagName} нет файла {assetName}.");
            if (!string.Equals(asset.State, "uploaded", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Файл {assetName} в релизе {release.TagName} ещё не загружен (состояние {asset.State}).");
            if (asset.Size <= 0 || asset.Size > MaxAssetBytes)
                throw new InvalidDataException($"Размер файла {assetName} ({asset.Size} байт) не подходит: ожидается от 1 байта до {ModuleVersion.FormatSize(MaxAssetBytes)}.");
            if (!IsReleaseDownload(asset.DownloadUrl, repo, release.TagName) ||
                !string.Equals(asset.DownloadUrl, $"https://github.com/{repo}/releases/download/{release.TagName}/{assetName}", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Адрес файла релиза не принадлежит репозиторию {repo}: {asset.DownloadUrl}");

            DateTime? published = null;
            if (DateTime.TryParse(release.PublishedAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                published = when;

            return new ReleaseInfo
            {
                Tag = release.TagName.Trim(),
                Version = version,
                PageUrl = IsHttpsUrl(release.HtmlUrl) ? release.HtmlUrl : $"https://github.com/{repo}/releases/tag/{Uri.EscapeDataString(release.TagName.Trim())}",
                AssetName = asset.Name,
                AssetUrl = asset.DownloadUrl,
                AssetSize = asset.Size,
                Sha256 = ParseDigest(asset.Digest),
                PublishedUtc = published,
                Notes = release.Body,
            };
        }

        /// <summary>«sha256:ab…» -> строчные hex; другой алгоритм или мусор - null.</summary>
        public static string ParseDigest(string digest)
        {
            const string prefix = "sha256:";
            if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            var hex = digest.Substring(prefix.Length).Trim().ToLowerInvariant();
            return hex.Length == 64 && hex.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) ? hex : null;
        }

        /// <summary>Файл релиза отдаёт github.com по адресу /{repo}/releases/download/{tag}/..., дальше он идёт редиректом на хранилище GitHub.</summary>
        public static bool IsReleaseDownload(string url, string repo, string tag)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
                return false;
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
                return false;
            var prefix = $"/{repo}/releases/download/{tag}/";
            return Uri.UnescapeDataString(uri.AbsolutePath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Куда GitHub может перенаправить загрузку: github.com и его хранилища, только https.</summary>
        public static bool IsAllowedRedirect(Uri target) =>
            target != null && target.IsAbsoluteUri && target.IsDefaultPort && target.Scheme == Uri.UriSchemeHttps && target.UserInfo.Length == 0 &&
            (string.Equals(target.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
             target.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

        private static bool IsHttpsUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase);

        [DataContract]
        private sealed class GitHubRelease
        {
            [DataMember(Name = "tag_name")] public string TagName { get; set; }
            [DataMember(Name = "html_url")] public string HtmlUrl { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
            [DataMember(Name = "published_at")] public string PublishedAt { get; set; }
            [DataMember(Name = "body")] public string Body { get; set; }
            [DataMember(Name = "assets")] public List<GitHubAsset> Assets { get; set; }
        }

        [DataContract]
        private sealed class GitHubAsset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
            [DataMember(Name = "browser_download_url")] public string DownloadUrl { get; set; }
        }
    }
}
