using AgriSage.Application.Features.Notifications;

namespace AgriSage.UnitTests.Application.Notifications;

// Exchange at home (EXCHANGES.md): pickups of an exchange's goods speak of "hàng đổi"; the Farmer is asked to pay the
// difference of a dearer replacement.
public sealed class ExchangeAtHomeNotificationTests
{
    [Theory]
    [InlineData("RETURN_PICKUP_SCHEDULED", "Cửa hàng sẽ đến lấy hàng đổi", "Cửa hàng sẽ đến lấy hàng trả")]
    [InlineData("RETURN_PICKUP_COMPLETED", "Đã lấy hàng đổi", "Đã lấy hàng trả")]
    [InlineData("RETURN_PICKUP_FAILED", "Chưa lấy được hàng đổi", "Chưa lấy được hàng trả")]
    [InlineData("RETURN_PICKUP_ASSIGNED", "Bạn được giao việc lấy hàng đổi", "Bạn được giao việc lấy hàng trả")]
    [InlineData("RETURN_PICKUP_CANCELLED", "Việc lấy hàng đổi đã được hủy", "Việc lấy hàng trả đã được hủy")]
    public void A_pickup_of_exchanged_goods_names_them_and_a_plain_return_keeps_its_text(string action, string exchange, string plain)
    {
        Assert.Equal(exchange, BusinessNotificationPolicy.Describe(action, "{\"pickupId\":\"x\",\"exchange\":true}").Title);
        Assert.Equal(plain, BusinessNotificationPolicy.Describe(action, "{\"pickupId\":\"x\"}").Title);
        Assert.Equal(plain, BusinessNotificationPolicy.Describe(action).Title);
    }

    [Fact]
    public void The_farmer_is_asked_to_pay_the_difference_with_its_amount()
    {
        Assert.True(BusinessNotificationPolicy.Supports("EXCHANGE_PAYMENT_REQUIRED"));
        var description = BusinessNotificationPolicy.Describe("EXCHANGE_PAYMENT_REQUIRED", "{\"amount\":40000,\"orderNumber\":\"OD-1\"}");
        Assert.Equal("EXCHANGE_PAYMENT_REQUIRED", description.Type);
        Assert.Equal("Thanh toán chênh lệch đổi hàng", description.Title);
        Assert.Contains("40.000 đ", description.Message);
    }
}
