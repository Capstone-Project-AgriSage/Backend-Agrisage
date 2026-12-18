using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CreditPlanLedger : Migration
    {
        // WholeDongWriteSafety lists the money columns that existed then; the two tables get their trigger again with the
        // columns they have now.
        private const string WholeVndTriggers = """
            DO $body$
            DECLARE t record;
            BEGIN
              FOR t IN SELECT table_schema,table_name,string_agg(quote_literal(column_name),',' ORDER BY column_name) AS args
                FROM information_schema.columns WHERE table_schema=current_schema() AND data_type='numeric'
                  AND numeric_scale=2 AND numeric_precision=18 AND table_name IN ('debt_entries','debt_transactions')
                GROUP BY table_schema,table_name
              LOOP
                EXECUTE format('DROP TRIGGER IF EXISTS whole_vnd_write ON %I.%I', t.table_schema,t.table_name);
                EXECUTE format('CREATE TRIGGER whole_vnd_write BEFORE INSERT OR UPDATE ON %I.%I FOR EACH ROW EXECUTE FUNCTION agrisage_validate_whole_vnd(%s)', t.table_schema,t.table_name,t.args);
              END LOOP;
            END $body$;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_transactions_transaction_type",
                table: "debt_transactions");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_delivery_attempt_id",
                table: "debt_entries");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_outstanding_within_original",
                table: "debt_entries");

            migrationBuilder.AddColumn<int>(
                name: "credit_installments",
                table: "orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "credit_interest_free_months",
                table: "orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "credit_monthly_rate",
                table: "orders",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "credit_overdue_monthly_rate",
                table: "orders",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "credit_plan",
                table: "orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "credit_terms_accepted_at",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "credit_terms_accepted_by",
                table: "orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "interest_delta",
                table: "debt_transactions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_interest_delta",
                table: "debt_transactions",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "installment_count",
                table: "debt_entries",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "installment_number",
                table: "debt_entries",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<DateOnly>(
                name: "interest_accrued_through",
                table: "debt_entries",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "interest_amount",
                table: "debt_entries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<int>(
                name: "interest_free_months",
                table: "debt_entries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "interest_outstanding",
                table: "debt_entries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "monthly_interest_rate",
                table: "debt_entries",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_interest_amount",
                table: "debt_entries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_interest_exact",
                table: "debt_entries",
                type: "numeric(20,6)",
                precision: 20,
                scale: 6,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_interest_outstanding",
                table: "debt_entries",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "overdue_monthly_rate",
                table: "debt_entries",
                type: "numeric(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "plan_type",
                table: "debt_entries",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "received_on",
                table: "debt_entries",
                type: "date",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_credit_plan",
                table: "orders",
                sql: "credit_plan IN ('END_OF_MONTH', 'INSTALLMENTS', 'SEASON_END')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_orders_credit_terms",
                table: "orders",
                sql: "credit_plan IS NULL OR (settlement_type = 'CREDIT' AND credit_installments IS NOT NULL AND credit_interest_free_months IS NOT NULL AND credit_monthly_rate IS NOT NULL AND credit_overdue_monthly_rate IS NOT NULL AND credit_terms_accepted_at IS NOT NULL AND credit_terms_accepted_by IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_transactions_transaction_type",
                table: "debt_transactions",
                sql: "transaction_type IN ('CREDIT_SALE', 'PAYMENT', 'ADJUSTMENT_IN', 'ADJUSTMENT_OUT', 'RETURN', 'REVERSAL', 'INTEREST', 'OVERDUE_INTEREST')");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_delivery_attempt_id_installment_number",
                table: "debt_entries",
                columns: new[] { "delivery_attempt_id", "installment_number" },
                unique: true,
                filter: "delivery_attempt_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries",
                columns: new[] { "source_stock_movement_id", "installment_number" },
                unique: true,
                filter: "source_stock_movement_id IS NOT NULL AND delivery_attempt_id IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_installment",
                table: "debt_entries",
                sql: "installment_number BETWEEN 1 AND installment_count");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_interest_outstanding",
                table: "debt_entries",
                sql: "interest_outstanding BETWEEN 0 AND interest_amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_outstanding_within_original",
                table: "debt_entries",
                sql: "outstanding_amount - interest_outstanding - overdue_interest_outstanding BETWEEN 0 AND original_amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_overdue_interest_outstanding",
                table: "debt_entries",
                sql: "overdue_interest_outstanding BETWEEN 0 AND overdue_interest_amount");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_plan",
                table: "debt_entries",
                sql: "plan_type IS NULL OR (interest_free_months IS NOT NULL AND monthly_interest_rate IS NOT NULL AND overdue_monthly_rate IS NOT NULL AND received_on IS NOT NULL AND interest_accrued_through IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_plan_type",
                table: "debt_entries",
                sql: "plan_type IN ('END_OF_MONTH', 'INSTALLMENTS', 'SEASON_END')");

            migrationBuilder.AddForeignKey(
                name: "fk_orders_credit_terms_accepted_by",
                table: "orders",
                column: "credit_terms_accepted_by",
                principalTable: "users",
                principalColumn: "id");

            migrationBuilder.Sql(WholeVndTriggers);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_orders_credit_terms_accepted_by",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_credit_plan",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_orders_credit_terms",
                table: "orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_transactions_transaction_type",
                table: "debt_transactions");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_delivery_attempt_id_installment_number",
                table: "debt_entries");

            migrationBuilder.DropIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_installment",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_interest_outstanding",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_outstanding_within_original",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_overdue_interest_outstanding",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_plan",
                table: "debt_entries");

            migrationBuilder.DropCheckConstraint(
                name: "ck_debt_entries_plan_type",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "credit_installments",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_interest_free_months",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_monthly_rate",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_overdue_monthly_rate",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_plan",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_terms_accepted_at",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "credit_terms_accepted_by",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "interest_delta",
                table: "debt_transactions");

            migrationBuilder.DropColumn(
                name: "overdue_interest_delta",
                table: "debt_transactions");

            migrationBuilder.DropColumn(
                name: "installment_count",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "installment_number",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "interest_accrued_through",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "interest_amount",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "interest_free_months",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "interest_outstanding",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "monthly_interest_rate",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "overdue_interest_amount",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "overdue_interest_exact",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "overdue_interest_outstanding",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "overdue_monthly_rate",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "plan_type",
                table: "debt_entries");

            migrationBuilder.DropColumn(
                name: "received_on",
                table: "debt_entries");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_transactions_transaction_type",
                table: "debt_transactions",
                sql: "transaction_type IN ('CREDIT_SALE', 'PAYMENT', 'ADJUSTMENT_IN', 'ADJUSTMENT_OUT', 'RETURN', 'REVERSAL')");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_delivery_attempt_id",
                table: "debt_entries",
                column: "delivery_attempt_id",
                unique: true,
                filter: "delivery_attempt_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_debt_entries_fulfillment_source",
                table: "debt_entries",
                column: "source_stock_movement_id",
                unique: true,
                filter: "source_stock_movement_id IS NOT NULL AND delivery_attempt_id IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_debt_entries_outstanding_within_original",
                table: "debt_entries",
                sql: "outstanding_amount <= original_amount");

            migrationBuilder.Sql(WholeVndTriggers);
        }
    }
}
