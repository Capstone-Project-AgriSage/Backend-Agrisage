using AgriSage.Application.Features.Returns;

namespace AgriSage.UnitTests.Application.Returns;

public class ReturnInspectionResponsibilityTests
{
    [Fact]
    public void Confirming_store_responsibility_for_expiry_requires_a_note()
    {
        var validator = new ReturnInspectionRequestValidator();
        Assert.False(validator.Validate(new ReturnInspectionRequest("EXPIRED", StoreResponsible: true)).IsValid);
        Assert.True(validator.Validate(new ReturnInspectionRequest("EXPIRED", "Đã đối chiếu hạn dùng khi giao", true)).IsValid);
        Assert.True(validator.Validate(new ReturnInspectionRequest("EXPIRED", "Hết hạn sau thời gian khách giữ", false)).IsValid);
        Assert.False(validator.Validate(new ReturnInspectionRequest("EXPIRED", new string('x', 1000), true)).IsValid);
    }
}
