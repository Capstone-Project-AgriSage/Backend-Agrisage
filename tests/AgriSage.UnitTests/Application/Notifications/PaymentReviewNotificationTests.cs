using AgriSage.Application.Features.Notifications;

namespace AgriSage.UnitTests.Application.Notifications;

// P1: money payOS reports that the system did not take as a normal payment, and delivery incidents waiting for a decision,
// reach the store team with a text that says what to check.
public sealed class PaymentReviewNotificationTests
{
    [Theory]
    [InlineData("PAID_AFTER_CLOSE", "payOS báo đã nhận 50.000 đ cho thanh toán PM-20261204-0001 đã đóng")]
    [InlineData("AMOUNT_MISMATCH", "payOS báo nhận 50.000 đ, khác số 60.000 đ của thanh toán PM-20261204-0001")]
    [InlineData("NOT_APPLIED", "Đã nhận 50.000 đ qua payOS cho thanh toán PM-20261204-0001 nhưng không ghi được vào đơn")]
    public void Each_kind_of_payment_review_says_what_arrived_and_for_which_payment(string kind, string expected)
    {
        Assert.True(BusinessNotificationPolicy.Supports("PAYMENT_NEEDS_REVIEW"));
        var text = BusinessNotificationPolicy.Describe("PAYMENT_NEEDS_REVIEW",
            $$"""{"kind":"{{kind}}","paymentNumber":"PM-20261204-0001","expectedAmount":60000,"paidAmount":50000}""");

        Assert.Equal(("PAYMENT_NEEDS_REVIEW", "Thanh toán payOS cần kiểm tra"), (text.Type, text.Title));
        Assert.StartsWith(expected, text.Message.Replace(' ', ' '));
    }

    [Fact]
    public void A_delivery_incident_tells_the_store_that_the_next_trip_waits_for_it()
    {
        Assert.True(BusinessNotificationPolicy.Supports("DELIVERY_INCIDENT_REPORTED"));
        var text = BusinessNotificationPolicy.Describe("DELIVERY_INCIDENT_REPORTED", """{"incidentType":"DAMAGED"}""");

        Assert.Equal("DELIVERY_INCIDENT", text.Type);
        Assert.Contains("sau khi sự cố được xử lý", text.Message);
    }
}
