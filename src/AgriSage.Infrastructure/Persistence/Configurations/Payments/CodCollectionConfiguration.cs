using AgriSage.Domain.Features.Payments.Entities;
using AgriSage.Domain.Features.Deliveries.Entities;
using AgriSage.Domain.Features.Stores.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Payments;

internal sealed class CodCollectionConfiguration : EntityConfiguration<CodCollection>
{
    protected override string TableName => "cod_collections";
    protected override void ConfigureEntity(EntityTypeBuilder<CodCollection> b)
    {
        b.Property(x => x.Amount).IsMoney();
        b.Property(x => x.RemittedAmount).IsMoney().HasDbDefault(0m);
        b.HasReference<CodCollection, Store>(x => x.StoreId);
        b.HasReference<CodCollection, Delivery>(x => x.DeliveryId);
        b.HasReference<CodCollection, DeliveryAttempt>(x => x.DeliveryAttemptId);
        b.HasReference<CodCollection, StoreMember>(x => x.DriverMemberId);
        b.HasReference<CodCollection, Payment>(x => x.PaymentId);
        b.HasUserReference(x => x.CollectedBy);
        b.HasIndex(x => x.PaymentId).IsUnique();
        b.HasIndex(x => x.DeliveryAttemptId).IsUnique();
        b.HasIndex(x => new { x.StoreId, x.DriverMemberId, x.CollectedAt });
        b.HasCheck("amount", "amount > 0 AND remitted_amount >= 0 AND remitted_amount <= amount");
    }
}

internal sealed class CodRemittanceConfiguration : EntityConfiguration<CodRemittance>
{
    protected override string TableName => "cod_remittances";
    protected override void ConfigureEntity(EntityTypeBuilder<CodRemittance> b)
    {
        b.Property(x => x.Amount).IsMoney();
        b.Property(x => x.Note).HasMaxLength(1000);
        b.HasReference<CodRemittance, CodCollection>(x => x.CollectionId);
        b.HasUserReference(x => x.ReceivedBy);
        b.HasCheck("amount", "amount > 0");
    }
}
