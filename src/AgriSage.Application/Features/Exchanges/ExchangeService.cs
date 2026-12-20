using AgriSage.Application.Features.Credit;
using AgriSage.Application.Features.Debt;
using AgriSage.Application.Features.Deliveries;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Application.Common.Interfaces;
using AgriSage.Application.Common.Models;
using AgriSage.Application.Features.Inventory;
using AgriSage.Application.Features.Orders;
using AgriSage.Application.Features.Payments;
using AgriSage.Application.Features.Returns;
using AgriSage.Application.Features.Permissions;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Orders.Entities;
using AgriSage.Domain.Features.Orders.Enums;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Payments.Enums;
using AgriSage.Domain.Features.Returns.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Exchanges;

// Transaction owner. Reuses the return provenance/debt/stock steps and ordinary order fulfillment.
public sealed class ExchangeService(IAgriSageDbContext db, IRowLockService locks, ICurrentUserService user,
    IDateTimeProvider clock, AuditTrail audit, SalesReturnQueries returnQueries, SalesReturnService returns,
    OrderBuilder builder, OrderConfirmer confirmer, FulfillmentPostingService posting, PaymentAllocator allocator,
    IPermissionEvaluator permissions, DeliveryProofUrls proofUrls, IOrderPrepaymentLedger prepayments,
    ICreditEligibilityService eligibility, ExchangeOneTrip oneTrip)
{
    private async Task<Guid?> AccessAsync(bool mine, string action, CancellationToken token)
    {
        if (user.UserId == null) throw new AuthenticationFailedException("Authentication is required.");
        if (mine)
        {
            if (user.Role != "FARMER" || !await permissions.HasAsync("MY_EXCHANGES." + action, token)) throw new ForbiddenException();
            return await db.FarmerProfiles.AsNoTracking().Where(f => f.UserId == user.UserId).Select(f => (Guid?)f.Id)
                .SingleOrDefaultAsync(token) ?? throw new ForbiddenException("No customer profile.");
        }
        if (user.Role is not ("ADMIN" or "STORE_OWNER" or "SALES_STAFF") || !await permissions.HasAsync("EXCHANGES." + action, token))
            throw new ForbiddenException();
        return null;
    }
    public async Task<ReturnableResponse> ExchangeableAsync(Guid orderId, bool mine, CancellationToken token)
    {
        var farmer = await AccessAsync(mine, "READ", token);
        var order = await returnQueries.OrderAsync(orderId, await ActiveStore.GetIdAsync(db, token), farmer, false, token);
        RequireCompleted(order);
        var result = await returnQueries.ReturnableAsync(orderId, farmer, token, forExchange: true);
        return mine ? FarmerReturnView.Redact(result) : result;
    }
    public async Task CheckReplacementsAsync(CheckExchangeReplacementsRequest request, bool mine, CancellationToken token)
    {
        var farmer = await AccessAsync(mine, "CREATE", token);
        var order = await returnQueries.OrderAsync(request.OrderId, await ActiveStore.GetIdAsync(db, token), farmer, false, token);
        RequireCompleted(order);
        var draft = await builder.BuildAsync(Draft(order, request.Replacements.Select(i => new OrderItemRequest(i.StoreProductId, i.ProductPackagingId, i.Quantity)).ToList()), token);
        await CheckStockDemandAsync(draft.Items.Select(i => (i.StoreProductId, i.BaseQuantity)), token);
    }
    public async Task<ExchangeResponse> CreateAsync(CreateExchangeRequest request, bool mine, CancellationToken token)
    {
        var farmer = await AccessAsync(mine, "CREATE", token); var store = await ActiveStore.GetIdAsync(db, token);
        var actor = user.UserId!.Value;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
        await using var tx = await db.BeginTransactionAsync(token);
        await locks.LockOrderAsync(request.OrderId, token);
        var existing = await db.SalesExchanges.AsNoTracking().SingleOrDefaultAsync(e => e.StoreId == store && e.RequestedBy == actor && e.RequestKey == request.RequestKey, token);
        if (existing != null)
        {
            if (existing.RequestHash != hash) throw new ConflictException("This request key has already been used for a different exchange.");
            await tx.CommitAsync(token); return await DetailAsync(existing.Id, farmer, token);
        }
        var order = await returnQueries.OrderAsync(request.OrderId, store, farmer, false, token); RequireCompleted(order);
        // An order with a return or another exchange is no longer exchanged (AfterSalesLock).
        if (AfterSalesLock.ExchangeReason(await AfterSalesLock.LoadAsync(db, order.Id, token), false) is { } blocked)
            throw new BusinessRuleException(blocked);
        var atHome = ParseMethod(request.Method) == ExchangeMethod.AtHome;
        if ((mine || atHome) && request.Replacements.Count == 0)
            throw new BusinessRuleException("Select replacement goods first.");
        if (mine && string.IsNullOrWhiteSpace(request.EvidenceImageUrl))
            throw new BusinessRuleException("Vui lòng chụp hoặc chọn ảnh tình trạng hàng để cửa hàng xem trước khi duyệt đổi.",
                new Dictionary<string, string[]> { ["evidenceImageUrl"] = ["Ảnh tình trạng hàng là bắt buộc."] });
        if (atHome) RequireRegistered(order);
        // AT_HOME: the exchange's return is collected by a staff member at the given address (FLOW_4 pickup attempts).
        var returned = await returns.CreateCoreAsync(order, new(request.OrderId, request.Items, request.Reason,
            CollectionMethod: atHome ? SalesReturn.StaffPickup : SalesReturn.StoreDropOff,
            PickupAddressId: request.PickupAddressId, PickupAddress: request.PickupAddress,
            EvidenceImageUrl: request.EvidenceImageUrl), actor, token);
        var returnedItemIds = returned.Items.Select(i => i.OrderItemId).ToHashSet();
        var returnedProductIds = order.Items.Where(i => returnedItemIds.Contains(i.Id)).Select(i => i.StoreProductId).ToHashSet();
        if (request.Replacements.Any(i => returnedProductIds.Contains(i.StoreProductId)))
            throw new BusinessRuleException("Hàng thay thế phải khác sản phẩm đang đem đổi, kể cả khi chọn quy cách khác.");
        var exchange = new SalesExchange(returned, request.RequestKey, hash, actor, request.Reason.Trim());
        ApplyMethod(exchange, atHome ? ExchangeMethod.AtHome : ExchangeMethod.InStore, request.RefundMethod, request.RefundBank);
        if (request.Replacements.Count > 0)
        {
            var replacement = await builder.BuildAsync(Draft(order, request.Replacements.Select(i => new OrderItemRequest(i.StoreProductId, i.ProductPackagingId, i.Quantity)).ToList()), token);
            foreach (var item in replacement.Items) exchange.AddReplacement(item);
        }
        // 2026-12-07: the difference is settled by how the original order was settled; an exchange at home is one trip.
        var settlement = await OriginalSettlementAsync(order, token);
        if (atHome)
        {
            exchange.UseOneTrip(settlement, ReturnValue(returned));
            await RequireRefundRouteAsync(exchange, order, ReturnValue(returned), token);
        }
        else exchange.RecordOriginalSettlement(settlement);
        await RequireCreditAsync(exchange, order, ReturnValue(returned), token);
        await CheckStockAsync(exchange, token);
        db.SalesReturns.Add(returned); db.SalesExchanges.Add(exchange);
        Record(exchange, "REQUESTED"); await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        return await DetailAsync(exchange.Id, farmer, token);
    }
    public async Task<ExchangeListResponse> ListAsync(ExchangeListRequest request, bool mine, CancellationToken token)
    {
        var farmer = await AccessAsync(mine, "READ", token); var store = await ActiveStore.GetIdAsync(db, token);
        var query = from e in db.SalesExchanges.AsNoTracking()
                    join o in db.Orders.AsNoTracking() on e.OrderId equals o.Id
                    join r in db.SalesReturns.AsNoTracking() on e.SalesReturnId equals r.Id
                    where e.StoreId == store && (farmer == null || e.FarmerProfileId == farmer)
                    select new { E = e, o.OrderNumber, o.CustomerNameSnapshot, r.ReturnNumber };
        if (request.OrderId is {} orderId) query = query.Where(x => x.E.OrderId == orderId);
        if (EnumText.TryParse<ExchangeStatus>(request.Status, out var status)) query = query.Where(x => x.E.Status == status);
        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var search = request.Search.Trim().ToLowerInvariant();
            query = query.Where(x => x.OrderNumber.ToLower().Contains(search) || x.ReturnNumber.ToLower().Contains(search) || x.CustomerNameSnapshot.ToLower().Contains(search));
        }
        // Aggregate the same authorized/filter scope before paging. Exchange credit is noncash;
        // only the confirmed signed difference of a completed exchange is a receipt/refund.
        var count = await query.LongCountAsync(token);
        var completed = query.Where(x => x.E.Status == ExchangeStatus.Completed);
        var replacementIds = completed.Where(x => x.E.ReplacementOrderId != null).Select(x => x.E.ReplacementOrderId!.Value);
        var returnIds = completed.Select(x => x.E.SalesReturnId);
        var received = await db.Payments.AsNoTracking().Where(p => p.OrderId != null && replacementIds.Contains(p.OrderId.Value)
            && p.PaymentMethod != PaymentMethod.ExchangeCredit && (p.Status == PaymentStatus.Paid || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded))
            .SumAsync(p => (decimal?)p.Amount, token) ?? 0m;
        var refunded = await db.Refunds.AsNoTracking().Where(f => f.SalesReturnId != null && returnIds.Contains(f.SalesReturnId.Value)
            && f.RefundMethod != RefundMethod.ExchangeCredit && f.Status == RefundStatus.Completed)
            .SumAsync(f => (decimal?)f.Amount, token) ?? 0m;
        var rows = await query.OrderByDescending(x => x.E.CreatedAt).ThenBy(x => x.E.Id).Skip(request.Skip).Take(request.PageSize)
            .Select(x => new { x.E.Id, x.E.OrderId, x.OrderNumber, x.ReturnNumber, x.CustomerNameSnapshot, x.E.Status, x.E.ReplacementAmount, x.E.Difference, x.E.CreatedAt }).ToListAsync(token);
        var balances = await CounterBalancesAsync(store, rows.Select(x => x.Id).ToArray(), token);
        return new(rows.Select(x => new ExchangeListItem(x.Id, x.OrderId, x.OrderNumber, x.ReturnNumber, x.CustomerNameSnapshot,
            EnumText.Format(x.Status), x.ReplacementAmount, x.Difference, x.CreatedAt, balances.GetValueOrDefault(x.Id))).ToList(), request.Page, request.PageSize,
            count, new(received, refunded, received - refunded));
    }
    public async Task<ExchangeResponse> GetAsync(Guid id, bool mine, CancellationToken token) =>
        await DetailAsync(id, await AccessAsync(mine, "READ", token), token);

    public Task<ExchangeResponse> ApproveAsync(Guid id, CancellationToken token) => ChangeAsync(id, false, "APPROVE", async (e, r, o, actor) =>
    {
        await CheckStockAsync(e, token); r.EnsureWholeSellingUnits();
        await RequireCreditAsync(e, o, ReturnValue(r), token);
        e.Approve(); r.Approve(actor, clock.UtcNow);
        if (e.OneTrip) await PrepareOneTripAsync(e, r, o, actor, token);
    }, token);

    // One trip (EXCHANGES.md, 2026-12-07): the replacement DELIVERY order is created now and paid by exchange credit up to
    // the return value. CREDIT original → a CREDIT order, the rest becomes debt on delivery; confirmed now (credit reserved,
    // refused over the limit). Otherwise difference ≤ 0 → confirmed now; > 0 → the Farmer pays it by payOS within 3 days.
    private async Task PrepareOneTripAsync(SalesExchange e, SalesReturn r, Order o, Guid actor, CancellationToken token)
    {
        if (o.FarmerProfileId is {} farmer) await locks.LockFarmerProfileAsync(farmer, token);
        // Only a difference that becomes debt needs a CREDIT order; otherwise the exchange credit pays it all.
        var credit = e.OriginalSettlement == ExchangeOriginalSettlement.Credit && e.Difference > 0;
        var replacement = await BuildReplacementAsync(e, o, PickupAddress(r), token, credit);
        db.Orders.Add(replacement);
        var exchangeCredit = Math.Min(ReturnValue(r), e.ReplacementAmount);
        if (exchangeCredit > 0) await AddPaymentAsync(replacement, exchangeCredit, PaymentMethod.ExchangeCredit, e, actor, token);
        DateTimeOffset? due = null;
        if (credit || e.Difference <= 0) await confirmer.ConfirmCoreAsync(replacement, null, token);
        else
        {
            due = clock.UtcNow.AddDays(ExchangeOneTrip.PaymentDays);
            audit.Record("EXCHANGE_PAYMENT_REQUIRED", "ORDER", replacement.Id, e.StoreId,
                newValues: new { amount = e.Difference, orderNumber = replacement.OrderNumber, dueAt = due });
        }
        e.AttachReplacement(replacement, due);
    }
    public Task<ExchangeResponse> RejectAsync(Guid id, ReturnReasonRequest request, CancellationToken token) => ChangeAsync(id, false, "REJECT", (e, r, _, _) =>
    { e.Reject(); r.Reject(); return Task.CompletedTask; }, token, request.Reason);
    public Task<ExchangeResponse> CancelAsync(Guid id, ReturnReasonRequest request, bool mine, CancellationToken token) => ChangeAsync(id, mine, "CANCEL", async (e, r, _, actor) =>
    {
        if (mine && e.Status != ExchangeStatus.Requested) throw new BusinessRuleException("Only a requested exchange may be cancelled by its customer.");
        // One trip: the replacement order made on approval is voided (no delivery note may be open).
        await oneTrip.VoidReplacementAsync(e, actor, clock.UtcNow, "Đã hủy yêu cầu đổi hàng: " + request.Reason.Trim(), false, token);
        e.Cancel();
        // A staff member still on the way to collect the goods is called off (and told).
        if (r.Cancel(actor, clock.UtcNow, request.Reason.Trim()) is { } calledOff) returns.RecordPickupCancelled(r, calledOff, true);
    }, token, request.Reason);

    // AT_HOME pickups (EXCHANGES.md, exchange at home): the FLOW_4 pickup attempts on the exchange's return.
    public Task<ExchangeResponse> AssignPickupAsync(Guid id, AssignReturnPickupRequest request, CancellationToken token)
    {
        returns.EnsureAppointment(request.ScheduledAt);
        return ChangeAsync(id, false, "ASSIGN_PICKUP", async (e, r, _, actor) =>
        {
            RequireAtHome(e);
            await returns.AssignPickupCoreAsync(r, request, actor, true, token);
        }, token, request.Note, permission: "APPROVE");
    }
    public Task<ExchangeResponse> CancelPickupAsync(Guid id, ReturnReasonRequest request, CancellationToken token) =>
        ChangeAsync(id, false, "CANCEL_PICKUP", (e, r, _, actor) =>
        {
            RequireAtHome(e);
            returns.CancelPickupCore(r, request.Reason, actor, true);
            return Task.CompletedTask;
        }, token, request.Reason, permission: "APPROVE");
    // Before the goods are collected: IN_STORE ↔ AT_HOME, or another refund choice for AT_HOME.
    public Task<ExchangeResponse> ChangeMethodAsync(Guid id, ExchangeMethodRequest request, CancellationToken token) =>
        ChangeAsync(id, false, "CHANGE_METHOD", async (e, r, o, actor) =>
        {
            if (e.Status is not (ExchangeStatus.Requested or ExchangeStatus.Approved))
                throw new BusinessRuleException("The exchange method can only change before the goods are received.");
            var method = ParseMethod(request.Method);
            var hasAddress = request.PickupAddressId is not null || request.PickupAddress is not null;
            if (method == ExchangeMethod.AtHome)
            {
                RequireRegistered(o);
                if (e.Method == ExchangeMethod.InStore)
                {
                    if (!hasAddress) throw new BusinessRuleException("An exchange at home needs the pickup address.",
                        new Dictionary<string, string[]> { ["pickupAddress"] = ["Choose or enter the pickup address."] });
                    await returns.ChangeCollectionCoreAsync(r, new(SalesReturn.StaffPickup, request.PickupAddressId, request.PickupAddress),
                        actor, true, token);
                }
                else if (hasAddress)
                    throw new BusinessRuleException("To move the pickup address, switch the exchange to in-store and back.");
            }
            else if (e.Method == ExchangeMethod.AtHome)
                await returns.ChangeCollectionCoreAsync(r, new(SalesReturn.StoreDropOff), actor, true, token);
            ApplyMethod(e, method, request.RefundMethod, request.RefundBank);
            if (method == ExchangeMethod.AtHome)
            {
                var value = ReturnValue(r);
                if (!e.OneTrip)
                {
                    // New exchanges at home are one trip; switching after approval would skip the replacement order.
                    if (e.Status != ExchangeStatus.Requested)
                        throw new BusinessRuleException("Switch to an exchange at home before approving it.");
                    e.UseOneTrip(e.OriginalSettlement ?? await OriginalSettlementAsync(o, token), value);
                }
                await RequireRefundRouteAsync(e, o, value, token);
            }
        }, token, permission: "RECEIVE");
    public Task<ExchangeResponse> ReceiveAsync(Guid id, CancellationToken token) => ChangeAsync(id, false, "RECEIVE", (e, r, _, actor) =>
    { e.Receive(); r.MarkReceived(actor, clock.UtcNow); return Task.CompletedTask; }, token);
    public Task<ExchangeResponse> InspectAsync(Guid id, Guid itemId, ReturnInspectionRequest request, CancellationToken token) => ChangeAsync(id, false, "INSPECT", async (_, r, _, _) =>
    {
        var (condition, note) = ReturnInspectionPolicy.Resolve(request);
        r.InspectItem(itemId, condition, note);
        await returns.AllocateAcceptedValuesAsync(r, token);
    }, token, request.InspectionNote);
    public Task<ExchangeResponse> FinishInspectionAsync(Guid id, CancellationToken token) => ChangeAsync(id, false, "COMPLETE_INSPECTION", async (e, r, o, actor) =>
    {
        if (e.Method == ExchangeMethod.InStore && e.Items.Count == 0)
        {
            if (e.Status != ExchangeStatus.Received || r.Items.Any(i => !i.IsInspected || i.RequiresCompensationReview))
                throw new BusinessRuleException("Vui lòng kiểm tra tình trạng từng dòng hàng cũ trước khi chọn hàng mới.");
            if (r.Items.Any(i => i.IsAccepted)) { e.FinishInspection(r.TotalReturnAmount); return; }
        }
        // 2026-12-07: the exchange credit pays the replacement first; only the value it does not use reduces the original
        // debt. Two-trip exchanges started before keep the earlier rule (the whole value reduces the debt first).
        decimal? debtCap = e.OriginalSettlement is null ? null
            : Math.Max(0m, r.Items.Where(i => !i.IsDeleted && i.IsAccepted).Sum(i => i.ReturnValue) - e.ReplacementAmount);
        await returns.CompleteInspectionCoreAsync(r, o, actor, token, debtCap);
        if (r.Status == SalesReturnStatus.Rejected) e.RejectAfterInspection(r);
        else e.FinishInspection(r.TotalRefundAmount);
    }, token);
    public Task<ExchangeResponse> SetCounterReplacementsAsync(Guid id, CounterExchangeReplacementsRequest request, CancellationToken token) =>
        ChangeAsync(id, false, "CHOOSE_REPLACEMENTS", async (e, r, o, actor) =>
        {
            if (e.Method != ExchangeMethod.InStore || e.Status != ExchangeStatus.ReadyToComplete || r.Status != SalesReturnStatus.Received)
                throw new BusinessRuleException("Chỉ chọn hàng mới sau khi đã kiểm tra hàng cũ của yêu cầu đổi tại quầy.");
            var oldItemIds = r.Items.Select(i => i.OrderItemId).ToHashSet();
            var oldProducts = o.Items.Where(i => oldItemIds.Contains(i.Id)).Select(i => i.StoreProductId).ToHashSet();
            if (request.Replacements.Any(i => oldProducts.Contains(i.StoreProductId)))
                throw new BusinessRuleException("Hàng thay thế phải khác sản phẩm đang đem đổi, kể cả quy cách khác.");
            IReadOnlyCollection<OrderItem> lines = [];
            if (request.Replacements.Count > 0)
            {
                var draft = await builder.BuildAsync(Draft(o, request.Replacements.Select(i => new OrderItemRequest(i.StoreProductId, i.ProductPackagingId, i.Quantity)).ToList()), token);
                await OrderStockCheck.RequireAsync(db, OrderBuilder.StockDemands(draft), BusinessCalendar.Today(clock.UtcNow), "Vui lòng giảm số lượng hoặc chọn hàng mới khác.", token);
                lines = draft.Items;
            }
            await db.ExchangeItems.IgnoreQueryFilters().Where(i => i.ExchangeId == e.Id).LoadAsync(token);
            e.SetCounterReplacements(lines, await CounterCreditAsync(r, lines.Sum(i => i.LineTotalAmount), token), actor, clock.UtcNow);
            foreach (var item in e.Items.Where(i => !db.ExchangeItems.Local.Contains(i))) db.ExchangeItems.Add(item);
        }, token, permission: "COMPLETE");

    private async Task<decimal> CounterCreditAsync(SalesReturn r, decimal replacementAmount, CancellationToken token)
    {
        var excess = Math.Max(0m, r.TotalReturnAmount - replacementAmount);
        var outstanding = await db.DebtEntries.AsNoTracking().Where(d => d.OrderId == r.OrderId && d.OutstandingAmount > 0
            && d.Status != AgriSage.Domain.Features.Debt.Enums.DebtEntryStatus.Cancelled).SumAsync(d =>
                // A return takes off principal only, never interest that already arose.
                (decimal?)(d.OutstandingAmount - d.InterestOutstanding - d.OverdueInterestOutstanding), token) ?? 0m;
        return r.TotalReturnAmount - Math.Min(excess, outstanding);
    }
    public Task<ExchangeResponse> CompleteAsync(Guid id, CompleteExchangeRequest request, CancellationToken token) => ChangeAsync(id, false, "COMPLETE", async (e, r, o, actor) =>
    {
        if (e.Status == ExchangeStatus.Completed) return;
        if (e.Status != ExchangeStatus.ReadyToComplete || request.ConfirmedDifference != e.Difference)
            throw new BusinessRuleException("Inspect the goods and confirm the exact settlement difference first.");
        if (e.Method == ExchangeMethod.AtHome)
        {
            await CompleteAtHomeAsync(e, r, o, request, actor, token);
            return;
        }
        var deferred = r.Status == SalesReturnStatus.Received;
        if (deferred)
        {
            if (e.Items.Count == 0) throw new BusinessRuleException("Vui lòng chọn sản phẩm đổi trước khi hoàn tất.");
            var allLots = r.Items.Where(i => i.IsAccepted).Select(i => i.InventoryLotId)
                .Concat(request.Lots?.Select(i => i.InventoryLotId) ?? []).Distinct().ToArray();
            if (o.FarmerProfileId is {} customer) await locks.LockFarmerProfileAsync(customer, token);
            await locks.LockLotBalancesAsync(allLots, token);
            await returns.CompleteInspectionCoreAsync(r, o, actor, token, Math.Max(0m, r.TotalReturnAmount - e.ReplacementAmount));
            if (e.ReplacementAmount - r.TotalRefundAmount != request.ConfirmedDifference)
                throw new BusinessRuleException("Công nợ đã thay đổi. Vui lòng chọn lại hàng mới để cập nhật chênh lệch.");
        }
        var lots = request.Lots is { Count: > 0 } chosen ? chosen : throw new BusinessRuleException(
            "Confirm the actual lots and exact base quantity for every replacement line.",
            new Dictionary<string, string[]> { ["lots"] = ["Choose the lots handed over."] });
        if (o.FarmerProfileId is {} farmer) await locks.LockFarmerProfileAsync(farmer, token);
        // A CREDIT original: the difference becomes debt on the replacement (a CREDIT order, refused over the limit).
        var onCredit = !deferred && e.OriginalSettlement == ExchangeOriginalSettlement.Credit && e.Difference > 0;
        var replacement = await BuildReplacementAsync(e, o, null, token, onCredit);
        var reference = Texts.Clean(request.SettlementReference) ?? replacement.OrderNumber;
        var picks = new List<LotPick>();
        foreach (var item in e.Items)
        {
            var line = replacement.Items.Single(i => i.StoreProductId == item.StoreProductId && i.ProductPackagingId == item.ProductPackagingId);
            var selected = lots.Where(l => l.ReplacementItemId == item.Id).ToList();
            if (selected.Sum(l => l.BaseQuantity) != item.BaseQuantity) throw new BusinessRuleException("Confirm the actual lots and exact base quantity for every replacement line.");
            picks.AddRange(selected.Select(l => new LotPick(line.Id, l.InventoryLotId, l.BaseQuantity)));
        }
        if (lots.Any(l => !e.Items.Any(i => i.Id == l.ReplacementItemId))) throw new BusinessRuleException("Unknown replacement item.");
        db.Orders.Add(replacement);
        var credit = Math.Min(r.TotalRefundAmount, e.ReplacementAmount);
        if (credit > 0) await AddPaymentAsync(replacement, credit, PaymentMethod.ExchangeCredit, e, actor, token);
        if (e.Difference > 0 && !onCredit && !deferred) await AddPaymentAsync(replacement, e.Difference.Value, PaymentMethod.Cash, e, actor, token);
        if (deferred) await confirmer.ConfirmCounterExchangeAsync(replacement, picks, e.Id, token);
        else await confirmer.ConfirmCoreAsync(replacement, picks, token);
        // Make the scoped exception visible to financial posting inside this same transaction.
        if (deferred) e.CompleteCounterHandover(replacement, request.ConfirmedDifference, reference, clock.UtcNow);
        await posting.PostAsync(replacement, picks.Select(p => new FulfillmentLine(p.OrderItemId, p.InventoryLotId, p.BaseQuantity)).ToList(),
            FulfillmentSource.Pickup, null, null, actor, clock.UtcNow, token);
        if (credit > 0) await AddRefundAsync(r, credit, RefundMethod.ExchangeCredit, e, actor, reference, token);
        if (e.Difference < 0 && !deferred) await AddRefundAsync(r, -e.Difference.Value, RefundMethod.Cash, e, actor, reference, token);
        if (r.Status != SalesReturnStatus.Completed && (!deferred || e.Difference >= 0)) r.Complete(clock.UtcNow);
        if (!deferred) e.Complete(replacement, request.ConfirmedDifference, reference, clock.UtcNow);
    }, token, request.SettlementReference);

    // One trip: the store transfers what it still owes (refunded by bank transfer at the door), then records the transfer
    // screenshot and its reference here; the return completes when its refunds are complete.
    public Task<ExchangeResponse> CompleteRefundAsync(Guid id, CompleteExchangeRefundRequest request, CancellationToken token) =>
        ChangeAsync(id, false, "COMPLETE_REFUND", (e, r, _, actor) =>
        {
            if (e.Status != ExchangeStatus.Completed) throw new BusinessRuleException("Only a completed exchange has a refund to transfer.");
            var refund = r.Refunds.FirstOrDefault(f => !f.IsDeleted && f.Status == RefundStatus.Pending && f.RefundMethod == RefundMethod.BankTransfer)
                ?? throw new BusinessRuleException("This exchange has no bank transfer waiting.");
            var proof = proofUrls.Accept(request.RefundProofUrl, "refundProofUrl")
                ?? throw new BusinessRuleException("Attach the screenshot of the transfer.",
                    new Dictionary<string, string[]> { ["refundProofUrl"] = ["Attach the screenshot of the transfer."] });
            r.CompleteRefund(refund.Id, actor, clock.UtcNow, Texts.Clean(request.SettlementReference), proof);
            if (r.Refunds.Where(f => !f.IsDeleted && f.Status == RefundStatus.Completed).Sum(f => f.Amount) == r.TotalRefundAmount)
                r.Complete(clock.UtcNow);
            audit.Record("REFUND_COMPLETED", "REFUND", refund.Id, e.StoreId, newValues: new { refund.Amount, refund.RefundMethod, exchangeId = e.Id });
            return Task.CompletedTask;
        }, token, request.SettlementReference, permission: "COMPLETE");

    // AT_HOME settlement (EXCHANGES.md money table): the replacement goes out as a DELIVERY order to the pickup address.
    // No stock leaves here: the delivery note posts the SALE. Difference > 0 → the order waits for the Farmer's payOS
    // payment (rule D3); ≤ 0 → paid by exchange credit and confirmed now (FEFO); < 0 → the store refunds the difference by
    // bank transfer now (screenshot + reference) or in cash through the driver (refund PENDING until the delivery).
    private async Task CompleteAtHomeAsync(SalesExchange e, SalesReturn r, Order o, CompleteExchangeRequest request, Guid actor,
        CancellationToken token)
    {
        var difference = e.Difference!.Value;
        var reference = Texts.Clean(request.SettlementReference);
        var bankTransfer = difference < 0 && e.RefundMethod == ExchangeRefundMethod.BankTransfer;
        string? proof = null;
        if (bankTransfer)
        {
            proof = proofUrls.Accept(request.RefundProofUrl, "refundProofUrl");
            if (proof is null)
                throw new BusinessRuleException("A refund by bank transfer needs the transfer screenshot.",
                    new Dictionary<string, string[]>
                    {
                        ["refundProofUrl"] = ["Attach the screenshot of the transfer."],
                    });
        }
        if (o.FarmerProfileId is {} farmer) await locks.LockFarmerProfileAsync(farmer, token);
        var replacement = await BuildReplacementAsync(e, o, PickupAddress(r), token);
        db.Orders.Add(replacement);
        var credit = Math.Min(r.TotalRefundAmount, e.ReplacementAmount);
        if (credit > 0) await AddPaymentAsync(replacement, credit, PaymentMethod.ExchangeCredit, e, actor, token);
        if (difference <= 0) await confirmer.ConfirmCoreAsync(replacement, null, token);
        reference ??= replacement.OrderNumber;
        if (credit > 0) await AddRefundAsync(r, credit, RefundMethod.ExchangeCredit, e, actor, reference, token);
        if (bankTransfer) await AddRefundAsync(r, -difference, RefundMethod.BankTransfer, e, actor, reference, token, proof);
        else if (difference < 0) await AddCashOnDeliveryRefundAsync(r, -difference, e, actor, token);
        if (difference > 0)
            audit.Record("EXCHANGE_PAYMENT_REQUIRED", "ORDER", replacement.Id, e.StoreId,
                newValues: new { amount = difference, orderNumber = replacement.OrderNumber });
        // A debt-only return is already completed by inspection; settlement still creates its replacement order.
        if (r.Status != SalesReturnStatus.Completed
            && r.Refunds.Where(f => !f.IsDeleted && f.Status == RefundStatus.Completed).Sum(f => f.Amount) == r.TotalRefundAmount)
            r.Complete(clock.UtcNow);
        e.Complete(replacement, request.ConfirmedDifference, reference, clock.UtcNow);
    }

    // The replacement order at the exchange's snapshot prices; null address = counter pickup (IN_STORE).
    private async Task<Order> BuildReplacementAsync(SalesExchange e, Order o, DeliveryAddressRequest? address, CancellationToken token,
        bool onCredit = false)
    {
        var replacement = await builder.BuildAsync(Draft(o, e.Items.Select(i => new OrderItemRequest(i.StoreProductId, i.ProductPackagingId,
            i.Quantity, i.UnitPrice, "Exchange price snapshot")).ToList(), true, address, onCredit), token);
        if (replacement.TotalAmount != e.ReplacementAmount) throw new BusinessRuleException("Replacement value changed.");
        // The difference added to debt is paid under the terms the customer accepted for the original order.
        if (onCredit && o.AcceptedCreditTerms is { } terms)
            replacement.AcceptCreditTerms(terms, o.CreditTermsAcceptedBy!.Value, o.CreditTermsAcceptedAt!.Value);
        foreach (var item in e.Items)
        {
            var line = replacement.Items.Single(i => i.StoreProductId == item.StoreProductId && i.ProductPackagingId == item.ProductPackagingId);
            if (line.BaseQuantity != item.BaseQuantity) throw new BusinessRuleException("Replacement packaging conversion changed; contact the store owner.");
        }
        return replacement;
    }

    // `action` names the history entry (EXCHANGE_<action>); `permission` the EXCHANGES.* code when it differs.
    private async Task<ExchangeResponse> ChangeAsync(Guid id, bool mine, string action,
        Func<SalesExchange, SalesReturn, Order, Guid, Task> change, CancellationToken token, string? reason = null,
        string? permission = null)
    {
        var farmer = await AccessAsync(mine, permission ?? action, token); var store = await ActiveStore.GetIdAsync(db, token);
        await using var tx = await db.BeginTransactionAsync(token);
        var header = await db.SalesExchanges.AsNoTracking().Where(e => e.Id == id && e.StoreId == store && (farmer == null || e.FarmerProfileId == farmer))
            .Select(e => new { e.OrderId, e.SalesReturnId }).SingleOrDefaultAsync(token) ?? throw new NotFoundException("Exchange", id);
        await locks.LockOrderAsync(header.OrderId, token); await locks.LockSalesReturnAsync(header.SalesReturnId, token);
        var exchange = await db.SalesExchanges.Include(e => e.Items).SingleAsync(e => e.Id == id && e.StoreId == store, token);
        var returned = await db.SalesReturns.Include(r => r.Items).Include(r => r.Refunds).Include(r => r.Pickups)
            .SingleAsync(r => r.Id == header.SalesReturnId, token);
        var original = await returnQueries.OrderAsync(header.OrderId, store, farmer, false, token);
        if (action == "COMPLETE" && exchange.Status == ExchangeStatus.Completed)
        {
            await tx.CommitAsync(token); return await DetailAsync(id, farmer, token);
        }
        await change(exchange, returned, original, user.UserId!.Value);
        Record(exchange, action, reason); await db.SaveChangesAsync(token); await tx.CommitAsync(token);
        return await DetailAsync(id, farmer, token);
    }
    private async Task<ExchangeResponse> DetailAsync(Guid id, Guid? farmer, CancellationToken token)
    {
        var store = await ActiveStore.GetIdAsync(db, token);
        var e = await db.SalesExchanges.AsNoTracking().Include(e => e.Items).SingleOrDefaultAsync(e => e.Id == id && e.StoreId == store
            && (farmer == null || e.FarmerProfileId == farmer), token) ?? throw new NotFoundException("Exchange", id);
        var r = await returnQueries.GetAsync(e.SalesReturnId, farmer, token);
        var replacementOrder = e.ReplacementOrderId == null ? null : await db.Orders.AsNoTracking().Where(o => o.Id == e.ReplacementOrderId)
            .Select(o => new { o.Id, o.OrderNumber, o.Status, o.FulfillmentType, o.TotalAmount }).SingleAsync(token);
        ExchangeReplacementResponse? replacement = null;
        if (replacementOrder is not null)
        {
            var remaining = replacementOrder.Status is OrderStatus.Cancelled or OrderStatus.Completed ? 0m
                : Math.Max(0m, replacementOrder.TotalAmount - await prepayments.GetPaidAmountAsync(replacementOrder.Id, token));
            replacement = new(replacementOrder.Id, replacementOrder.OrderNumber, EnumText.Format(replacementOrder.Status),
                EnumText.Format(replacementOrder.FulfillmentType), remaining);
        }
        var originalItems = await db.OrderItems.IgnoreQueryFilters().AsNoTracking().Where(i => i.OrderId == e.OrderId)
            .Select(i => new ExchangeOriginalItemResponse(i.Id, i.ProductNameSnapshot, i.PackagingNameSnapshot, i.StoreProductId)).ToListAsync(token);
        // Staff see who acted; the Farmer's view hides the actor.
        var history = await (from a in db.AuditLogs.AsNoTracking()
                             where a.StoreId == store && a.EntityType == "EXCHANGE" && a.EntityId == id
                             orderby a.OccurredAt, a.Id
                             select new ExchangeHistoryResponse(a.Action, a.OccurredAt, farmer == null ? a.ActorUserId : null, a.Reason,
                                 farmer == null
                                     ? db.Users.IgnoreQueryFilters().Where(u => u.Id == a.ActorUserId).Select(u => u.FullName).FirstOrDefault()
                                     : null)).ToListAsync(token);
        var decider = e.DoorDecidedBy is { } deciderId
            ? await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == deciderId).Select(u => u.FullName).FirstOrDefaultAsync(token)
            : null;
        var transferDue = await db.Refunds.AsNoTracking().Where(f => f.SalesReturnId == e.SalesReturnId && f.Status == RefundStatus.Pending
            && f.RefundMethod == RefundMethod.BankTransfer).SumAsync(f => (decimal?)f.Amount, token) ?? 0m;
        var oneTripInfo = new ExchangeOneTripResponse(e.OneTrip, e.OriginalSettlement is { } os ? EnumText.Format(os) : null,
            e.PaymentDueAt, decider, e.DoorFailureReason, farmer == null ? e.DoorProofUrl : null, transferDue,
            ExchangeOneTrip.CashDue(e));
        var bank = e.RefundBankName is null ? null
            : new ExchangeRefundBankResponse(e.RefundBankName, e.RefundBankAccountNumber!, e.RefundBankAccountHolder!);
        var balances = await CounterBalancesAsync(store, [id], token);
        var deferred = e.Method == ExchangeMethod.InStore && (e.Items.Count == 0 || balances.ContainsKey(id));
        var outstanding = balances.GetValueOrDefault(id);
        if (replacement != null && outstanding != null && e.Difference > 0)
            replacement = replacement with { RemainingToPay = outstanding.Value };
        return new(e.Id, e.OrderId, r.OrderNumber, EnumText.Format(e.Status), e.Reason, e.ReplacementAmount, e.Difference,
            e.ReplacementOrderId, replacementOrder?.OrderNumber, e.SettlementReference, e.CreatedAt, e.CompletedAt,
            farmer == null ? r : FarmerReturnView.Redact(r), originalItems, e.Items.OrderBy(i => i.Id).Select(i => new ExchangeLineResponse(i.Id,
                i.StoreProductId, i.ProductPackagingId, i.ProductName, i.PackagingName, i.Quantity, i.BaseQuantity, i.UnitPrice, i.LineTotal)).ToList(), history,
            EnumText.Format(e.Method), e.RefundMethod is { } refundMethod ? EnumText.Format(refundMethod) : null, bank, replacement,
            oneTripInfo, e.Method == ExchangeMethod.InStore && e.Status == ExchangeStatus.ReadyToComplete && r.Status == "RECEIVED",
            deferred, outstanding);
    }
    // Only IDs from the authorized page/detail. Null before handover, zero once the full difference is settled.
    private async Task<Dictionary<Guid, decimal?>> CounterBalancesAsync(Guid store, Guid[] ids, CancellationToken token)
    {
        if (ids.Length == 0) return [];
        var rows = await db.SalesExchanges.AsNoTracking()
            .Where(e => e.StoreId == store && ids.Contains(e.Id) && e.Method == ExchangeMethod.InStore &&
                db.AuditLogs.Any(a => a.StoreId == store && a.EntityType == "EXCHANGE" &&
                    a.EntityId == e.Id && a.Action == "EXCHANGE_CHOOSE_REPLACEMENTS"))
            .Select(e => new
            {
                e.Id, e.Status, e.Difference, e.ReplacementOrderId,
                Settled = e.Difference > 0
                    ? db.Payments.Where(p => p.OrderId != null && p.OrderId == e.ReplacementOrderId &&
                        p.PaymentMethod != PaymentMethod.ExchangeCredit && (p.Status == PaymentStatus.Paid ||
                        p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded)).Sum(p => p.Amount)
                    : db.Refunds.Where(f => f.SalesReturnId == e.SalesReturnId && f.RefundMethod != RefundMethod.ExchangeCredit &&
                        f.Status == RefundStatus.Completed).Sum(f => f.Amount)
            }).ToListAsync(token);
        return rows.ToDictionary(x => x.Id, x => x.Status == ExchangeStatus.Completed &&
            x.ReplacementOrderId != null && x.Difference is decimal difference
                ? (decimal?)Math.Max(0m, Math.Abs(difference) - x.Settled) : null);
    }

    private Task CheckStockAsync(SalesExchange e, CancellationToken token) =>
        CheckStockDemandAsync(e.Items.Select(i => (i.StoreProductId, i.BaseQuantity)), token);
    private async Task CheckStockDemandAsync(IEnumerable<(Guid StoreProductId, long BaseQuantity)> items, CancellationToken token)
    {
        var demand = items.GroupBy(i => i.StoreProductId).ToList();
        var stock = await SellableStock.AvailableBaseAsync(db, demand.Select(g => g.Key).ToArray(), BusinessCalendar.Today(clock.UtcNow), token);
        if (demand.Any(g => g.Sum(i => i.BaseQuantity) > stock.GetValueOrDefault(g.Key))) throw new BusinessRuleException("Not enough sellable replacement stock.");
    }
    private async Task AddPaymentAsync(Order order, decimal amount, PaymentMethod method, SalesExchange e, Guid actor, CancellationToken token)
    {
        var number = await NumberAsync(true, e.StoreId, token);
        var p = new Payment(e.StoreId, number, PaymentContext.OrderPayment, method, amount, clock.UtcNow, e.FarmerProfileId, actor,
            "Exchange " + e.Id, orderId: order.Id);
        p.MarkPaid(PaymentConfirmationSource.Staff, clock.UtcNow, actor); db.Payments.Add(p);
        await allocator.AllocateAsync(p, order, null, actor, token);
        audit.Record("PAYMENT_RECEIVED", "PAYMENT", p.Id, e.StoreId, newValues: new { p.Amount, p.PaymentMethod, exchangeId = e.Id });
    }
    // The driver hands this cash over at the delivery of the replacement (DeliveryAttemptService completes it).
    private async Task AddCashOnDeliveryRefundAsync(SalesReturn r, decimal amount, SalesExchange e, Guid actor, CancellationToken token)
    {
        var refund = r.RequestRefund(await NumberAsync(false, e.StoreId, token), RefundMethod.Cash, amount, actor, clock.UtcNow,
            note: ExchangeCashHandover.RefundNote(e.Id));
        db.Refunds.Add(refund);
        audit.Record("REFUND_PENDING", "REFUND", refund.Id, e.StoreId, newValues: new { refund.Amount, refund.RefundMethod, exchangeId = e.Id });
    }
    private async Task AddRefundAsync(SalesReturn r, decimal amount, RefundMethod method, SalesExchange e, Guid actor, string reference,
        CancellationToken token, string? proofFileUrl = null)
    {
        var refund = r.RequestRefund(await NumberAsync(false, e.StoreId, token), method, amount, actor, clock.UtcNow, note: "Exchange " + e.Id);
        r.CompleteRefund(refund.Id, actor, clock.UtcNow, reference, proofFileUrl);
        // Explicit Add makes this new child visible to subsequent number allocation without saving midway.
        db.Refunds.Add(refund);
        audit.Record("REFUND_COMPLETED", "REFUND", refund.Id, e.StoreId, newValues: new { refund.Amount, refund.RefundMethod, exchangeId = e.Id });
    }
    private async Task<string> NumberAsync(bool payment, Guid store, CancellationToken token)
    {
        var day = BusinessCalendar.Today(clock.UtcNow); var prefix = payment ? DocumentNumbers.Payment : DocumentNumbers.Refund;
        var next = payment
            ? await DocumentNumbers.NextAsync(db.Payments.IgnoreQueryFilters().AsNoTracking().Where(p => p.StoreId == store).Select(p => p.PaymentNumber), prefix, day, token)
            : await DocumentNumbers.NextAsync(db.Refunds.IgnoreQueryFilters().AsNoTracking().Where(r => r.StoreId == store).Select(r => r.RefundNumber), prefix, day, token);
        var local = payment ? db.Payments.Local.Where(p => p.StoreId == store).Select(p => p.PaymentNumber)
            : db.Refunds.Local.Where(r => r.StoreId == store).Select(r => r.RefundNumber);
        return DocumentNumbers.Format(prefix, day, Math.Max(DocumentNumbers.SequenceOf(next, prefix, day), local.Select(n => DocumentNumbers.SequenceOf(n, prefix, day) + 1).DefaultIfEmpty(1).Max()));
    }
    private void Record(SalesExchange e, string action, string? reason = null) => audit.Record("EXCHANGE_" + action, "EXCHANGE", e.Id, e.StoreId,
        newValues: new { e.Status, e.Difference, e.ReplacementOrderId }, reason: Texts.Clean(reason));
    private static OrderDraft Draft(Order o, IReadOnlyList<OrderItemRequest> items, bool snapshots = false,
        DeliveryAddressRequest? deliverTo = null, bool onCredit = false) => new(
        OrderSource.Counter, o.CustomerType, onCredit ? SettlementType.Credit : SettlementType.FullPayment,
        deliverTo is null ? FulfillmentType.Pickup : FulfillmentType.Delivery,
        items, o.FarmerProfileId, o.CustomerNameSnapshot, o.CustomerPhoneSnapshot, DeliveryAddress: deliverTo,
        Note: "Exchange for " + o.OrderNumber, AllowPriceOverride: snapshots, CreditCheckedByCaller: onCredit);
    private static ExchangeMethod ParseMethod(string? value) =>
        value is null ? ExchangeMethod.InStore
        : EnumText.TryParse<ExchangeMethod>(value, out var method) ? method
        : throw new BusinessRuleException("Method is IN_STORE or AT_HOME.");
    // Bank details only travel inside the domain call: never in audit values or logs.
    private static void ApplyMethod(SalesExchange e, ExchangeMethod method, string? refund, ExchangeRefundBankRequest? bank)
    {
        ExchangeRefundMethod? refundMethod = refund is null ? null
            : EnumText.TryParse<ExchangeRefundMethod>(refund, out var parsed) ? parsed
            : throw new BusinessRuleException("Refund method is CASH_ON_DELIVERY or BANK_TRANSFER.");
        e.ChooseMethod(method, refundMethod, bank?.BankName, bank?.AccountNumber, bank?.AccountHolder);
    }
    // An exchange at home is collected and delivered to a registered Farmer (address book, payOS, notifications).
    private static void RequireRegistered(Order o)
    {
        if (o.FarmerProfileId is null)
            throw new BusinessRuleException("An exchange at home needs a registered customer; a walk-in customer exchanges at the store.");
    }
    private static void RequireAtHome(SalesExchange e)
    {
        if (e.Method != ExchangeMethod.AtHome) throw new BusinessRuleException("Only an exchange at home has a pickup by the store.");
        if (e.OneTrip) throw new BusinessRuleException("A one-trip exchange is collected by the driver who delivers the new goods.");
    }
    private static DeliveryAddressRequest PickupAddress(SalesReturn r) => new(r.PickupRecipientName!, r.PickupRecipientPhone!,
        r.PickupAddressLine!, r.PickupProvince!, r.PickupWard, r.PickupDistrict, r.PickupLatitude, r.PickupLongitude);
    // Value of the old goods at their snapshot prices (all lines; a one-trip exchange is all or nothing at the door).
    private static decimal ReturnValue(SalesReturn r) => r.Items.Where(i => !i.IsDeleted).Sum(i => i.ReturnValue);
    // CREDIT original → CREDIT; otherwise ONLINE when it was paid by payOS, else CASH.
    private async Task<ExchangeOriginalSettlement> OriginalSettlementAsync(Order o, CancellationToken token) =>
        o.SettlementType == SettlementType.Credit ? ExchangeOriginalSettlement.Credit
        : await db.Payments.AsNoTracking().AnyAsync(p => p.OrderId == o.Id && p.PaymentMethod == PaymentMethod.PayOs
            && (p.Status == PaymentStatus.Paid || p.Status == PaymentStatus.PartiallyRefunded || p.Status == PaymentStatus.Refunded), token)
            ? ExchangeOriginalSettlement.Online : ExchangeOriginalSettlement.Cash;
    // A difference added to debt must fit the credit limit (user, 2026-12-07: refused, not split). Re-checked under the
    // customer lock when the replacement is confirmed.
    private async Task RequireCreditAsync(SalesExchange e, Order o, decimal returnValue, CancellationToken token)
    {
        if (e.OriginalSettlement != ExchangeOriginalSettlement.Credit || o.FarmerProfileId is not { } farmer) return;
        var added = Math.Max(0m, e.ReplacementAmount - returnValue);
        if (added == 0) return;
        var check = await eligibility.CheckAsync(farmer, added, token);
        if (!check.Eligible)
            throw new BusinessRuleException(check.ReasonCode == "INSUFFICIENT_CREDIT"
                    ? $"The difference {added:0.##} added to debt exceeds the available credit {check.AvailableCredit:0.##}; the exchange is refused."
                    : check.Message,
                new Dictionary<string, string[]> { ["credit"] = [check.ReasonCode] });
    }
    // One trip, new goods cheaper: what the debt does not take is refunded. An ONLINE original, or a CREDIT original whose
    // debt cannot take it all, is refunded by bank transfer, so the Farmer must give the bank details.
    private async Task RequireRefundRouteAsync(SalesExchange e, Order o, decimal returnValue, CancellationToken token)
    {
        if (!e.OneTrip || e.RefundMethod == ExchangeRefundMethod.BankTransfer) return;
        var owed = returnValue - e.ReplacementAmount;
        if (owed <= 0 || e.OriginalSettlement == ExchangeOriginalSettlement.Cash) return;
        if (e.OriginalSettlement == ExchangeOriginalSettlement.Credit)
        {
            var debt = await db.DebtEntries.AsNoTracking().Where(d => d.OrderId == o.Id && d.OutstandingAmount > 0
                && d.Status != AgriSage.Domain.Features.Debt.Enums.DebtEntryStatus.Cancelled).SumAsync(d =>
                // A return takes off principal only, never interest that already arose.
                (decimal?)(d.OutstandingAmount - d.InterestOutstanding - d.OverdueInterestOutstanding), token) ?? 0m;
            if (owed <= debt) return;
        }
        throw new BusinessRuleException("The store refunds this difference by bank transfer: choose BANK_TRANSFER and give the bank details.",
            new Dictionary<string, string[]> { ["refundMethod"] = ["Choose bank transfer and enter the bank details."] });
    }
    private static void RequireCompleted(Order o)
    { if (o.Status != OrderStatus.Completed) throw new BusinessRuleException("Only a completed order is eligible for exchange."); }
}
