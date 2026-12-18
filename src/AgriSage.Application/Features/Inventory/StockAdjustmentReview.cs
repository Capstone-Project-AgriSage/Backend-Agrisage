using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Models;
using AgriSage.Domain.Features.Inventory.Entities;
using AgriSage.Domain.Features.Inventory.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Inventory;

public sealed partial class StockAdjustmentService
{
    private const string Prefix = "REQUEST_";
    public Task<StockAdjustmentView> ApproveAsync(Guid id, StockAdjustmentDecision request, CancellationToken token) => DecideAsync(id, request, true, token);
    public Task<StockAdjustmentView> RejectAsync(Guid id, StockAdjustmentDecision request, CancellationToken token) => DecideAsync(id, request, false, token);
    private async Task<StockAdjustmentView> DecideAsync(Guid id, StockAdjustmentDecision request, bool approve, CancellationToken token)
    {
        var actor = InventoryActors.Require(currentUser, manage: true);
        var note = request.Note?.Trim();
        if (note?.Length > 150 || (!approve && string.IsNullOrWhiteSpace(note)))
            throw new BusinessRuleException("Nhập lý do từ chối; ghi chú duyệt tối đa 150 ký tự.");
        var store = await ActiveStore.GetIdAsync(context, token);
        await using var tx = await context.BeginTransactionAsync(token);
        await locks.LockStoreAsync(store, token);
        var movement = await Documents(store).Include(m => m.Items).SingleOrDefaultAsync(m => m.Id == id, token)
            ?? throw new NotFoundException("Stock adjustment", id);
        if (movement.Status == (approve ? StockMovementStatus.Posted : StockMovementStatus.Cancelled)) return await Read(store, id, token);
        if (movement.Status != StockMovementStatus.Draft) throw new ConflictException("Yêu cầu không còn chờ duyệt.");
        var ids = movement.Items.Select(i => i.InventoryLotId).ToArray();
        await locks.LockLotBalancesAsync(ids, token);
        var lots = await context.InventoryLots.Include(l => l.Balance).Where(l => ids.Contains(l.Id) && l.StoreProduct.StoreId == store).ToDictionaryAsync(l => l.Id, token);
        var before = new { lots = lots.Values.OrderBy(l => l.Id).Select(l => new { l.Id, l.Balance.QuantityOnHand, l.Balance.TotalCostValue }).ToArray() };
        foreach (var line in movement.Items)
        {
            var snapshot = Decode(line.Note);
            if (approve)
            {
                var lot = lots[line.InventoryLotId];
                if (lot.Balance.Version != snapshot.Version || lot.Balance.QuantityOnHand != snapshot.Quantity)
                    throw new ConflictException("Tồn kho hoặc giữ hàng đã thay đổi. Hãy từ chối và lập yêu cầu mới sau khi đối chiếu.");
                ValidateCount(lot, line.QuantityDeltaBase, snapshot.CountedWhole, snapshot.CountedLoose);
                movement.FinalizeAdjustment(lot.Id, lot.AdjustCount(line.QuantityDeltaBase, line.UnitCostSnapshot, snapshot.CountedWhole, snapshot.CountedLoose));
            }
            movement.RecordAdjustmentDecision(line.InventoryLotId, Encode(snapshot with { Reviewer = actor, ReviewedAt = posting.Now, ReviewNote = note }));
        }
        if (approve) movement.Post(actor, posting.Now); else movement.Cancel();
        audit?.Record(approve ? "STOCK_ADJUSTMENT_APPROVED" : "STOCK_ADJUSTMENT_REJECTED", "STOCK_MOVEMENT", id, store,
            newValues: new { movement.Status, reviewer = actor }, reason: note);
        if (approve) audit?.Record("INVENTORY_ADJUSTED", "STOCK_MOVEMENT", id, store, before,
            new { lots = lots.Values.OrderBy(l => l.Id).Select(l => new { l.Id, l.Balance.QuantityOnHand, l.Balance.TotalCostValue }).ToArray() }, movement.Reason);
        await context.SaveChangesAsync(token);
        var result = await Read(store, id, token);
        await tx.CommitAsync(token);
        return result;
    }
    private static void ValidateCount(InventoryLot lot, long delta, long? whole, long? loose)
    {
        var b = lot.Balance;
        if (delta == long.MinValue || delta == 0 || (decimal)b.QuantityOnHand + delta < b.QuantityReserved || (decimal)b.QuantityOnHand + delta > long.MaxValue)
            throw new BusinessRuleException("Số điều chỉnh không hợp lệ hoặc thấp hơn số đang giữ cho đơn.",
                new Dictionary<string, string[]> { [lot.Id.ToString()] = ["Số điều chỉnh không hợp lệ hoặc vượt tồn chưa giữ."] });
        if (whole.HasValue || loose.HasValue)
        {
            if (!b.PackagingConfirmed || whole is null or < 0 || loose is null or < 0
                || (decimal)whole * b.StockPackagingConversion + loose != (decimal)b.QuantityOnHand + delta
                || (decimal)whole * b.StockPackagingConversion < b.WholeReservedBaseQuantity || loose < b.QuantityReserved - b.WholeReservedBaseQuantity)
                throw new BusinessRuleException("Số bao nguyên và hàng lẻ phải khớp tổng đếm và không thấp hơn số đang giữ.");
        }
    }
    private IQueryable<StockMovement> Documents(Guid store) => context.StockMovements.Where(m => m.StoreId == store && m.ReasonCode != null && m.ReasonCode.StartsWith(Prefix));
    private static string Encode(AdjustmentSnapshot snapshot)
    {
        var value = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        if (value.Length > 500) throw new BusinessRuleException("Ghi chú duyệt quá dài.");
        return value;
    }
    private static AdjustmentSnapshot Decode(string? text) => JsonSerializer.Deserialize<AdjustmentSnapshot>(text!)!;
    public async Task<StockAdjustmentView> GetAsync(Guid id, CancellationToken token) => await Read(await ActiveStore.GetIdAsync(context, token), id, token);
    private async Task<StockAdjustmentView> Read(Guid store, Guid id, CancellationToken token)
    {
        var m = await Documents(store).AsNoTracking().Include(m => m.Items).SingleOrDefaultAsync(m => m.Id == id, token) ?? throw new NotFoundException("Stock adjustment", id);
        var ids = m.Items.Select(i => i.InventoryLotId).ToArray();
        var lots = await context.InventoryLots.AsNoTracking().Include(l => l.Balance).Include(l => l.StoreProduct).ThenInclude(p => p.Product)
            .ThenInclude(p => p.Packagings).ThenInclude(p => p.Unit).Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, token);
        var name = await context.Users.IgnoreQueryFilters().Where(u => u.Id == m.CreatedBy).Select(u => u.FullName).FirstOrDefaultAsync(token) ?? "";
        var submitted = await context.AuditLogs.AsNoTracking().Where(a => a.StoreId == store && a.EntityId == id && a.Action == "STOCK_ADJUSTMENT_SUBMITTED")
            .Select(a => a.NewValues).FirstOrDefaultAsync(token);
        string? evidence = null;
        if (submitted is not null)
        {
            using var json = JsonDocument.Parse(submitted);
            if (json.RootElement.TryGetProperty("evidenceImageUrl", out var image)) evidence = image.GetString();
        }
        return new(m.Id, m.MovementNumber, m.Status == StockMovementStatus.Draft ? "PENDING_APPROVAL" : m.Status is StockMovementStatus.Posted or StockMovementStatus.Reversed ? "APPROVED" : "REJECTED",
            m.ReasonCode![Prefix.Length..], m.Reason, m.CreatedBy, name, m.OccurredAt, m.Items.Select(i => {
                var l = lots[i.InventoryLotId];
                var packs = l.StoreProduct.Product.Packagings;
                return new StockAdjustmentLineView(l.Id, l.StoreProduct.Product.Name, l.LotNumber,
                    packs.FirstOrDefault(p => p.IsBaseUnit)?.Unit.Code ?? "", l.Balance.StockPackagingConversion,
                    packs.FirstOrDefault(p => p.Id == l.Balance.StockPackagingId)?.Unit.Code, i.QuantityDeltaBase, i.TotalCostSnapshot, Decode(i.Note));
            }).ToArray(), evidence);
    }
    public async Task<StockAdjustmentPage> ListAsync(StockAdjustmentListRequest request, CancellationToken token)
    {
        await using var read = await context.BeginSnapshotReadAsync(token);
        var store = await ActiveStore.GetIdAsync(context, token);
        var query = Documents(store).AsNoTracking();
        if (request.InventoryLotId is { } lot) query = query.Where(m => m.Items.Any(i => i.InventoryLotId == lot));
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim().ToLowerInvariant();
            query = query.Where(m => m.MovementNumber.ToLower().Contains(term)
                || context.Users.IgnoreQueryFilters().Any(u => u.Id == m.CreatedBy && u.FullName.ToLower().Contains(term))
                || (from i in context.StockMovementItems join l in context.InventoryLots on i.InventoryLotId equals l.Id
                    where i.StockMovementId == m.Id && (l.StoreProduct.Product.Name.ToLower().Contains(term)
                        || (l.LotNumber != null && l.LotNumber.ToLower().Contains(term))) select i.Id).Any());
        }
        query = request.Status switch
        {
            "PENDING_APPROVAL" => query.Where(m => m.Status == StockMovementStatus.Draft),
            "APPROVED" => query.Where(m => m.Status == StockMovementStatus.Posted || m.Status == StockMovementStatus.Reversed),
            "REJECTED" => query.Where(m => m.Status == StockMovementStatus.Cancelled),
            _ => query
        };
        var counts = await query.GroupBy(m => m.Status).Select(g => new { Status = g.Key, Count = g.LongCount() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, token);
        var count = counts.Values.Sum();
        var summary = new StockAdjustmentSummary(counts.GetValueOrDefault(StockMovementStatus.Draft),
            counts.GetValueOrDefault(StockMovementStatus.Posted) + counts.GetValueOrDefault(StockMovementStatus.Reversed),
            counts.GetValueOrDefault(StockMovementStatus.Cancelled));
        var ids = await query.OrderByDescending(m => m.OccurredAt).ThenByDescending(m => m.Id).Skip(request.Skip).Take(request.PageSize).Select(m => m.Id).ToArrayAsync(token);
        var rows = new List<StockAdjustmentView>();
        foreach (var id in ids) rows.Add(await Read(store, id, token));
        await read.CommitAsync(token);
        return new(rows, request.Page, request.PageSize, count, summary);
    }
}
