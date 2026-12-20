using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Common.Validators;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Products.Enums;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed record PurchasePlanInput(Guid SupplierId, DateOnly ExpectedOn, IReadOnlyList<PurchasePlanLineInput> Lines,
    Guid? OperationKey = null, string? Note = null, bool Commit = false);
public sealed record PurchasePlanLineInput(Guid StoreProductId, Guid ProductPackagingId, long PurchaseQuantity,
    decimal? EstimatedUnitCost = null);
public sealed record PurchasePlanSchedule(DateOnly ExpectedOn);
public sealed record PurchasePlanDecision(string Reason);
public sealed record PurchasePlanListRequest : PaginationRequest
{
    public Guid? StoreProductId { get; init; }
    public bool PendingOnly { get; init; }
    public string? Search { get; init; }
    public string? Status { get; init; }
    public Guid? SupplierId { get; init; }
    public DateOnly? FromDate { get; init; }
    public DateOnly? ToDate { get; init; }
}
public sealed class PurchasePlanListRequestValidator : AbstractValidator<PurchasePlanListRequest>
{
    public PurchasePlanListRequestValidator()
    {
        RuleFor(r => r.StoreProductId).NotEqual(Guid.Empty).When(r => r.StoreProductId.HasValue);
        Include(new PaginationRequestValidator());
        RuleFor(r => r.Search).MaximumLength(100);
        RuleFor(r => r.Status).Must(s => s is null or "" or "DRAFT" or "COMMITTED" or "ORDERED" or "PARTIALLY_RECEIVED" or "COMPLETED" or "CANCELLED" or "PENDING_APPROVAL" or "REJECTED" or "CLOSED_SHORT");
        RuleFor(r => r.ToDate).GreaterThanOrEqualTo(r => r.FromDate).When(r => r.FromDate.HasValue && r.ToDate.HasValue);
    }
}
public sealed record PurchasePlanLineView(Guid StoreProductId, Guid ProductPackagingId, long PurchaseQuantity,
    long ConversionToBase, long OrderedBaseQuantity, long ReceivedBaseQuantity, string ProductName, string Sku,
    string PurchaseUnit, string BaseUnit, decimal? EstimatedUnitCost, StockDisplayPackaging? DisplayPackaging = null)
{
    public long RemainingBaseQuantity => Math.Max(0, OrderedBaseQuantity - ReceivedBaseQuantity);
    public decimal? EstimatedAmount => PurchaseQuantity * EstimatedUnitCost;
}
public sealed record PurchasePlanReceiptLine(Guid StoreProductId, long BaseQuantity, string ProductName, string BaseUnit, long ReplacementBaseQuantity);
public sealed record PurchasePlanReceipt(Guid Id, string ReceiptNumber, string Status, DateTimeOffset ReceivedAt,
    IReadOnlyList<PurchasePlanReceiptLine> Lines, DateTimeOffset? ConfirmedAt);
public sealed record PurchasePlanView(Guid Id, Guid SupplierId, string SupplierName, string Status, DateOnly ExpectedOn,
    DateTimeOffset? OrderedAt, IReadOnlyList<PurchasePlanLineView> Lines, IReadOnlyList<PurchasePlanReceipt> Receipts,
    string PlanNumber, string? Note, DateTimeOffset CreatedAt, string? CreatedByName, DateTimeOffset? CommittedAt, Guid CreatedBy, IReadOnlyList<ApprovalEvent> ApprovalHistory)
{
    public decimal? EstimatedTotal => Lines.All(line => line.EstimatedAmount.HasValue) ? Lines.Sum(line => line.EstimatedAmount) : null;
    public decimal ProgressPercent => Lines.Count == 0 ? 0 : Lines.Average(line => 100m * Math.Min(line.ReceivedBaseQuantity, line.OrderedBaseQuantity) / line.OrderedBaseQuantity);
}
public sealed record PurchasePlanListItem(Guid Id, Guid SupplierId, string SupplierName, string Status, DateOnly ExpectedOn,
    string PlanNumber, int ItemCount, decimal? EstimatedTotal, decimal ProgressPercent, string? CreatedByName);
