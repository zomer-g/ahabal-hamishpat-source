using Ahabal.Core.Errors;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A ת.ז. missing from settings is taken from the chosen certificate.
/// </summary>
/// <remarks>
/// Reported 5.11, from a diagnostic log: the certificate was chosen under 0.6.4, which could
/// not read the number from it, so the setting stayed empty. 0.6.5 read it — "מספר זהות נקרא
/// מהתעודה: כן" — and still skipped the first half, 149 cases failing with "no certificate
/// chosen". Saves settings, so it shares the collection that reads them.
/// </remarks>
[Collection("HostBound")]
public sealed class AdoptIdFromCertificateTests
{
    [Fact]
    public void A_missing_number_is_filled_from_the_certificate_and_saved()
    {
        // Put back afterwards: a thumbprint left on disk makes every host built later start in
        // card mode.
        var before = Settings.Load();
        var settings = new Settings { CertificateThumbprint = "ABC123" };

        try
        {
            AhabalHost.AdoptIdFromCertificate(settings, _ => "123456782");

            Assert.Equal("123456782", settings.UserId);
            Assert.Equal("123456782", Settings.Load().UserId);
        }
        finally
        {
            before.Save();
        }
    }

    [Fact]
    public void A_number_already_there_is_not_replaced()
    {
        var settings = new Settings { CertificateThumbprint = "ABC123", UserId = "000000018" };

        AhabalHost.AdoptIdFromCertificate(settings, _ => throw new InvalidOperationException("not asked"));

        Assert.Equal("000000018", settings.UserId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("123456789")]
    public void Nothing_is_taken_that_is_not_an_id_number(string? fromCertificate)
    {
        var settings = new Settings { CertificateThumbprint = "ABC123" };

        AhabalHost.AdoptIdFromCertificate(settings, _ => fromCertificate);

        Assert.Null(settings.UserId);
    }

    [Fact]
    public void A_certificate_that_cannot_be_reached_leaves_it_empty_without_failing()
    {
        var settings = new Settings { CertificateThumbprint = "ABC123" };

        AhabalHost.AdoptIdFromCertificate(settings, _ => throw new CardUnavailableException("card out"));

        Assert.Null(settings.UserId);
    }
}
