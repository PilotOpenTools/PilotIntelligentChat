using System;
using System.Linq;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class RecentIdsTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void A_created_object_is_offered_until_the_search_shows_it()
        {
            var clock = Start;
            var recent = new RecentIds(TimeSpan.FromMinutes(30), () => clock);
            var task = Guid.NewGuid();
            recent.Add(task);

            clock = Start.AddSeconds(63);
            Assert.Equal(task, Assert.Single(recent.Missing(new Guid[0])));

            recent.Forget(new[] { task });
            Assert.Empty(recent.Missing(new Guid[0]));
        }

        [Fact]
        public void Objects_the_search_already_found_are_not_added_twice()
        {
            var recent = new RecentIds(TimeSpan.FromMinutes(30));
            var task = Guid.NewGuid();
            recent.Add(task);

            Assert.Empty(recent.Missing(new[] { task }));
        }

        [Fact]
        public void An_old_entry_expires()
        {
            var clock = Start;
            var recent = new RecentIds(TimeSpan.FromMinutes(30), () => clock);
            recent.Add(Guid.NewGuid());

            clock = Start.AddMinutes(31);

            Assert.Empty(recent.Missing(new Guid[0]));
        }

        [Fact]
        public void Older_objects_come_first()
        {
            var clock = Start;
            var recent = new RecentIds(TimeSpan.FromMinutes(30), () => clock);
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            recent.Add(first);
            clock = Start.AddSeconds(5);
            recent.Add(second);

            Assert.Equal(new[] { first, second }, recent.Missing(null).ToArray());
        }
    }
}
