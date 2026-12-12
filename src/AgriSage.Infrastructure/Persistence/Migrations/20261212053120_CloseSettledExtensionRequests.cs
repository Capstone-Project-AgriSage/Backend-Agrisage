using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgriSage.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// D2: an extension request still PENDING on an entry with nothing left to pay is closed, as the application now does when
    /// an entry is paid, returned, reduced to zero or written off. Data only; the schema does not change.
    /// </summary>
    public partial class CloseSettledExtensionRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE debt_extension_requests r
                SET status = 'CLOSED',
                    decided_at = now(),
                    decision_note = 'Khoản nợ không còn tiền phải trả nên yêu cầu gia hạn tự đóng'
                FROM debt_entries e
                WHERE e.id = r.debt_entry_id
                  AND r.status = 'PENDING'
                  AND e.outstanding_amount = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Closing is not undone: those requests had nothing left to answer.
        }
    }
}
