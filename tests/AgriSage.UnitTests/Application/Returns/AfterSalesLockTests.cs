using AgriSage.Application.Features.Returns;
using static AgriSage.Application.Features.Returns.AfterSalesLock;

namespace AgriSage.UnitTests.Application.Returns;

// User, 2026-12-03: a returned order is no longer exchanged (the rest can still be returned until nothing is left);
// an exchanged order and its replacement are neither returned nor exchanged again.
public class AfterSalesLockTests
{
    private static readonly State None = new([], []);
    private static readonly State Returned = new([new("RT-1"), new("RT-2")], []);
    private static readonly State Exchanging = new([], [new("TH-9", false, null, null)]);
    private static readonly State Exchanged = new([], [new("TH-9", true, Guid.NewGuid(), "OD-7")]);

    [Fact]
    public void Nothing_earlier_leaves_both_open_unless_the_window_closed()
    {
        Assert.Null(ReturnReason(None, false, false));
        Assert.Null(ExchangeReason(None, false));
        Assert.Equal(ReturnPolicy.WindowClosedReason, ReturnReason(None, true, true));
        Assert.Equal(ReturnPolicy.WindowClosedReason, ExchangeReason(None, true));
    }

    [Fact]
    public void A_return_locks_the_exchange_and_the_return_only_when_nothing_is_left()
    {
        Assert.Null(ReturnReason(Returned, false, false));
        Assert.Contains("RT-1, RT-2", ReturnReason(Returned, false, true));
        Assert.Contains("đã có yêu cầu trả hàng (RT-1, RT-2)", ExchangeReason(Returned, false));
    }

    [Fact]
    public void An_exchange_locks_both_without_inviting_another_return_or_exchange()
    {
        Assert.Contains("đang có yêu cầu đổi hàng (TH-9)", ReturnReason(Exchanging, false, false));
        Assert.Contains("đang có yêu cầu đổi hàng (TH-9)", ExchangeReason(Exchanging, false));
        Assert.Contains("chỉ được đổi hàng một lần", ReturnReason(Exchanged, true, true));
        Assert.StartsWith("Đơn hàng này đã đổi hàng thành công (TH-9)", ExchangeReason(Exchanged, false));
        Assert.DoesNotContain("vui lòng làm trên đơn đó", ExchangeReason(Exchanged, false));
    }
}
