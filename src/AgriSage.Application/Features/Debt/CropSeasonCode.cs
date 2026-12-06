using System.Globalization;
using System.Text;

namespace AgriSage.Application.Features.Debt;

public static class CropSeasonCode
{
    public static string Generate(string name, int harvestYear, IEnumerable<string> existingCodes)
    {
        var normalized = name.Normalize(NormalizationForm.FormD);
        var ascii = new string(normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => c is 'đ' or 'Đ' ? 'D' : c).ToArray());
        var initials = string.Concat(ascii.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsAsciiLetter(w[0])).Select(w => char.ToUpperInvariant(w[0])));
        var prefix = string.IsNullOrEmpty(initials) ? "VU" : initials[..Math.Min(initials.Length, 12)];
        var basis = $"{prefix}-{harvestYear}";
        var used = existingCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = basis;
        for (var suffix = 2; used.Contains(code); suffix++) code = $"{basis}-{suffix}";
        return code;
    }
}
