using NetIntelligentChat.Core.Host;
using PilotIntelligentChat.Core.Pilot;
using Xunit;

namespace PilotIntelligentChat.Core.Tests
{
    /// <summary>Что пишет журнал о подтверждении записи: нажатие пользователя и разрешение без карточки различаются.</summary>
    public sealed class ConfirmationLabelTests
    {
        [Fact]
        public void A_card_the_user_approved_stays_Approved()
        {
            Assert.Equal("Approved", PilotTools.ConfirmationLabel(ConfirmationDecision.Approved, false));
        }

        [Fact]
        public void A_write_allowed_without_a_card_is_AutoApproved()
        {
            Assert.Equal("AutoApproved", PilotTools.ConfirmationLabel(ConfirmationDecision.Approved, true));
        }

        [Theory]
        [InlineData(ConfirmationDecision.Rejected, "Rejected")]
        [InlineData(ConfirmationDecision.TimedOut, "TimedOut")]
        [InlineData(ConfirmationDecision.Cancelled, "Cancelled")]
        public void Refusals_keep_their_names(ConfirmationDecision decision, string expected)
        {
            Assert.Equal(expected, PilotTools.ConfirmationLabel(decision, true));
            Assert.Equal(expected, PilotTools.ConfirmationLabel(decision, false));
        }
    }
}
