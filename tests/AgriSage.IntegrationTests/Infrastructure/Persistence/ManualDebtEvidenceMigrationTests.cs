using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public class ManualDebtEvidenceMigrationTests
{
    [Fact]
    public void Migration_preserves_legacy_entries_and_adds_evidence_constraints_without_rewriting_debt()
    {
        var operations = new ManualDebtEvidence().UpOperations;
        var columns = operations.OfType<AddColumnOperation>().ToList();
        Assert.Equal(3, columns.Count);
        Assert.All(columns, c => Assert.Equal("debt_entries", c.Table));
        Assert.True(columns.Single(c => c.Name == "incurred_on").IsNullable);
        var photo = columns.Single(c => c.Name == "proof_file_url");
        Assert.True(photo.IsNullable);
        Assert.Equal(1000, photo.MaxLength);
        Assert.Equal(false, columns.Single(c => c.Name == "is_opening_debt").DefaultValue);
        Assert.Equal(2, operations.OfType<AddCheckConstraintOperation>().Count());
        Assert.All(operations, operation => Assert.True(operation is AddColumnOperation or AddCheckConstraintOperation));
    }
}
