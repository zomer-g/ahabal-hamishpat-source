using System.Text.Json;

using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The plain index beside a case's documents — תיק.md and case.json.
/// </summary>
public class CaseReadableCopyTests
{
    private static PortalRow Row(string title, string date, string argument) => new()
    {
        Fields = { ["EntityName"] = title, ["EntityDate"] = date },
        Labels = { ["EntityName"] = "שם", ["EntityDate"] = "תאריך" },
        Actions = { ["Doc"] = new PortalPostback("_ctl0:btnDocument", argument) },
    };

    private static (CaseReadableCopy.ReadableCase Model, string Markdown) Render()
    {
        var detail = new PortalCaseDetail
        {
            CaseNumber = "56001-12-22",
            Motions = new PortalTable
            {
                What = "בקשות והחלטות",
                Rows =
                [
                    Row("בקשה של תובע 1 מתן הוראות", "16/11/2025", "7001"),
                    Row("תגובה/תשובה", "17/11/2025", "7002"),
                    Row("הודעה בלי תאריך", "", "7003"),
                ],
            },
            Sittings =
            [
                new PortalSitting
                {
                    Date = "18/11/2025", StartTime = "09:00", SittingType = "קדם משפט",
                    Status = "התקיים", CollectedAt = DateTimeOffset.Now,
                },
            ],
        };

        var manifest = new ArchiveManifest
        {
            CaseStorageKey = "56001-12-2022",
            CaseDisplay = "56001-12-22",
            PortalDocuments =
            [
                new ArchivedPortalDocument
                {
                    Key = "7001", FileName = "בקשות והחלטות - בקשה של תובע 1 (7001).pdf",
                    Source = "בקשות והחלטות", DownloadedAt = DateTimeOffset.Now,
                },
            ],
        };

        var timeline = CaseTimeline.Build("56001-12-22", null, detail, manifest);
        var header = new CaseReadableCopy.CaseHeader(
            "56001-12-22", null, "פלונית נ' התמנון", "שלום ירושלים", "סגור", null, "התמנון", null,
            "ממשק בתי תוכנה אינו מרשה גישה לתיק זה (שגיאה 5893).");

        var model = CaseReadableCopy.Build(header, timeline, detail.Sittings, manifest, DateTimeOffset.Now);
        return (model, CaseReadableCopy.RenderMarkdown(model));
    }

    [Fact]
    public void A_document_on_disk_is_linked_by_its_path_inside_the_case_folder()
    {
        var (model, md) = Render();

        var saved = model.Entries.Single(e => e.Title == "בקשה של תובע 1 מתן הוראות");
        Assert.Equal("מסמכים/בקשות והחלטות - בקשה של תובע 1 (7001).pdf", saved.Document!.Path);
        Assert.False(saved.Document.TextLayer);

        // Angle brackets, so a path with spaces stays one link.
        Assert.Contains("(<מסמכים/בקשות והחלטות - בקשה של תובע 1 (7001).pdf>)", md);
        Assert.Contains("תמונות עמוד, ללא שכבת טקסט", md);
    }

    [Fact]
    public void What_is_not_on_disk_or_not_dated_says_so_rather_than_being_filled_in()
    {
        var (model, md) = Render();

        var notSaved = model.Entries.Single(e => e.Title == "תגובה/תשובה");
        Assert.Null(notSaved.Document!.Path);
        Assert.Contains("לא נשמר במחשב עדיין", md);

        var undated = model.Entries.Single(e => e.Title == "הודעה בלי תאריך");
        Assert.Null(undated.Date);
        Assert.Contains("### תאריך לא ידוע", md);
    }

    [Fact]
    public void Every_entry_and_the_case_say_which_source_said_it()
    {
        var (model, md) = Render();

        Assert.All(model.Entries, e => Assert.Equal("אתר נט המשפט", e.Source));
        Assert.Contains("שגיאה 5893", md);
        Assert.Contains("# פלונית נ' התמנון — תיק 56001-12-22", md);
        Assert.Contains("| 18/11/2025 | 09:00 | קדם משפט | התקיים |", md);
    }

