using System.Globalization;
using System.Text.Json;

namespace AgriSage.Application.Features.Notifications;

public static class BusinessNotificationPolicy
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");
    public static bool Supports(string action) => action is "ORDER_PLACED" or "ORDER_CONFIRMED" or "ORDER_CANCELLED"
        or "ORDER_PREPARING_STARTED" or "ORDER_MARKED_READY" or "ORDER_PICKED_UP"
        or "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" or "DELIVERY_ASSIGNED"
        or "DELIVERY_DISPATCHED" or "DELIVERY_ATTEMPT_COMPLETED" or "DELIVERY_CANCELLED"
        or "DELIVERY_CREATED" or "PAYMENT_FAILED" or "DEBT_PAYMENT_REJECTED" or "PAYMENT_REVERSED"
        or "DEBT_CREATED" or "DEBT_MANUAL_ENTRY" or "CUSTOMER_CREDIT_LIMIT_CHANGED"
        or "DEBT_DISPUTE" or "DEBT_EXTENSION_REQUESTED" or "DEBT_EXTENSION_REJECTED" or "DEBT_ROLLOVER" or "DEBT_CHANGE_DUE_DATE" or "DEBT_ADJUST" or "DEBT_CANCEL" or "DEBT_KEEP"
        or "DEBT_WAIVE_INTEREST" or "DEBT_RESCHEDULE"
        or "RETURN_REQUESTED" or "RETURN_APPROVED" or "RETURN_REJECTED" or "RETURN_CANCELLED"
        or "RETURN_INSPECTION_COMPLETED" or "REFUND_PENDING" or "REFUND_COMPLETED"
        or "REFUND_FAILED" or "REFUND_CANCELLED" or "ORDER_CREATED" or "COUNTER_SALE_COMPLETED"
        or "ORDER_ITEM_REMAINING_CANCELLED" or "ORDER_CONFIRMATION_RETRY_REQUIRED"
        or "RETURN_PICKUP_ASSIGNED" or "RETURN_PICKUP_SCHEDULED" or "RETURN_PICKUP_CANCELLED"
        or "RETURN_PICKUP_COMPLETED" or "RETURN_PICKUP_FAILED" or "EXCHANGE_PAYMENT_REQUIRED"
        or "PAYMENT_NEEDS_REVIEW" or "DELIVERY_INCIDENT_REPORTED" or "DELIVERY_FOLLOW_UP_REQUIRED"
        or "PURCHASE_PLAN_SUBMITTED" or "PURCHASE_PLAN_APPROVED" or "PURCHASE_PLAN_REJECTED" or "PURCHASE_PLAN_CLOSED_SHORT" or "GOODS_RECEIPT_SUBMITTED" or "GOODS_RECEIPT_CONFIRMED" or "GOODS_RECEIPT_REJECTED";

    // With `facts`, debt, payment and credit-limit notifications name the amount, due date, order and Farmer (the type and
    // title stay the same, so the apps need no change); without them, or for other actions, the generic text below.
    public static (string Type, string Title, string Message) Describe(string action, string? newValues = null,
        bool debtPayment = false, NotificationFacts? facts = null)
    {
        var generic = Generic(action, newValues, debtPayment);
        return facts is not null && Detail(action, facts, debtPayment) is { } message ? (generic.Type, generic.Title, message) : generic;
    }

    private static string? Detail(string action, NotificationFacts f, bool debtPayment)
    {
        // The debt is named by its order when it has one ("khoản nợ của đơn DH-0012"), else by its entry number.
        var debt = f.OrderNumber is not null ? $"khoản nợ của đơn {f.OrderNumber}" : f.EntryNumber is not null ? $"khoản nợ {f.EntryNumber}" : "khoản nợ";
        var forOrder = f.OrderNumber is null ? "" : $" của đơn {f.OrderNumber}";
        var code = f.EntryNumber is null ? "" : $" (mã {f.EntryNumber})";
        var of = f.FarmerName is null ? "" : $" của {f.FarmerName}";
        return action switch
        {
            "DEBT_CREATED" when f.Amount is { } total && f.DueDate is { } firstDue && f.Installments > 1 =>
                $"Bạn có khoản nợ mới {Money(total)}{forOrder}, trả {f.Installments} kỳ, kỳ đầu hạn {firstDue:dd/MM/yyyy}. Vui lòng xem chi tiết công nợ.",
            "DEBT_CREATED" or "DEBT_MANUAL_ENTRY" when f.Amount is { } amount && f.DueDate is { } due =>
                $"Bạn có khoản nợ mới {Money(amount)}{forOrder}, hạn trả {due:dd/MM/yyyy}{code}. Vui lòng xem chi tiết công nợ.",
            "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" when debtPayment && f.Amount is { } paid =>
                $"Đã nhận {Money(paid)} trả nợ{of}. Vui lòng xem số nợ còn lại.",
            "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" when f.Amount is { } paid =>
                $"Đã nhận {Money(paid)}{(f.OrderNumber is null ? "" : $" cho đơn {f.OrderNumber}")}. Vui lòng xem chi tiết thanh toán.",
            "DEBT_PAYMENT_REJECTED" when f.Amount is { } refused =>
                $"Cửa hàng chưa xác nhận khoản chuyển khoản trả nợ {Money(refused)}{of}, công nợ chưa thay đổi.{ReasonText(f.Reason)}",
            "PAYMENT_REVERSED" when f.Amount is { } taken =>
                $"Cửa hàng đã hủy ghi nhận khoản trả nợ {Money(taken)}{(f.PaymentNumber is null ? "" : $" (phiếu {f.PaymentNumber})")}, số tiền này được cộng lại vào công nợ."
                + $"{ReasonText(f.Reason)} Vui lòng liên hệ cửa hàng nếu bạn đã trả khoản tiền này.",
            "DEBT_DISPUTE" when f.Outstanding is { } owed =>
                $"{f.FarmerName ?? "Nông dân"} khiếu nại {debt} ({Money(owed)}).{ReasonText(f.Reason)} Vui lòng kiểm tra và xử lý.",
            "DEBT_EXTENSION_REQUESTED" when f.Outstanding is { } owedNow =>
                $"{f.FarmerName ?? "Nông dân"} xin gia hạn {debt} ({Money(owedNow)}).{ReasonText(f.Reason)} Vui lòng xem và trả lời yêu cầu.",
            "DEBT_EXTENSION_REJECTED" =>
                $"Cửa hàng chưa đồng ý gia hạn {debt}.{ReasonText(f.Reason)} Vui lòng liên hệ cửa hàng nếu cần.",
            "DEBT_ROLLOVER" or "DEBT_CHANGE_DUE_DATE" when f.DueDate is { } newDue =>
                $"Hạn trả {debt} đã đổi sang ngày {newDue:dd/MM/yyyy}. Vui lòng xem chi tiết công nợ.",
            "DEBT_ADJUST" when f.Outstanding is { } left =>
                $"Cửa hàng đã giảm {debt}, số còn nợ {Money(left)}. Vui lòng xem chi tiết công nợ.",
            "DEBT_WAIVE_INTEREST" when f.Amount is { } waived && f.Outstanding is { } stillOwed =>
                $"Cửa hàng đã miễn {Money(waived)} tiền lãi của {debt}, số còn nợ {Money(stillOwed)}. Vui lòng xem chi tiết công nợ.",
            "DEBT_RESCHEDULE" when f.Months is { } months && f.DueDate is { } nextDue =>
                $"Cửa hàng đã lùi lịch trả góp {(f.OrderNumber is null ? "" : $"của đơn {f.OrderNumber} ")}thêm {months} tháng, "
                + $"kỳ gần nhất hạn {nextDue:dd/MM/yyyy}.{(f.ChargeInterest == false ? " Các tháng lùi thêm không tính lãi." : "")} Vui lòng xem lịch trả mới.",
            "DEBT_CANCEL" when f.OrderNumber is not null || f.EntryNumber is not null =>
                $"Cửa hàng đã xóa {debt}. Bạn không còn phải trả khoản này.",
            "DEBT_KEEP" when f.Outstanding is { } kept =>
                $"Cửa hàng đã xem xét khiếu nại và giữ nguyên {debt} ({Money(kept)}). Vui lòng liên hệ cửa hàng nếu cần.",
            "CUSTOMER_CREDIT_LIMIT_CHANGED" when f.CreditLimit is { } limit => f.PreviousCreditLimit is { } previous
                ? $"Hạn mức tín dụng{of} đã đổi từ {Money(previous)} thành {Money(limit)}."
                : $"Hạn mức tín dụng{of} hiện là {Money(limit)}.",
            _ => null,
        };
    }

    internal static string Money(decimal amount) => amount.ToString("N0", Vietnamese) + " đ";

    // The Farmer's own words, shortened: the full reason is in the debt's history.
    private static string ReasonText(string? reason)
    {
        var text = reason?.Trim().TrimEnd('.', ' ');
        if (string.IsNullOrEmpty(text)) return "";
        return $" Lý do: {(text.Length > 120 ? text[..117] + "..." : text)}.";
    }

    private static (string Type, string Title, string Message) Generic(string action, string? newValues, bool debtPayment) => action switch
    {
        "ORDER_PLACED" => ("ORDER_PLACED", "Đơn hàng mới chờ xác nhận", "Nông dân vừa đặt đơn hàng mới. Vui lòng kiểm tra và xác nhận đơn hàng."),
        "ORDER_CREATED" => ("ORDER_PLACED", "Đơn hàng mới chờ xác nhận", "Một đơn hàng mới đã được tạo tại cửa hàng và đang chờ xác nhận."),
        "COUNTER_SALE_COMPLETED" => ("ORDER_STATUS_CHANGED", "Đơn bán tại quầy đã hoàn tất", "Đơn bán tại quầy đã được thanh toán và bàn giao hàng."),
        "ORDER_ITEM_REMAINING_CANCELLED" => ("ORDER_STATUS_CHANGED", "Đã hủy phần hàng còn lại", "Phần hàng còn lại của đơn hàng đã được hủy. Vui lòng xem chi tiết đơn hàng."),
        "ORDER_CONFIRMED" => ("ORDER_STATUS_CHANGED", "Đơn hàng đã được xác nhận", "Đơn hàng đã được xác nhận. Vui lòng xem chi tiết đơn hàng."),
        // P3: an online FULL_PAYMENT order left unpaid is cancelled by the system (audit values carry automatic = true).
        "ORDER_CANCELLED" when Flag(newValues, "automatic") => ("ORDER_STATUS_CHANGED", "Đơn hàng đã tự hủy",
            $"Đơn hàng{Text(newValues, "orderNumber", " ")} đã tự hủy vì chưa được thanh toán sau 24 giờ. Bạn có thể đặt lại khi cần."),
        "ORDER_CANCELLED" => ("ORDER_STATUS_CHANGED", "Đơn hàng đã được hủy", "Đơn hàng đã được hủy. Vui lòng xem chi tiết đơn hàng."),
        "ORDER_PREPARING_STARTED" => ("ORDER_STATUS_CHANGED", "Đơn hàng đang được chuẩn bị", "Cửa hàng đang chuẩn bị hàng cho bạn."),
        "ORDER_MARKED_READY" => ("ORDER_STATUS_CHANGED", "Đơn hàng đã sẵn sàng", "Đơn hàng của bạn đã sẵn sàng để nhận hoặc giao."),
        "ORDER_PICKED_UP" => ("ORDER_STATUS_CHANGED", "Đã ghi nhận nhận hàng", "Cửa hàng đã ghi nhận lần nhận hàng của bạn."),
        "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" when debtPayment =>
            ("DEBT_PAYMENT_CONFIRMED", "Đã xác nhận thanh toán công nợ", "Khoản thanh toán công nợ đã được xác nhận."),
        "PAYMENT_RECEIVED" or "DEBT_PAYMENT_CONFIRMED" => ("PAYMENT_CONFIRMED", "Đã xác nhận thanh toán", "Khoản thanh toán đã được xác nhận."),
        "PAYMENT_FAILED" or "DEBT_PAYMENT_REJECTED" => ("PAYMENT_FAILED", "Thanh toán không thành công", "Khoản thanh toán không thành công hoặc bị từ chối. Vui lòng kiểm tra chi tiết thanh toán."),
        "PAYMENT_REVERSED" => ("DEBT_PAYMENT_REVERSED", "Đã hủy ghi nhận khoản trả nợ", "Cửa hàng đã hủy ghi nhận một khoản trả nợ. Vui lòng xem lại số nợ còn phải trả."),
        "DEBT_CREATED" or "DEBT_MANUAL_ENTRY" => ("DEBT_CREATED", "Có khoản công nợ mới", "Một khoản công nợ mới đã phát sinh. Vui lòng kiểm tra số tiền và hạn thanh toán."),
        "DEBT_EXTENSION_REQUESTED" => ("DEBT_EXTENSION_REQUESTED", "Nông dân xin gia hạn nợ", "Có yêu cầu gia hạn mới về một khoản công nợ. Vui lòng xem lý do và trả lời."),
        "DEBT_EXTENSION_REJECTED" => ("DEBT_EXTENSION_REJECTED", "Cửa hàng chưa đồng ý gia hạn", "Cửa hàng đã xem yêu cầu gia hạn khoản nợ của bạn và chưa đồng ý. Vui lòng xem lý do hoặc liên hệ cửa hàng."),
        "DEBT_DISPUTE" => ("DEBT_DISPUTED", "Nông dân khiếu nại công nợ", "Có khiếu nại mới về khoản công nợ. Vui lòng kiểm tra lý do và xử lý."),
        // F3.14: the Farmer is told when the store changes a debt: new due date, reduced, forgiven, dispute kept.
        "DEBT_ROLLOVER" or "DEBT_CHANGE_DUE_DATE" => ("DEBT_DUE_DATE_CHANGED", "Hạn trả nợ đã thay đổi", "Cửa hàng đã cập nhật hạn trả của một khoản công nợ. Vui lòng xem hạn trả mới."),
        "DEBT_ADJUST" => ("DEBT_REDUCED", "Khoản công nợ đã được giảm", "Cửa hàng đã giảm số tiền của một khoản công nợ. Vui lòng xem số tiền còn nợ."),
        "DEBT_CANCEL" => ("DEBT_CANCELLED", "Khoản công nợ đã được xóa", "Cửa hàng đã xóa một khoản công nợ của bạn. Vui lòng xem chi tiết."),
        // 2026-12-18: the owner waives interest or moves the unpaid instalments later.
        "DEBT_WAIVE_INTEREST" => ("DEBT_REDUCED", "Tiền lãi đã được miễn", "Cửa hàng đã miễn một phần tiền lãi của khoản công nợ. Vui lòng xem số tiền còn nợ."),
        "DEBT_RESCHEDULE" => ("DEBT_DUE_DATE_CHANGED", "Lịch trả góp đã được lùi", "Cửa hàng đã lùi lịch trả góp của bạn. Vui lòng xem lịch trả mới."),
        "DEBT_KEEP" => ("DEBT_DISPUTE_RESOLVED", "Khiếu nại công nợ đã được xử lý", "Cửa hàng đã xem xét khiếu nại và giữ nguyên số nợ. Vui lòng liên hệ cửa hàng nếu cần."),
        "ORDER_CONFIRMATION_RETRY_REQUIRED" => ("PAYMENT_NEEDS_REVIEW", "Đã nhận tiền, cần kiểm tra giữ hàng", "Đơn đã nhận thanh toán. Kiểm tra tồn kho và tiếp tục xác nhận hoặc hoàn tiền; không thu lại tiền khách."),
        "DELIVERY_CREATED" => ("DELIVERY_REQUIRED", "Đơn hàng cần giao", "Phiếu giao hàng mới đã được tạo. Vui lòng kiểm tra và phân công giao hàng."),
        "DELIVERY_ASSIGNED" => ("DELIVERY_ASSIGNED", "Bạn được giao một phiếu giao hàng", "Vui lòng kiểm tra phiếu giao hàng vừa được phân công."),
        "DELIVERY_DISPATCHED" => ("ORDER_STATUS_CHANGED", "Đơn hàng đang được giao", "Nhân viên đang giao hàng cho bạn."),
        "DELIVERY_CANCELLED" => ("ORDER_STATUS_CHANGED", "Phiếu giao hàng đã được hủy", "Phiếu giao hàng của bạn có thay đổi. Vui lòng xem chi tiết."),
        "DELIVERY_ATTEMPT_COMPLETED" when SnapshotStatus(newValues) == "FAILED" =>
            ("DELIVERY_FAILED", "Giao hàng thất bại", "Lần giao hàng không thành công. Vui lòng xem chi tiết và phương án giao lại."),
        "DELIVERY_ATTEMPT_COMPLETED" when SnapshotStatus(newValues) == "PARTIAL_SUCCESS" =>
            ("DELIVERY_PARTIAL", "Đã giao một phần đơn hàng", "Một phần hàng đã được giao. Vui lòng kiểm tra số lượng còn lại."),
        "DELIVERY_ATTEMPT_COMPLETED" when SnapshotStatus(newValues) == "SUCCESS" =>
            ("DELIVERY_COMPLETED", "Giao hàng thành công", "Lần giao hàng đã hoàn tất thành công. Vui lòng xem chi tiết đơn hàng."),
        "DELIVERY_ATTEMPT_COMPLETED" => ("DELIVERY_COMPLETED", "Đã cập nhật kết quả giao hàng", "Vui lòng xem số lượng đã giao và hàng còn lại trong phiếu giao hàng."),
        "CUSTOMER_CREDIT_LIMIT_CHANGED" => ("CREDIT_LIMIT_CHANGED", "Hạn mức tín dụng đã thay đổi", "Cửa hàng đã cập nhật hạn mức tín dụng của bạn."),
        "RETURN_REQUESTED" => ("RETURN_REQUESTED", "Có yêu cầu trả hàng mới", "Vui lòng kiểm tra và xử lý yêu cầu trả hàng mới."),
        "RETURN_APPROVED" => ("RETURN_RESULT", "Yêu cầu trả hàng được chấp thuận", "Cửa hàng đã chấp thuận yêu cầu trả hàng. Vui lòng xem hướng dẫn trả hàng."),
        "RETURN_REJECTED" => ("RETURN_RESULT", "Yêu cầu trả hàng bị từ chối", "Cửa hàng đã từ chối yêu cầu trả hàng. Vui lòng xem chi tiết hoặc liên hệ cửa hàng."),
        "RETURN_CANCELLED" => ("RETURN_RESULT", "Yêu cầu trả hàng đã được hủy", "Yêu cầu trả hàng đã được hủy. Vui lòng xem chi tiết đơn hàng."),
        "RETURN_INSPECTION_COMPLETED" => ("RETURN_RESULT", "Đã có kết quả kiểm tra hàng trả", "Cửa hàng đã kiểm tra hàng trả và cập nhật kết quả xử lý."),
        // Exchange at home: the pickup of an exchange's goods speaks of "hàng đổi" (audit values carry exchange = true).
        "RETURN_PICKUP_ASSIGNED" when IsExchange(newValues) => ("RETURN_PICKUP_ASSIGNED", "Bạn được giao việc lấy hàng đổi", "Vui lòng xem địa chỉ và giờ hẹn lấy hàng đổi vừa được phân công."),
        "RETURN_PICKUP_SCHEDULED" when IsExchange(newValues) => ("RETURN_PICKUP", "Cửa hàng sẽ đến lấy hàng đổi", "Nhân viên cửa hàng sẽ đến lấy hàng bạn muốn đổi. Vui lòng xem giờ hẹn trong chi tiết yêu cầu đổi hàng."),
        "RETURN_PICKUP_CANCELLED" when IsExchange(newValues) => ("RETURN_PICKUP_CANCELLED", "Việc lấy hàng đổi đã được hủy", "Một việc lấy hàng đổi của bạn đã được hủy hoặc chuyển cho người khác."),
        "RETURN_PICKUP_COMPLETED" when IsExchange(newValues) => ("RETURN_PICKUP", "Đã lấy hàng đổi", "Nhân viên cửa hàng đã lấy hàng bạn muốn đổi và đang mang về cửa hàng kiểm tra."),
        "RETURN_PICKUP_FAILED" when IsExchange(newValues) => ("RETURN_PICKUP", "Chưa lấy được hàng đổi", "Lần lấy hàng đổi chưa thành công. Vui lòng xem lý do trong chi tiết yêu cầu đổi hàng."),
        "EXCHANGE_PAYMENT_REQUIRED" => ("EXCHANGE_PAYMENT_REQUIRED", "Thanh toán chênh lệch đổi hàng",
            $"Hàng mới đắt hơn hàng đổi lại{AmountText(newValues)}. Vui lòng thanh toán phần chênh lệch trong đơn thay thế để cửa hàng giao hàng."),
        // Return pickup attempts (FLOW_4 §6).
        "RETURN_PICKUP_ASSIGNED" => ("RETURN_PICKUP_ASSIGNED", "Bạn được giao việc lấy hàng trả", "Vui lòng xem địa chỉ và giờ hẹn lấy hàng trả vừa được phân công."),
        "RETURN_PICKUP_SCHEDULED" => ("RETURN_PICKUP", "Cửa hàng sẽ đến lấy hàng trả", "Nhân viên cửa hàng sẽ đến lấy hàng trả. Vui lòng xem giờ hẹn trong chi tiết yêu cầu trả hàng."),
        "RETURN_PICKUP_CANCELLED" => ("RETURN_PICKUP_CANCELLED", "Việc lấy hàng trả đã được hủy", "Một việc lấy hàng trả của bạn đã được hủy hoặc chuyển cho người khác."),
        "RETURN_PICKUP_COMPLETED" => ("RETURN_PICKUP", "Đã lấy hàng trả", "Nhân viên cửa hàng đã lấy hàng trả và đang mang về cửa hàng."),
        "RETURN_PICKUP_FAILED" => ("RETURN_PICKUP", "Chưa lấy được hàng trả", "Lần lấy hàng trả chưa thành công. Vui lòng xem lý do trong chi tiết yêu cầu trả hàng."),
        "REFUND_PENDING" => ("REFUND_REQUESTED", "Có yêu cầu hoàn tiền", "Có khoản hoàn tiền đang chờ xử lý. Vui lòng kiểm tra yêu cầu hoàn tiền."),
        "REFUND_COMPLETED" => ("REFUND_RESULT", "Hoàn tiền thành công", "Khoản hoàn tiền đã được xác nhận hoàn tất. Vui lòng kiểm tra chi tiết đơn hàng."),
        "REFUND_FAILED" => ("REFUND_RESULT", "Hoàn tiền không thành công", "Khoản hoàn tiền chưa thực hiện thành công. Vui lòng xem chi tiết hoặc liên hệ cửa hàng."),
        "REFUND_CANCELLED" => ("REFUND_RESULT", "Yêu cầu hoàn tiền đã được hủy", "Yêu cầu hoàn tiền đã được hủy. Vui lòng kiểm tra chi tiết đơn hàng."),
        // P1: money payOS reports that was not taken as a normal payment; for the store team only.
        "PAYMENT_NEEDS_REVIEW" => ("PAYMENT_NEEDS_REVIEW", "Thanh toán payOS cần kiểm tra", ReviewText(newValues)),
        // FLOW_2 §8: an open incident stops the next trip until the store decides.
        "DELIVERY_INCIDENT_REPORTED" => ("DELIVERY_INCIDENT", "Sự cố giao hàng cần xử lý",
            "Có sự cố giao hàng đang chờ cửa hàng xử lý. Phiếu giao chỉ được giao tiếp sau khi sự cố được xử lý."),
        // D6: a cancelled delivery note leaves the order holding stock (and maybe the Farmer's money); for the store team only.
        "DELIVERY_FOLLOW_UP_REQUIRED" => ("DELIVERY_FOLLOW_UP", "Đơn cần xử lý sau khi hủy phiếu giao", FollowUpText(newValues)),
        "PURCHASE_PLAN_SUBMITTED" => ("PURCHASE_REVIEW", "Kế hoạch nhập chờ duyệt", "Mở chứng từ để xem chi tiết."),
        "PURCHASE_PLAN_APPROVED" => ("PURCHASE_REVIEW", "Kế hoạch nhập đã được duyệt", "Mở chứng từ để xem chi tiết."),
        "PURCHASE_PLAN_REJECTED" => ("PURCHASE_REVIEW", "Kế hoạch nhập bị từ chối", "Mở chứng từ để xem chi tiết."),
        "PURCHASE_PLAN_CLOSED_SHORT" => ("PURCHASE_REVIEW", "Đã kết thúc kế hoạch nhập thiếu hàng", "Mở chứng từ để xem chi tiết."),
        "GOODS_RECEIPT_SUBMITTED" => ("PURCHASE_REVIEW", "Phiếu nhập chờ duyệt", "Mở chứng từ để xem chi tiết."),
        "GOODS_RECEIPT_CONFIRMED" => ("PURCHASE_REVIEW", "Phiếu nhập đã được ghi kho", "Mở chứng từ để xem chi tiết."),
        "GOODS_RECEIPT_REJECTED" => ("PURCHASE_REVIEW", "Phiếu nhập bị từ chối", "Mở chứng từ để xem chi tiết."),
        _ => throw new InvalidOperationException("Unsupported business notification.")
    };

    private static string ReviewText(string? values)
    {
        string? kind = null, number = null, status = null;
        decimal? paid = null, expected = null;
        if (values is not null)
        {
            using var document = JsonDocument.Parse(values);
            var root = document.RootElement;
            if (root.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String) kind = k.GetString();
            if (root.TryGetProperty("paymentNumber", out var n) && n.ValueKind == JsonValueKind.String) number = n.GetString();
            if (root.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String) status = st.GetString();
            if (root.TryGetProperty("paidAmount", out var p) && p.TryGetDecimal(out var pv)) paid = pv;
            if (root.TryGetProperty("expectedAmount", out var e) && e.TryGetDecimal(out var ev)) expected = ev;
        }

        var payment = number is null ? "một thanh toán" : $"thanh toán {number}";
        var received = paid is { } amount ? Money(amount) : "tiền";
        return kind switch
        {
            "PAID_AFTER_CLOSE" => $"payOS báo đã nhận {received} cho {payment} đã đóng. Kiểm tra tài khoản rồi hoàn tiền cho khách hoặc ghi nhận thủ công.",
            "AMOUNT_MISMATCH" => $"payOS báo nhận {received}, khác số {(expected is { } x ? Money(x) : "cần trả")} của {payment}. "
                + (status == "FAILED" ? "Link đã hết hạn nên thanh toán đã đóng" : "Thanh toán vẫn đang chờ") + ": kiểm tra tài khoản và xử lý thủ công.",
            "NOT_APPLIED" => $"Đã nhận {received} qua payOS cho {payment} nhưng không ghi được vào đơn. Kiểm tra và xử lý thủ công.",
            _ => "payOS báo một khoản tiền chưa được ghi nhận như thanh toán bình thường. Vui lòng kiểm tra.",
        };
    }

    private static string FollowUpText(string? values)
    {
        var delivery = Text(values, "deliveryNumber", " ");
        var order = Text(values, "orderNumber", " ");
        var paid = Number(values, "paidAvailable") is { } amount && amount > 0 ? $", khách đã trả {Money(amount)}" : "";
        return $"Phiếu giao{delivery} đã hủy nhưng đơn{order} vẫn đang giữ hàng{paid}. "
            + "Hãy tạo phiếu giao mới, hoặc hủy phần còn lại của đơn (và hoàn tiền nếu khách đã trả).";
    }

    private static bool Flag(string? values, string name)
    {
        if (values is null) return false;
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;
    }

    // " DH-0012" (with the prefix) when the value is there, else "".
    private static string Text(string? values, string name, string prefix)
    {
        if (values is null) return "";
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()) ? prefix + value.GetString() : "";
    }

    private static decimal? Number(string? values, string name)
    {
        if (values is null) return null;
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty(name, out var value) && value.TryGetDecimal(out var number) ? number : null;
    }

    private static bool IsExchange(string? values)
    {
        if (values is null) return false;
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty("exchange", out var flag) && flag.ValueKind == JsonValueKind.True;
    }

    private static string AmountText(string? values)
    {
        if (values is null) return "";
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty("amount", out var amount) && amount.TryGetDecimal(out var value)
            ? $" {Money(value)}" : "";
    }

    private static string? SnapshotStatus(string? values)
    {
        if (values is null) return null;
        using var document = JsonDocument.Parse(values);
        return document.RootElement.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String
            ? status.GetString() : null;
    }
}