public sealed record PurchasePlanSummary(long Draft, long Committed, long AwaitingReceipt, long Completed, decimal EstimatedTotal,
    decimal RemainingEstimatedTotal, long DraftsMissingUnitCost, long PendingApproval);
public sealed record PurchasePlanPage(IReadOnlyList<PurchasePlanListItem> Items, int Page, int PageSize,
    long TotalCount, PurchasePlanSummary Summary)
{
    public int TotalPages => (int)Math.Ceiling((decimal)TotalCount / PageSize);
}

public sealed class PurchasePlanService(IAgriSageDbContext context, IRowLockService locks,
    ICurrentUserService currentUser, IDateTimeProvider clock, AuditTrail audit, IPermissionEvaluator permissions)
{
    public async Task<AgriSage.Application.Features.GoodsReceipts.Import.DownloadFile> DownloadOrderAsync(
        Guid id, IPurchaseOrderSpreadsheet spreadsheet, CancellationToken token)
    {
        var plan = await GetAsync(id, token);
        if (plan.Status is not ("COMMITTED" or "ORDERED" or "PARTIALLY_RECEIVED" or "COMPLETED" or "CLOSED_SHORT"))
            throw new ConflictException("Chỉ tải đơn đặt hàng từ kế hoạch đã được duyệt và chưa hủy.");
        var storeId = await ActiveStore.GetIdAsync(context, token);
        var storeName = await context.Stores.AsNoTracking().Where(s => s.Id == storeId).Select(s => s.Name).SingleAsync(token);
        return new(spreadsheet.Create(plan, storeName), $"Don-dat-hang-{plan.PlanNumber}.xlsx",
            AgriSage.Application.Features.GoodsReceipts.Import.ReceiptImportRules.ContentType);
    }

    public async Task<PurchasePlanPage> ListAsync(PurchasePlanListRequest request, CancellationToken token)
    {
        await using var snapshot = await context.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(context, token);
        var plans = from plan in context.PurchasePlans.AsNoTracking()
                    join supplier in context.Suppliers.IgnoreQueryFilters().AsNoTracking() on plan.SupplierId equals supplier.Id
                    where plan.StoreId == store
                    select new { plan, SupplierName = supplier.Name };
        if (request.SupplierId is { } supplierId) plans = plans.Where(row => row.plan.SupplierId == supplierId);
        if (request.StoreProductId is { } productId)
            plans = plans.Where(row => row.plan.Lines.Any(line => line.StoreProductId == productId));
        if (request.PendingOnly)
            plans = plans.Where(row => (row.plan.Status == "COMMITTED" || row.plan.Status == "ORDERED" || row.plan.Status == "PARTIALLY_RECEIVED")
                && row.plan.Lines.Any(line => line.ReceivedBaseQuantity < line.OrderedBaseQuantity
                    && (!request.StoreProductId.HasValue || line.StoreProductId == request.StoreProductId.Value)));
        if (!string.IsNullOrEmpty(request.Status)) plans = plans.Where(row => row.plan.Status == request.Status);
        if (request.FromDate is { } from) plans = plans.Where(row => row.plan.ExpectedOn >= from);
        if (request.ToDate is { } to) plans = plans.Where(row => row.plan.ExpectedOn <= to);
        if (Texts.Clean(request.Search)?.ToLowerInvariant() is { } search)
            plans = plans.Where(row => row.plan.PlanNumber.ToLower().Contains(search) || row.SupplierName.ToLower().Contains(search)
                || row.plan.Lines.Any(line => context.StoreProducts.IgnoreQueryFilters().Any(product => product.Id == line.StoreProductId
                    && (product.Product.Name.ToLower().Contains(search) || product.Product.Sku.ToLower().Contains(search)
                        || product.StoreSku != null && product.StoreSku.ToLower().Contains(search)))));

        var lineTotals = context.PurchasePlanLines.AsNoTracking().GroupBy(line => line.PurchasePlanId).Select(group => new
        {
            PlanId = group.Key,
            MissingUnitCost = (int?)group.Count(line => line.EstimatedUnitCost == null),
            MissingRemainingUnitCost = (int?)group.Count(line => line.EstimatedUnitCost == null &&
                line.ReceivedBaseQuantity < line.OrderedBaseQuantity),
            Total = group.Sum(line => line.EstimatedUnitCost * line.PurchaseQuantity),
            RemainingTotal = group.Sum(line => line.EstimatedUnitCost *
                (line.ReceivedBaseQuantity < line.OrderedBaseQuantity ? line.OrderedBaseQuantity - line.ReceivedBaseQuantity : 0) / line.ConversionToBase)
        });
        var planTotals = from row in plans
                         join totals in lineTotals on row.plan.Id equals totals.PlanId into byPlan
                         from totals in byPlan.DefaultIfEmpty()
                         select new
                         {
                             row.plan.Status,
                             totals.MissingUnitCost,
                             totals.MissingRemainingUnitCost,
                             totals.Total,
                             totals.RemainingTotal
                         };
        var groups = await planTotals.GroupBy(row => row.Status).Select(group => new
        {
            Status = group.Key, Count = group.LongCount(),
            MissingUnitCost = group.LongCount(row => row.MissingUnitCost > 0),
            Total = group.Sum(row => row.MissingUnitCost == 0 ? row.Total ?? 0 : 0),
            RemainingTotal = group.Sum(row => row.MissingRemainingUnitCost == 0 ? row.RemainingTotal ?? 0 : 0)
        }).ToListAsync(token);
        var page = await plans.OrderByDescending(row => row.plan.CreatedAt).ThenByDescending(row => row.plan.Id)
            .Select(row => new PurchasePlanListItem(row.plan.Id, row.plan.SupplierId, row.SupplierName, row.plan.Status,
                row.plan.ExpectedOn, row.plan.PlanNumber, row.plan.Lines.Count,
                row.plan.Lines.All(line => line.EstimatedUnitCost != null)
                    ? row.plan.Lines.Sum(line => line.EstimatedUnitCost * line.PurchaseQuantity) : null,
                row.plan.Lines.Average(line => (decimal?)(100m * (line.ReceivedBaseQuantity < line.OrderedBaseQuantity ? line.ReceivedBaseQuantity : line.OrderedBaseQuantity) / line.OrderedBaseQuantity)) ?? 0,
                context.Users.IgnoreQueryFilters().Where(user => user.Id == row.plan.CreatedBy).Select(user => user.FullName).FirstOrDefault()))
            .Skip(request.Skip).Take(request.PageSize).ToListAsync(token);
        await snapshot.CommitAsync(token);
        long Count(string status) => groups.SingleOrDefault(group => group.Status == status)?.Count ?? 0;
        return new(page, request.Page, request.PageSize, groups.Sum(group => group.Count),
            new(Count("DRAFT"), Count("COMMITTED"), Count("ORDERED") + Count("PARTIALLY_RECEIVED"), Count("COMPLETED"),
                groups.Where(group => group.Status is "COMMITTED" or "ORDERED" or "PARTIALLY_RECEIVED" or "COMPLETED" or "CLOSED_SHORT").Sum(group => group.Total),
                groups.Where(group => group.Status is "COMMITTED" or "ORDERED" or "PARTIALLY_RECEIVED").Sum(group => group.RemainingTotal),
                groups.SingleOrDefault(group => group.Status == "DRAFT")?.MissingUnitCost ?? 0, Count("PENDING_APPROVAL")));
    }

    public async Task<PurchasePlanView> GetAsync(Guid id, CancellationToken token)
    {
        await using var snapshot = await context.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(context, token);
        var plan = await LoadAsync(context, store, id, token, tracking: false);
        var supplierName = await context.Suppliers.IgnoreQueryFilters().AsNoTracking().Where(s => s.Id == plan.SupplierId)
            .Select(s => s.Name).SingleAsync(token);
        var products = plan.Lines.Select(line => line.StoreProductId).ToArray();
        var labels = await context.StoreProducts.IgnoreQueryFilters().AsNoTracking().Where(p => products.Contains(p.Id))
            .Select(p => new { p.Id, p.Product.Name, Sku = p.StoreSku ?? p.Product.Sku,
                BaseUnit = p.Product.Packagings.Where(unit => unit.IsBaseUnit).Select(unit => unit.Unit.Code).FirstOrDefault() ?? "" })
            .ToDictionaryAsync(p => p.Id, token);
        var packagingIds = plan.Lines.Select(line => line.ProductPackagingId).ToArray();
        var units = await context.ProductPackagings.IgnoreQueryFilters().AsNoTracking().Where(p => packagingIds.Contains(p.Id))
            .Select(p => new { p.Id, Name = p.PackagingName ?? p.Unit.Name, p.Unit.Code }).ToDictionaryAsync(p => p.Id, token);
        var creator = await context.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == plan.CreatedBy)
            .Select(u => u.FullName).FirstOrDefaultAsync(token);
        var replacements = from move in context.StockMovements.AsNoTracking()
                           join item in context.StockMovementItems.AsNoTracking() on move.Id equals item.StockMovementId
                           where move.StoreId == store && move.ReasonCode == "SUPPLIER_RETURN_REPLACEMENT"
                               && move.Status == AgriSage.Domain.Features.Inventory.Enums.StockMovementStatus.Posted
                           select item;
        var receipts = await context.GoodsReceipts.AsNoTracking().Where(r => r.PurchasePlanId == id && r.StoreId == store)
            .OrderBy(r => r.ReceivedAt).ThenBy(r => r.Id)
            .Select(r => new { r.Id, r.ReceiptNumber, r.Status, r.ReceivedAt, r.ConfirmedAt,
                Lines = r.Items.OrderBy(line => line.Id).Select(line => new PurchasePlanReceiptLine(
                    line.StoreProductId, line.BaseQuantity, line.StoreProduct.Product.Name,
                    line.StoreProduct.Product.Packagings.Where(unit => unit.IsBaseUnit)
                        .Select(unit => unit.Unit.Code).FirstOrDefault() ?? "",
                    -(replacements.Where(item => item.GoodsReceiptItemId == line.Id).Sum(item => (long?)item.QuantityDeltaBase) ?? 0))).ToList() })
            .ToListAsync(token);
        var history = await ApprovalEvent.ReadAsync(context, store, id, "PURCHASE_PLAN", token,
            "PURCHASE_PLAN_SUBMITTED", "PURCHASE_PLAN_APPROVED", "PURCHASE_PLAN_REJECTED", "PURCHASE_PLAN_CLOSED_SHORT", "PURCHASE_PLAN_CANCELLED");
        var packagingMetadata = await InventoryQuantityReadModel.LoadAsync(context, products, BusinessCalendar.Today(clock.UtcNow), token);
        await snapshot.CommitAsync(token);
        return new(plan.Id, plan.SupplierId, supplierName, plan.Status, plan.ExpectedOn, plan.OrderedAt,
            plan.Lines.OrderBy(line => line.Id).Select(line => new PurchasePlanLineView(
                line.StoreProductId, line.ProductPackagingId, line.PurchaseQuantity, line.ConversionToBase,
                line.OrderedBaseQuantity, line.ReceivedBaseQuantity, labels[line.StoreProductId].Name,
                labels[line.StoreProductId].Sku, units[line.ProductPackagingId].Name, labels[line.StoreProductId].BaseUnit, line.EstimatedUnitCost,
                InventoryPackagingSnapshots.ForTransaction(packagingMetadata.GetValueOrDefault(line.StoreProductId)?.DisplayPackaging,
                    units[line.ProductPackagingId].Code, line.ConversionToBase))).ToList(),
            receipts.Select(r => new PurchasePlanReceipt(r.Id, r.ReceiptNumber, EnumText.Format(r.Status), r.ReceivedAt, r.Lines, r.ConfirmedAt)).ToList(),
            plan.PlanNumber, plan.Note, plan.CreatedAt, creator, plan.CommittedAt, plan.CreatedBy, history);
    }

    public async Task<PurchasePlanView> CreateAsync(PurchasePlanInput request, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(context, token);
        var actor = Actor();
        if (request.Commit) await EnsureCanCommitAsync(token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        InventoryWriteReplay<object>? replay = request.OperationKey is { } key
            ? new(context, store, actor, "PURCHASE_PLAN", key, ReplayPayload(request)) : null;
        if (replay is not null && await replay.FindAsync(token) is { } previous)
        {
            await transaction.CommitAsync(token);
            return await GetAsync(previous.ResultId, token);
        }
        var number = await DocumentNumbers.NextAsync(context.PurchasePlans.AsNoTracking().Where(plan => plan.StoreId == store)
            .Select(plan => plan.PlanNumber), DocumentNumbers.PurchasePlan, BusinessCalendar.Today(clock.UtcNow), token);
        var plan = new PurchasePlan(store, request.SupplierId, actor, request.ExpectedOn, number, Texts.Clean(request.Note));
        await ApplyDraftAsync(plan, request, token);
        context.PurchasePlans.Add(plan);
        if (request.Commit)
            audit.Record("PURCHASE_PLAN_APPROVED", "PURCHASE_PLAN", plan.Id, store, newValues: new { plan.Status });
        replay?.Record(plan.Id, clock.UtcNow);
        audit.Record("PURCHASE_PLAN_CREATED", "PURCHASE_PLAN", plan.Id, store, newValues: new { plan.PlanNumber, plan.Status, request });
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return await GetAsync(plan.Id, token);
    }

    public async Task<PurchasePlanView> UpdateAsync(Guid id, PurchasePlanInput request, CancellationToken token)
    {
        var actor = Actor();
        if (request.Commit) await EnsureCanCommitAsync(token);
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var plan = await LoadAsync(context, store, id, token);
        if (plan.CreatedBy != actor && currentUser.Role != "STORE_OWNER")
            throw new ForbiddenException("Only the plan creator or the store owner may edit this draft.");
        if (request.Commit && plan.CreatedBy != actor)
            throw new ForbiddenException("The plan creator must submit the plan for approval.");
        var before = new { plan.Status, plan.SupplierId, plan.ExpectedOn, plan.Note };
        await ApplyDraftAsync(plan, request, token);
        audit.Record("PURCHASE_PLAN_UPDATED", "PURCHASE_PLAN", plan.Id, store, before, new { plan.Status, request });
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return await GetAsync(id, token);
    }

    private async Task ApplyDraftAsync(PurchasePlan plan, PurchasePlanInput request, CancellationToken token)
    {
        if (request.Note is { Length: > 1000 }) throw new BusinessRuleException("The note cannot exceed 1000 characters.");
        var conversions = await ValidateTermsAsync(plan.StoreId, request, token);
        plan.SetDraft(request.SupplierId, request.ExpectedOn, Texts.Clean(request.Note));
        var retained = request.Lines.Select(line => line.StoreProductId).ToHashSet();
        foreach (var removed in plan.Lines.Where(line => !retained.Contains(line.StoreProductId)).ToArray())
        {
            plan.RemoveLine(removed);
            context.PurchasePlanLines.Remove(removed);
        }
        foreach (var line in request.Lines)
            plan.SetLine(line.StoreProductId, line.ProductPackagingId, line.PurchaseQuantity,
                conversions[line.ProductPackagingId], line.EstimatedUnitCost);
        if (request.Commit) plan.Commit(clock.UtcNow);
    }

    private async Task<Dictionary<Guid, long>> ValidateTermsAsync(Guid store, PurchasePlanInput request, CancellationToken token)
    {
        if (request.Lines is not { Count: > 0 and <= 100 } || request.Lines.Any(line => line is null) ||
            request.Lines.Select(line => line.StoreProductId).Distinct().Count() != request.Lines.Count)
            throw new BusinessRuleException("Enter 1–100 lines with one entry per store product.");
        ValidateDate(request.ExpectedOn);
        if (!await context.Suppliers.AnyAsync(s => s.Id == request.SupplierId && s.StoreId == store && s.IsActive, token))
            throw new BusinessRuleException("Select an active supplier for this store.");
        var productIds = request.Lines.Select(line => line.StoreProductId).ToArray();
        var packagingIds = request.Lines.Select(line => line.ProductPackagingId).Distinct().ToArray();
        var products = await context.StoreProducts.AsNoTracking()
            .Where(p => p.StoreId == store && p.IsActive && p.Product.Status != ProductStatus.Discontinued && productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.ProductId, token);
        var packagings = await context.ProductPackagings.AsNoTracking()
            .Where(p => packagingIds.Contains(p.Id) && p.IsPurchaseUnit && p.Status == PackagingStatus.Active)
            .ToDictionaryAsync(p => p.Id, token);
        foreach (var line in request.Lines)
        {
            if (!products.TryGetValue(line.StoreProductId, out var product) ||
                !packagings.TryGetValue(line.ProductPackagingId, out var packaging) || packaging.ProductId != product)
                throw new BusinessRuleException("A purchase packaging does not belong to an active store product.");
            if (line.PurchaseQuantity <= 0 || line.PurchaseQuantity > long.MaxValue / packaging.ConversionToBase)
                throw new BusinessRuleException("The purchase quantity or its base conversion is invalid.");
            if (line.EstimatedUnitCost is { } cost &&
                (cost < 0 || !AgriSage.Domain.Common.CostRounding.IsMoney(cost) || AgriSage.Domain.Common.CostRounding.RoundPurchasePrice(cost) > AgriSage.Domain.Common.CostRounding.MaxMoney / line.PurchaseQuantity))
                throw new BusinessRuleException("Enter a nonnegative estimated unit cost and a valid line amount, in whole VND.");
        }
        return packagings.ToDictionary(entry => entry.Key, entry => entry.Value.ConversionToBase);
    }

    private enum Change { Submit, Approve, Reject, Order, Cancel, CloseShort }

    public Task<PurchasePlanView> SubmitAsync(Guid id, CancellationToken token) => ChangeAsync(id, Change.Submit, token);

    public Task<PurchasePlanView> CommitAsync(Guid id, CancellationToken token) => ChangeAsync(id, Change.Approve, token);

    public Task<PurchasePlanView> RejectAsync(Guid id, string reason, CancellationToken token) =>
        ChangeAsync(id, Change.Reject, token, reason: reason);

    public Task<PurchasePlanView> OrderAsync(Guid id, DateOnly expectedOn, CancellationToken token) =>
        ChangeAsync(id, Change.Order, token, expectedOn: expectedOn);

    public Task<PurchasePlanView> CancelAsync(Guid id, string reason, CancellationToken token) => ChangeAsync(id, Change.Cancel, token, reason: reason);

    public Task<PurchasePlanView> CloseShortAsync(Guid id, string reason, CancellationToken token) =>
        ChangeAsync(id, Change.CloseShort, token, reason: reason);

    private async Task<PurchasePlanView> ChangeAsync(Guid id, Change change, CancellationToken token,
        DateOnly? expectedOn = null, string? reason = null)
    {
        var actor = Actor();
        if (change != Change.Submit) EnsureOwner();
        reason = Texts.Clean(reason);
        if (change is Change.Reject or Change.CloseShort or Change.Cancel && (reason is null || reason.Length > 1000))
            throw new BusinessRuleException("Enter a reason of 1 to 1000 characters.");

        var store = await ActiveStore.GetIdAsync(context, token);
        await using var transaction = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var plan = await LoadAsync(context, store, id, token);
        if (change == Change.Submit && plan.CreatedBy != actor)
            throw new ForbiddenException("Only the plan creator may submit it.");
        if (change == Change.Approve && plan.Status is ("DRAFT" or "REJECTED") && plan.CreatedBy != actor)
            throw new BusinessRuleException("The plan creator must submit the plan for approval.");

        var before = new { plan.Status, plan.ExpectedOn };
        string action;
        switch (change)
        {
            case Change.Submit when plan.Status != "PENDING_APPROVAL":
                await ValidatePlanAsync(plan, token);
                plan.Submit();
                action = "PURCHASE_PLAN_SUBMITTED";
                break;
            case Change.Approve when plan.Status != "COMMITTED":
                await ValidatePlanAsync(plan, token);
                plan.Commit(clock.UtcNow);
                action = "PURCHASE_PLAN_APPROVED";
                break;
            case Change.Reject when plan.Status != "REJECTED":
                plan.Reject();
                action = "PURCHASE_PLAN_REJECTED";
                break;
            case Change.Order when !plan.IsReceiving || plan.ExpectedOn != expectedOn:
                var date = expectedOn!.Value;
                ValidateDate(date);
                if (!await context.Suppliers.AnyAsync(s => s.Id == plan.SupplierId && s.StoreId == store && s.IsActive, token))
                    throw new BusinessRuleException("The supplier is not active.");
                plan.Order(date, clock.UtcNow);
                action = "PURCHASE_PLAN_UPDATED";
                break;
            case Change.Cancel when plan.Status != "CANCELLED":
                plan.Cancel(clock.UtcNow);
                action = "PURCHASE_PLAN_CANCELLED";
                break;
            case Change.CloseShort when plan.Status != "CLOSED_SHORT":
                if (await context.GoodsReceipts.AnyAsync(r => r.PurchasePlanId == id &&
                    r.Status == AgriSage.Domain.Features.GoodsReceipts.Enums.GoodsReceiptStatus.PendingApproval, token))
                    throw new BusinessRuleException("Resolve pending receipt approvals before closing the plan.");
                plan.CloseShort(clock.UtcNow);
                action = "PURCHASE_PLAN_CLOSED_SHORT";
                break;
            default:
                await transaction.CommitAsync(token);
                return await GetAsync(id, token);
        }

        audit.Record(action, "PURCHASE_PLAN", id, store, before, new { plan.Status, plan.ExpectedOn }, reason);
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return await GetAsync(id, token);
    }

    private Task<Dictionary<Guid, long>> ValidatePlanAsync(PurchasePlan plan, CancellationToken token) =>
        ValidateTermsAsync(plan.StoreId, new(plan.SupplierId, plan.ExpectedOn, plan.Lines.Select(line =>
            new PurchasePlanLineInput(line.StoreProductId, line.ProductPackagingId, line.PurchaseQuantity, line.EstimatedUnitCost)).ToArray()), token);

    internal static async Task<PurchasePlan> ForReceivingAsync(IAgriSageDbContext context, Guid store, Guid supplier,
        Guid planId, CancellationToken token, bool existingReceipt = false)
    {
        var plan = await LoadAsync(context, store, planId, token, tracking: existingReceipt);
        if ((!plan.IsReceiving && !(existingReceipt && plan.Status == "COMPLETED")) || plan.SupplierId != supplier)
            throw new BusinessRuleException("The receipt must use the supplier of an open purchase plan.");
        return plan;
    }

    private static async Task<PurchasePlan> LoadAsync(IAgriSageDbContext context, Guid store, Guid id,
        CancellationToken token, bool tracking = true)
    {
        var query = context.PurchasePlans.Include(plan => plan.Lines);
        return await (tracking ? query : query.AsNoTracking())
            .SingleOrDefaultAsync(plan => plan.Id == id && plan.StoreId == store, token)
            ?? throw new NotFoundException("Purchase plan", id);
    }

    private void ValidateDate(DateOnly date)
    {
        var today = BusinessCalendar.Today(clock.UtcNow);
        if (date < today || date > today.AddYears(2))
            throw new BusinessRuleException("Choose an expected receipt date within the next two years.");
    }

    private Guid Actor() => currentUser.UserId ?? throw new AuthenticationFailedException("Authentication is required.");

    private void EnsureOwner()
    {
        _ = Actor();
        if (currentUser.Role != "STORE_OWNER")
            throw new ForbiddenException("Only the store owner may commit, order or cancel a purchase plan.");
    }

    private async Task EnsureCanCommitAsync(CancellationToken token)
    {
        EnsureOwner();
        if (!await permissions.HasAsync("GOODS_RECEIPTS.CONFIRM", token))
            throw new ForbiddenException("You do not have permission to commit this purchase plan.");
    }

    private static object ReplayPayload(PurchasePlanInput request) =>
        !request.Commit && request.Note is null && request.Lines is not null && request.Lines.All(line => line is { EstimatedUnitCost: null })
            ? new { request.SupplierId, request.ExpectedOn,
                Lines = request.Lines.Select(line => new { line.StoreProductId, line.ProductPackagingId, line.PurchaseQuantity }).ToArray(), request.OperationKey }
            : request;
}
