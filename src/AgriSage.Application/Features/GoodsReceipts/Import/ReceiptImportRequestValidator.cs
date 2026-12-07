using FluentValidation;

namespace AgriSage.Application.Features.GoodsReceipts.Import;

// Header form fields; the file itself is checked by GoodsReceiptImportService (type, size, rows).
public sealed class ReceiptImportRequestValidator : AbstractValidator<ReceiptImportRequest>
{
    public ReceiptImportRequestValidator()
    {
        RuleFor(r => r.SupplierId).NotEmpty()
            .WithMessage("Điền nhà cung cấp trong trang Thông tin đơn hàng của Excel hoặc chọn nhà cung cấp khi nhập.");
        RuleFor(r => r.SupplierInvoiceNumber).MaximumLength(100);
        RuleFor(r => r.SupplierDeliveryReference).MaximumLength(100);
        RuleFor(r => r.SupplierInvoiceNumber).NotEmpty()
            .WithMessage("Điền số hóa đơn khi đã có mã chứng từ giao hàng.")
            .When(r => !string.IsNullOrWhiteSpace(r.SupplierDeliveryReference));
        RuleFor(r => r.Note).MaximumLength(1000);
    }

    // Import validates after merging workbook headers, outside the API validation filter.
    // Use the application's validation exception so malformed input returns 400, not 500.
    public async Task ValidateForImportAsync(ReceiptImportRequest request, CancellationToken cancellationToken)
    {
        var result = await ValidateAsync(request, cancellationToken);
        if (!result.IsValid)
        {
            throw new AgriSage.Application.Common.Exceptions.ValidationException(result.Errors
                .GroupBy(error => char.ToLowerInvariant(error.PropertyName[0]) + error.PropertyName[1..])
                .ToDictionary(group => group.Key, group => group.Select(error => error.ErrorMessage).Distinct().ToArray()));
        }
    }
}
