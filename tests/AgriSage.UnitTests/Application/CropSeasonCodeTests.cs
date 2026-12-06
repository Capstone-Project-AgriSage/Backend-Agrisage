using AgriSage.Application.Features.Debt;

namespace AgriSage.UnitTests.Application;

public sealed class CropSeasonCodeTests
{
    [Theory]
    [InlineData("Đông Xuân 2026–2027", "DX-2027")]
    [InlineData("Hè Thu 2027", "HT-2027")]
    [InlineData("123", "VU-2027")]
    public void Codes_remove_accents_and_use_harvest_year(string name, string expected)
        => Assert.Equal(expected, CropSeasonCode.Generate(name, 2027, []));

    [Fact]
    public void Collisions_use_the_first_free_suffix_case_insensitively()
        => Assert.Equal("DX-2027-3", CropSeasonCode.Generate("Đông Xuân", 2027, ["dx-2027", "DX-2027-2", "DX-2027-4"]));
}
