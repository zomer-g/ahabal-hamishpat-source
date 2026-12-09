using Ahabal.Core.Portal;
using Ahabal.Core.Public;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Which refused documents a watch pass tries again by itself — and when it stops.
/// </summary>
/// <remarks>
/// On 13.9.2026 the public site delivered a decision at 12:25 and refused the same one at 21:18,
/// so a refusal is worth another try. What is pinned here is how narrow that try is: only a
/// document somebody asked for, never past a cap, and a count that neither a re-read of the case
/// nor a new press can quietly lose or inflate.
/// </remarks>
public class PublicDocumentRetryTests
{
    private static readonly DateTimeOffset First = new(2026, 9, 13, 12, 0, 0, TimeSpan.FromHours(3));

    private static PortalRow Row(string date) => new()
    {
        Fields = new Dictionary<string, string>
        {
            ["CaseDisplayIdentifier"] = "21001-08-21",
            ["DecisionTypeName"] = "החלטה",
            ["DecisionSignatureDate"] = date,
        },
        Labels = new Dictionary<string, string>
        {
            ["CaseDisplayIdentifier"] = "מספר תיק",
            ["DecisionTypeName"] = "סוג החלטה",
            ["DecisionSignatureDate"] = "תאריך מתן החלטה",
        },
        Actions = new Dictionary<string, PortalPostback>
        {
            ["מסמך"] = new("btnDocument", $"78557031&{date.Replace("/", string.Empty)}&1"),
        },
    };

    private static PublicCaseResult Read(DateTimeOffset at, params PortalRow[] rows) => new(
        "21001-08-21",
        "פלוני נ' אלמוני",
        "המחוזי חיפה",
        new PortalTable { What = "החלטות פומביות", Rows = [.. rows], CollectedAt = at },
        at,
        Problem: null);

    private static string Key() => "21001-08-" + Guid.NewGuid().ToString("N")[..8];

    private static PublicDecision Held(string key) => PublicStore.Load(key, "21001-08-21").Decisions[0];

    private const string Refused = "האתר הציבורי לא מסר את המסמך כרגע (\"מסמך אינו זמין כעת.\").";

    [Fact]
    public void A_decision_nobody_asked_for_is_never_fetched_unasked()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("13/09/2026")), First);

        Assert.False(PublicStore.AwaitsRetry(Held(key)));
        Assert.Null(PublicStore.NextRetry(PublicStore.Load(key, "21001-08-21")));
    }

    [Fact]
    public void A_refused_press_is_tried_again_until_the_cap_and_then_left_to_the_button()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("13/09/2026")), First);
        var id = Held(key).Id;

        PublicStore.RecordDocument(key, id, null, Refused);
        Assert.True(PublicStore.AwaitsRetry(Held(key)));

        for (var attempt = 1; attempt <= PublicStore.MaxAutoRetries; attempt++)
        {
            Assert.Equal(id, PublicStore.NextRetry(PublicStore.Load(key, "21001-08-21"))?.Id);
            PublicStore.RecordDocument(key, id, null, Refused, automatic: true);
            Assert.Equal(attempt, Held(key).AutoRetries);
        }

        // Stops. The reason stays on the row, and the button is still there.
        Assert.False(PublicStore.AwaitsRetry(Held(key)));
        Assert.Null(PublicStore.NextRetry(PublicStore.Load(key, "21001-08-21")));
        Assert.Equal(Refused, Held(key).Problem);
    }

    [Fact]
    public void A_new_press_starts_the_count_again_and_a_delivery_clears_it()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("13/09/2026")), First);
        var id = Held(key).Id;

        PublicStore.RecordDocument(key, id, null, Refused);
        PublicStore.RecordDocument(key, id, null, Refused, automatic: true);
        PublicStore.RecordDocument(key, id, null, Refused, automatic: true);
        Assert.Equal(2, Held(key).AutoRetries);

        PublicStore.RecordDocument(key, id, null, Refused);
        Assert.Equal(0, Held(key).AutoRetries);

        var file = new PublicDecisionFile("13.09.2026 החלטה.pdf", 1, 50_000, First, null);
        PublicStore.RecordDocument(key, id, file, null, automatic: true);

        var delivered = Held(key);
        Assert.NotNull(delivered.File);
        Assert.Null(delivered.Problem);
        Assert.Equal(0, delivered.AutoRetries);
        Assert.False(PublicStore.AwaitsRetry(delivered));
    }

    [Fact]
    public void Reading_the_case_again_keeps_the_count()
    {
        // Every pass re-reads the list before it retries. A re-read that reset the count would
        // make the cap unreachable, and the retry a request made every half hour for ever.
        var key = Key();
        PublicStore.Record(key, Read(First, Row("13/09/2026")), First);
        var id = Held(key).Id;

        PublicStore.RecordDocument(key, id, null, Refused);
        PublicStore.RecordDocument(key, id, null, Refused, automatic: true);
        PublicStore.RecordDocument(key, id, null, Refused, automatic: true);

        PublicStore.Record(key, Read(First.AddMinutes(30), Row("13/09/2026")), First.AddMinutes(30));

        Assert.Equal(2, Held(key).AutoRetries);
        Assert.Equal(Refused, Held(key).Problem);
    }

    [Fact]
    public void The_least_tried_document_goes_first()
    {
        var key = Key();
        PublicStore.Record(key, Read(First, Row("13/09/2026"), Row("12/09/2026")), First);
        var held = PublicStore.Load(key, "21001-08-21");
        var (a, b) = (held.Decisions[0].Id, held.Decisions[1].Id);

        PublicStore.RecordDocument(key, a, null, Refused);
        PublicStore.RecordDocument(key, b, null, Refused);
        PublicStore.RecordDocument(key, a, null, Refused, automatic: true);

        Assert.Equal(b, PublicStore.NextRetry(PublicStore.Load(key, "21001-08-21"))?.Id);
    }
}
