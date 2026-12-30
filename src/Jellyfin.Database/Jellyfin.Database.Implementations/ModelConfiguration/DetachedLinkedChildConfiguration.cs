// SlopTank modification notice: added or changed by SlopTank on 2026-12-25.
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>
/// DetachedLinkedChild configuration.
/// </summary>
public class DetachedLinkedChildConfiguration : IEntityTypeConfiguration<DetachedLinkedChild>
{
    /// <inheritdoc/>
    public void Configure(EntityTypeBuilder<DetachedLinkedChild> builder)
    {
        builder.ToTable("DetachedLinkedChildren");
        builder.HasKey(e => new { e.ParentId, e.SortOrder, e.MoveKey });
        builder.HasIndex(e => e.MoveKey);
    }
}
