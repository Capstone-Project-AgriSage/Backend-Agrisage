using AgriSage.Application.Common.Exceptions;

namespace AgriSage.Application.Features.Orders;

public static class OrderDiscounts
{
    public static decimal Apply(decimal listedPrice, OrderDiscountRequest discount, decimal maximumPercent)
    {
        if (string.IsNullOrWhiteSpace(discount.Reason) || discount.Reason.Trim().Length > 500)
            throw new BusinessRuleException("Cần nhập lý do giảm giá, tối đa 500 ký tự.");
        if (discount.Type is not ("PERCENT" or "AMOUNT") || discount.Value <= 0
            || discount.Value != decimal.Round(discount.Value, 2) || listedPrice <= 0)
            throw new BusinessRuleException("Hình thức hoặc mức giảm giá không hợp lệ.");
        if (discount.Type == "PERCENT" && (discount.Value >= 100 || discount.Value > maximumPercent))
            throw new BusinessRuleException($"Mức giảm giá vượt giới hạn {maximumPercent}% của nhân viên.");
        var amount = discount.Type == "PERCENT" ? listedPrice * discount.Value / 100m : discount.Value;
        if (amount >= listedPrice || amount * 100m > listedPrice * maximumPercent)
            throw new BusinessRuleException($"Mức giảm giá vượt giới hạn {maximumPercent}% hoặc làm giá sau giảm không lớn hơn 0.");
        amount = decimal.Round(amount, 2, MidpointRounding.ToZero);
        if (amount <= 0) throw new BusinessRuleException("Mức giảm giá quá nhỏ.");
        return listedPrice - amount;
    }
}
