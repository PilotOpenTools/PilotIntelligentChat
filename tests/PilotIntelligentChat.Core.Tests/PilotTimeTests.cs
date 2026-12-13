using System;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    public sealed class PilotTimeTests
    {
        [Fact]
        public void Utc_time_gets_the_Z_suffix()
        {
            Assert.Equal("2026-12-13T03:35:01Z", PilotTime.Iso(new DateTime(2026, 12, 13, 3, 35, 1, DateTimeKind.Utc)));
        }

        [Fact]
        public void Time_without_a_zone_is_taken_as_utc_because_that_is_how_pilot_gives_it()
        {
            Assert.Equal("2026-12-13T03:35:01Z", PilotTime.Iso(new DateTime(2026, 12, 13, 3, 35, 1, DateTimeKind.Unspecified)));
        }

        [Fact]
        public void Local_time_is_converted_to_utc()
        {
            var local = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Local);

            Assert.Equal(local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"), PilotTime.Iso(local));
        }

        [Fact]
        public void A_missing_time_stays_missing()
        {
            Assert.Null(PilotTime.Iso((DateTime?)null));
        }
    }
}
