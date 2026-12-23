using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Attachments (נספחים) read from a folder screen's hidden store.
/// </summary>
/// <remarks>
/// The stores are shaped exactly as the two recordings of 17.10 captured them; the numbers
/// are invented. The postbacks asserted here are the ones a person's click on the eye sent.
/// </remarks>
public class PortalAttachmentsTests
{
    private static PortalRow Row(string argument) => new()
    {
        Fields = { ["EntityName"] = "x" },
        Actions = { ["Doc"] = new PortalPostback("_ctl0:btnDocument", argument) },
    };

    private const string Motions = """
        [{"DocumentID":100,"ProcessID":56,"EntityName":"בקשה של עד הגנה מתן הוראות / הבהרה","EntityDate":"13/11/2025 14:49:55","EntityID":7001,"EntityType":87,"IsIDCPublished":true,
          "Attch":[{"DocumentMainID":100,"PresentationDate":"13/11/2025 14:49:55","DocumentDesc":"זימון עד","DocumentID":101,"IsIDCPublished":true,"MediaType":"מסמך"},
                   {"DocumentMainID":100,"PresentationDate":"13/11/2025 14:49:55","DocumentDesc":"","DocumentID":102,"IsIDCPublished":false,"MediaType":"מסמך"}]},
         {"DocumentID":200,"ProcessID":57,"EntityName":"תגובה/תשובה","EntityDate":"16/11/2025 14:22:27","EntityID":7002,"EntityType":46,"IsIDCPublished":true,"Attch":[]}]
        """;

    private const string Pleas = """
        [{"DocumentDesc":"כתב תביעה","PresentationDate":"27/12/2022 07:00:00","DocumentID":300,"IsIDCPublished":true,"CaseID":9000,"InputDocumentSubmissionID":"1",
          "Attch":[{"DocumentMainID":300,"DocumentID":301,"IsIDCPublished":true,"CaseID":9000,"PresentationDate":"27/12/2022 07:00:00","DocumentDesc":"","MediaType":"מסמך"},
                   {"DocumentMainID":300,"DocumentID":302,"IsIDCPublished":true,"CaseID":9000,"PresentationDate":"27/12/2022 07:00:00","DocumentDesc":"","MediaType":"מסמך"}]}]
        """;

    [Fact]
    public void A_motion_attachment_opens_through_the_attachment_button()
    {
        var motion = Row("7001");
        var response = Row("7002");

        var found = PortalAttachments.Attach(PortalCaseCollector.Folder.Motions, [motion, response], Motions);

        Assert.Equal(2, found);
        Assert.NotNull(motion.Attachments);
        Assert.Equal(2, motion.Attachments!.Count);

        var first = motion.Attachments[0];
        Assert.Equal(1, first.Number);
        Assert.Equal("זימון עד", first.Description);
        Assert.Equal(new PortalPostback("_ctl0:btnViewAttachedDocuments", "101&מסמך"), first.Open);

        // Not offered by the screen, so not pressed here either.
        Assert.False(motion.Attachments[1].Published);
        Assert.Null(motion.Attachments[1].Open);
        Assert.Null(motion.Attachments[1].Description);

        // "None" is an answer, and it is kept apart from "not read".
        Assert.NotNull(response.Attachments);
        Assert.Empty(response.Attachments!);
    }

    [Fact]
    public void A_plea_attachment_opens_through_the_document_button_with_its_own_argument()
    {
        var plea = Row("9000&300");

        PortalAttachments.Attach(PortalCaseCollector.Folder.Pleas, [plea], Pleas);

        Assert.Equal(
            [
                new PortalPostback("_ctl0:btnDocument", "9000&301&מסמך"),
                new PortalPostback("_ctl0:btnDocument", "9000&302&מסמך"),
            ],
            plea.Attachments!.Select(a => a.Open));
    }

    [Fact]
    public void A_store_that_was_not_read_leaves_every_row_unread_rather_than_empty()
    {
        var motion = Row("7001");

        Assert.Null(PortalAttachments.Attach(PortalCaseCollector.Folder.Motions, [motion], null));
        Assert.Null(PortalAttachments.Attach(PortalCaseCollector.Folder.Motions, [motion], "not json"));
        Assert.Null(motion.Attachments);
    }

    [Fact]
    public void A_row_the_store_does_not_mention_stays_unread()
    {
        var stranger = Row("4242");

        PortalAttachments.Attach(PortalCaseCollector.Folder.Motions, [stranger], Motions);

        Assert.Null(stranger.Attachments);
    }

