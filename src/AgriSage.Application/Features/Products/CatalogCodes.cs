using System.Globalization;
using System.Text;

namespace AgriSage.Application.Features.Products;

// Codes of categories, brands and units when the caller sends none: the name without accents, in capitals, words joined
// by "-" ("Phân bón lá" → "PHAN-BON-LA"); the first free one of CODE, CODE-2, CODE-3... (case-insensitive).
public static class CatalogCodes
{
    // Room kept free at the end of the column for "-<number>".
    private const int SuffixRoom = 6;

    public static string Base(string name, string fallback, int maxLength)
    {
        var builder = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            var letter = c is 'đ' or 'Đ' ? 'D' : c;
            if (char.IsAsciiLetterOrDigit(letter))
            {
                builder.Append(char.ToUpperInvariant(letter));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var code = builder.ToString().Trim('-');
        if (code.Length > maxLength - SuffixRoom)
        {
            code = code[..(maxLength - SuffixRoom)].TrimEnd('-');
        }

        return code.Length == 0 ? fallback : code;
    }

    public static string FirstFree(string basis, IEnumerable<string> existingCodes)
    {
        var used = existingCodes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = basis;
        for (var suffix = 2; used.Contains(code); suffix++)
        {
            code = $"{basis}-{suffix}";
        }

        return code;
    }
}
