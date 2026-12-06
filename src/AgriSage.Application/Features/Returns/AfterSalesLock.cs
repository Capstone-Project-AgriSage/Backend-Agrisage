using AgriSage.Application.Common.Interfaces;
using AgriSage.Domain.Features.Exchanges.Entities;
using AgriSage.Domain.Features.Returns.Enums;
using Microsoft.EntityFrameworkCore;

namespace AgriSage.Application.Features.Returns;

// What an order's earlier returns and exchanges still allow (user, 2026-12-03; FLOW_4 §6):
// - an order with a return (any but rejected/cancelled) can no longer be exchanged; the rest can still be returned
//   until nothing is left;
// - an order with an exchange (any but rejected/cancelled) can no longer be returned or exchanged; once the exchange is
//   completed both the original and replacement orders remain locked (one exchange only).
// The reasons are Vietnamese and shown to the Farmer as they are.
public static class AfterSalesLock
{
    public sealed record ReturnRow(string ReturnNumber);
    public sealed record ExchangeRow(string ReturnNumber, bool Completed, Guid? ReplacementOrderId, string? ReplacementOrderNumber);
    public sealed record State(IReadOnlyList<ReturnRow> Returns, IReadOnlyList<ExchangeRow> Exchanges)
    {
        public ExchangeRow? Completed => Exchanges.FirstOrDefault(e => e.Completed);
    }

    public static async Task<State> LoadAsync(IAgriSageDbContext context, Guid orderId, CancellationToken token)
    {
        var exchanges = await (from e in context.SalesExchanges.AsNoTracking()
                               join r in context.SalesReturns.AsNoTracking() on e.SalesReturnId equals r.Id
                               join o in context.Orders.IgnoreQueryFilters().AsNoTracking() on e.ReplacementOrderId equals o.Id into replacement
                               from o in replacement.DefaultIfEmpty()
                               where (e.OrderId == orderId || e.ReplacementOrderId == orderId && e.Status == ExchangeStatus.Completed)
                                   && e.Status != ExchangeStatus.Rejected && e.Status != ExchangeStatus.Cancelled
                               orderby e.CreatedAt
                               select new ExchangeRow(r.ReturnNumber, e.Status == ExchangeStatus.Completed,
                                   e.ReplacementOrderId == orderId ? null : e.ReplacementOrderId,
                                   o == null || e.ReplacementOrderId == orderId ? null : o.OrderNumber)).ToListAsync(token);
        var returns = await context.SalesReturns.AsNoTracking()
            .Where(r => r.OrderId == orderId && r.Status != SalesReturnStatus.Rejected && r.Status != SalesReturnStatus.Cancelled
                && !context.SalesExchanges.Any(e => e.SalesReturnId == r.Id))
            .OrderBy(r => r.RequestedAt).Select(r => new ReturnRow(r.ReturnNumber)).ToListAsync(token);
        return new(returns, exchanges);
    }

    /// <summary>Why nothing more can be returned; null when a return can be requested.</summary>
    public static string? ReturnReason(State state, bool windowClosed, bool nothingLeft)
    {
        if (state.Completed is { } done)
            return $"Đơn hàng này đã đổi hàng thành công ({done.ReturnNumber}). Mỗi đơn chỉ được đổi hàng một lần; đơn gốc và hàng thay thế không được trả hoặc đổi tiếp.";
        if (state.Exchanges.Count > 0)
            return $"Đơn này đang có yêu cầu đổi hàng ({state.Exchanges[0].ReturnNumber}) nên không trả hàng được.";
        if (windowClosed) return ReturnPolicy.WindowClosedReason;
        if (nothingLeft && state.Returns.Count > 0)
            return $"Đơn này đã trả hết hàng ({string.Join(", ", state.Returns.Select(r => r.ReturnNumber))}) hoặc phần còn lại đang chờ cửa hàng xử lý.";
        return null;
    }

    /// <summary>Why the order cannot be exchanged; null when an exchange can be requested.</summary>
    public static string? ExchangeReason(State state, bool windowClosed)
    {
        if (state.Completed is { } done)
            return $"Đơn hàng này đã đổi hàng thành công ({done.ReturnNumber}). Mỗi đơn chỉ được đổi hàng một lần; đơn gốc và hàng thay thế không được trả hoặc đổi tiếp.";
        if (state.Exchanges.Count > 0)
            return $"Đơn này đang có yêu cầu đổi hàng ({state.Exchanges[0].ReturnNumber}); vui lòng chờ cửa hàng xử lý xong.";
        if (state.Returns.Count > 0)
            return $"Đơn này đã có yêu cầu trả hàng ({string.Join(", ", state.Returns.Select(r => r.ReturnNumber))}) nên không đổi hàng được; bạn vẫn có thể trả phần còn lại.";
        return windowClosed ? ReturnPolicy.WindowClosedReason : null;
    }
}
