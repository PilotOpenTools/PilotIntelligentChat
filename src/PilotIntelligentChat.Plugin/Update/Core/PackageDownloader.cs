// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PilotIntelligentChat.Update
{
    /// <summary>
    /// Скачивает файл релиза в память и сверяет размер и SHA-256 из ответа API. Модуль потом исполняется в клиентах
    /// Pilot, поэтому файл без контрольной суммы не берётся. Размер ограничен ожидаемым: лишние байты обрывают загрузку.
    /// </summary>
    internal sealed class PackageDownloader
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(3);

        private readonly HttpClient _http;

        public PackageDownloader(HttpClient http) => _http = http;

        public async Task<byte[]> DownloadAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken ct)
        {
            if (release == null)
                throw new ArgumentNullException(nameof(release));
            if (!release.CanInstall)
                throw new InvalidDataException($"GitHub не сообщил контрольную сумму файла {release.AssetName} в релизе {release.Tag}: ставить его нельзя. Скачайте файл вручную со страницы релиза.");

            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(Timeout);
                try
                {
                    return await ReadAsync(release, progress, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new TimeoutException($"Файл {release.AssetName} не скачался за {(int)Timeout.TotalMinutes} мин.");
                }
            }
        }

        private async Task<byte[]> ReadAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken ct)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, release.AssetUrl))
            using (var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var declared = response.Content.Headers.ContentLength;
                if (declared.HasValue && declared.Value != release.AssetSize)
                    throw new InvalidDataException($"Размер файла {release.AssetName}: GitHub отдаёт {declared} байт, в описании релиза {release.AssetSize}.");

                using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var target = new MemoryStream((int)release.AssetSize))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        if (target.Length + read > release.AssetSize)
                            throw new InvalidDataException($"Файл {release.AssetName} больше заявленных {release.AssetSize} байт: загрузка прервана.");
                        target.Write(buffer, 0, read);
                        progress?.Report((double)target.Length / release.AssetSize);
                    }

                    if (target.Length != release.AssetSize)
                        throw new InvalidDataException($"Файл {release.AssetName} скачан не полностью: {target.Length} из {release.AssetSize} байт.");
                    var bytes = target.ToArray();
                    var actual = FileUtil.Sha256Hex(bytes);
                    if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Контрольная сумма файла {release.AssetName} не совпала (получено {actual}, GitHub сообщает {release.Sha256}). Файл не принят.");
                    return bytes;
                }
            }
        }
    }
}
