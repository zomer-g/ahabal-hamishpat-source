using Ahabal.Core.Storage;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Naming an assembled document on disk.
///
/// The keys here are the ones the live portal returned for case 80001-05-26: a plea's is
/// two ids joined by an ampersand, a motion's is a bare number. Both end up in a file name,
/// in a folder the lawyer is meant to open in Explorer.
/// </summary>
public class PortalArchiveNamingTests
{
    [Fact]
    public void Keeps_a_pleas_two_part_key_out_of_the_file_name_as_written()
    {
        // "83878714&515489919" — an ampersand is legal in a Windows file name and awkward
        // in every command line, script and URL it later passes through.
        var name = CaseArchive.BuildPortalFileName("83878714&515489919", "עתירה", "כתבי טענות");

        Assert.DoesNotContain("&", name);
        Assert.Contains("עתירה", name);
        Assert.Contains("83878714-515489919", name);
        Assert.EndsWith(".pdf", name);
    }

    [Fact]
    public void Names_a_motion_by_its_own_id()
    {
        var name = CaseArchive.BuildPortalFileName(
            "115053885", "בקשה של עותר 1 אישור המצאה", "בקשות והחלטות");

        Assert.Equal("בקשות והחלטות - בקשה של עותר 1 אישור המצאה (115053885).pdf", name);
    }

    [Fact]
    public void Survives_a_title_the_filesystem_would_reject()
    {
        // Portal titles are free text and have carried slashes and quotes before now.
        var name = CaseArchive.BuildPortalFileName(
            "42", "בקשה 3/2026 \"דחופה\": עיון < מסמכים", "בקשות והחלטות");

        // Compared by character, not by substring: string.Contains(string) is
        // culture-sensitive, and a culture-sensitive search treats most control characters
        // as ignorable — so it reports finding them in every string, including this one.
        Assert.DoesNotContain(name, c => Path.GetInvalidFileNameChars().Contains(c));
        Assert.EndsWith(".pdf", name);
        Assert.DoesNotContain("  ", name);
    }

    [Fact]
    public void Still_names_a_document_that_has_no_title()
    {
        // A row whose text columns were all empty still has to land somewhere findable.
        var name = CaseArchive.BuildPortalFileName("115053885", null, "בקשות והחלטות");

        Assert.Equal("בקשות והחלטות 115053885.pdf", name);
    }

    [Fact]
    public void Trims_a_title_long_enough_to_break_the_path()
    {
        var name = CaseArchive.BuildPortalFileName("42", new string('א', 400), "כתבי טענות");

        // Well inside MAX_PATH once the archive folder is in front of it.
        Assert.True(name.Length < 120, $"name is {name.Length} characters");
        Assert.EndsWith("(42).pdf", name);
    }

    [Fact]
    public void Two_documents_in_one_case_never_collide()
    {
        // The key is what makes them distinct, and it is always present — two motions can
        // easily carry the same title.
        var first = CaseArchive.BuildPortalFileName("115053885", "בקשה", "בקשות והחלטות");
        var second = CaseArchive.BuildPortalFileName("167635876", "בקשה", "בקשות והחלטות");

        Assert.NotEqual(first, second);
    }
}
