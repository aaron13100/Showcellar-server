// SlopTank modification notice: added or changed by SlopTank on 2026-12-25.
using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Persistence;

/// <summary>
/// A playlist or collection that got an entry back, with the entries now stored for it.
/// </summary>
/// <param name="ParentId">The playlist or collection.</param>
/// <param name="Children">Its stored entries in order.</param>
public sealed record RelinkedParent(Guid ParentId, IReadOnlyList<(Guid ItemId, LinkedChildType Type)> Children);
