using AgriSage.Application.Features.Stores;

namespace AgriSage.UnitTests.Application.Stores;

// STORE.md §validation: three required fields, every optional field is checked only when it has a value.
public class StoreRequestValidatorTests
{
    private static readonly StoreRequestValidator Validator = new();
    private static StoreRequest Valid() => new("Cua hang AgriSage", "12 Duong 3/2", "Can Tho");

    [Fact]
    public void Only_name_address_and_province_are_required()
    {
        Assert.True(Validator.Validate(Valid()).IsValid);
        Assert.False(Validator.Validate(Valid() with { Name = " " }).IsValid);
        Assert.False(Validator.Validate(Valid() with { AddressLine = "" }).IsValid);
        Assert.False(Validator.Validate(Valid() with { Province = "" }).IsValid);
    }

    [Fact]
    public void Blank_optional_fields_are_accepted_so_they_can_be_cleared()
    {
        Assert.True(Validator.Validate(Valid() with { Ward = "", District = " ", PhoneNumber = "", Email = " ", TaxCode = "" }).IsValid);
    }

    [Theory]
    [InlineData("0901234567", true)]
    [InlineData("+84 901 234 567", true)]
    [InlineData("(0292) 3822-123", true)]
    [InlineData("12345", false)]
    [InlineData("0901abc4567", false)]
    [InlineData("0901234567890123456789", false)]
    public void Phone_number_accepts_digits_and_common_separators(string phone, bool valid) =>
        Assert.Equal(valid, Validator.Validate(Valid() with { PhoneNumber = phone }).IsValid);

    [Theory]
    [InlineData("store@example.com", true)]
    [InlineData("not-an-email", false)]
    [InlineData("a@", false)]
    public void Email_must_be_well_formed(string email, bool valid) =>
        Assert.Equal(valid, Validator.Validate(Valid() with { Email = email }).IsValid);

    [Theory]
    [InlineData("1234567890", true)]
    [InlineData("1234567890-001", true)]
    [InlineData("12345", false)]
    [InlineData("12345678AB", false)]
    [InlineData("-123456789", false)]
    [InlineData("1234567890-0012345", false)]
    public void Tax_code_is_ten_to_fourteen_digits_with_optional_branch_suffix(string code, bool valid) =>
        Assert.Equal(valid, Validator.Validate(Valid() with { TaxCode = code }).IsValid);

    [Fact]
    public void Lengths_match_the_database_columns()
    {
        Assert.True(Validator.Validate(Valid() with { Name = new string('a', 200), AddressLine = new string('a', 500), Province = new string('a', 150) }).IsValid);
        Assert.False(Validator.Validate(Valid() with { Name = new string('a', 201) }).IsValid);
        Assert.False(Validator.Validate(Valid() with { AddressLine = new string('a', 501) }).IsValid);
        Assert.False(Validator.Validate(Valid() with { Province = new string('a', 151) }).IsValid);
        Assert.False(Validator.Validate(Valid() with { Ward = new string('a', 151) }).IsValid);
        Assert.False(Validator.Validate(Valid() with { District = new string('a', 151) }).IsValid);
    }

    [Fact]
    public void Messages_are_in_vietnamese_and_name_the_field()
    {
        var result = Validator.Validate(new StoreRequest("", "", ""));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(StoreRequest.Name) && e.ErrorMessage == "Nhập tên cửa hàng.");
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(StoreRequest.AddressLine));
        Assert.Contains(result.Errors, e => e.PropertyName == nameof(StoreRequest.Province));
    }
}
