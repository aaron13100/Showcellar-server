// SlopTank modification notice: added or changed by SlopTank on 2026-12-12, 2026-12-24, 2026-12-27.
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>Configures the per-user, per-item playback progress revision.</summary>
public sealed class PlaybackProgressRevisionConfiguration : IEntityTypeConfiguration<PlaybackProgressRevision>
{
    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<PlaybackProgressRevision> builder)
    {
        builder.HasKey(value => new { value.UserId, value.ItemId });

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(value => value.UserId)
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);
    }
}
