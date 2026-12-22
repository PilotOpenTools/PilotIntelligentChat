// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class PackageDownloaderTests
    {
        private static ReleaseInfo ReleaseFor(byte[] zip, bool withDigest = true) =>
            ReleaseParser.Parse(TestData.ReleaseJson("2.9.0.0", zip, withDigest: withDigest), TestData.Repo, "PilotIntelligentChat.zip");

        private static PackageDownloader Downloader(Func<HttpRequestMessage, HttpResponseMessage> respond, out FakeHandler handler)
        {
            handler = new FakeHandler(respond);
            return new PackageDownloader(new HttpClient(handler));
        }

        [Fact]
        public async Task Downloads_and_verifies_the_file()
        {
            var zip = new byte[300_000];
            new Random(1).NextBytes(zip);
            var downloader = Downloader(r => Http.Bytes(zip), out var handler);
            var progress = new CollectingProgress();

            var bytes = await downloader.DownloadAsync(ReleaseFor(zip), progress, CancellationToken.None);

            Assert.Equal(zip, bytes);
            Assert.Equal("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip", handler.Requests[0].RequestUri.ToString());
            Assert.NotEmpty(progress.Values);
            Assert.Equal(1.0, progress.Values[progress.Values.Count - 1], 3);
        }

        private sealed class CollectingProgress : IProgress<double>
        {
            public System.Collections.Generic.List<double> Values { get; } = new System.Collections.Generic.List<double>();
            public void Report(double value) => Values.Add(value);
        }

        [Fact]
        public async Task Refuses_a_release_without_checksum_before_any_request()
        {
            var zip = new byte[] { 1, 2, 3 };
            var downloader = Downloader(r => Http.Bytes(zip), out var handler);
            await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(ReleaseFor(zip, withDigest: false), null, CancellationToken.None));
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task Refuses_changed_content_with_the_same_size()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var swapped = new byte[] { 9, 9, 9, 9 };
            var downloader = Downloader(r => Http.Bytes(swapped), out _);
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, CancellationToken.None));
            Assert.Contains("Контрольная сумма", ex.Message);
        }

        [Fact]
        public async Task Refuses_a_larger_file_while_streaming()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var downloader = Downloader(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(new byte[400_000]) }, out _);
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, CancellationToken.None));
            Assert.Contains("больше заявленных", ex.Message);
        }

        [Fact]
        public async Task Refuses_a_truncated_file()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var downloader = Downloader(r => new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnknownLengthContent(new byte[] { 1, 2 }) }, out _);
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, CancellationToken.None));
            Assert.Contains("не полностью", ex.Message);
        }

        [Fact]
        public async Task Refuses_when_content_length_differs_from_the_release()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var downloader = Downloader(r => Http.Bytes(new byte[] { 1, 2, 3, 4, 5 }), out _);
            var ex = await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, CancellationToken.None));
            Assert.Contains("Размер файла", ex.Message);
        }

        [Fact]
        public async Task Http_error_is_reported()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var downloader = Downloader(r => new HttpResponseMessage(HttpStatusCode.NotFound), out _);
            await Assert.ThrowsAsync<HttpRequestException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, CancellationToken.None));
        }

        [Fact]
        public async Task Cancellation_stays_cancellation_not_timeout()
        {
            var zip = new byte[] { 1, 2, 3, 4 };
            var downloader = Downloader(r => Http.Bytes(zip), out _);
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadAsync(ReleaseFor(zip), null, cts.Token));
            }
        }

        /// <summary>Тело без заявленной длины (как chunked): проверяется то, что реально прочитано.</summary>
        private sealed class UnknownLengthContent : HttpContent
        {
            private readonly byte[] _data;

            public UnknownLengthContent(byte[] data) => _data = data;

            protected override Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext context) => stream.WriteAsync(_data, 0, _data.Length);

            protected override bool TryComputeLength(out long length)
            {
                length = 0;
                return false;
            }
        }
    }
}
