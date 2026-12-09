using Ahabal.Core.Models;
using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The merge that lets one case be read as one list.
///
/// Everything asserted here is a rule about a court file rather than about a screen. The
/// merge exists so a lawyer never has to know that decisions arrive from one system and
/// pleas from another — and the moment it starts guessing in order to achieve that, it is
/// worse than the split it replaced. So: a row nothing could date is not placed on a day,
/// a near match is not folded into one entry, and a source that failed is not reported as a
/// source with nothing in it.
/// </summary>
public class CaseTimelineTests
{
    private static readonly DateTimeOffset Collected =
        new(2026, 8, 21, 13, 29, 0, TimeSpan.FromHours(3));

    private static ArchiveManifest EmptyArchive() => new()
    {
        CaseStorageKey = "80001-05-2026",
        CaseDisplay = "80001-05-26",
    };

    private static CaseSnapshot Snapshot(
        List<Decision>? decisions = null,
        List<Protocol>? protocols = null,
        List<ProcessEntity>? processes = null) => new()
    {
        CaseDisplay = "80001-05-26",
        SyncedAt = Collected,
        Decisions = decisions ?? [],
        Protocols = protocols ?? [],
        Processes = processes ?? [],
    };

    private static Decision ADecision(
        long id, string name, DateTimeOffset? at, long? documentId = null) => new()
    {
        DecisionId = id,
        Name = name,
        SignedAt = at,
        SignedBy = "כב' השופט פלוני אלמוני",
        DocumentId = documentId,
    };

    /// <summary>A plea row in the shape the live portal returned one.</summary>
    private static PortalRow PleaRow(
        string date, string title, string? documentArgument = "83878714&515489919") => new()
    {
        Labels = new Dictionary<string, string>
        {
            ["SubmitDate"] = "תאריך הגשה",
            ["DocumentDesc"] = "שם המסמך",
            ["PartyName"] = "מגיש",
        },
        Fields = new Dictionary<string, string>
        {
            ["SubmitDate"] = date,
            ["DocumentDesc"] = title,
            ["PartyName"] = "עותר 1",
        },
        Actions = documentArgument is null
            ? []
            : new Dictionary<string, PortalPostback>
            {
                ["DocumentDesc"] = new(CaseTimeline.DocumentButton, documentArgument),
            },
    };

    private static PortalTable Table(string what, params PortalRow[] rows) => new()
    {
        What = what,
        Rows = [.. rows],
        CollectedAt = Collected,
    };

    private static PortalCaseDetail Detail(
        PortalTable? pleas = null, PortalTable? motions = null, string? problem = null) => new()
    {
        CaseNumber = "80001-05-26",
        Pleas = pleas,
        Motions = motions,
        Problem = problem,
        CollectedAt = Collected,
    };

