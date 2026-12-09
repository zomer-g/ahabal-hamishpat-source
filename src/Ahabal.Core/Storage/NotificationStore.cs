namespace Ahabal.Core.Storage;

/// <summary>
/// Something the application said out loud, kept so it can be read again afterwards.
/// </summary>
/// <remarks>
/// A Windows notification is on screen for ten seconds and then sits in the Action Centre
/// until somebody tidies it away — which is to say it is usually gone by the time a lawyer who
/// was in court is back at the desk. This is the copy that stays.
/// </remarks>
public sealed class AppNotification
{
    public required string Id { get; set; }

    /// <summary>What kind of event this was. <c>watchDecisions</c> is the only one today.</summary>
    public required string Kind { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>The line the Windows notification itself carried.</summary>
    public required string Title { get; set; }

    public string? CaseDisplay { get; set; }

    public string? CaseName { get; set; }

    /// <summary>Where in the application the event can be followed up, as a route.</summary>
    public string? Route { get; set; }

    /// <summary>
    /// One line per thing the event was about — a decision's row as the site drew it — and at
    /// most <see cref="NotificationStore.ItemsPerNotification"/> of them.
    /// </summary>
    public List<string> Items { get; set; } = [];

    /// <summary>How many things the event was about. May be more than <see cref="Items"/> holds.</summary>
    public int Count { get; set; }

    /// <summary>When the lawyer marked it as read. Null until they do — never set by a clock.</summary>
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>
/// Every notification this installation has raised, newest first, encrypted like the rest.
/// </summary>
/// <remarks>
/// Read state is explicit, for the reason <see cref="WhatsNewStore"/> gives: a panel that
/// cleared itself on a timer or at the next launch would hide a decision from someone who
/// opened the application, was interrupted, and came back tomorrow.
///
/// Bounded, and what goes first is what has already been read. Two hundred unread
/// notifications would be a machine nobody is looking at, and the oldest of those can go too.
/// </remarks>
public sealed class NotificationStore
{
    public const int Capacity = 200;

    /// <summary>
    /// How many lines one notification keeps. The rest are in the case itself, and a
    /// notification that reproduced a whole list would be a second, staler copy of it.
    /// </summary>
    public const int ItemsPerNotification = 5;

    private readonly Lock _gate = new();
    private readonly string _path;
    private readonly List<AppNotification> _items;

    public NotificationStore()
        : this(Path.Combine(AppPaths.Root, "notifications.dat"))
    {
    }

    /// <summary>A store at a path of the caller's choosing, so tests do not share one file.</summary>
    public NotificationStore(string path)
    {
        _path = path;
        _items = ProtectedStore.Read<List<AppNotification>>(path) ?? [];
    }

    public IReadOnlyList<AppNotification> All
    {
        get
        {
            lock (_gate) return [.. _items.OrderByDescending(n => n.CreatedAt)];
        }
    }

    public int UnreadCount
    {
        get
        {
            lock (_gate) return _items.Count(n => n.ReadAt is null);
        }
    }

    public AppNotification Add(AppNotification notification)
    {
        lock (_gate)
        {
            if (notification.Items.Count > ItemsPerNotification)
            {
                notification.Items = [.. notification.Items.Take(ItemsPerNotification)];
            }

            _items.Add(notification);
            Trim();
            Persist();
            return notification;
        }
    }

    /// <returns>False when there is no such notification any more.</returns>
    public bool MarkRead(string id, DateTimeOffset at)
    {
        lock (_gate)
        {
            var notification = _items.FirstOrDefault(n => n.Id == id);
            if (notification is null) return false;

            // The first reading is the one recorded. Marking it again says nothing new.
            if (notification.ReadAt is null)
            {
                notification.ReadAt = at;
                Persist();
            }

            return true;
        }
    }

    /// <returns>How many were unread before.</returns>
    public int MarkAllRead(DateTimeOffset at)
    {
        lock (_gate)
        {
            var marked = 0;

            foreach (var notification in _items.Where(n => n.ReadAt is null))
            {
                notification.ReadAt = at;
                marked++;
            }

            if (marked > 0) Persist();
            return marked;
        }
    }

    /// <summary>Drops every notification. Used by the "delete all local data" control.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
            Persist();
        }
    }

    private void Trim()
    {
        while (_items.Count > Capacity)
        {
            var oldest = _items.Where(n => n.ReadAt is not null).OrderBy(n => n.CreatedAt).FirstOrDefault()
                         ?? _items.OrderBy(n => n.CreatedAt).First();

            _items.Remove(oldest);
        }
    }

    private void Persist()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        ProtectedStore.Write(_path, _items);
    }
}
