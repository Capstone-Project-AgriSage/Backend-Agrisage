using AgriSage.Application.Features.Payments;
using AgriSage.Domain.Common.Exceptions;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;

namespace AgriSage.UnitTests.Domain.Features.Payments;

public class BankDebtProofTests
{
    private const string Url = "https://cdn.example.com/proofs/2026/12/0123456789abcdef0123456789abcdef.png";
    private static Payment Receipt(PaymentMethod method = PaymentMethod.BankTransfer) =>
        new(Guid.NewGuid(), "PAY-PROOF", PaymentContext.DebtRepayment, method, 100_000m, DateTimeOffset.UtcNow, Guid.NewGuid());

    [Fact]
    public void Attaching_evidence_keeps_receipt_pending_and_unallocated_and_survives_confirmation()
    {
        var payment = Receipt();
        payment.SetBankTransferProof(" " + Url + " ");
        Assert.Equal(Url, payment.ProofFileUrl);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Empty(payment.Allocations);
        Assert.Null(payment.ConfirmedAt);
        payment.MarkPaid(PaymentConfirmationSource.Staff, DateTimeOffset.UtcNow, Guid.NewGuid());
        Assert.Equal(Url, payment.ProofFileUrl);
        Assert.Throws<DomainException>(() => payment.SetBankTransferProof(null));
    }

    [Fact]
    public void Cash_and_order_payments_cannot_attach_bank_debt_evidence()
    {
        Assert.Throws<DomainException>(() => Receipt(PaymentMethod.Cash).SetBankTransferProof(Url));
        var order = new Payment(Guid.NewGuid(), "PAY-ORDER", PaymentContext.OrderPayment, PaymentMethod.BankTransfer,
            100_000m, DateTimeOffset.UtcNow, orderId: Guid.NewGuid());
        Assert.Throws<DomainException>(() => order.SetBankTransferProof(Url));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://example.com/proof.png")]
    [InlineData("/local/proof.png")]
    public void Unsafe_links_are_rejected_by_request_and_domain(string url)
    {
        var request = new BankDebtPaymentRequest(Guid.NewGuid(), 100_000m, BankTransactionCode: "TX-PROOF", ProofFileUrl: url);
        Assert.False(new BankDebtPaymentRequestValidator().Validate(request).IsValid);
        Assert.Throws<DomainException>(() => Receipt().SetBankTransferProof(url));
    }

    [Fact]
    public void Legacy_clients_and_receipts_may_have_no_photo_and_bank_code_is_still_required()
    {
        var request = new BankDebtPaymentRequest(Guid.NewGuid(), 100_000m, BankTransactionCode: "TX-PROOF");
        var validator = new BankDebtPaymentRequestValidator();
        Assert.True(validator.Validate(request).IsValid);
        Assert.True(validator.Validate(request with { ProofFileUrl = Url }).IsValid);
        Assert.False(validator.Validate(request with { BankTransactionCode = null, ProofFileUrl = Url }).IsValid);
        Assert.False(validator.Validate(request with { ProofFileUrl = Url + new string('x', 1000) }).IsValid);
        Assert.Null(Receipt().ProofFileUrl);
    }
}
