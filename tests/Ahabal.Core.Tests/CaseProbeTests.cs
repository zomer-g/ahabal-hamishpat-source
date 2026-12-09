using Ahabal.Core.Models;
using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Which identity can see a case, and — much more importantly — when to refuse to say.
/// </summary>
/// <remarks>
/// A case is listed under exactly one נט המשפט identity and is simply absent from the others.
/// Absent, not refused: nothing anywhere reports an error, the case just is not in the list.
/// So getting the identity wrong does not produce a failure to investigate, it produces a
/// real case that reports itself as not existing — and that is the hardest shape of wrong to
/// notice, which is why most of what is pinned here is what the probe declines to decide.
/// </remarks>
public class CaseProbeTests
{
    private static readonly DateTimeOffset Collected = new(2026, 9, 9, 8, 14, 0, TimeSpan.FromHours(3));

    private static readonly PortalIdentity Lawyer = new("1", "עו\"ד גיא זומר", true);
    private static readonly PortalIdentity Association = new("2", "התמנון - מידע ציבורי לכל (ע\"ר)", false);
    private static readonly PortalIdentity Person = new("3", "ת\"ז 111111118", false);

    private static CaseKey.New Key(string display)
    {
        Assert.True(CaseKey.TryParseNew(display, out var key, out var error), error);
        return key!;
    }

    private static PortalCase Case(string number, string identity) => new()
    {
        CaseNumber = number,
        CollectedAt = Collected,
        Identity = identity,
    };

    private static PortalSnapshot Snapshot(params PortalCase[] cases) =>
        new() { Cases = [.. cases] };

    [Fact]
    public void Finds_the_one_identity_whose_list_holds_the_case()
    {
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("38001-02-26", "2"), Case("12345-05-26", "1")),
            [Lawyer, Association],
            alreadyTracked: false);

        Assert.Equal("2", probe.Identity);
        Assert.Equal("התמנון - מידע ציבורי לכל (ע\"ר)", probe.IdentityLabel);
        Assert.False(probe.Searched);
    }

    [Fact]
    public void Accepts_the_number_in_either_spelling_of_the_year()
    {
        // A lawyer writes 38001-02-26; the store writes 38001-02-2026 so that 1926 and 2026
        // cannot collide. Requiring the second would be exposing an implementation detail as
        // an interface.
        var probe = CaseProbe.FromDisk(
            Key("38001-02-2026"),
            Snapshot(Case("38001-02-26", "1")),
            [Lawyer],
            alreadyTracked: false);

        Assert.Equal("1", probe.Identity);
    }

    [Fact]
    public void Ignores_the_case_type_the_portal_prints_into_the_number()
    {
        // The portal writes the number with its proceeding type attached. CoreNumber is what
        // strips it, and the probe has to compare on the same footing at both ends.
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("עת\"מ 38001-02-26", "1")),
            [Lawyer],
            alreadyTracked: false);

        Assert.Equal("1", probe.Identity);
    }

    [Fact]
    public void Chooses_nothing_when_two_identities_both_list_it()
    {
        // The state is real: a lawyer who also represents an association can appear in one
        // case twice. Picking the first would not fail — it would succeed as somebody else,
        // and file everything collected afterwards under the wrong standing. The portal
        // warns about exactly this when it asks the same question itself.
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("38001-02-26", "1"), Case("38001-02-26", "2")),
            [Lawyer, Association],
            alreadyTracked: false);

        Assert.Null(probe.Identity);
        Assert.Null(probe.IdentityLabel);
        Assert.Equal(2, probe.Matches.Count);
    }

    [Fact]
    public void Says_which_identities_were_never_asked_rather_than_answering_for_them()
    {
        // "asked, not there" and "never asked" are different facts, and only the second one
        // means a retry could change the answer. An identity whose list has never been
        // collected must not contribute a silent "no".
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("12345-05-26", "1")),
            [Lawyer, Association, Person],
            alreadyTracked: false);

        Assert.Null(probe.Identity);

        var asked = probe.PerIdentity.Single(p => p.Value == "1");
        Assert.Null(asked.Problem);
        Assert.False(asked.Found);

        Assert.All(
            probe.PerIdentity.Where(p => p.Value != "1"),
            p => Assert.NotNull(p.Problem));

        Assert.True(probe.AnyUnasked);
    }

    [Fact]
    public void Reports_an_identity_that_only_the_stored_list_knows_about()
    {
        // A list collected before the identity picker was ever read still names its owner.
        // Dropping it because it is not in the current picker would hide the one answer
        // already on the disk.
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("38001-02-26", "9")),
            [Lawyer],
            alreadyTracked: false);

        Assert.Equal("9", probe.Identity);
        Assert.Contains(probe.PerIdentity, p => p.Value == "9");
    }

    [Fact]
    public void A_live_search_that_could_not_read_a_list_does_not_call_the_case_missing()
    {
        // The failure this whole layer exists to prevent, in miniature: one identity answers
        // "not in my list" and the other could not be reached, and the honest total is "we
        // do not know" — not "the case does not exist".
        var probe = CaseProbe.Resolve(
            Key("38001-02-26"),
            alreadyTracked: false,
            searched: true,
            [
                new IdentityProbe("1", "עו\"ד", false, null),
                new IdentityProbe("2", "ע\"ר", false, "מסך התיקים לא נטען."),
            ]);

        Assert.Null(probe.Identity);
        Assert.Empty(probe.Matches);
        Assert.True(probe.AnyUnasked);
        Assert.True(probe.Searched);
    }

    [Fact]
    public void Carries_the_normalised_number_in_both_spellings()
    {
        var probe = CaseProbe.FromDisk(Key("38001-02-26"), Snapshot(), [], alreadyTracked: false);

        Assert.Equal("38001-02-26", probe.Display);
        Assert.Equal("38001-02-2026", probe.StorageKey);
    }

    [Fact]
    public void Says_when_the_case_is_already_being_tracked()
    {
        // Otherwise the form offers to add a case that is already in the list, and the add
        // silently does nothing — which reads as the button being broken.
        var probe = CaseProbe.FromDisk(
            Key("38001-02-26"),
            Snapshot(Case("38001-02-26", "1")),
            [Lawyer],
            alreadyTracked: true);

        Assert.True(probe.AlreadyTracked);
    }
}