    // Shaped as the decision screen's store was recorded on 21.10; numbers invented.
    private const string Decisions = """
        [{"DecisionDisplayName":"החלטה  שניתנה ע\"י  רשמת פלונית","DecisionSignatureDate":"08/01/2023 07:36:26","DecisionSignatureUserName":"רשמת פלונית","DecisionID":8001,"DocumentID":500,"IsIDCPublished":true,"SummaryVersionDocumentID":0,"IsIDCPublishedForSummary":false,"IsCanceledDecision":false},
         {"DecisionDisplayName":"החלטה  שניתנה ע\"י  רשמת פלונית","DecisionSignatureDate":"27/11/2025 08:38:18","DecisionSignatureUserName":"רשמת פלונית","DecisionID":7003,"DocumentID":600,"IsIDCPublished":true,"SummaryVersionDocumentID":0,"IsIDCPublishedForSummary":false,"IsCanceledDecision":false}]
        """;

    [Fact]
    public void A_decision_row_gets_its_decision_id_from_the_store()
    {
        // The row's own document button sends DocumentID&1 — recorded live on 21.10.
        var first = Row("500&1");
        var second = Row("600&1");

        PortalAttachments.Attach(PortalCaseCollector.Folder.Decisions, [first, second], Decisions);

        Assert.Equal("8001", first.StoreId);
        Assert.Equal("7003", second.StoreId);

        // The decision screen has no attachments: "none", not "not read".
        Assert.Empty(first.Attachments!);
    }

    [Fact]
    public void A_decision_given_on_a_motion_is_recognised_by_id_and_only_by_id()
    {
        // 56001-12-22: 22 of 53 decisions are also motion entries, whose EntityID is the
        // decision's DecisionID. The other decision has the same title and is kept.
        var standalone = Row("500&1");
        var onAMotion = Row("600&1");
        PortalAttachments.Attach(PortalCaseCollector.Folder.Decisions, [standalone, onAMotion], Decisions);

        var motions = new PortalTable { What = "בקשות", Rows = [Row("7003"), Row("7001")] };
        var decisions = new PortalTable { What = "החלטות", Rows = [standalone, onAMotion] };

        Assert.Equal(["600&1"], PortalDecisions.AlsoUnderMotions(decisions, motions));
    }

    [Fact]
    public void A_decision_whose_store_was_not_read_is_kept_rather_than_dropped()
    {
        var unread = Row("600&1");
        var motions = new PortalTable { What = "בקשות", Rows = [Row("7003")] };
        var decisions = new PortalTable { What = "החלטות", Rows = [unread] };

        Assert.Empty(PortalDecisions.AlsoUnderMotions(decisions, motions));
    }

    // Shaped as the protocols store was recorded on 21.10; numbers invented.
    private const string Protocols = """
        [{"SittingDateString":"18/09/2024","Pages":"7  -  1","DocumentID":900,"IsIDCPublished":true,"ProtocolID":31,"IsRecorded":false,"TranscriptionOrderDocumentID":0,"TranscriptionOrderAutoStatusID":0,"IsTranscriptionOrderIDCPublished":false},
         {"SittingDateString":"18/11/2025","Pages":"9  -  8","DocumentID":901,"IsIDCPublished":true,"ProtocolID":32,"IsRecorded":true,"TranscriptionOrderDocumentID":4977,"TranscriptionOrderAutoStatusID":0,"IsTranscriptionOrderIDCPublished":true},
         {"SittingDateString":"04/12/2025","Pages":"11  -  10","DocumentID":902,"IsIDCPublished":true,"ProtocolID":33,"IsRecorded":true,"TranscriptionOrderDocumentID":5034,"TranscriptionOrderAutoStatusID":1,"IsTranscriptionOrderIDCPublished":false}]
        """;

    [Fact]
    public void A_transcript_hangs_on_its_protocol_and_opens_through_the_recorded_button()
    {
        var plain = Row("900");
        var transcribed = Row("901");
        var notOffered = Row("902");

        PortalAttachments.Attach(PortalCaseCollector.Folder.Protocols, [plain, transcribed, notOffered], Protocols);

        // No transcript was ordered: "none", not "not read".
        Assert.Empty(plain.Attachments!);

        var transcript = Assert.Single(transcribed.Attachments!);
        Assert.Equal("תמליל הדיון", transcript.Label);
        Assert.Equal(new PortalPostback("_ctl0:btnGetTranscriptionDocument", "4977"), transcript.Open);
        Assert.Equal("32", transcribed.StoreId);

        // Ordered, but not offered for viewing: named, and never pressed.
        var unpublished = Assert.Single(notOffered.Attachments!);
        Assert.False(unpublished.Published);
        Assert.Null(unpublished.Open);
    }

