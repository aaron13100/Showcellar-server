// SlopTank modification notice: added or changed by SlopTank on 2026-12-25.
using System;

namespace Jellyfin.Database.Implementations.Entities;

/// <summary>
/// A playlist or collection entry whose item left the library without being deleted on request.
/// </summary>
public class DetachedLinkedChild
{
    /// <summary>
    /// Gets or sets the playlist or collection.
    /// </summary>
    public required Guid ParentId { get; set; }

    /// <summary>
    /// Gets or sets the position the entry held.
    /// </summary>
    public required int SortOrder { get; set; }

    /// <summary>
    /// Gets or sets what identifies the removed file wherever it is found again.
    /// </summary>
    public required string MoveKey { get; set; }

    /// <summary>
    /// Gets or sets the kind of link.
    /// </summary>
    public required LinkedChildType ChildType { get; set; }

    /// <summary>
    /// Gets or sets when the entry was set aside.
    /// </summary>
    public required DateTime DateCreated { get; set; }
}
