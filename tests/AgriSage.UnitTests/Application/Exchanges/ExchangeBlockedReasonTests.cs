using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Returns;

namespace AgriSage.UnitTests.Application.Exchanges;

// The exchangeable order says why nothing can be exchanged: a completed exchange first, then the store's 30-day window.
public class ExchangeBlockedReasonTests
{
    [Fact]
    public void A_completed_exchange_wins_then_the_closed_window_then_nothing()
    {
        Assert.Equal(ExchangeService.AlreadyExchangedReason, ExchangeService.BlockedReason(true, ReturnPolicy.WindowClosedReason));
        Assert.Equal(ReturnPolicy.WindowClosedReason, ExchangeService.BlockedReason(false, ReturnPolicy.WindowClosedReason));
        Assert.Null(ExchangeService.BlockedReason(false, null));
    }
}
