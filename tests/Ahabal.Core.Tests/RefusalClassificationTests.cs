using Ahabal.Core.Errors;
using Ahabal.Core.Soap;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Telling "נט המשפט said no" apart from "we could not ask".
///
/// The sync leans on exactly this distinction. A refusal is an answer: the certificate
/// authenticated, the request arrived, and the server declined this case — which for most
/// of a practice is simply true, because ממשק בתי תוכנה identifies by ת״ז alone and has no
/// identity picker, so every case held under an association or a firm comes back refused.
/// The portal collects such a case perfectly well, so the sync records the refusal and
/// marks the case updated.
///
/// A card that is missing or locked is not an answer, and must still fail the sync.
///
/// Only 5893 used to be caught, and every other refusal escaped, failed the job and skipped
/// the "this case was updated" mark — so a case whose pleas and documents had just been
/// fetched went on reporting "טרם עודכן" for ever. These tests pin the two properties that
/// make the wider catch safe.
/// </summary>
public class RefusalClassificationTests
{
    private static ResponseHeader Header(string id, string? desc) => new("req-1", id, desc);

    [Theory]
    [InlineData("1848")]
    [InlineData("1849")]
    [InlineData("2594")]
    [InlineData("2627")]
    [InlineData("2681")]
    [InlineData("5533")]
    [InlineData("5893")]
    public void Every_code_we_recognise_is_an_answer_from_the_server(string id)
    {
        var thrown = Record.Exception(() => ResponseUnwrapper.ThrowIfError(Header(id, "…")));

        // The sync catches this one type. A refusal that did not derive from it would
        // escape and fail the job, which is the bug these tests exist for.
        Assert.IsAssignableFrom<NetHamishpatException>(thrown);
    }

    [Fact]
    public void A_code_we_have_never_seen_is_still_an_answer_and_keeps_the_server_own_words()
    {
        // "התיק חסוי למשתמש" arrived under a code that is not in the catalogue, and that is
        // exactly the case that used to escape. It has to classify as a refusal without
        // anyone having to add it first.
        var thrown = Record.Exception(
            () => ResponseUnwrapper.ThrowIfError(Header("9999", "התיק חסוי למשתמש")));

        var refusal = Assert.IsType<NetHamishpatException>(thrown);

        Assert.Equal("9999", refusal.MessageId);
        // The server's own Hebrew, carried through rather than replaced by a summary of a
        // message nobody has interpreted yet.
        Assert.Equal("התיק חסוי למשתמש", refusal.MessageDesc);
    }

    [Fact]
    public void A_card_that_cannot_be_used_is_not_an_answer()
    {
        // Deliberately outside the hierarchy. If it were inside it, a locked card would be
        // recorded against the case as "נט המשפט will not serve this", and the case would
        // be marked updated when nothing had been fetched at all.
        Assert.IsNotAssignableFrom<NetHamishpatException>(
            new CardUnavailableException("הכרטיס אינו זמין."));
    }

    [Fact]
    public void Success_and_an_empty_result_are_not_refusals()
    {
        // 1868 is "your query matched nothing", which is a normal state for a new case and
        // must never be mistaken for a case נט המשפט refuses to serve.
        Assert.Null(Record.Exception(() => ResponseUnwrapper.ThrowIfError(Header("0", null))));
        Assert.Null(Record.Exception(() => ResponseUnwrapper.ThrowIfError(Header("1868", null))));
    }
}
