using AgriSage.Application.Features.Exchanges;
using AgriSage.Application.Features.Returns;

namespace AgriSage.UnitTests.Application.Exchanges;

public class ExchangeValidationTests
{
    [Fact]
    public void Counter_creation_may_wait_for_replacement_selection_but_at_home_creation_still_needs_it()
    {
        var id = Guid.NewGuid();
        var request = new CreateExchangeRequest(id, Guid.NewGuid(), "Đổi tại quầy", [new(id, 1, "OTHER", OriginalStockMovementItemId: id)], []);
        var validator = new CreateExchangeRequestValidator();
        Assert.True(validator.Validate(request).IsValid);
        var atHome = request with { Method = "AT_HOME", PickupAddress = new("Nguyen Van A", "0912345678", "Ap 3", "Can Tho") };
        Assert.Contains(validator.Validate(atHome).Errors, error => error.PropertyName == "Replacements");
    }

    [Fact]
    public void Transfer_refund_requires_photo_but_reference_is_optional()
    {
        var validator = new CompleteExchangeRefundRequestValidator();
        Assert.True(validator.Validate(new CompleteExchangeRefundRequest(null, "https://cdn.test/photo.png")).IsValid);
        Assert.True(validator.Validate(new CompleteExchangeRefundRequest("", "https://cdn.test/photo.png")).IsValid);
        Assert.False(validator.Validate(new CompleteExchangeRefundRequest("BANK-REF", "")).IsValid);
        Assert.False(validator.Validate(new CompleteExchangeRefundRequest(new string('x', 201), "https://cdn.test/photo.png")).IsValid);
    }

    [Fact]
    public void Replacement_check_rejects_empty_duplicate_and_invalid_quantities()
    {
        var id = Guid.NewGuid(); var validator = new CheckExchangeReplacementsRequestValidator();
        Assert.True(validator.Validate(new CheckExchangeReplacementsRequest(id, [new(id, id, 1)])).IsValid);
        Assert.False(validator.Validate(new CheckExchangeReplacementsRequest(id, [])).IsValid);
        Assert.False(validator.Validate(new CheckExchangeReplacementsRequest(id, [new(id, id, 0)])).IsValid);
        Assert.False(validator.Validate(new CheckExchangeReplacementsRequest(id, [new(id, id, 1111111111)])).IsValid);
        Assert.False(validator.Validate(new CheckExchangeReplacementsRequest(id, [new(id, id, 1), new(id, id, 1)])).IsValid);
    }
    [Fact]
    public void Invalid_sources_duplicate_replacements_and_empty_reason_are_rejected()
    {
        var id = Guid.NewGuid();
        var request = new CreateExchangeRequest(id, Guid.NewGuid(), "Reason", [new(id, 1, "OTHER", OriginalStockMovementItemId: id)], [new(id, id, 1)]);
        var validator = new CreateExchangeRequestValidator(); Assert.True(validator.Validate(request).IsValid);
        Assert.False(validator.Validate(request with { Reason = " " }).IsValid);
        Assert.False(validator.Validate(request with { RequestKey = Guid.Empty }).IsValid);
        Assert.False(validator.Validate(request with { Replacements = [new(id,id,1), new(id,id,1)] }).IsValid);
        Assert.False(validator.Validate(request with { Items = [new(id, 1, "OTHER")] }).IsValid);
        Assert.False(validator.Validate(request with { Replacements = [null!] }).IsValid);
    }
    [Fact]
    public void Settlement_rejects_fractional_money_bad_lots_and_nonphysical_refund_method()
    {
        var id = Guid.NewGuid(); var validator = new CompleteExchangeRequestValidator();
        var valid = new CompleteExchangeRequest(-10m, "Receipt", [new(id,id,1)]);
        Assert.True(validator.Validate(valid).IsValid);
        Assert.False(validator.Validate(valid with { ConfirmedDifference = decimal.MinValue }).IsValid);
        Assert.False(validator.Validate(valid with { ConfirmedDifference = 0.001m }).IsValid);
        Assert.False(validator.Validate(valid with { Lots = [new(id,id,1), new(id,id,1)] }).IsValid);
        Assert.False(validator.Validate(valid with { Lots = [null!] }).IsValid);
        Assert.False(new RefundRequestValidator().Validate(new RefundRequest("EXCHANGE_CREDIT", 10m)).IsValid);
    }