    [Fact]
    public void A_judgment_listed_among_the_decisions_too_stays_a_judgment()
    {
        // 56001-12-22, 21.10: "פסקי דין" and "החלטות בתיק" both list the judgment, with the same
        // document. Merged as a decision, the case had no judgment in it at all.
        PortalRow Decision(string title, string date, string argument) => new()
        {
            Fields = { ["DecisionDisplayName"] = title, ["DecisionSignatureDate"] = date },
            Labels = { ["DecisionDisplayName"] = "שם", ["DecisionSignatureDate"] = "תאריך החלטה" },
            Actions = { ["Doc"] = new PortalPostback("_ctl0:btnDocument", argument) },
        };

        var detail = new PortalCaseDetail
        {
            CaseNumber = "56001-12-22",
            Verdicts = new PortalTable { What = "פסקי דין", Rows = [Decision("פסק דין", "08/05/2026", "513368103&1")] },
            Decisions = new PortalTable
            {
                What = "החלטות בתיק",
                Rows = [Decision("פסק דין", "08/05/2026", "513368103&1"), Decision("החלטה", "01/06/2026", "515911758&1")],
            },
        };

        var manifest = new ArchiveManifest { CaseStorageKey = "k", CaseDisplay = "56001-12-22" };
        var timeline = CaseTimeline.Build("56001-12-22", null, detail, manifest);

        var judgment = Assert.Single(timeline.Items, i => i.Title == "פסק דין");
        Assert.Equal("verdict", judgment.Kind);
        Assert.Single(timeline.Items, i => i.Kind == "decision");
    }

    [Fact]
    public void Both_files_are_written_plain_and_in_hebrew()
    {
        var (model, _) = Render();
        var key = "readable-" + Guid.NewGuid().ToString("N")[..8];

        var detail = new PortalCaseDetail { CaseNumber = "1-01-26" };
        var manifest = new ArchiveManifest { CaseStorageKey = key, CaseDisplay = "1-01-26" };
        var timeline = CaseTimeline.Build("1-01-26", null, detail, manifest);

        var path = CaseReadableCopy.Write(
            key,
            new CaseReadableCopy.CaseHeader("1-01-26", "תיק לבדיקה", null, null, null, null, null, null, null),
            timeline, [], manifest, DateTimeOffset.Now);

        try
        {
            Assert.Equal(CaseReadableCopy.MarkdownName, Path.GetFileName(path));
            Assert.Contains("# תיק לבדיקה — תיק 1-01-26", File.ReadAllText(path));

            var json = File.ReadAllText(Path.Combine(CaseArchive.DirectoryFor(key), CaseReadableCopy.JsonName));
            Assert.Contains("\"nickname\": \"תיק לבדיקה\"", json);
            Assert.DoesNotContain("\\u05", json);
            Assert.Equal(CaseReadableCopy.Schema, JsonDocument.Parse(json).RootElement.GetProperty("schema").GetInt32());
        }
        finally
        {
            Directory.Delete(CaseArchive.DirectoryFor(key), recursive: true);
        }
    }

    [Fact]
    public void A_transcript_without_a_protocol_document_is_in_the_timeline_and_the_copy()
    {
        var row = new PortalRow
        {
            Fields = { ["SittingDate"] = "04/12/2025", ["Pages"] = "11 - 10" },
            Labels = { ["SittingDate"] = "תאריך דיון", ["Pages"] = "מעמוד עד עמוד" },
            Attachments =
            [
                new PortalAttachment(1, 5034, null, "04/12/2025", null, true,
                    new PortalPostback("_ctl0:btnGetTranscriptionDocument", "5034"), "תמליל הדיון"),
            ],
        };

        var detail = new PortalCaseDetail
        {
            CaseNumber = "1-01-26",
            Protocols = new PortalTable { What = "פרוטוקולים", Rows = [row] },
        };

        var manifest = new ArchiveManifest
        {
            CaseStorageKey = "1-01-2026",
            CaseDisplay = "1-01-26",
            PortalDocuments =
            [
                new ArchivedPortalDocument
                {
                    Key = "5034", FileName = "תמליל (5034).pdf", Source = "פרוטוקולים",
                    DownloadedAt = DateTimeOffset.Now,
                },
            ],
        };

        var timeline = CaseTimeline.Build("1-01-26", null, detail, manifest);

        var item = Assert.Single(timeline.Items);
        Assert.Null(item.Document);
        Assert.True(item.TranscriptsRead);
        Assert.Equal("5034", Assert.Single(item.Transcripts).Key);

        var header = new CaseReadableCopy.CaseHeader("1-01-26", null, null, null, null, null, null, null, null);
        var md = CaseReadableCopy.RenderMarkdown(
            CaseReadableCopy.Build(header, timeline, [], manifest, DateTimeOffset.Now));

        Assert.Contains("תמליל (5034).pdf", md);
    }
}
