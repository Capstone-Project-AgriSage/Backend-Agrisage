using AgriSage.Application.Features.Returns;

namespace AgriSage.UnitTests.Application.Returns;

// Store return policy (2026-12-03, FLOW_4 §6): a source can be requested back through the 30th Vietnam calendar day
// after the goods were received.
public class ReturnPolicyTests
{
    private static DateTimeOffset Vn(int month, int day, int hour, int minute = 0) =>
        new DateTimeOffset(2026, month, day, hour, minute, 0, TimeSpan.FromHours(7)).ToUniversalTime();

    [Fact]
    public void The_deadline_is_the_30th_vietnam_day_after_receipt()
    {
        // 23:30 in Vietnam on 1 Dec is still 1 Dec there, though it is already 16:30 UTC.
        Assert.Equal(new DateOnly(2026, 12, 31), ReturnPolicy.Deadline(Vn(12, 1, 23, 30)));
        // 00:30 in Vietnam on 2 Dec is 1 Dec in UTC; the Vietnam day counts.
        Assert.Equal(new DateOnly(2027, 1, 1), ReturnPolicy.Deadline(Vn(12, 2, 0, 30)));
    }

    [Fact]
    public void The_window_is_open_through_the_last_day_and_closed_the_next()
    {
        var received = Vn(12, 1, 9);
        Assert.True(ReturnPolicy.IsOpen(received, Vn(12, 1, 9)));
        Assert.True(ReturnPolicy.IsOpen(received, Vn(12, 31, 23, 59)));
        Assert.False(ReturnPolicy.IsOpen(received, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(7))));
        Assert.Equal(30, ReturnPolicy.WindowDays);
    }
}
