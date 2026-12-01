using AgriSage.Application.Common;
using AgriSage.Application.Features.Auth.Dtos.Requests;
using AgriSage.Application.Features.Auth.Validators;
using AgriSage.Application.Features.Returns;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using static AgriSage.UnitTests.Domain.Features.Products.CatalogTestData;

namespace AgriSage.UnitTests;

// Regression cases replacing the five former simulated failures in Report5.
// ReportCase identifies the function and UTCID used by the workbook.
public sealed class Report5RegressionTests
{
    [Fact]
    [Trait("ReportCase", "FO02/UTCID09")]
    public void D01_Email_with_two_leading_spaces_is_trimmed()
    {
        Assert.Equal("farmer@example.com", ContactNormalizer.NormalizeEmail("  farmer@example.com"));
    }

    [Fact]
    [Trait("ReportCase", "FO13/UTCID14")]
    public void D02_Reserving_81_when_only_80_are_available_is_rejected_without_mutation()
    {
        var today = new DateOnly(2026, 11, 27);
        var lot = new InventoryLot(Guid.NewGuid(), "REPORT-D02", expiryDate: today.AddMonths(6));
        lot.ReceiveStock(100, 1000m);
        lot.Reserve(20, today);
        var costBefore = (lot.Balance.TotalCostValue, lot.Balance.AverageUnitCost);

        Assert.Throws<DomainException>(() => lot.Reserve(81, today));

        Assert.Equal(100, lot.Balance.QuantityOnHand);
        Assert.Equal(20, lot.Balance.QuantityReserved);
        Assert.Equal(80, lot.Balance.AvailableQuantity);
        Assert.Equal(costBefore, (lot.Balance.TotalCostValue, lot.Balance.AverageUnitCost));
    }

    [Fact]
    [Trait("ReportCase", "FO04/UTCID12")]
    public void D03_Empty_login_identifier_is_rejected()
    {
        var result = new LoginRequestValidator().Validate(new LoginRequest("", "Abc12345!"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == "Identifier");
    }

    [Fact]
    [Trait("ReportCase", "FO20/UTCID10")]
    public void D04_Zero_cart_quantity_is_rejected_without_adding_an_item()
    {
        var cart = new Cart(Guid.NewGuid(), Guid.NewGuid());
        var (product, _, box) = CreateProductWithPackagings();
        var storeProduct = CreateStoreProduct(product);

        Assert.Throws<DomainException>(() => cart.SetItemQuantity(storeProduct, box, 0));

        Assert.Empty(cart.Items);

        var existing = cart.SetItemQuantity(storeProduct, box, 2);
        Assert.Throws<DomainException>(() => cart.SetItemQuantity(storeProduct, box, 0));
        Assert.Same(existing, Assert.Single(cart.Items));
        Assert.Equal(2, existing.Quantity);
    }

    [Fact]
    [Trait("ReportCase", "FO24/UTCID14")]
    public void D05_Zero_cash_refund_amount_is_rejected()
    {
        var result = new RefundRequestValidator().Validate(new RefundRequest("CASH", 0m, Guid.NewGuid()));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == "Amount");
    }
}
