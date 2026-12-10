using System.Text;

using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The copy of a notification that is still there after Windows has forgotten it.
/// </summary>
public sealed class NotificationStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "ahabal-notifications", Guid.NewGuid().ToString("N"));

    private string File_ => Path.Combine(_directory, "notifications.dat");

    private static readonly DateTimeOffset Morning = new(2026, 9, 12, 9, 0, 0, TimeSpan.FromHours(3));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static AppNotification Note(string title, DateTimeOffset at, int items = 1) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12],
        Kind = "watchDecisions",
        Title = title,
        CreatedAt = at,
        CaseDisplay = "21001-08-21",
        Route = "/watched/21001-08-2021",
        Items = [.. Enumerable.Range(1, items).Select(i => $"החלטה {i}")],
        Count = items,
    };

    [Fact]
    public void Lists_the_newest_first_and_counts_what_has_not_been_read()
    {
        var store = new NotificationStore(File_);

        store.Add(Note("ראשונה", Morning));
        store.Add(Note("שנייה", Morning.AddHours(1)));

        Assert.Equal(["שנייה", "ראשונה"], store.All.Select(n => n.Title));
        Assert.Equal(2, store.UnreadCount);
    }

    [Fact]
    public void Nothing_becomes_read_by_being_reopened()
    {
        // A panel that cleared itself at the next launch would hide a decision from whoever
        // opened the application, was called away, and came back tomorrow.
        new NotificationStore(File_).Add(Note("החלטה חדשה בתיק במעקב", Morning));

        var reopened = new NotificationStore(File_);

        Assert.Equal(1, reopened.UnreadCount);
        Assert.Null(reopened.All[0].ReadAt);
    }

    [Fact]
    public void Marks_one_as_read_or_every_one_of_them()
    {
        var store = new NotificationStore(File_);
        var first = store.Add(Note("ראשונה", Morning));
        store.Add(Note("שנייה", Morning.AddHours(1)));
        store.Add(Note("שלישית", Morning.AddHours(2)));

        Assert.True(store.MarkRead(first.Id, Morning.AddHours(3)));
        Assert.Equal(2, store.UnreadCount);

        Assert.Equal(2, store.MarkAllRead(Morning.AddHours(4)));
        Assert.Equal(0, store.UnreadCount);

        // Read is not deleted. What was announced stays available to look back at.
        Assert.Equal(3, new NotificationStore(File_).All.Count);
    }

    [Fact]
    public void The_first_reading_is_the_one_kept()
    {
        var store = new NotificationStore(File_);
        var note = store.Add(Note("ראשונה", Morning));

        store.MarkRead(note.Id, Morning.AddHours(1));
        store.MarkRead(note.Id, Morning.AddHours(5));

        Assert.Equal(Morning.AddHours(1), store.All[0].ReadAt);
    }

    [Fact]
    public void An_unknown_notification_is_reported_rather_than_ignored()
    {
        Assert.False(new NotificationStore(File_).MarkRead("no-such-id", Morning));
    }

    [Fact]
    public void Keeps_a_few_lines_and_the_true_count()
    {
        var store = new NotificationStore(File_);

        store.Add(Note("12 החלטות חדשות בתיק במעקב", Morning, items: 12));

        var kept = store.All[0];
        Assert.Equal(NotificationStore.ItemsPerNotification, kept.Items.Count);
        Assert.Equal(12, kept.Count);
    }

    [Fact]
    public void Is_not_readable_as_plain_text_on_disk()
    {
        // The watch list is a list of cases somebody cares about; what was found in them is no
        // less private. Encrypted like everything else under the data root.
        new NotificationStore(File_).Add(Note("החלטה חדשה בתיק במעקב", Morning));

        var bytes = File.ReadAllBytes(File_);
        var title = Encoding.UTF8.GetBytes("21001-08-21");

        Assert.False(bytes.AsSpan().IndexOf(title) >= 0, "the case number was written in the clear");
    }

    [Fact]
    public void When_full_a_read_notification_goes_before_an_unread_one()
    {
        var store = new NotificationStore(File_);
        var unread = store.Add(Note("הישנה ביותר, טרם נקראה", Morning));

        for (var i = 1; i <= NotificationStore.Capacity; i++)
        {
            var note = store.Add(Note($"נקראה {i}", Morning.AddMinutes(i)));
            store.MarkRead(note.Id, Morning.AddMinutes(i));
        }

        Assert.Equal(NotificationStore.Capacity, store.All.Count);
        Assert.Contains(store.All, n => n.Id == unread.Id);
    }
}