    [Fact]
    public void Only_the_document_buttons_are_allowed_and_the_attachment_button_only_on_motions()
    {
        Assert.True(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Protocols, "_ctl0:btnGetTranscriptionDocument"));
        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Motions, "_ctl0:btnGetTranscriptionDocument"));
        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Protocols, "_ctl0:btnDownloadFile"));
        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Protocols, "_ctl0:btnGoTranscriptionOrder"));

        Assert.True(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Pleas, "_ctl0:btnDocument"));
        Assert.True(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Motions, "_ctl0:btnViewAttachedDocuments"));

        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Pleas, "_ctl0:btnViewAttachedDocuments"));
        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Motions, "_ctl0:btnDetails"));
        Assert.False(PortalAttachments.IsDocumentButton(PortalCaseCollector.Folder.Pleas, "_ctl0:btnShowDocumentViewingHistory"));
    }

    // A sitting whose transcript is offered while its protocol is not. Numbers invented.
    private const string TranscriptOnly = """
        [{"SittingDateString":"18/11/2025","Pages":"9  -  8","DocumentID":901,"IsIDCPublished":true,"ProtocolID":32,"TranscriptionOrderDocumentID":4977,"IsTranscriptionOrderIDCPublished":true},
         {"SittingDateString":"04/12/2025","Pages":"11  -  10","DocumentID":0,"IsIDCPublished":false,"ProtocolID":33,"TranscriptionOrderDocumentID":5034,"IsTranscriptionOrderIDCPublished":true},
         {"SittingDateString":"09/12/2025","Pages":"13  -  12","DocumentID":null,"IsIDCPublished":false,"ProtocolID":34,"TranscriptionOrderDocumentID":0,"TranscriptionOrderAutoStatusID":2,"IsTranscriptionOrderIDCPublished":false}]
        """;

    private static PortalRow Undocumented(string date, string pages, params PortalPostback[] buttons)
    {
        var row = new PortalRow { Fields = { ["SittingDate"] = date, ["Pages"] = pages } };
        for (var i = 0; i < buttons.Length; i++) row.Actions[$"b{i}"] = buttons[i];
        return row;
    }

    [Fact]
    public void A_transcript_is_found_on_a_sitting_that_has_no_protocol_document()
    {
        var documented = Row("901");
        var bare = Undocumented("04/12/2025", "11 - 10");

        var found = PortalAttachments.Attach(PortalCaseCollector.Folder.Protocols, [documented, bare], TranscriptOnly);

        Assert.Equal(2, found);
        Assert.Equal("4977", Assert.Single(documented.Attachments!).Open!.Argument);
        Assert.Equal(
            new PortalPostback("_ctl0:btnGetTranscriptionDocument", "5034"),
            Assert.Single(bare.Attachments!).Open);
        Assert.Equal("33", bare.StoreId);
    }

    [Fact]
    public void Two_sittings_that_look_the_same_are_not_guessed_between()
    {
        var first = Undocumented("04/12/2025", "11 - 10");
        var second = Undocumented("04/12/2025", "11 - 10");
        var otherPages = Undocumented("04/12/2025", "15 - 14");

        PortalAttachments.Attach(
            PortalCaseCollector.Folder.Protocols, [first, second, otherPages], TranscriptOnly);

        Assert.Null(first.Attachments);
        Assert.Null(second.Attachments);
        Assert.Null(otherPages.Attachments);
    }

    [Fact]
    public void A_transcript_button_drawn_in_the_row_is_enough_when_the_store_does_not_match()
    {
        var row = Undocumented("01/01/2026", "2 - 1", new PortalPostback("_ctl0:btnGetTranscriptionDocument", "6001"));

        PortalAttachments.Attach(PortalCaseCollector.Folder.Protocols, [row], TranscriptOnly);

        var transcript = Assert.Single(row.Attachments!);
        Assert.Equal("6001", transcript.Open!.Argument);
        Assert.Equal("תמליל הדיון", transcript.Label);
    }

    [Fact]
    public void Ordering_a_transcript_is_never_taken_for_one_and_the_row_is_logged()
    {
        var row = Undocumented("09/12/2025", "13 - 12", new PortalPostback("_ctl0:btnGoTranscriptionOrder", "34"));

        PortalAttachments.Attach(PortalCaseCollector.Folder.Protocols, [row], TranscriptOnly);

        Assert.Empty(row.Attachments!);

        var line = Assert.Single(PortalAttachments.DescribeUnopened(
            PortalCaseCollector.Folder.Protocols, [row], TranscriptOnly));
        Assert.Contains("btnGoTranscriptionOrder", line);
        Assert.Contains("TranscriptionOrderAutoStatusID=2", line);
    }
}
