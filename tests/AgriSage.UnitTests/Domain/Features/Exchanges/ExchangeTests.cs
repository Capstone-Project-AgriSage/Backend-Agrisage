using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Returns.Entities;
using static AgriSage.UnitTests.Domain.Features.Orders.OrderTestData;

namespace AgriSage.UnitTests.Domain.Features.Exchanges;

public class ExchangeTests
{
    [Fact]
    public void All_customer_damaged_goods_reject_the_exchange_without_a_replacement_or_credit()
    {
        var (o, item) = CreateConfirmedOrderWithItem(); o.RecordFulfillment(item.Id, BaseQuantity, StaffId, Now);
        var r = new SalesReturn(o, "RT-REFUSED", StaffId, Now);
        var line = r.AddItem(o, item, 6, 0, Guid.NewGuid(), "DAMAGED_PRODUCT", originalStockMovementItemId: Guid.NewGuid());
        var e = new SalesExchange(r, Guid.NewGuid(), new string('B', 64), StaffId, "Customer request");
        e.AddReplacement(item); e.Approve(); r.Approve(StaffId, Now); e.Receive(); r.MarkReceived(StaffId, Now);
        Assert.Throws<DomainException>(() => e.RejectAfterInspection(r));
        r.InspectItem(line.Id, AgriSage.Domain.Features.Returns.Enums.ReturnConditionStatus.Damaged, "Customer damage.");
        r.CompleteInspection(StaffId, Now, 0m);
        e.RejectAfterInspection(r);
        Assert.Equal(ExchangeStatus.Rejected, e.Status);
        Assert.Null(e.Difference); Assert.Null(e.ReplacementOrderId);
        Assert.Throws<DomainException>(() => e.FinishInspection(0m));
    }
    private static (SalesExchange E, AgriSage.Domain.Features.Orders.Entities.Order O) Create()
    {
        var (o, item) = CreateConfirmedOrderWithItem(); o.RecordFulfillment(item.Id, BaseQuantity, StaffId, Now);
        var r = new SalesReturn(o, "RT-TEST", StaffId, Now);
        var e = new SalesExchange(r, Guid.NewGuid(), new string('A', 64), StaffId, "Wrong product");
        e.AddReplacement(item); return (e, o);
    }
    [Theory]
    [InlineData(0, 240000)]
    [InlineData(200000, 40000)]
    [InlineData(240000, 0)]
    [InlineData(300000, -60000)]
    public void Settlement_uses_paid_return_credit_and_keeps_signed_difference(decimal credit, decimal difference)
    {
        var (e, o) = Create(); e.Approve(); e.Receive(); e.FinishInspection(credit);
        Assert.Equal(difference, e.Difference); Assert.Equal(ExchangeStatus.ReadyToComplete, e.Status);
        Assert.Throws<DomainException>(() => e.Complete(o, difference + 1, "Receipt", Now));
        Assert.Throws<DomainException>(() => e.Cancel());
    }
    [Fact]
    public void Goods_cannot_be_released_before_inspection_and_terminal_states_cannot_be_reused()
    {
        var (e, o) = Create(); Assert.Throws<DomainException>(() => e.Receive());
        e.Approve(); Assert.Throws<DomainException>(() => e.Complete(o, 0, "Receipt", Now));
        e.Cancel(); Assert.Throws<DomainException>(() => e.Approve()); Assert.Throws<DomainException>(() => e.Receive());
        var (rejected, _) = Create(); rejected.Reject(); Assert.Throws<DomainException>(() => rejected.Approve());
    }
    [Fact]
    public void Completion_requires_a_distinct_matching_customer_and_value_and_is_terminal()
    {
        var (e, original) = Create(); e.Approve(); e.Receive(); e.FinishInspection(e.ReplacementAmount);
        // The original completed order is never a replacement document.
        Assert.Throws<DomainException>(() => e.Complete(original, 0, "Receipt", Now));
    }

    // Exchange at home (EXCHANGES.md): method and refund choice, before the goods are received.
    [Fact]
    public void An_exchange_is_in_store_by_default_and_at_home_defaults_to_cash_on_delivery()
    {
        var (e, _) = Create();
        Assert.Equal(ExchangeMethod.InStore, e.Method); Assert.Null(e.RefundMethod);
        e.ChooseMethod(ExchangeMethod.AtHome);
        Assert.Equal(ExchangeMethod.AtHome, e.Method); Assert.Equal(ExchangeRefundMethod.CashOnDelivery, e.RefundMethod);
        Assert.Null(e.RefundBankName);
    }

    [Fact]
    public void A_bank_transfer_refund_keeps_valid_trimmed_bank_details_and_in_store_clears_them()
    {
        var (e, _) = Create();
        e.ChooseMethod(ExchangeMethod.AtHome, ExchangeRefundMethod.BankTransfer, " Vietcombank ", " 0123456789 ", " NGUYEN VAN A ");
        Assert.Equal(("Vietcombank", "0123456789", "NGUYEN VAN A"), (e.RefundBankName, e.RefundBankAccountNumber, e.RefundBankAccountHolder));
        e.Approve();
        e.ChooseMethod(ExchangeMethod.InStore);
        Assert.Equal(ExchangeMethod.InStore, e.Method);
        Assert.Null(e.RefundMethod); Assert.Null(e.RefundBankName); Assert.Null(e.RefundBankAccountNumber); Assert.Null(e.RefundBankAccountHolder);
    }

    [Theory]
    [InlineData(null, "0123456789", "A")]
    [InlineData("VCB", "12345", "A")]
    [InlineData("VCB", "01234567AB", "A")]
    [InlineData("VCB", "0123456789", " ")]
    public void A_bank_transfer_refund_needs_complete_valid_bank_details(string? bank, string account, string holder)
    {
        var (e, _) = Create();
        Assert.Throws<DomainException>(() => e.ChooseMethod(ExchangeMethod.AtHome, ExchangeRefundMethod.BankTransfer, bank, account, holder));
        Assert.Equal(ExchangeMethod.InStore, e.Method);
    }

    [Fact]
    public void Refund_choices_belong_to_at_home_only_and_the_method_is_fixed_once_the_goods_are_received()
    {
        var (e, _) = Create();
        Assert.Throws<DomainException>(() => e.ChooseMethod(ExchangeMethod.InStore, ExchangeRefundMethod.CashOnDelivery));
        Assert.Throws<DomainException>(() => e.ChooseMethod(ExchangeMethod.AtHome, ExchangeRefundMethod.CashOnDelivery, "VCB", "0123456789", "A"));
        e.ChooseMethod(ExchangeMethod.AtHome); e.Approve(); e.Receive();
        Assert.Throws<DomainException>(() => e.ChooseMethod(ExchangeMethod.InStore));
    }
}
