using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReturnCollection : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "collection_method",
                table: "sales_returns",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "STORE_DROP_OFF");

            migrationBuilder.AddColumn<string>(
                name: "pickup_address_line",
                table: "sales_returns",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "pickup_assigned_at",
                table: "sales_returns",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pickup_assigned_by",
                table: "sales_returns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "pickup_assigned_store_member_id",
                table: "sales_returns",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_district",
                table: "sales_returns",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "pickup_latitude",
                table: "sales_returns",
                type: "numeric(10,7)",
                precision: 10,
                scale: 7,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "pickup_longitude",
                table: "sales_returns",
                type: "numeric(10,7)",
                precision: 10,
                scale: 7,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_province",
                table: "sales_returns",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_recipient_name",
                table: "sales_returns",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_recipient_phone",
                table: "sales_returns",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "pickup_ward",
                table: "sales_returns",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_sales_returns_pickup_assigned_store_member_id",
                table: "sales_returns",
                column: "pickup_assigned_store_member_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_returns_collection_method",
                table: "sales_returns",
                sql: "collection_method IN ('STORE_DROP_OFF', 'STAFF_PICKUP')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_returns_pickup_address",
                table: "sales_returns",
                sql: "(collection_method = 'STAFF_PICKUP' AND NULLIF(btrim(pickup_recipient_name), '') IS NOT NULL AND NULLIF(btrim(pickup_recipient_phone), '') IS NOT NULL AND NULLIF(btrim(pickup_address_line), '') IS NOT NULL AND NULLIF(btrim(pickup_province), '') IS NOT NULL) OR (collection_method = 'STORE_DROP_OFF' AND pickup_recipient_name IS NULL AND pickup_recipient_phone IS NULL AND pickup_address_line IS NULL AND pickup_province IS NULL AND pickup_ward IS NULL AND pickup_district IS NULL AND pickup_latitude IS NULL AND pickup_longitude IS NULL AND pickup_assigned_store_member_id IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_sales_returns_pickup_assignment",
                table: "sales_returns",
                sql: "(pickup_assigned_store_member_id IS NULL AND pickup_assigned_by IS NULL AND pickup_assigned_at IS NULL) OR (pickup_assigned_store_member_id IS NOT NULL AND pickup_assigned_by IS NOT NULL AND pickup_assigned_at IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "fk_sales_returns_pickup_assigned_by",
                table: "sales_returns",
                column: "pickup_assigned_by",
                principalTable: "users",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "fk_sales_returns_pickup_assigned_store_member_id",
                table: "sales_returns",
                column: "pickup_assigned_store_member_id",
                principalTable: "store_members",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_sales_returns_pickup_assigned_by",
                table: "sales_returns");

            migrationBuilder.DropForeignKey(
                name: "fk_sales_returns_pickup_assigned_store_member_id",
                table: "sales_returns");

            migrationBuilder.DropIndex(
                name: "ix_sales_returns_pickup_assigned_store_member_id",
                table: "sales_returns");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_returns_collection_method",
                table: "sales_returns");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_returns_pickup_address",
                table: "sales_returns");

            migrationBuilder.DropCheckConstraint(
                name: "ck_sales_returns_pickup_assignment",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "collection_method",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_address_line",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_assigned_at",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_assigned_by",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_assigned_store_member_id",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_district",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_latitude",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_longitude",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_province",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_recipient_name",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_recipient_phone",
                table: "sales_returns");

            migrationBuilder.DropColumn(
                name: "pickup_ward",
                table: "sales_returns");
        }
    }
}
