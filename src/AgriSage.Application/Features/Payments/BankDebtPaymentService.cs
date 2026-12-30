using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Features.Customers;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Payments;

public sealed record BankDebtPaymentRequest(Guid FarmerProfileId, decimal Amount,
    DateTimeOffset? PaymentDate = null, string? Note = null, string? Reference = null, Guid? OperationKey = null, string? BankTransactionCode = null, string? ProofFileUrl = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? ExpectedVersion = null);
public sealed record RejectDebtPaymentRequest(string Reason);
public sealed class BankDebtPaymentRequestValidator : AbstractValidator<BankDebtPaymentRequest>
{
    public BankDebtPaymentRequestValidator()
    {
        RuleFor(r => r.FarmerProfileId).NotEmpty();
        RuleFor(r => r.Amount).Must(a => a > 0 && Credit.CreditMoney.Valid(a));
        RuleFor(r => r.Note).MaximumLength(1000);
        RuleFor(r => r.Reference).MaximumLength(150);
        RuleFor(r => r.BankTransactionCode).NotEmpty().MaximumLength(150);
        RuleFor(r => r.ProofFileUrl).MaximumLength(1000).Must(Texts.IsHttpsUrl).When(r => !string.IsNullOrWhiteSpace(r.ProofFileUrl));
    }
}
public sealed class RejectDebtPaymentRequestValidator : AbstractValidator<RejectDebtPaymentRequest>
{
    public RejectDebtPaymentRequestValidator() => RuleFor(r => r.Reason).NotEmpty().MaximumLength(1000);
}
public interface IBankDebtPaymentService
{
    Task<PaymentResponse> RecordAsync(BankDebtPaymentRequest request, CancellationToken token);
    Task<PaymentResponse> ConfirmAsync(Guid id, CancellationToken token, string? bankTransactionCode = null, long? expectedVersion = null);
    Task<PaymentResponse> RejectAsync(Guid id, RejectDebtPaymentRequest request, CancellationToken token);
}

