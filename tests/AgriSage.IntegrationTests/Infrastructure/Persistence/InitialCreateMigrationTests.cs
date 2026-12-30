using AgriSage.Infrastructure.Persistence;
using AgriSage.Infrastructure.Persistence.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace AgriSage.IntegrationTests.Infrastructure.Persistence;

// Reviews InitialCreate without a database: migrations are the schema source of truth after AGRI-14.
public class InitialCreateMigrationTests
{
    private static AgriSageDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AgriSageDbContext>()
            .UseNpgsql("Host=localhost;Database=agrisage_model_only")
            .Options);

    // Every new migration is added here on purpose, so it cannot slip in without a reviewed test.
    [Fact]
    public void Migrations_are_the_reviewed_list_in_order()
    {
        using var context = CreateContext();

        Assert.Equal(
            [
                "20260929092546_InitialCreate",
                "20261002155111_PaymentOrderLinkAndOrderRefunds",
                "20261003001732_StocktakeItemSnapshotTime",
                "20261003085951_CustomerGroupDefaultCreditTier",
                "20261004055235_CreditDebtPostingSafety",
                "20261007062351_AuthSessionsNotificationsOperations",
                "20261009151702_DynamicPermissions",
                "20261010064131_AiDiagnosisPermissions",
                "20261020030801_PermissionOverrideInheritance",
                "20261027143255_EventDrivenRealtime",
                "20261101232318_AdvisoryProblemProducts",
                "20261102090829_InventoryReplenishment",
                "20261102193332_LockDebtPermissionDelegation",
                "20261102203458_CropSeasonsAndDebtPolicy",
                "20261102205426_CropSeasonDebtPermissions",
                "20261103161207_DebtReminderStartDate",
                "20261112151319_ContentContactPermissions",
                "20261116161710_StocktakeItemSnapshotMovementCount",
                "20261120145730_AiProviderSettings",
                "20261123071131_SalesInvoices",
                "20261124232200_DebtFollowUps",
                "20261125060116_SalesExchanges",
                "20261125170025_DebtSmsOutbox",
                "20261125174054_SeasonalSuggestions",
                "20261127090827_DeliveryLocationTracking",
                "20261130144925_SimulatedSmsMessages",
                "20261201090000_ExchangeStaffDefaults",
                "20261201104847_ReturnCollection",
                "20261201135311_ReturnPickupAttempts",
                "20261201151515_StocktakeApprovalWorkflow",
                "20261202031813_SeasonalRuleItemPriority",
                "20261202034028_ReplenishmentOrderTerms",
                "20261202034918_DemandBasedFallbackMinimum",
                "20261202113635_StocktakeSetup",
                "20261202124517_InventoryWriteSafetyAndPurchasePlans",
                "20261202155555_InventoryOperationsPhaseThree",
                "20261202164505_ExchangeAtHome",
                "20261203090000_InventoryForwardOnlySafety",
                "20261203115919_GoodsReceiptApprovalWorkflow",
                "20261203125205_PurchasePlanCommitment",
                "20261204023900_PurchaseReceivingApproval",
                "20261204162253_LotPackagingInventory",
                "20261205150929_AutomaticSafetyStock",
                "20261205181203_SharedCropSeasonCalendar",
                "20261206050926_ReturnInspectionCompensationPolicy",
                "20261207072947_GoodsReceiptQualityInspection",
                "20261207073829_StoreInformationPermissions",
                "20261207081432_RejectedGoodsSupplierHandling",
                "20261207162736_ExchangeOneTrip",
                "20261208121412_FinancialWriteIdempotency",
                "20261209074545_DebtPolicyExtensionAndWarning",
                "20261209075216_PayOsDebtSelections",
                "20261209145235_DebtExtensionRequests",
                "20261209145951_SalesFulfillmentCod",
                "20261210161500_AddSalesReturnEvidenceImage",
                "20261210161600_StaffDiscountLimit",
                "20261210200401_StaffStockDisposalPermission",
                "20261212053120_CloseSettledExtensionRequests",
                "20261214153000_WholeDongWriteSafety",
                "20261215090000_ExactClientMoneyWriteSafety",
                "20261215155112_CreditInterestPolicy",
                "20261215162539_CreditPlanLedger",
                "20261215180314_EvenMonthlyInterest",
                "20261218032933_CreditPlanReview",
                "20261218120000_ZeroFreeMonths",
                "20261218162311_ConfigurableCreditSchedule",
                "20261218170606_PreserveInterestBreaks",
                "20261222163044_CustomerCreditPreference",
                "20261222163539_CreditTierRestrictions",
                "20261223155811_BankDebtPaymentProof",
                "20261223160353_ManualDebtEvidence",
                "20261228070716_DebtPrecisionAndReversal"
            ],
            context.Database.GetMigrations());
    }

    [Fact]
    public void Return_compensation_migration_only_expands_the_inspection_check_without_rewriting_history()
    {
        var migration = new ReturnInspectionCompensationPolicy();
        Assert.Collection(migration.UpOperations,
            operation => Assert.Equal("ck_sales_return_items_condition_status", Assert.IsType<DropCheckConstraintOperation>(operation).Name),
            operation =>
            {
                var check = Assert.IsType<AddCheckConstraintOperation>(operation);
                Assert.Equal("sales_return_items", check.Table);
                Assert.Equal("condition_status IN ('PENDING_INSPECTION', 'RESELLABLE', 'DAMAGED', 'EXPIRED', 'UNUSABLE', 'STORE_FAULT')", check.Sql);
            });
        Assert.DoesNotContain(migration.UpOperations, operation => operation is SqlOperation or AddColumnOperation or DropColumnOperation);
    }

    [Fact]
    public void Receipt_quality_migration_preserves_history_and_bounds_rejected_quantities()
    {
        var migration = new GoodsReceiptQualityInspection();
        var columns = migration.UpOperations.OfType<AddColumnOperation>().ToDictionary(column => column.Name);
        Assert.Equal(0L, columns["rejected_quantity"].DefaultValue);
        Assert.True(columns["quality_note"].IsNullable);
        Assert.Contains(migration.UpOperations.OfType<AddCheckConstraintOperation>(), check =>
            check.Sql.Contains("rejected_quantity >= 0") && check.Sql.Contains("rejected_quantity <= received_quantity"));
        Assert.DoesNotContain(migration.UpOperations, operation => operation is DropColumnOperation or DropTableOperation or UpdateDataOperation);
    }

    [Fact]
    public void Rejected_goods_handling_migration_defaults_counters_to_zero_and_bounds_them()
    {
        var ops = new RejectedGoodsSupplierHandling().UpOperations;
        Assert.Equal(2, ops.OfType<AddColumnOperation>().Count());
        Assert.All(ops.OfType<AddColumnOperation>(), column => Assert.Equal(0L, column.DefaultValue));
        Assert.Contains(ops.OfType<AddCheckConstraintOperation>(), check => check.Sql.Contains("returned_rejected_quantity <= rejected_quantity"));
        Assert.Contains(ops.OfType<AddCheckConstraintOperation>(), check => check.Sql.Contains("replacement_requested_quantity <= returned_rejected_quantity"));
        Assert.DoesNotContain(ops, operation => operation is DropColumnOperation or DropTableOperation or UpdateDataOperation);
    }

    [Fact]
    public void Model_snapshot_matches_the_current_model()
    {
        using var context = CreateContext();

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Purchase_receiving_migration_preserves_legacy_rows_and_adds_workflow_constraints()
    {
        var migration = new PurchaseReceivingApproval();
        var creator = Assert.Single(migration.UpOperations.OfType<AddColumnOperation>());
        Assert.Equal(("goods_receipts", "created_by", true), (creator.Table, creator.Name, creator.IsNullable));
        Assert.DoesNotContain(migration.UpOperations, operation => operation is DropColumnOperation or SqlOperation);
        Assert.Contains(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation => operation.Sql.Contains("CLOSED_SHORT"));
        Assert.Contains(migration.UpOperations.OfType<AddCheckConstraintOperation>(), operation => operation.Sql.Contains("received_base_quantity >= 0"));
        Assert.IsType<SqlOperation>(migration.DownOperations[0]);
    }

    [Fact]
    public void Purchase_plan_migration_backfills_numbers_before_enforcing_uniqueness_and_respects_existing_grants()
    {
        var operations = new PurchasePlanCommitment().UpOperations.ToList();
        var backfill = Assert.Single(operations.OfType<SqlOperation>(), operation => operation.Sql.Contains("UPDATE purchase_plans"));
        var index = Assert.Single(operations.OfType<CreateIndexOperation>());
        Assert.True(index.IsUnique);
        Assert.True(operations.IndexOf(backfill) < operations.IndexOf(index));
        Assert.Contains("committed_at = p.ordered_at", backfill.Sql);
        Assert.Contains(operations.OfType<SqlOperation>(), operation => operation.Sql.Contains("ON CONFLICT (role_id, permission_id) DO NOTHING"));
    }

    [Fact]
    public void Goods_receipt_approval_migration_preserves_existing_receipt_states()
    {
        var migration = new GoodsReceiptApprovalWorkflow();
        Assert.Collection(migration.UpOperations,
            operation => Assert.Equal("ck_goods_receipts_status", Assert.IsType<DropCheckConstraintOperation>(operation).Name),
            operation =>
            {
                var column = Assert.IsType<AddColumnOperation>(operation);
                Assert.Equal("rejection_reason", column.Name);
                Assert.True(column.IsNullable);
                Assert.Equal(1000, column.MaxLength);
            },
            operation => Assert.Equal("status IN ('DRAFT', 'CONFIRMED', 'CANCELLED', 'REVERSED', 'PENDING_APPROVAL', 'REJECTED')",
                Assert.IsType<AddCheckConstraintOperation>(operation).Sql));
        Assert.Contains("rejection_reason IS NOT NULL", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
    }

    [Fact]
    public void Debt_precision_preserves_old_money_and_prevents_a_second_reversal()
    {
        using var context = CreateContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var migration = migrations.CreateMigration(migrations.Migrations["20261228070716_DebtPrecisionAndReversal"], context.Database.ProviderName!);
        var columns = migration.UpOperations.OfType<AddColumnOperation>();
        Assert.Equal(0, Assert.Single(columns, x => x.Name == "overdue_interest_carry").DefaultValue);
        Assert.True(Assert.Single(columns, x => x.Name == "previous_debt_status").IsNullable);
        Assert.True(Assert.Single(migration.UpOperations.OfType<CreateIndexOperation>()).IsUnique);
        Assert.Contains("RAISE EXCEPTION", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
    }

    [Fact]
    public void Return_collection_only_adds_snapshot_assignment_columns_and_safe_constraints()
    {
        using var context = CreateContext();
        var migrations = context.GetService<IMigrationsAssembly>();
        var migration = migrations.CreateMigration(migrations.Migrations["20261201104847_ReturnCollection"], context.Database.ProviderName!);
        Assert.All(migration.UpOperations, op => Assert.True(op is AddColumnOperation or AddForeignKeyOperation or CreateIndexOperation or AddCheckConstraintOperation));
        var columns = migration.UpOperations.OfType<AddColumnOperation>().ToList();
        Assert.Equal(12, columns.Count);
        Assert.All(columns, c => Assert.Equal("sales_returns", c.Table));
        Assert.Equal("STORE_DROP_OFF", Assert.Single(columns, c => c.Name == "collection_method").DefaultValue);
        Assert.All(columns.Where(c => c.Name != "collection_method"), c => Assert.True(c.IsNullable));
        Assert.Equal(3, migration.UpOperations.OfType<AddCheckConstraintOperation>().Count());
        Assert.All(migration.UpOperations.OfType<AddForeignKeyOperation>(), fk => Assert.Equal(ReferentialAction.NoAction, fk.OnDelete));
    }

    [Fact]
    public void Up_creates_the_67_tables_without_destructive_operations()
    {
        var operations = new InitialCreate().UpOperations;

        Assert.Equal(67, operations.OfType<CreateTableOperation>().Count());
        Assert.DoesNotContain(operations, operation =>
            operation is DropTableOperation or DropColumnOperation or DropIndexOperation or DropForeignKeyOperation
                or RenameTableOperation or RenameColumnOperation or AlterColumnOperation or AlterTableOperation
                or DeleteDataOperation or UpdateDataOperation or InsertDataOperation);
    }

    [Fact]
    public void No_foreign_key_cascades_or_sets_null()
    {
        var operations = new InitialCreate().UpOperations;
        var foreignKeys = operations.OfType<CreateTableOperation>().SelectMany(table => table.ForeignKeys)
            .Concat(operations.OfType<AddForeignKeyOperation>())
            .ToList();

        Assert.Equal(263, foreignKeys.Count);
        Assert.All(foreignKeys, foreignKey => Assert.Contains(foreignKey.OnDelete, new[] { ReferentialAction.Restrict, ReferentialAction.NoAction }));
    }

    [Fact]
    public void Expression_indexes_are_created_last_and_dropped_first_from_PostgreSqlRawIndexes()
    {
        var migration = new InitialCreate();

        var upSql = migration.UpOperations.OfType<SqlOperation>().Select(operation => operation.Sql);
        var downSql = migration.DownOperations.Take(2).OfType<SqlOperation>().Select(operation => operation.Sql);

        Assert.Equal(PostgreSqlRawIndexes.All, upSql);
        Assert.IsType<SqlOperation>(migration.UpOperations[^1]);
        Assert.Equal([PostgreSqlRawIndexes.DropUsersEmailLower, PostgreSqlRawIndexes.DropInventoryLotsLogicalLot], downSql);
    }

    [Fact]
    public void Down_drops_every_table_it_created()
    {
        var migration = new InitialCreate();

        var created = migration.UpOperations.OfType<CreateTableOperation>().Select(table => table.Name).Order();
        var dropped = migration.DownOperations.OfType<DropTableOperation>().Select(table => table.Name).Order();

        Assert.Equal(created, dropped);
    }
}
