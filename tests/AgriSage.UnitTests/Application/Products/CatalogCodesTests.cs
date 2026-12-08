using AgriSage.Application.Features.Products;

namespace AgriSage.UnitTests.Application.Products;

public sealed class CatalogCodesTests
{
    [Theory]
    [InlineData("Phân bón lá", "PHAN-BON-LA")]
    [InlineData("Thuốc bảo vệ thực vật", "THUOC-BAO-VE-THUC-VAT")]
    [InlineData("Đạm Cà Mau", "DAM-CA-MAU")]
    [InlineData("  Bayer  ", "BAYER")]
    [InlineData("Syngenta (Việt Nam) / VN", "SYNGENTA-VIET-NAM-VN")]
    [InlineData("NPK 16-16-8", "NPK-16-16-8")]
    public void Base_removes_accents_and_joins_words_with_a_dash(string name, string expected)
        => Assert.Equal(expected, CatalogCodes.Base(name, "X", 50));

    [Theory]
    [InlineData("!!!")]
    [InlineData("   ")]
    [InlineData("---")]
    public void Base_falls_back_when_the_name_has_no_letter_or_digit(string name)
        => Assert.Equal("DM", CatalogCodes.Base(name, "DM", 50));

    [Fact]
    public void Base_leaves_room_for_a_number_suffix_in_the_column()
    {
        var code = CatalogCodes.Base(new string('a', 80), "DM", 30);

        Assert.True(code.Length + "-99999".Length <= 30);
        Assert.Equal(new string('A', code.Length), code);
    }

    [Fact]
    public void Base_does_not_end_on_a_dash_after_cutting()
    {
        // Room is 24 characters: 23 letters, then the dash between the words is the 24th and would dangle.
        var code = CatalogCodes.Base(new string('a', 23) + " bbbbbbbb", "DM", 30);

        Assert.Equal(new string('A', 23), code);
    }

    [Fact]
    public void FirstFree_returns_the_base_when_unused()
        => Assert.Equal("BAYER", CatalogCodes.FirstFree("BAYER", ["BASF", "BAYER-X"]));

    [Fact]
    public void FirstFree_uses_the_first_free_suffix_ignoring_case()
        => Assert.Equal("BAYER-3", CatalogCodes.FirstFree("BAYER", ["bayer", "BAYER-2", "BAYER-4"]));
}