    [Fact]
    public void Puts_both_sources_in_one_list_newest_first()
    {
        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "החלטה בבקשה מס' 4", new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.FromHours(3)))]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        Assert.Equal(2, result.Items.Count);

        // The plea is the later of the two and leads, which is the entire point: neither
        // source alone would have shown a lawyer what happened most recently in their case.
        Assert.Equal("כתב תשובה", result.Items[0].Title);
        Assert.Equal(TimelineSources.Portal, result.Items[0].Source);
        Assert.Equal("החלטה בבקשה מס' 4", result.Items[1].Title);
        Assert.Equal(TimelineSources.Api, result.Items[1].Source);
    }

    [Fact]
    public void Reads_a_row_date_from_the_column_that_names_one_and_says_which()
    {
        var result = CaseTimeline.Build(
            "80001-05-26", null,
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        var item = Assert.Single(result.Items);

        Assert.Equal(new DateTime(2026, 6, 10), item.Date!.Value.DateTime);

        // Named, because these columns have never been catalogued. The honest claim is not
        // "this is the filing date" but "this is what the column called «תאריך הגשה» said".
        Assert.Equal("תאריך הגשה", item.DateColumn);
    }

    [Fact]
    public void Leaves_a_row_undated_rather_than_placing_it_on_a_guessed_day()
    {
        var row = PleaRow("לא ידוע", "כתב תשובה");

        var result = CaseTimeline.Build(
            "80001-05-26", null, Detail(pleas: Table("כתבי טענות", row)), EmptyArchive());

        var item = Assert.Single(result.Items);

        Assert.Null(item.Date);
        Assert.Null(item.DateColumn);
        Assert.Equal(1, result.Undated);

        // An entry on the wrong day reads as fact. One the list admits it could not place
        // reads as what it is.
        Assert.Equal("כתב תשובה", item.Title);
    }

    [Fact]
    public void Sorts_undated_entries_last_without_pretending_they_are_old()
    {
        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "החלטה ישנה", new DateTimeOffset(1999, 1, 1, 0, 0, 0, TimeSpan.FromHours(2)))]),
            Detail(pleas: Table("כתבי טענות", PleaRow("", "כתב ללא תאריך"))),
            EmptyArchive());

        Assert.Equal("החלטה ישנה", result.Items[0].Title);
        Assert.Equal("כתב ללא תאריך", result.Items[1].Title);
        Assert.Null(result.Items[1].Date);
    }

    [Fact]
    public void Folds_two_entries_into_one_only_on_an_exact_match()
    {
        var same = new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.FromHours(3));

        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "כתב תשובה", same, documentId: 5150)]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        var item = Assert.Single(result.Items);

        // The API's survives, because its document is the filed PDF rather than pictures of
        // one — and the fold is recorded rather than being invisible.
        Assert.Equal(TimelineSources.Api, item.Source);
        Assert.Equal(TimelineSources.Portal, item.AlsoIn);
        Assert.True(item.Document!.HasTextLayer);
    }

    [Fact]
    public void Keeps_both_when_the_titles_differ_even_slightly()
    {
        var same = new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.FromHours(3));

        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "כתב תשובה", same, documentId: 5150)]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה מתוקן"))),
            EmptyArchive());

        // Two rows are a nuisance. One row assembled from a near match is a case file that
        // is quietly missing a document.
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, i => Assert.Null(i.AlsoIn));
    }

    [Fact]
    public void Never_lets_an_entry_without_a_file_absorb_one_that_has_a_file()
    {
        var same = new DateTimeOffset(2026, 6, 10, 0, 0, 0, TimeSpan.FromHours(3));

        var result = CaseTimeline.Build(
            "80001-05-26",
            // The API knows about it and has no file for it.
            Snapshot([ADecision(1, "כתב תשובה", same)]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        // Folding here would leave the entry on screen and the readable copy unreachable.
        Assert.Equal(2, result.Items.Count);
        Assert.Contains(result.Items, i => i.Document is { Source: TimelineSources.Portal });
    }

    [Fact]
    public void Shows_one_entry_when_two_api_lists_name_the_same_document()
    {
        // What ממשק בתי תוכנה actually does: a decision with a document is also returned as
        // an entity inside a process, naming the same file. Before this was folded, every
        // such decision appeared twice in the merged list — identical in every visible
        // respect, once as "החלטה" and once as "הליך". The old per-source tabs hid it by
        // never putting the two lists on one screen.
        var snapshot = Snapshot(
            decisions: [ADecision(1, "הוראה למשיב 1 להגיש כתב תשובה", Collected, documentId: 500000002)],
            processes:
            [
                new ProcessEntity
                {
                    EntityId = 9,
                    DisplayName = "הוראה למשיב 1 להגיש כתב תשובה",
                    Date = Collected,
                    DocumentId = 500000002,
                },
            ]);

        var result = CaseTimeline.Build("80001-05-26", snapshot, null, EmptyArchive());

        var item = Assert.Single(result.Items);

        // The decision survives: it carries who signed it and what kind of decision it is,
        // while the process entity carries only its position inside a process.
        Assert.Equal("decision", item.Kind);
        Assert.Equal("הליך", item.AlsoListedAs);
        Assert.Equal(1, result.WithDocuments);
    }

    [Fact]
    public void Keeps_two_entries_that_have_no_document_to_prove_they_are_one()
    {
        // Same title, same day, both from the API, neither naming a file. Nothing here is
        // evidence that they are one filing, so nothing is folded.
        var snapshot = Snapshot(
            decisions: [ADecision(1, "הוראה", Collected)],
            processes: [new ProcessEntity { EntityId = 9, DisplayName = "הוראה", Date = Collected }]);

        var result = CaseTimeline.Build("80001-05-26", snapshot, null, EmptyArchive());

        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, i => Assert.Null(i.AlsoListedAs));
    }

    [Fact]
    public void Folding_never_costs_a_filing_the_only_date_anyone_had_for_it()
    {
        var snapshot = Snapshot(
            // The decision outranks the process entity by kind — but it has no date.
            decisions: [ADecision(1, "הוראה", at: null, documentId: 500000002)],
            processes:
            [
                new ProcessEntity
                {
                    EntityId = 9,
                    DisplayName = "הוראה",
                    Date = Collected,
                    DocumentId = 500000002,
                },
            ]);

        var result = CaseTimeline.Build("80001-05-26", snapshot, null, EmptyArchive());

        var item = Assert.Single(result.Items);

        Assert.NotNull(item.Date);
        Assert.Equal("process", item.Kind);
        Assert.Equal(0, result.Undated);
    }

    [Fact]
    public void Prefers_the_api_protocols_and_drops_the_portal_copies_of_them()
    {
        var snapshot = Snapshot(protocols:
        [
            new Protocol
            {
                DecisionId = 77,
                SignedAt = new DateTimeOffset(2026, 4, 3, 0, 0, 0, TimeSpan.FromHours(3)),
                DocumentId = 900,
            },
        ]);

        var detail = Detail();
        detail.Protocols = Table("פרוטוקולים", PleaRow("03/04/2026", "פרוטוקול דיון מיום 3.4"));

        var result = CaseTimeline.Build("80001-05-26", snapshot, detail, EmptyArchive());

        var item = Assert.Single(result.Items);
        Assert.Equal(TimelineSources.Api, item.Source);
        Assert.Equal("protocol", item.Kind);
    }

    [Fact]
    public void Uses_the_portal_protocols_when_the_api_refuses_the_case()
    {
        var detail = Detail();
        detail.Protocols = Table("פרוטוקולים", PleaRow("03/04/2026", "פרוטוקול דיון מיום 3.4"));

        var result = CaseTimeline.Build("80001-05-26", null, detail, EmptyArchive());

        var item = Assert.Single(result.Items);
        Assert.Equal(TimelineSources.Portal, item.Source);
        Assert.Equal("protocol", item.Kind);
    }

    [Fact]
    public void Keeps_the_portal_row_intact_under_the_portal_own_headers()
    {
        var result = CaseTimeline.Build(
            "80001-05-26", null,
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        var item = Assert.Single(result.Items);

        // The merged shape reads three things out of a row. Everything else survives under
        // נט המשפט's own column names, because a mapping written against columns nobody has
        // catalogued is how "תאריך הגשה" becomes "תאריך החלטה".
        Assert.Equal("עותר 1", item.Fields!["PartyName"]);
        Assert.Equal("מגיש", item.Labels!["PartyName"]);
    }

    [Fact]
    public void Reports_each_source_state_separately_from_its_row_count()
    {
        var manifest = EmptyArchive();
        manifest.ApiProblem = "ממשק בתי תוכנה אינו מרשה גישה לתיק זה (שגיאה 5893).";

        var result = CaseTimeline.Build(
            "80001-05-26", null,
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            manifest);

        // A merged list cannot show that half of it is missing — the rows that did arrive
        // look like the whole answer. So the state travels alongside.
        Assert.False(result.Api.Collected);
        Assert.Equal(manifest.ApiProblem, result.Api.Problem);

        Assert.True(result.PortalStatus.Collected);
        Assert.Null(result.PortalStatus.Problem);
    }

    [Fact]
    public void Carries_a_portal_failure_rather_than_reporting_an_empty_case()
    {
        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "החלטה", Collected)]),
            Detail(problem: "מסך כתבי הטענות לא נטען."),
            EmptyArchive());

        Assert.Single(result.Items);
        Assert.Equal("מסך כתבי הטענות לא נטען.", result.PortalStatus.Problem);
    }

    [Fact]
    public void Counts_which_files_are_already_on_this_machine()
    {
        var manifest = EmptyArchive();
        manifest.Documents.Add(new ArchivedDocument
        {
            DocumentId = 5150,
            FileName = "5150 - החלטה.pdf",
            DownloadedAt = Collected,
        });
        manifest.PortalDocuments.Add(new ArchivedPortalDocument
        {
            Key = "83878714&515489919",
            FileName = "כתבי טענות - כתב תשובה.pdf",
            DownloadedAt = Collected,
        });

        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([
                ADecision(1, "החלטה", Collected, documentId: 5150),
                ADecision(2, "החלטה שנייה", Collected.AddDays(-1), documentId: 6000),
            ]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            manifest);

        Assert.Equal(3, result.WithDocuments);
        Assert.Equal(2, result.LocalCopies);
        Assert.Equal(0, result.FailedDocuments);
    }

    [Fact]
    public void Says_why_a_download_failed_rather_than_offering_the_button_again_in_silence()
    {
        var manifest = EmptyArchive();
        manifest.Documents.Add(new ArchivedDocument
        {
            DocumentId = 5150,
            FileName = string.Empty,
            DownloadedAt = Collected,
            LastError = "המסמך לא נמצא בשרת.",
        });

        var result = CaseTimeline.Build(
            "80001-05-26", Snapshot([ADecision(1, "החלטה", Collected, documentId: 5150)]),
            null, manifest);

        var item = Assert.Single(result.Items);

        Assert.False(item.Document!.Local);
        Assert.Equal("המסמך לא נמצא בשרת.", item.Document.Problem);
        Assert.Equal(1, result.FailedDocuments);
    }

    [Fact]
    public void Gives_rows_without_documents_ids_that_cannot_collide()
    {
        var result = CaseTimeline.Build(
            "80001-05-26", null,
            Detail(pleas: Table(
                "כתבי טענות",
                PleaRow("10/06/2026", "כתב תשובה", documentArgument: null),
                PleaRow("10/06/2026", "כתב תשובה", documentArgument: null))),
            EmptyArchive());

        // Two identical rows are still two rows. An id that collided would have one of them
        // silently replace the other in every set this feeds — including "what is new".
        Assert.Equal(2, result.Items.Count);
        Assert.Equal(2, result.Items.Select(i => i.Id).Distinct().Count());
    }

    [Fact]
    public void Counts_the_kinds_so_the_filters_can_say_how_many_each_holds()
    {
        var result = CaseTimeline.Build(
            "80001-05-26",
            Snapshot([ADecision(1, "החלטה א", Collected), ADecision(2, "החלטה ב", Collected)]),
            Detail(pleas: Table("כתבי טענות", PleaRow("10/06/2026", "כתב תשובה"))),
            EmptyArchive());

        var decisions = Assert.Single(result.Kinds, k => k.Kind == "decision");
        Assert.Equal(2, decisions.Count);
        Assert.Equal("החלטה", decisions.Label);

        Assert.Single(result.Kinds, k => k.Kind == "plea" && k.Count == 1);
    }

    [Fact]
    public void Answers_for_a_case_that_has_never_been_touched_without_inventing_anything()
    {
        var result = CaseTimeline.Build("80001-05-26", null, null, EmptyArchive());

        Assert.Empty(result.Items);
        Assert.False(result.Api.Collected);
        Assert.False(result.PortalStatus.Collected);
        Assert.Null(result.Api.Problem);
        Assert.Null(result.PortalStatus.Problem);
    }
}
