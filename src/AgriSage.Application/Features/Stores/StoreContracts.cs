using FluentValidation;
using System.Text.RegularExpressions;

namespace AgriSage.Application.Features.Stores;

public sealed record StoreRequest(string Name, string AddressLine, string Province, string? Ward = null, string? District = null,
    string? PhoneNumber = null, string? Email = null, string? TaxCode = null);

public sealed record StoreResponse(Guid Id, string Code, string Name, string AddressLine, string? Ward, string? District, string Province,
    string? PhoneNumber, string? Email, string? TaxCode, string Status, DateTimeOffset UpdatedAt);

public interface IStoreService
{
    Task<StoreResponse> GetAsync(CancellationToken cancellationToken);
    Task<StoreResponse> UpdateAsync(StoreRequest request, CancellationToken cancellationToken);
}

public sealed partial class StoreRequestValidator : AbstractValidator<StoreRequest>
{
    public StoreRequestValidator()
    {
        RuleFor(r => r.Name).NotEmpty().WithMessage("Nhập tên cửa hàng.").MaximumLength(200).WithMessage("Tên cửa hàng tối đa 200 ký tự.");
        RuleFor(r => r.AddressLine).NotEmpty().WithMessage("Nhập địa chỉ.").MaximumLength(500).WithMessage("Địa chỉ tối đa 500 ký tự.");
        RuleFor(r => r.Province).NotEmpty().WithMessage("Nhập tỉnh/thành.").MaximumLength(150).WithMessage("Tỉnh/thành tối đa 150 ký tự.");
        RuleFor(r => r.Ward).MaximumLength(150);
        RuleFor(r => r.District).MaximumLength(150);
        RuleFor(r => r.PhoneNumber).Must(ValidPhone).WithMessage("Số điện thoại chỉ gồm số, khoảng trắng và + - . ( ), từ 8 đến 20 ký tự.")
            .When(r => !string.IsNullOrWhiteSpace(r.PhoneNumber));
        RuleFor(r => r.Email).EmailAddress().WithMessage("Email không hợp lệ.").MaximumLength(255).WithMessage("Email tối đa 255 ký tự.")
            .When(r => !string.IsNullOrWhiteSpace(r.Email));
        RuleFor(r => r.TaxCode).Must(ValidTaxCode).WithMessage("Mã số thuế chỉ gồm số và dấu gạch ngang, từ 10 đến 14 ký tự.")
            .When(r => !string.IsNullOrWhiteSpace(r.TaxCode));
    }

    private static bool ValidPhone(string? value) =>
        value is not null && value.Trim().Length is >= 8 and <= 20 && PhoneShape().IsMatch(value.Trim())
        && value.Count(char.IsDigit) >= 8;

    private static bool ValidTaxCode(string? value) => value is not null && TaxCodeShape().IsMatch(value.Trim());

    [GeneratedRegex(@"^[0-9+().\- ]+$")]
    private static partial Regex PhoneShape();

    [GeneratedRegex(@"^[0-9][0-9\-]{8,12}[0-9]$")]
    private static partial Regex TaxCodeShape();
}
