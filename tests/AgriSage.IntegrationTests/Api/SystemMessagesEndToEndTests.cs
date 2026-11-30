using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgriSage.Domain.Features.Identity.Enums;
using AgriSage.Infrastructure.Messaging;
using AgriSage.IntegrationTests.Infrastructure.Debt;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using static AgriSage.IntegrationTests.Api.EndToEndHost;

namespace AgriSage.IntegrationTests.Api;

// "Tin nhắn hệ thống" end to end (AUTH_NOTIFICATIONS_OPERATIONS.md, 2026-11-30): with the simulated SMS provider, a Farmer's
// phone verification code and password reset code are kept in simulated_sms_messages by the real sender and store, and the
// Admin, only the Admin, reads them. Every call goes through HTTP; the test database is the only one written.
public sealed class SystemMessagesEndToEndTests(StaffHttpTests.StaffApiFactory factory) : IClassFixture<StaffHttpTests.StaffApiFactory>
{
    private const string Phone = "0987650101";

    [CreditDbFact]
    public async Task The_admin_reads_the_codes_the_simulated_sms_sent_and_nobody_else_can()
    {
        var token = TestContext.Current.CancellationToken;
        await using var e = await CreditTestDatabase.StartAsync(token);
        await using var host = Start(factory, e, services =>
        {
            services.RemoveAll<IOptions<MessageDeliveryOptions>>();
            services.AddSingleton(Options.Create(new MessageDeliveryOptions { SmsProvider = "Simulated" }));
        });
        await host.GrantDefaultsAsync(RoleCode.Farmer, "FARMER", token);
        using var anonymous = host.App.CreateClient();

        // A Farmer registers, asks for the phone code, and (signed out) for a password reset code.
        var registered = await OkAsync(await anonymous.PostAsJsonAsync("/api/auth/register",
            new { fullName = "Nông dân tin nhắn", phoneNumber = Phone, email = (string?)null, password = "lua-mua-2026" }, token), token);
        using var farmer = host.App.CreateClient();
        farmer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", registered.GetProperty("accessToken").GetString());
        Assert.Equal(HttpStatusCode.Accepted, (await farmer.PostAsync("/api/auth/phone-verification/request", null, token)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await anonymous.PostAsJsonAsync("/api/auth/forgot-password", new { identifier = Phone }, token)).StatusCode);

        // The Admin sees both, newest first, with their 6-digit codes.
        var adminId = await host.AddMemberAsync(RoleCode.Admin, "ADMIN", "Quản trị viên", token);
        using var admin = await host.ClientAsync(adminId, "ADMIN", token);
        var page = await OkAsync(await admin.GetAsync("/api/admin/system-messages?page=1&pageSize=20", token), token);
        Assert.Equal(2, page.GetProperty("totalCount").GetInt64());
        var items = page.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["PasswordReset", "PhoneVerification"], items.Select(i => i.GetProperty("purpose").GetString()));
        Assert.All(items, item =>
        {
            Assert.Equal(Phone, item.GetProperty("destination").GetString());
            Assert.Matches("^[0-9]{6}$", item.GetProperty("code").GetString()!);
            Assert.Contains(item.GetProperty("code").GetString()!, item.GetProperty("text").GetString());
        });

        // The phone code works: the Farmer confirms with the code the Admin page shows.
        var phoneCode = items.Single(i => i.GetProperty("purpose").GetString() == "PhoneVerification").GetProperty("code").GetString();
        Assert.Equal(HttpStatusCode.NoContent, (await farmer.PostAsJsonAsync("/api/auth/phone-verification/confirm", new { code = phoneCode }, token)).StatusCode);

        // Filter by part of the number (spaces ignored); another number finds nothing.
        Assert.Equal(2, (await OkAsync(await admin.GetAsync("/api/admin/system-messages?phone=650%20101", token), token)).GetProperty("totalCount").GetInt64());
        Assert.Equal(0, (await OkAsync(await admin.GetAsync("/api/admin/system-messages?phone=0911111111", token), token)).GetProperty("totalCount").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/admin/system-messages?pageSize=500", token)).StatusCode);

        // Nobody else: not the Store Owner, not the Farmer, not anonymous.
        using var owner = await host.ClientAsync(e.User.UserId!.Value, "STORE_OWNER", token);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/admin/system-messages", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await farmer.GetAsync("/api/admin/system-messages", token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/system-messages", token)).StatusCode);
    }
}