    // Exchange at home: AT_HOME without lots and with an optional reference; sent but blank or empty stays invalid.
    [Fact]
    public void Settlement_lets_an_exchange_at_home_omit_lots_and_reference()
    {
        var validator = new CompleteExchangeRequestValidator();
        Assert.True(validator.Validate(new CompleteExchangeRequest(-10m)).IsValid);
        Assert.True(validator.Validate(new CompleteExchangeRequest(-10m, "CK-123", RefundProofUrl: "https://cdn/x.jpg")).IsValid);
        Assert.False(validator.Validate(new CompleteExchangeRequest(-10m, " ")).IsValid);
        Assert.False(validator.Validate(new CompleteExchangeRequest(-10m, Lots: [])).IsValid);
    }

    [Fact]
    public void Create_at_home_needs_one_address_and_bank_details_only_for_a_transfer()
    {
        var id = Guid.NewGuid(); var validator = new CreateExchangeRequestValidator();
        var address = new AgriSage.Application.Features.Orders.DeliveryAddressRequest("Nguyen Van A", "0912345678", "Ap 3", "Can Tho");
        var bank = new ExchangeRefundBankRequest("Vietcombank", "0123456789", "NGUYEN VAN A");
        var request = new CreateExchangeRequest(id, Guid.NewGuid(), "Reason", [new(id, 1, "OTHER", OriginalStockMovementItemId: id)],
            [new(id, id, 1)], Method: "AT_HOME", PickupAddressId: id);
        Assert.True(validator.Validate(request).IsValid);
        Assert.True(validator.Validate(request with { PickupAddressId = null, PickupAddress = address }).IsValid);
        Assert.True(validator.Validate(request with { RefundMethod = "BANK_TRANSFER", RefundBank = bank }).IsValid);
        Assert.False(validator.Validate(request with { PickupAddressId = null }).IsValid);
        Assert.False(validator.Validate(request with { PickupAddress = address }).IsValid);
        Assert.False(validator.Validate(request with { PickupAddressId = null, PickupAddress = address with { RecipientPhone = "123" } }).IsValid);
        Assert.False(validator.Validate(request with { RefundMethod = "BANK_TRANSFER" }).IsValid);
        Assert.False(validator.Validate(request with { RefundBank = bank }).IsValid);
        Assert.False(validator.Validate(request with { RefundMethod = "BANK_TRANSFER", RefundBank = bank with { AccountNumber = "12AB56" } }).IsValid);
        Assert.False(validator.Validate(request with { Method = "DRONE" }).IsValid);
        Assert.False(validator.Validate(request with { RefundMethod = "PAYOS" }).IsValid);
        // In store: no address, no refund choice.
        Assert.False(validator.Validate(request with { Method = null }).IsValid);
        Assert.True(validator.Validate(request with { Method = null, PickupAddressId = null }).IsValid);
    }

    [Fact]
    public void A_method_change_may_keep_the_address_while_staying_at_home()
    {
        var validator = new ExchangeMethodRequestValidator();
        Assert.True(validator.Validate(new ExchangeMethodRequest("AT_HOME", RefundMethod: "CASH_ON_DELIVERY")).IsValid);
        Assert.True(validator.Validate(new ExchangeMethodRequest("IN_STORE")).IsValid);
        Assert.False(validator.Validate(new ExchangeMethodRequest("IN_STORE", RefundMethod: "CASH_ON_DELIVERY")).IsValid);
        Assert.False(validator.Validate(new ExchangeMethodRequest("")).IsValid);
    }
}
