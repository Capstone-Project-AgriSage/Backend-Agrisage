using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

public sealed class SalesReturnEvidenceMigrationTests
{
    [Fact]
    public void Adds_nullable_evidence_url_without_rewriting_existing_returns()
    {
        var column = Assert.IsType<AddColumnOperation>(Assert.Single(new AddSalesReturnEvidenceImage().UpOperations));
        Assert.Equal("sales_returns", column.Table);
        Assert.Equal("evidence_image_url", column.Name);
        Assert.Equal("character varying(1000)", column.ColumnType);
        Assert.Equal(1000, column.MaxLength);
        Assert.True(column.IsNullable);
    }
}
