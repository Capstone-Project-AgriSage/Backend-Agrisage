using AgriSage.Application.Features.Notifications;

namespace AgriSage.UnitTests.Application.Notifications;

// P2, P3 and D6 (FLOW_2, 2026-12-05): the texts say what happened and what the reader has to do.
public sealed class PaymentDeliveryExceptionNotificationTests
{
    [Fact]
    public void An_order_cancelled_by_the_system_says_it_was_not_paid_within_24_hours()
    {
        var text = BusinessNotificationPolicy.Describe("ORDER_CANCELLED",
            """{"status":"CANCELLED","automatic":true,"unpaidHours":24,"orderNumber":"DH-20261205-0001"}""");

        Assert.Equal(("ORDER_STATUS_CHANGED", "Đơn hàng đã tự hủy"), (text.Type, text.Title));
        Assert.Equal("Đơn hàng DH-20261205-0001 đã tự hủy vì chưa được thanh toán sau 24 giờ. Bạn có thể đặt lại khi cần.", text.Message);
    }

    [Fact]
    public void An_order_cancelled_by_a_person_keeps_the_usual_text()
    {
        var text = BusinessNotificationPolicy.Describe("ORDER_CANCELLED", """{"status":"CANCELLED"}""");

        Assert.Equal("Đơn hàng đã được hủy", text.Title);
    }

    [Fact]
    public void A_cancelled_delivery_that_leaves_the_order_holding_goods_and_money_asks_the_store_to_act()
    {
        Assert.True(BusinessNotificationPolicy.Supports("DELIVERY_FOLLOW_UP_REQUIRED"));
        var text = BusinessNotificationPolicy.Describe("DELIVERY_FOLLOW_UP_REQUIRED",
            """{"deliveryNumber":"DL-20261205-0001","orderNumber":"DH-20261205-0001","paidAvailable":150000}""");

        Assert.Equal(("DELIVERY_FOLLOW_UP", "Đơn cần xử lý sau khi hủy phiếu giao"), (text.Type, text.Title));
        Assert.StartsWith("Phiếu giao DL-20261205-0001 đã hủy nhưng đơn DH-20261205-0001 vẫn đang giữ hàng, khách đã trả 150.000 đ.",
            text.Message.Replace(' ', ' '));
    }

    [Fact]
    public void Without_money_paid_the_follow_up_does_not_mention_any()
    {
        var text = BusinessNotificationPolicy.Describe("DELIVERY_FOLLOW_UP_REQUIRED",
            """{"deliveryNumber":"DL-1","orderNumber":"DH-1","paidAvailable":0}""");

        Assert.Contains("vẫn đang giữ hàng. ", text.Message);
        Assert.DoesNotContain(", khách đã trả", text.Message);
    }

    [Theory]
    [InlineData("PENDING", "Thanh toán vẫn đang chờ")]
    [InlineData("FAILED", "Link đã hết hạn nên thanh toán đã đóng")]
    public void A_mismatched_amount_says_whether_the_payment_is_still_open(string status, string expected)
    {
        var text = BusinessNotificationPolicy.Describe("PAYMENT_NEEDS_REVIEW",
            $$"""{"kind":"AMOUNT_MISMATCH","paymentNumber":"PM-1","expectedAmount":60000,"paidAmount":50000,"status":"{{status}}"}""");

        Assert.Contains(expected, text.Message);
    }
}
