using AgriSage.Application.Common;
using AgriSage.Application.Common.Exceptions;
using AgriSage.Domain.Features.Returns.Enums;

namespace AgriSage.Application.Features.Returns;

internal static class ReturnInspectionPolicy
{
    public const int ExpiryNoteLimit = 950;
    public static (ReturnConditionStatus Condition, string? Note) Resolve(ReturnInspectionRequest request)
    {
        EnumText.TryParse<ReturnConditionStatus>(request.ConditionStatus, out var condition);
        var note = Texts.Clean(request.InspectionNote);
        if (condition == ReturnConditionStatus.Expired && request.StoreResponsible)
        {
            if (note is null) throw new BusinessRuleException("Ghi rõ bằng chứng hàng hết hạn thuộc trách nhiệm cửa hàng.");
            if (note.Length > ExpiryNoteLimit) throw new BusinessRuleException("Ghi chú xác minh hết hạn quá dài. Tối đa 950 ký tự.");
            return (ReturnConditionStatus.StoreFault, "Hết hạn sử dụng — cửa hàng chịu trách nhiệm. " + note);
        }
        return (condition, note);
    }
}
