// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class GitHubReleaseClientTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc);

        private sealed class Clock
        {
            public DateTime Now = T0;
        }

        private static (GitHubReleaseClient Client, FakeHandler Handler, TempDir Dir, Clock Clock) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            var dir = new TempDir();
            var handler = new FakeHandler(respond);
            var clock = new Clock();
            var client = new GitHubReleaseClient(new HttpClient(handler), dir.Combine("latest-release.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => clock.Now);
            return (client, handler, dir, clock);
        }

        private static HttpResponseMessage RateLimited(HttpStatusCode code = HttpStatusCode.Forbidden)
        {
            var response = new HttpResponseMessage(code) { Content = new StringContent("{\"message\":\"API rate limit exceeded\"}") };
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            return response;
        }

        [Fact]
        public async Task Asks_api_once_then_serves_a_fresh_cache_without_network()
        {
            var (client, handler, dir, clock) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0"), etag: "\"abc\""));
            using (dir)
            {
                var first = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(first.Error);
                Assert.False(first.FromCache);
                Assert.Equal("2.9.0.0", first.Release.Tag);
                Assert.Single(handler.Requests);
                Assert.Equal("https://api.github.com/repos/PilotOpenTools/PilotIntelligentChat/releases/latest", handler.Requests[0].RequestUri.ToString());
                Assert.Contains("application/vnd.github+json", handler.Requests[0].Headers.Accept.ToString());

                clock.Now = T0.AddHours(11);
                var second = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.True(second.FromCache);
                Assert.Equal("2.9.0.0", second.Release.Tag);
                Assert.Single(handler.Requests);
            }
        }

        [Fact]
        public async Task Stale_cache_is_revalidated_with_etag_and_304_costs_no_rate_limit()
        {
            var (client, handler, dir, clock) = Create(r =>
                r.Headers.TryGetValues("If-None-Match", out var etag) && etag.Single() == "\"abc\""
                    ? new HttpResponseMessage(HttpStatusCode.NotModified)
                    : Http.Json(TestData.ReleaseJson("2.9.0.0"), etag: "\"abc\""));
            using (dir)
            {
                await client.GetLatestAsync(false, CancellationToken.None);
                clock.Now = T0.AddHours(13);

                var again = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal(2, handler.Requests.Count);
                Assert.Equal("\"abc\"", handler.Requests[1].Headers.GetValues("If-None-Match").Single());
                Assert.True(again.FromCache);
                Assert.Null(again.Error);
                Assert.Equal(clock.Now, again.FetchedUtc);

                // 304 продлил жизнь кэша: сразу после него сеть не нужна
                var third = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal(2, handler.Requests.Count);
                Assert.True(third.FromCache);
            }
        }

        [Fact]
        public async Task Force_asks_even_when_cache_is_fresh()
        {
            var (client, handler, dir, _) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
            using (dir)
            {
                await client.GetLatestAsync(false, CancellationToken.None);
                await client.GetLatestAsync(true, CancellationToken.None);
                Assert.Equal(2, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task Network_blocked_by_backoff_returns_only_the_cache()
        {
            var (client, handler, dir, clock) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
            using (dir)
            {
                await client.GetLatestAsync(false, CancellationToken.None);
                clock.Now = T0.AddDays(2);

                var check = await client.GetLatestAsync(false, CancellationToken.None, allowNetwork: false);
                Assert.Single(handler.Requests);
                Assert.True(check.FromCache);
                Assert.Equal("2.9.0.0", check.Release.Tag);
                Assert.NotNull(check.Error);
            }
        }

        [Fact]
        public async Task Network_blocked_without_cache_has_no_release_and_no_request()
        {
            var (client, handler, dir, _) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None, allowNetwork: false);
                Assert.Empty(handler.Requests);
                Assert.Null(check.Release);
                Assert.NotNull(check.Error);
            }
        }

        [Fact]
        public async Task Network_error_falls_back_to_stale_cache_and_reports_the_error()
        {
            var fail = false;
            var (client, _, dir, clock) = Create(r =>
            {
                if (fail)
                    throw new HttpRequestException("нет сети");
                return Http.Json(TestData.ReleaseJson("2.9.0.0"));
            });
            using (dir)
            {
                await client.GetLatestAsync(false, CancellationToken.None);
                clock.Now = T0.AddHours(20);
                fail = true;

                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal("2.9.0.0", check.Release.Tag);
                Assert.True(check.FromCache);
                Assert.Equal("нет сети", check.Error);
            }
        }

        [Fact]
        public async Task Network_error_without_cache_gives_error_and_no_release()
        {
            var (client, _, dir, _) = Create(r => throw new HttpRequestException("нет сети"));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.Equal("нет сети", check.Error);
            }
        }

        [Fact]
        public async Task Server_error_is_an_error_with_status_in_text()
        {
            var (client, _, dir, _) = Create(r => new HttpResponseMessage(HttpStatusCode.BadGateway));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.Contains("502", check.Error);
            }
        }

        [Fact]
        public async Task Repository_without_releases_is_said_plainly()
        {
            var (client, _, dir, _) = Create(r => new HttpResponseMessage(HttpStatusCode.NotFound));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.Contains("нет опубликованных релизов", check.Error);
            }
        }

        [Fact]
        public async Task Broken_json_is_an_error_not_a_crash()
        {
            var (client, _, dir, _) = Create(r => Http.Json("<html>captive portal</html>"));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.NotNull(check.Error);
            }
        }

        [Fact]
        public async Task Prerelease_in_answer_is_an_error()
        {
            var (client, _, dir, _) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0", prerelease: true)));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.NotNull(check.Error);
            }
        }

        [Theory]
        [InlineData(HttpStatusCode.Forbidden)]
        [InlineData((HttpStatusCode)429)]
        public async Task Rate_limit_and_unopenable_release_page_is_a_clear_error(HttpStatusCode code)
        {
            // страница /releases/latest не привела на страницу тега (прокси, captive portal): понятная ошибка, а не исключение
            var (client, handler, dir, _) = Create(r => r.RequestUri.Host == "api.github.com" ? RateLimited(code) : new HttpResponseMessage(HttpStatusCode.OK));
            using (dir)
            {
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.Contains("лимит", check.Error);
                Assert.Contains(handler.Requests, r => r.RequestUri.AbsolutePath == "/PilotOpenTools/PilotIntelligentChat/releases/latest");
            }
        }

        [Fact]
        public async Task Rate_limit_fallback_follows_the_redirect_and_finds_the_asset_but_has_no_checksum()
        {
            // обработчик, который сам делает редирект так, как это сделал бы HttpClient: итоговый запрос - страница тега
            var handler = new RedirectingHandler();
            using (var dir = new TempDir())
            {
                var client = new GitHubReleaseClient(new HttpClient(handler), dir.Combine("c.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => T0);
                var check = await client.GetLatestAsync(false, CancellationToken.None);

                Assert.True(check.FromWebPage);
                Assert.NotNull(check.Error);
                Assert.Equal("2.9.0.0", check.Release.Tag);
                Assert.Equal("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip", check.Release.AssetUrl);
                Assert.Null(check.Release.Sha256);
                Assert.Equal(0, check.Release.AssetSize);
                Assert.False(check.Release.CanInstall);
            }
        }

        private sealed class RedirectingHandler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri.ToString();
                HttpResponseMessage response;
                if (url.StartsWith("https://api.github.com/"))
                {
                    response = RateLimited();
                }
                else if (url == "https://github.com/PilotOpenTools/PilotIntelligentChat/releases/latest")
                {
                    response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://github.com/PilotOpenTools/PilotIntelligentChat/releases/tag/2.9.0.0"),
                    };
                    return Task.FromResult(response);
                }
                else if (url == "https://github.com/PilotOpenTools/PilotIntelligentChat/releases/expanded_assets/2.9.0.0")
                {
                    response = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<a href=\"/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/Other.zip\">o</a>" +
                                                    "<a href=\"/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip\" rel=\"nofollow\">PilotIntelligentChat.zip</a>"),
                    };
                }
                else
                {
                    response = new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                response.RequestMessage = request;
                return Task.FromResult(response);
            }
        }

        [Fact]
        public async Task Rate_limit_page_without_the_asset_is_an_error()
        {
            using (var dir = new TempDir())
            {
                var handler = new RedirectingHandler();
                var http = new HttpClient(new ReplaceAssetHandler(handler));
                var client = new GitHubReleaseClient(http, dir.Combine("c.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => T0);
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Null(check.Release);
                Assert.NotNull(check.Error);
            }
        }

        private sealed class ReplaceAssetHandler : DelegatingHandler
        {
            public ReplaceAssetHandler(HttpMessageHandler inner) : base(inner) { }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var response = await base.SendAsync(request, cancellationToken);
                if (request.RequestUri.AbsolutePath.Contains("expanded_assets"))
                    response.Content = new StringContent("<a href=\"/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/Other.zip\">o</a>");
                return response;
            }
        }

        [Fact]
        public async Task Web_page_result_is_not_cached_so_the_next_check_asks_the_api_again()
        {
            var handler = new RedirectingHandler();
            using (var dir = new TempDir())
            {
                var path = dir.Combine("c.xml");
                var client = new GitHubReleaseClient(new HttpClient(handler), path, TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => T0);
                await client.GetLatestAsync(false, CancellationToken.None);
                Assert.False(File.Exists(path));
            }
        }

        [Fact]
        public async Task Cache_for_another_repository_or_garbage_is_ignored()
        {
            using (var dir = new TempDir())
            {
                var path = dir.Combine("c.xml");
                File.WriteAllText(path, "это не xml");
                var handler = new FakeHandler(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
                var client = new GitHubReleaseClient(new HttpClient(handler), path, TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => T0);

                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal("2.9.0.0", check.Release.Tag);
                Assert.Single(handler.Requests);

                // тот же файл кэша, но другой репозиторий: кэш чужой, спрашиваем заново
                var other = new GitHubReleaseClient(new HttpClient(handler), path, "someone/else", "PilotIntelligentChat.zip", utcNow: () => T0);
                var otherCheck = await other.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal(2, handler.Requests.Count);
                Assert.Null(otherCheck.Release); // ответ FakeHandler содержит ссылку на PilotOpenTools, а не на someone/else
            }
        }

        [Fact]
        public async Task Cancellation_by_the_caller_is_not_swallowed()
        {
            var (client, _, dir, _) = Create(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
            using (dir)
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetLatestAsync(false, cts.Token));
            }
        }

        [Fact]
        public async Task Unwritable_cache_does_not_break_the_check()
        {
            using (var dir = new TempDir())
            {
                // путь кэша лежит «внутри файла»: запись невозможна
                var blocker = dir.Combine("blocker");
                File.WriteAllText(blocker, "x");
                var handler = new FakeHandler(r => Http.Json(TestData.ReleaseJson("2.9.0.0")));
                var client = new GitHubReleaseClient(new HttpClient(handler), Path.Combine(blocker, "c.xml"), TestData.Repo, "PilotIntelligentChat.zip", utcNow: () => T0);
                var check = await client.GetLatestAsync(false, CancellationToken.None);
                Assert.Equal("2.9.0.0", check.Release.Tag);
            }
        }
    }
}
