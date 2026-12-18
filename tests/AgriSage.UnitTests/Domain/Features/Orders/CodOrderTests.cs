using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using static AgriSage.UnitTests.Domain.Features.Orders.OrderTestData;

namespace AgriSage.UnitTests.Domain.Features.Orders;

public sealed class CodOrderTests
{
    [Fact] public void Cod_requires_delivery() => Assert.Throws<DomainException>(() => CreateOrder(settlementType: SettlementType.Cod));

    [Fact]
    public void Delivered_cod_waits_for_sufficient_customer_payment()
    {
        var (order, item) = CreateOrderWithItem(FulfillmentType.Delivery, SettlementType.Cod);
        order.Confirm(StaffId, Now);
        order.MarkOutForDelivery();
        order.RecordFulfillment(item.Id, item.BaseQuantity, StaffId, Now);
        order.AwaitCodPayment();
        Assert.Equal(OrderStatus.PartiallyFulfilled, order.Status);
        order.CompleteCodIfPaid(order.TotalAmount - 1, StaffId, Now);
        Assert.Equal(OrderStatus.PartiallyFulfilled, order.Status);
        order.CompleteCodIfPaid(order.TotalAmount, StaffId, Now);
        Assert.Equal(OrderStatus.Completed, order.Status);
    }

    [Fact]
    public void Fully_paid_cod_with_goods_still_open_cannot_complete()
    {
        var (order, _) = CreateOrderWithItem(FulfillmentType.Delivery, SettlementType.Cod);
        order.Confirm(StaffId, Now);
        order.MarkOutForDelivery();
        order.CompleteCodIfPaid(order.TotalAmount, StaffId, Now);
        Assert.Equal(OrderStatus.OutForDelivery, order.Status);
    }

    [Fact]
    public void Cash_remittance_may_be_partial_but_never_exceed_cash_collected()
    {
        var collection = new CodCollection(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100, StaffId, Now);
        collection.Remit(40);
        Assert.Equal(40, collection.RemittedAmount);
        Assert.Throws<DomainException>(() => collection.Remit(61));
        Assert.Throws<DomainException>(() => collection.Remit(0));
        collection.Remit(60);
        Assert.Equal(collection.Amount, collection.RemittedAmount);
    }
}
