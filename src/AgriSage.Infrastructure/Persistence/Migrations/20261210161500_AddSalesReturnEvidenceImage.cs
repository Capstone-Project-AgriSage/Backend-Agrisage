using AgriSage.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AgriSageDbContext))]
[Migration("20261210161500_AddSalesReturnEvidenceImage")]
public partial class AddSalesReturnEvidenceImage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<string>(
            name: "evidence_image_url",
            table: "sales_returns",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "evidence_image_url", table: "sales_returns");
}
