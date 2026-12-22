// Adapted for PilotIntelligentChat from PilotOpenTools/PilotLookUp (97839ac), Apache-2.0.
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace PilotIntelligentChat.Update.Tests
{
    public class RedirectGuardHandlerTests
    {
        private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, out FakeHandler inner)
        {
            inner = new FakeHandler(respond);
            return new HttpClient(new RedirectGuardHandler(inner));
        }

        [Fact]
        public async Task Follows_github_to_its_storage()
        {
            var client = Client(r => r.RequestUri.Host == "github.com"
                ? Http.Redirect("https://release-assets.githubusercontent.com/blob/1")
                : Http.Bytes(new byte[] { 1, 2, 3 }), out var inner);

            var response = await client.GetAsync("https://github.com/PilotOpenTools/PilotIntelligentChat/releases/download/2.9.0.0/PilotIntelligentChat.zip");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(new byte[] { 1, 2, 3 }, await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(2, inner.Requests.Count);
        }

        [Fact]
        public async Task Relative_location_is_resolved_against_the_request()
        {
            var client = Client(r => r.RequestUri.AbsolutePath == "/a" ? Http.Redirect("/b") : Http.Bytes(new byte[] { 7 }), out var inner);
            var response = await client.GetAsync("https://github.com/a");
            Assert.Equal("https://github.com/b", inner.Requests[1].RequestUri.ToString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Theory]
        [InlineData("https://evil.example/x")]
        [InlineData("http://github.com/x")]
        [InlineData("https://github.com.evil.example/x")]
        [InlineData("https://user@github.com/x")]
        public async Task Refuses_redirect_outside_the_allowlist(string target)
        {
            var client = Client(r => Http.Redirect(target), out var inner);
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://github.com/x"));
            Assert.Single(inner.Requests); // запрос на чужой адрес не отправлен
        }

        [Fact]
        public async Task Stops_after_three_hops()
        {
            var n = 0;
            var client = Client(r => Http.Redirect("https://github.com/hop" + (++n)), out var inner);
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://github.com/start"));
            Assert.Equal(RedirectGuardHandler.MaxHops + 1, inner.Requests.Count);
        }

        [Fact]
        public async Task Three_hops_are_fine()
        {
            var n = 0;
            var client = Client(r => n++ < RedirectGuardHandler.MaxHops ? Http.Redirect("https://github.com/hop" + n) : Http.Bytes(new byte[] { 1 }), out _);
            var response = await client.GetAsync("https://github.com/start");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Redirect_without_location_is_an_error()
        {
            var client = Client(r => new HttpResponseMessage(HttpStatusCode.Found), out _);
            await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://github.com/x"));
        }

        [Fact]
        public async Task Keeps_user_agent_and_accept_on_the_next_hop()
        {
            var client = Client(r => r.RequestUri.AbsolutePath == "/a" ? Http.Redirect("https://github.com/b") : Http.Bytes(new byte[] { 1 }), out var inner);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("PilotIntelligentChat-Updater/2.9.0");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/octet-stream");
            await client.GetAsync("https://github.com/a");
            Assert.Equal("PilotIntelligentChat-Updater/2.9.0", inner.Requests[1].Headers.UserAgent.ToString());
            Assert.Equal("application/octet-stream", inner.Requests[1].Headers.Accept.ToString());
        }

        [Fact]
        public async Task Never_sends_authorization_to_the_next_hop()
        {
            var client = Client(r => r.RequestUri.AbsolutePath == "/a" ? Http.Redirect("https://objects.githubusercontent.com/b") : Http.Bytes(new byte[] { 1 }), out var inner);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer secret");
            await client.GetAsync("https://github.com/a");
            Assert.Null(inner.Requests[1].Headers.Authorization);
        }

        [Fact]
        public async Task Does_not_follow_redirects_of_non_get_requests()
        {
            var client = Client(r => Http.Redirect("https://evil.example/x"), out var inner);
            var response = await client.PostAsync("https://github.com/x", new StringContent("{}"));
            Assert.Equal(HttpStatusCode.Found, response.StatusCode);
            Assert.Single(inner.Requests);
        }
    }
}
