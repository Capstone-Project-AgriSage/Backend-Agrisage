using AgriSage.Application.Features.Permissions;

namespace AgriSage.UnitTests;

public class ExchangeStaffPermissionTests
{
    [Theory]
    [InlineData("EXCHANGES.APPROVE")]
    [InlineData("EXCHANGES.COMPLETE_INSPECTION")]
    [InlineData("EXCHANGES.COMPLETE")]
    public void Sales_staff_can_finish_the_exchange_workflow_by_default(string code)
    {
        var permission = PermissionCatalog.ByCode[code];
        Assert.Contains("SALES_STAFF", permission.DefaultRoles);
        Assert.True(permission.AllowsRole("SALES_STAFF"));
        Assert.False(permission.AllowsRole("FARMER"));
        Assert.False(permission.AllowsRole("DELIVERY_STAFF"));
    }
}
