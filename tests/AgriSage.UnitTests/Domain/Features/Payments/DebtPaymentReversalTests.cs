using AgriSage.Application.Features.Notifications;
using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;

namespace AgriSage.UnitTests.Domain.Features.Payments;

public class DebtPaymentReversalTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 30, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Owner = Guid.NewGuid();

    private static Payment Repayment(PaymentMethod method = PaymentMethod.Cash, string? note = null) =>
        new(Guid.NewGuid(), "PAY-1", PaymentContext.DebtRepayment, method, 500_000m, At, Guid.NewGuid(), Owner, note);

    [Fact]
    public void Reversing_cancels_the_payment_and_every_allocation()
    {
        var payment = Repayment();
        payment.MarkPaid(PaymentConfirmationSource.Staff, At, Owner);
        payment.AllocateToDebtEntry(Guid.NewGuid(), 200_000m, At);
        payment.AllocateToDebtEntry(Guid.NewGuid(), 300_000m, At);

        payment.ReverseMistakenRepayment(Owner, At.AddDays(1), "Nhập nhầm");

        Assert.Equal((PaymentStatus.Cancelled, At.AddDays(1)), (payment.Status, payment.CancelledAt));
        Assert.All(payment.Allocations, a => Assert.Equal((PaymentAllocationStatus.Reversed, "Nhập nhầm", (Guid?)Owner), (a.Status, a.ReversalReason, a.ReversedBy)));
        Assert.Throws<DomainException>(() => payment.ReverseMistakenRepayment(Owner, At, "Lần nữa"));
    }

    [Fact]
    public void Only_a_confirmed_debt_repayment_taken_by_staff_can_be_reversed()
    {
        Assert.Throws<DomainException>(() => Repayment().ReverseMistakenRepayment(Owner, At, "Chưa xác nhận"));

        var online = Repayment(PaymentMethod.PayOs);
        online.MarkPaid(PaymentConfirmationSource.PayOsWebhook, At);
        Assert.Throws<DomainException>(() => online.ReverseMistakenRepayment(Owner, At, "Tiền đã vào"));

        var order = new Payment(Guid.NewGuid(), "PAY-2", PaymentContext.OrderPayment, PaymentMethod.Cash, 1_000m, At, orderId: Guid.NewGuid());
        order.MarkPaid(PaymentConfirmationSource.Staff, At, Owner);
        Assert.Throws<DomainException>(() => order.ReverseMistakenRepayment(Owner, At, "Tiền đơn hàng"));
    }

    // The same transfer is entered again, for the right customer or amount.
    [Fact]
    public void A_reversed_receipt_frees_its_bank_code_and_keeps_it_readable()
    {
        var payment = Repayment(PaymentMethod.BankTransfer, note: new string('x', 1000));
        payment.SetBankTransactionCode("ft-001");
        payment.MarkPaid(PaymentConfirmationSource.Staff, At, Owner);
        payment.ReverseMistakenRepayment(Owner, At, "Nhầm khách");

        Assert.Null(payment.BankTransactionCode);
        Assert.Equal(1000, payment.Note!.Length);
        Assert.EndsWith(" · Mã giao dịch đã nhập: FT-001", payment.Note);
    }

    // Documented on 2026-12-08: a refused or cancelled receipt retains its code.
    [Fact]
    public void A_refused_or_cancelled_receipt_keeps_its_bank_code()
    {
        var (refused, cancelled) = (Repayment(PaymentMethod.BankTransfer), Repayment(PaymentMethod.BankTransfer));
        refused.SetBankTransactionCode("FT-1");
        cancelled.SetBankTransactionCode("FT-2");
        refused.MarkFailed(At);
        cancelled.Cancel(At);
        Assert.Equal(("FT-1", "FT-2"), (refused.BankTransactionCode, cancelled.BankTransactionCode));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Nhập nhầm số tiền", true)]
    public void A_reversal_needs_a_reason(string reason, bool valid) =>
        Assert.Equal(valid, new ReverseDebtPaymentRequestValidator().Validate(new ReverseDebtPaymentRequest(reason)).IsValid);

    [Fact]
    public void The_farmer_reads_the_amount_the_receipt_and_the_reason()
    {
        Assert.True(BusinessNotificationPolicy.Supports("PAYMENT_REVERSED"));
        var (type, title, message) = BusinessNotificationPolicy.Describe("PAYMENT_REVERSED", debtPayment: true,
            facts: new NotificationFacts(Amount: 500_000m, Reason: "Nhập nhầm khách", PaymentNumber: "PAY-1"));
        Assert.Equal(("DEBT_PAYMENT_REVERSED", "Đã hủy ghi nhận khoản trả nợ"), (type, title));
        Assert.Equal("Cửa hàng đã hủy ghi nhận khoản trả nợ 500.000 đ (phiếu PAY-1), số tiền này được cộng lại vào công nợ."
            + " Lý do: Nhập nhầm khách. Vui lòng liên hệ cửa hàng nếu bạn đã trả khoản tiền này.", message);
        Assert.Contains("chưa xác nhận khoản chuyển khoản trả nợ 500.000 đ", BusinessNotificationPolicy.Describe("DEBT_PAYMENT_REJECTED",
            debtPayment: true, facts: new NotificationFacts(Amount: 500_000m, Reason: "Sai mã")).Message);
    }
}
