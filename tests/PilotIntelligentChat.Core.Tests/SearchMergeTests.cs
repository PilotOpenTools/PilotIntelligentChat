using System;
using System.Linq;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Ответ сервера и локального кэша объединяются: только что созданное задание не должно пропадать из поиска.</summary>
    public sealed class SearchMergeTests
    {
        private static Guid[] Ids(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToArray();

        [Fact]
        public void An_object_known_only_to_the_client_cache_is_added_after_the_server_ones()
        {
            var server = Ids(2);
            var created = Guid.NewGuid();

            var merged = SearchMerge.Combine(server, 2, server.Concat(new[] { created }), 3, 100);

            Assert.Equal(server.Concat(new[] { created }), merged.Ids);
            Assert.Equal(1, merged.FromCache);
            Assert.Equal(3, merged.Total);
        }

        [Fact]
        public void An_empty_server_answer_does_not_hide_what_the_cache_found()
        {
            var created = Guid.NewGuid();

            var merged = SearchMerge.Combine(new Guid[0], 0, new[] { created }, 1, 100);

            Assert.Equal(new[] { created }, merged.Ids);
            Assert.Equal(1, merged.FromCache);
            Assert.Equal(1, merged.Total);
        }

        [Fact]
        public void Nothing_is_added_when_the_cache_knows_nothing_new_and_the_server_total_is_kept()
        {
            var server = Ids(3);

            var merged = SearchMerge.Combine(server, 250, server, 3, 100);

            Assert.Equal(server, merged.Ids);
            Assert.Equal(0, merged.FromCache);
            Assert.Equal(250, merged.Total);
        }

        [Fact]
        public void Without_a_server_answer_only_the_cache_is_used_and_not_counted_as_added()
        {
            var cache = Ids(2);

            var merged = SearchMerge.Combine(null, 0, cache, 2, 100);

            Assert.Equal(cache, merged.Ids);
            Assert.Equal(0, merged.FromCache);
            Assert.Equal(2, merged.Total);
        }

        [Fact]
        public void The_list_is_cut_at_the_asked_size_but_the_total_stays()
        {
            var server = Ids(5);

            var merged = SearchMerge.Combine(server, 5, null, 0, 3);

            Assert.Equal(server.Take(3), merged.Ids);
            Assert.Equal(5, merged.Total);
        }
    }
}
