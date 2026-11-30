using AgriSage.Domain.Features.Notifications.Entities;
using AgriSage.Infrastructure.Persistence.Configurations.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AgriSage.Infrastructure.Persistence.Configurations.Notifications;

// DATABASE_DESIGN §35.27: simulated_sms_messages, append-only; the Admin page reads it newest first.
internal sealed class SimulatedSmsEntryConfiguration : EntityConfiguration<SimulatedSmsEntry>
{
    protected override string TableName => "simulated_sms_messages";

    protected override void ConfigureEntity(EntityTypeBuilder<SimulatedSmsEntry> builder)
    {
        builder.Property(x => x.Destination).HasMaxLength(SimulatedSmsEntry.MaxDestinationLength);
        builder.Property(x => x.Purpose).HasMaxLength(SimulatedSmsEntry.MaxPurposeLength);
        builder.Property(x => x.Code).HasMaxLength(SimulatedSmsEntry.MaxCodeLength);
        builder.Property(x => x.Text).HasMaxLength(SimulatedSmsEntry.MaxTextLength);
        builder.HasIndex(x => x.SentAt).IsDescending();
    }
}
