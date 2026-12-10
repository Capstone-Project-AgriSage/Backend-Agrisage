using AgriSage.Domain.Features.Debt.Entities;
using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Payments;

internal sealed class PaymentDebtSelectionConfiguration : EntityConfiguration<PaymentDebtSelection>
{
    protected override string TableName => "payment_debt_selections";

    protected override void ConfigureEntity(EntityTypeBuilder<PaymentDebtSelection> builder)
    {
        builder.Property(selection => selection.Amount).IsMoney();
        builder.HasReference<PaymentDebtSelection, Payment>(selection => selection.PaymentId);
        builder.HasReference<PaymentDebtSelection, DebtEntry>(selection => selection.DebtEntryId);
        builder.HasIndex(selection => new { selection.PaymentId, selection.DebtEntryId }).IsUnique();
    }
}
