using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Application.Features.Notifications;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// Notifications end to end (secondary flow of the demo): a Farmer places a credit pickup order; the store team (owner and sale
// staff) is told there is a new order, the Farmer is not; the store confirms and hands the goods over, and the Farmer is told
// the order was confirmed, picked up and that a debt arose. Notifications come from the audit outbox: the test runs the same
// dispatcher the background worker runs, twice, and nothing is duplicated. The Farmer reads one, then all, and archives one;
// nobody can touch another person's notification. Every call goes through HTTP with the real services.
public sealed class NotificationsEndToEndTests(StaffHttpTests.StaffApiFactory factory)
    : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    [CreditDbFact]
    public async Task Order_events_reach_the_right_people_once_and_the_farmer_reads_and_archives_them()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);

        // The Farmer places a credit pickup order: the store team is told, the Farmer is not.
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 2L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new { source = "FARMER_MOBILE", settlementType = "CREDIT", fulfillmentType = "PICKUP", creditPlan = await EndOfMonthPlanAsync(farmer, null, token) }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        Assert.True(await DispatchAsync(host, token) > 0);
        Assert.Contains("ORDER_PLACED", await TypesAsync(owner, token));
        Assert.Contains("ORDER_PLACED", await TypesAsync(staff, token));
        Assert.Empty(await TypesAsync(farmer, token));

        // The store confirms and hands the goods over: the Farmer is told about the order and the new debt.
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        var orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid();
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId, lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 2L } } } },
        }, token), token);
        await DispatchAsync(host, token);
        var farmerTypes = await TypesAsync(farmer, token);
        Assert.Contains("ORDER_STATUS_CHANGED", farmerTypes);
        Assert.Contains("DEBT_CREATED", farmerTypes);
        Assert.DoesNotContain("ORDER_PLACED", farmerTypes);
        var unread = await UnreadAsync(farmer, token);
        Assert.Equal(farmerTypes.Count, unread);

        // Running the dispatcher again adds nothing (each event is delivered once).
        Assert.Equal(0, await DispatchAsync(host, token));
        Assert.Equal(farmerTypes.Count, (await TypesAsync(farmer, token)).Count);

        // Nobody touches another person's notification; the Farmer reads one, then all, and archives one.
        var items = (await OkAsync(await farmer.GetAsync("/api/me/notifications", token), token)).GetProperty("items").EnumerateArray().ToList();
        var first = items[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await staff.PostAsync($"/api/me/notifications/{first}/read", null, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await farmer.PostAsync($"/api/me/notifications/{first}/read", null, token)).StatusCode);
        Assert.Equal(unread - 1, await UnreadAsync(farmer, token));
        Assert.Equal(HttpStatusCode.NoContent, (await farmer.PostAsync("/api/me/notifications/read-all", null, token)).StatusCode);
        Assert.Equal(0, await UnreadAsync(farmer, token));
        Assert.Equal(HttpStatusCode.NoContent, (await farmer.DeleteAsync($"/api/me/notifications/{first}", token)).StatusCode);
        Assert.Equal(items.Count - 1, (await TypesAsync(farmer, token)).Count);
    }

    // The debt notifications name the figures (2026-11-19): the new debt with its amount, order, due date and entry number; an
    // online repayment with its amount and payer, to the Farmer and the store; a dispute with the Farmer's name, amount and
    // reason, to the store; the kept dispute, the reduction with what is left, and the new credit limit, to the Farmer.
    [CreditDbFact]
    public async Task Debt_notifications_name_the_amount_due_date_order_and_farmer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        var staffId = await host.AddMemberAsync(RoleCode.SalesStaff, "SALES_STAFF", "Sale Staff", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);
        using var staff = await host.ClientAsync(staffId, "SALES_STAFF", token);

        // A credit pickup of 2 bottles (1 000 000 each): the Farmer is told the debt, its order, due date and number.
        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 2L }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders",
            new { source = "FARMER_MOBILE", settlementType = "CREDIT", fulfillmentType = "PICKUP", creditPlan = await EndOfMonthPlanAsync(farmer, null, token) }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var orderNumber = order.GetProperty("orderNumber").GetString();
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid(), lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 2L } } } },
        }, token), token);
        await DispatchAsync(host, token);
        Guid entryId;
        string entryNumber;
        DateOnly due;
        using (var scope = e.Scope())
        {
            var entry = await scope.ServiceProvider.GetRequiredService<AgriSage.Infrastructure.Persistence.AgriSageDbContext>()
                .DebtEntries.AsNoTracking().SingleAsync(x => x.OrderId == orderId, token);
            (entryId, entryNumber, due) = (entry.Id, entry.EntryNumber, entry.DueDate);
        }
        Assert.Equal($"Bạn có khoản nợ mới 2.000.000 đ của đơn {orderNumber}, hạn trả {due:dd/MM/yyyy} (mã {entryNumber}). Vui lòng xem chi tiết công nợ.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_CREATED", token)));

        // 500 000 paid online: the Farmer, the owner and sale staff read the amount and the payer.
        var payment = await OkAsync(await farmer.PostAsJsonAsync("/api/me/payments/payos",
            new { paymentContext = "DEBT_REPAYMENT", amount = 500_000m }, token), token);
        await OkAsync(await farmer.PostAsync($"/api/payments/{payment.GetProperty("paymentId").GetGuid()}/simulate-paid", null, token), token);
        await DispatchAsync(host, token);
        const string paid = "Đã nhận 500.000 đ trả nợ của Farmer Test. Vui lòng xem số nợ còn lại.";
        foreach (var reader in new[] { farmer, owner, staff })
            Assert.Equal(paid, Assert.Single(await MessagesAsync(reader, "DEBT_PAYMENT_CONFIRMED", token)));

        // The Farmer disputes the rest: the store team reads who, which debt, how much and why.
        await OkAsync(await farmer.PostAsJsonAsync($"/api/me/debt-entries/{entryId}/dispute", new { reason = "Tôi chỉ lấy 1 chai." }, token), token);
        await DispatchAsync(host, token);
        var dispute = $"Farmer Test khiếu nại khoản nợ của đơn {orderNumber} (1.500.000 đ). Lý do: Tôi chỉ lấy 1 chai. Vui lòng kiểm tra và xử lý.";
        Assert.Equal(dispute, Assert.Single(await MessagesAsync(owner, "DEBT_DISPUTED", token)));
        Assert.Equal(dispute, Assert.Single(await MessagesAsync(staff, "DEBT_DISPUTED", token)));
        Assert.Empty(await MessagesAsync(farmer, "DEBT_DISPUTED", token));

        // The owner keeps it, then reduces it by 200 000; the Farmer reads the kept amount and what is left.
        await OkAsync(await owner.PostAsJsonAsync($"/api/debt-entries/{entryId}/keep", new { reason = "Phiếu giao ghi 2 chai" }, token), token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/debt-entries/{entryId}/adjust",
            new { amount = 200_000m, reason = "Giảm cho khách quen", reasonCode = "TRI_AN" }, token), token);
        await DispatchAsync(host, token);
        Assert.Equal($"Cửa hàng đã xem xét khiếu nại và giữ nguyên khoản nợ của đơn {orderNumber} (1.500.000 đ). Vui lòng liên hệ cửa hàng nếu cần.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_DISPUTE_RESOLVED", token)));
        Assert.Equal($"Cửa hàng đã giảm khoản nợ của đơn {orderNumber}, số còn nợ 1.300.000 đ. Vui lòng xem chi tiết công nợ.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_REDUCED", token)));

        // A new credit limit: the Farmer and the owner read the old and new limits.
        await OkAsync(await owner.PutAsJsonAsync($"/api/customers/{e.FarmerId}/credit/limit",
            new { creditLimit = 25_000_000m, reason = "Khách trả đúng hạn" }, token), token);
        await DispatchAsync(host, token);
        const string limit = "Hạn mức tín dụng của Farmer Test đã đổi từ 20.000.000 đ thành 25.000.000 đ.";
        Assert.Equal(limit, Assert.Single(await MessagesAsync(farmer, "CREDIT_LIMIT_CHANGED", token)));
        Assert.Equal(limit, Assert.Single(await MessagesAsync(owner, "CREDIT_LIMIT_CHANGED", token)));
    }

    // Credit plan review (2026-12-18): a purchase in 3 payments is announced with its count and first due date; when the owner
    // waives interest and moves the unpaid payments later, the Farmer is told how much, and the new first due date.
    [CreditDbFact]
    public async Task Instalment_debt_waived_interest_and_a_reschedule_are_told_to_the_farmer()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e);
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        using var farmer = await host.ClientAsync(e.FarmerUserId, "FARMER", token);

        await OkAsync(await farmer.PostAsJsonAsync("/api/me/cart/items",
            new { storeProductId = e.StoreProductId, productPackagingId = e.PackagingId, quantity = 6L }, token), token);
        var quote = await OkAsync(await farmer.PostAsJsonAsync("/api/me/credit-plans/quote", new { amount = 6_000_000m }, token), token);
        var order = await OkAsync(await farmer.PostAsJsonAsync("/api/me/orders", new
        {
            source = "FARMER_MOBILE", settlementType = "CREDIT", fulfillmentType = "PICKUP",
            creditPlan = new { plan = "INSTALLMENTS", installments = 3, termsAccepted = true, termsKey = quote.GetProperty("termsKey").GetString() },
        }, token), token);
        var orderId = order.GetProperty("id").GetGuid();
        var orderNumber = order.GetProperty("orderNumber").GetString();
        var confirmed = await OkAsync(await owner.PostAsync($"/api/orders/{orderId}/confirm", null, token), token);
        await OkAsync(await owner.PostAsJsonAsync($"/api/orders/{orderId}/pickup", new
        {
            items = new[] { new { orderItemId = confirmed.GetProperty("items")[0].GetProperty("id").GetGuid(), lots = new[] { new { inventoryLotId = e.LotId, baseQuantity = 6L } } } },
        }, token), token);
        await DispatchAsync(host, token);
        List<AgriSage.Domain.Features.Debt.Entities.DebtEntry> Debts()
        {
            using var scope = e.Scope();
            return scope.ServiceProvider.GetRequiredService<AgriSage.Infrastructure.Persistence.AgriSageDbContext>()
                .DebtEntries.AsNoTracking().Where(x => x.OrderId == orderId).OrderBy(x => x.InstallmentNumber).ToList();
        }
        var debts = Debts();
        Assert.Equal($"Bạn có khoản nợ mới 6.000.000 đ của đơn {orderNumber}, trả 3 kỳ, kỳ đầu hạn {debts[0].DueDate:dd/MM/yyyy}. Vui lòng xem chi tiết công nợ.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_CREATED", token)));

        // Ten days after the first due date: the first payment owes in-term and late interest; the owner waives all of it.
        var today = DateOnly.FromDateTime(host.Clock.UtcNow.UtcDateTime.AddHours(7));
        host.Clock.Advance(TimeSpan.FromDays(debts[0].DueDate.DayNumber - today.DayNumber + 10));
        using (var scope = host.App.Services.CreateScope())
            foreach (var account in await scope.ServiceProvider.GetRequiredService<AgriSage.Application.Features.Debt.DebtInterestJob>().DueAccountsAsync(token))
            {
                using var run = host.App.Services.CreateScope();
                await run.ServiceProvider.GetRequiredService<AgriSage.Application.Features.Debt.DebtInterestJob>().AccrueAsync(account, token);
            }
        var first = Debts()[0];
        var interest = first.InterestOutstanding + first.OverdueInterestOutstanding;
        Assert.True(interest > 0, $"interest {interest}");
        var waived = await OkAsync(await owner.PostAsJsonAsync($"/api/debt-entries/{first.Id}/waive-interest",
            new { amount = interest, reason = "Khách gặp khó khăn", reasonCode = "KHO_KHAN", operationKey = Guid.NewGuid() }, token), token);
        await DispatchAsync(host, token);
        Assert.Equal($"Cửa hàng đã miễn {Vnd(interest)} tiền lãi của khoản nợ của đơn {orderNumber}, "
            + $"số còn nợ {Vnd(waived.GetProperty("outstandingAmount").GetDecimal())}. Vui lòng xem chi tiết công nợ.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_REDUCED", token)));

        // The owner moves the unpaid payments 2 months later without interest for the added months.
        await OkAsync(await owner.PostAsJsonAsync($"/api/debt-entries/{first.Id}/reschedule",
            new { months = 2, chargeInterest = false, reason = "Mất mùa do mưa trái vụ", reasonCode = "MAT_MUA" }, token), token);
        await DispatchAsync(host, token);
        Assert.Equal($"Cửa hàng đã lùi lịch trả góp của đơn {orderNumber} thêm 2 tháng, kỳ gần nhất hạn {debts[0].DueDate.AddMonths(2):dd/MM/yyyy}. "
            + "Các tháng lùi thêm không tính lãi. Vui lòng xem lịch trả mới.",
            Assert.Single(await MessagesAsync(farmer, "DEBT_DUE_DATE_CHANGED", token)));
    }

    private static string Vnd(decimal amount) => amount.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " đ";

    private static async Task<List<string>> MessagesAsync(HttpClient client, string type, CancellationToken token) =>
        (await OkAsync(await client.GetAsync("/api/me/notifications?pageSize=100", token), token)).GetProperty("items")
        .EnumerateArray().Where(n => n.GetProperty("notificationType").GetString() == type)
        .Select(n => n.GetProperty("message").GetString()!).ToList();

    // What the background worker does: take the due outbox events and dispatch each in its own scope.
    private static async Task<int> DispatchAsync(EndToEndHost host, CancellationToken token)
    {
        List<Guid> due;
        using (var scope = host.App.Services.CreateScope())
            due = await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DueAsync(500, token);
        foreach (var id in due)
        {
            using var scope = host.App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<NotificationDispatcher>().DispatchAsync(id, token);
        }
        return due.Count;
    }

    private static async Task<List<string>> TypesAsync(HttpClient client, CancellationToken token) =>
        (await OkAsync(await client.GetAsync("/api/me/notifications?pageSize=100", token), token)).GetProperty("items")
        .EnumerateArray().Select(n => n.GetProperty("notificationType").GetString()!).ToList();

    private static async Task<long> UnreadAsync(HttpClient client, CancellationToken token) =>
        (await OkAsync(await client.GetAsync("/api/me/notifications/unread-count", token), token)).GetProperty("count").GetInt64();
}
