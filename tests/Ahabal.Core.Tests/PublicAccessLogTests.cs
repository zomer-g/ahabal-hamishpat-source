using Ahabal.Core.Public;
using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The line every look at the public site owes, written where the log says it is.
/// </summary>
/// <remarks>
/// Nothing asked this before 13.9.2026. That day the file looked frozen when read from outside
/// the application, while the application's own log screen listed every check — the outside
/// view was the stale one. Whether a call here writes where the log says is the first thing to
/// settle the next time the two disagree.
/// </remarks>
public class PublicAccessLogTests
{
    [Fact]
    public void A_recorded_look_is_in_the_file_the_log_names()
    {
        var marker = $"99999-{Guid.NewGuid():N}"[..20];

        PublicAccessLog.Record(marker, "מסמך: בדיקה", 3);

        Assert.StartsWith(AppPaths.PublicDirectory, PublicAccessLog.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(marker, File.ReadAllText(PublicAccessLog.FilePath));

        var recent = PublicAccessLog.Recent(200).FirstOrDefault(a => a.CaseNumber == marker);
        Assert.NotNull(recent);
        Assert.Equal("מסמך: בדיקה", recent.Outcome);
        Assert.Equal(3, recent.Decisions);
    }

    [Fact]
    public void A_site_message_with_line_breaks_stays_one_record()
    {
        var marker = $"88888-{Guid.NewGuid():N}"[..20];

        PublicAccessLog.Record(marker, "שורה\tאחת\nושורה שנייה");

        var lines = File.ReadAllLines(PublicAccessLog.FilePath).Where(l => l.Contains(marker)).ToList();
        Assert.Single(lines);
        Assert.Equal(4, lines[0].Split('\t').Length);
    }
}