// Manual incoming bank receipts share the existing Payment aggregate and allocation pipeline.
public sealed class BankDebtPaymentService(IAgriSageDbContext db, IRowLockService locks, CustomerWrites access,
    IDateTimeProvider clock, PaymentAllocator allocator, PaymentQueries queries, AuditTrail audit) : IBankDebtPaymentService
{
    public async Task<PaymentResponse> RecordAsync(BankDebtPaymentRequest request, CancellationToken token)
    {
        var actor = access.Actor();
        var store = await ActiveStore.GetIdAsync(db, token);
        var at = request.PaymentDate?.ToUniversalTime() ?? clock.UtcNow;
        if (at > clock.UtcNow) throw new BusinessRuleException("Payment date cannot be in the future.");
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var replay = request.OperationKey is { } key
            ? new FinancialWriteReplay<BankDebtPaymentRequest>(db, store, actor, "BANK_DEBT_RECEIPT", key, request) : null;
        if (replay is not null && await replay.FindAsync(token) is { } previous)
            return await queries.GetAsync(previous.ResultId, null, token);
        var bankCode = string.IsNullOrWhiteSpace(request.BankTransactionCode) ? null : request.BankTransactionCode.Trim().ToUpperInvariant();
        if (bankCode is not null && await db.Payments.AnyAsync(p => p.StoreId == store && p.BankTransactionCode == bankCode, token))
            throw new ConflictException("This bank transaction code was already recorded.");
        await locks.LockFarmerProfileAsync(request.FarmerProfileId, token);
        await access.FindAsync(request.FarmerProfileId, token);
        var account = await db.DebtAccounts.Where(a => a.StoreId == store && a.FarmerProfileId == request.FarmerProfileId)
            .Select(a => new { a.CurrentBalance, a.Version }).SingleOrDefaultAsync(token);
        if (request.ExpectedVersion is { } expected && expected != account?.Version)
            throw new ConflictException("Sổ nợ đã thay đổi. Kiểm tra lại trước khi ghi chuyển khoản.");
        var balance = account?.CurrentBalance ?? 0m;
        if (request.Amount <= 0 || request.Amount > balance) throw new BusinessRuleException("Payment must be positive and within current outstanding debt.");
        var number = await DocumentNumbers.NextAsync(db.Payments.IgnoreQueryFilters().AsNoTracking().Where(p => p.StoreId == store)
            .Select(p => p.PaymentNumber), DocumentNumbers.Payment, BusinessCalendar.Today(clock.UtcNow), token);
        var payment = new Payment(store, number, PaymentContext.DebtRepayment, PaymentMethod.BankTransfer,
            request.Amount, at, request.FarmerProfileId, actor, Texts.Clean(request.Note));
        payment.SetBankTransferReference(request.Reference);
        payment.SetBankTransactionCode(bankCode);
        payment.SetBankTransferProof(request.ProofFileUrl);
        db.Payments.Add(payment);
        replay?.Record(payment.Id, clock.UtcNow);
        audit.Record("DEBT_PAYMENT_RECORDED", "PAYMENT", payment.Id, store,
            newValues: new { payment.Amount, request.Reference, payment.BankTransactionCode, payment.ProofFileUrl, payment.PayerFarmerProfileId, Status = "PENDING" });
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(payment.Id, null, token);
    }

    public Task<PaymentResponse> ConfirmAsync(Guid id, CancellationToken token, string? bankTransactionCode = null, long? expectedVersion = null) => MutateAsync(id, null, token, bankTransactionCode, expectedVersion);
    public Task<PaymentResponse> RejectAsync(Guid id, RejectDebtPaymentRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Reason)) throw new BusinessRuleException("Rejection requires a reason.");
        return MutateAsync(id, request.Reason.Trim(), token);
    }

    private async Task<PaymentResponse> MutateAsync(Guid id, string? rejectReason, CancellationToken token, string? bankTransactionCode = null, long? expectedVersion = null)
    {
        var actor = await access.OwnerActorAsync(rejectReason is null ? "BANK_PAYMENTS.CONFIRM" : "BANK_PAYMENTS.REJECT", token);
        var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        await locks.LockPaymentAsync(id, token);
        var payment = await db.Payments.Include(p => p.Allocations).SingleOrDefaultAsync(p => p.Id == id && p.StoreId == store, token)
            ?? throw new NotFoundException("Payment", id);
        if (payment.PaymentMethod != PaymentMethod.BankTransfer || payment.PaymentContext != PaymentContext.DebtRepayment)
            throw new BusinessRuleException("Only bank debt receipts use manual confirmation or rejection.");
        var verifiedCode = string.IsNullOrWhiteSpace(bankTransactionCode) ? null : bankTransactionCode.Trim().ToUpperInvariant();
        if (rejectReason is null && verifiedCode is not null && payment.BankTransactionCode is { } existingCode && verifiedCode != existingCode)
            throw new ConflictException("The receipt already has a different bank transaction code.");
        if (rejectReason is null && payment.Status == PaymentStatus.Paid && verifiedCode is not null && payment.BankTransactionCode is null)
            throw new ConflictException("A posted receipt cannot acquire or change its bank transaction code.");
        if (rejectReason == null && payment.Status == PaymentStatus.Paid)
        {
            await tx.CommitAsync(token);
            return await queries.GetAsync(id, null, token);
        }
        if (payment.Status != PaymentStatus.Pending) throw new BusinessRuleException("Only pending payments can be reviewed.");
        if (rejectReason == null)
        {
            if (payment.BankTransactionCode is null)
            {
                if (verifiedCode is null) throw new BusinessRuleException("Verify and supply the bank transaction code before confirming this receipt.");
                if (await db.Payments.AnyAsync(p => p.StoreId == store && p.Id != id && p.BankTransactionCode == verifiedCode, token))
                    throw new ConflictException("This bank transaction code was already recorded.");
                payment.SetBankTransactionCode(verifiedCode);
            }
            await locks.LockFarmerProfileAsync(payment.PayerFarmerProfileId!.Value, token);
            if (expectedVersion.HasValue && !await db.DebtAccounts.AnyAsync(a => a.StoreId == store &&
                a.FarmerProfileId == payment.PayerFarmerProfileId && a.Version == expectedVersion, token))
                throw new ConflictException("Sổ nợ đã thay đổi. Xem lại phân bổ trước khi xác nhận.");
            payment.MarkPaid(PaymentConfirmationSource.Staff, clock.UtcNow, actor);
            await allocator.AllocateAsync(payment, null, null, actor, token);
        }
        else payment.MarkFailed(clock.UtcNow);
        audit.Record(rejectReason == null ? "DEBT_PAYMENT_CONFIRMED" : "DEBT_PAYMENT_REJECTED", "PAYMENT", id, store,
            newValues: new { payment.Amount, payment.BankTransactionCode, Status = EnumText.Format(payment.Status) }, reason: rejectReason);
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await queries.GetAsync(id, null, token);
    }
}
