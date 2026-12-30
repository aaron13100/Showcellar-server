// SlopTank modification notice: added or changed by SlopTank on 2026-12-12, 2026-12-24, 2026-12-27.
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>Configures per-device receipt retention watermarks.</summary>
public sealed class PlaybackProgressDeviceWatermarkConfiguration : IEntityTypeConfiguration<PlaybackProgressDeviceWatermark>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PlaybackProgressDeviceWatermark> builder)
    {
        builder.HasKey(value => new { value.UserId, value.DeviceId });

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(value => value.UserId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
