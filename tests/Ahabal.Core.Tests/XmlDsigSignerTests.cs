using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;

using Ahabal.Core.Security;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The signer, tested against the template recovered from the server's own responses.
///
/// This cannot prove the court accepts the payload — only the live server can, and it is
/// down. What it can prove is that the signature is cryptographically valid and that its
/// shape matches the one the server itself emits. That distinction matters: when the live
/// probe runs, a 2627 should mean "the server rejected a correct-looking signature", not
/// "we built the document wrong and wasted a run".
/// </summary>
public class XmlDsigSignerTests
{
    private const string Payload =
        "<GetSystemTableRequest>" +
        "<RequestHeader><RequestId>900000001</RequestId><UserType>תז</UserType><UserId>012345678</UserId></RequestHeader>" +
        "<RequestData><TableName>rt_DocumentType</TableName></RequestData>" +
        "</GetSystemTableRequest>";

    /// <summary>A throwaway RSA certificate; no smart card needed to test the structure.</summary>
    private static X509Certificate2 TestCertificate()
    {
        // `using` is safe here: CreateSelfSigned copies the key into the certificate.
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Ahabal Test, SERIALNUMBER=IL-012345678", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1));
    }

    private static XmlDocument Parse(string xml)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(xml);
        return document;
    }

    private static readonly SignatureVariant MirrorServer = SignatureVariant.Matrix[0];

    [Fact]
    public void Produces_a_cryptographically_valid_signature()
    {
        using var certificate = TestCertificate();
        var signed = XmlDsigSigner.Sign(Payload, certificate, MirrorServer);

        var publicKey = certificate.GetRSAPublicKey()!;
        Assert.True(XmlDsigSigner.Verify(signed, publicKey));
    }

    [Fact]
    public void Default_variant_matches_the_shape_the_server_itself_emits()
    {
        using var certificate = TestCertificate();
        var document = Parse(XmlDsigSigner.Sign(Payload, certificate, MirrorServer));

        string Algorithm(string element) => document
            .GetElementsByTagName(element, "http://www.w3.org/2000/09/xmldsig#")
            .Cast<XmlElement>()
            .First()
            .GetAttribute("Algorithm");

        // Inclusive c14n, not exclusive. Exclusive is the modern default and it is wrong here.
        Assert.Equal("http://www.w3.org/TR/2001/REC-xml-c14n-20010315", Algorithm("CanonicalizationMethod"));

        // RSA-SHA1 with SHA-1 digests. Also outdated, also what the server uses.
        Assert.Equal("http://www.w3.org/2000/09/xmldsig#rsa-sha1", Algorithm("SignatureMethod"));
        Assert.Equal("http://www.w3.org/2000/09/xmldsig#sha1", Algorithm("DigestMethod"));
    }

    [Fact]
    public void Default_variant_is_enveloping_with_the_payload_inside_SignedDoc()
    {
        using var certificate = TestCertificate();
        var document = Parse(XmlDsigSigner.Sign(Payload, certificate, MirrorServer));

        var dataObject = document
            .GetElementsByTagName("Object", "http://www.w3.org/2000/09/xmldsig#")
            .Cast<XmlElement>()
            .Single();

        Assert.Equal("SignedDoc", dataObject.GetAttribute("Id"));
        Assert.Contains("GetSystemTableRequest", dataObject.InnerXml);

        var reference = document
            .GetElementsByTagName("Reference", "http://www.w3.org/2000/09/xmldsig#")
            .Cast<XmlElement>()
            .Single();
        Assert.Equal("#SignedDoc", reference.GetAttribute("URI"));
    }

    [Fact]
    public void Default_variant_carries_the_certificate_beside_the_signature_not_inside_KeyInfo()
    {
        using var certificate = TestCertificate();
        var document = Parse(XmlDsigSigner.Sign(Payload, certificate, MirrorServer));

        // The unusual bit, and quite likely how the server maps a signature to a lawyer:
        // KeyInfo holds only the raw RSA key, while the certificate sits in a sibling
        // <Certificate><CertBase64> element outside <Signature>.
        Assert.Equal("SignaturePackage", document.DocumentElement!.LocalName);

        var keyInfo = document
            .GetElementsByTagName("KeyInfo", "http://www.w3.org/2000/09/xmldsig#")
            .Cast<XmlElement>()
            .Single();
        Assert.Contains("RSAKeyValue", keyInfo.InnerXml);
        Assert.DoesNotContain("X509Data", keyInfo.InnerXml);

        var certBase64 = document.GetElementsByTagName("CertBase64").Cast<XmlElement>().Single();
        Assert.Equal(Convert.ToBase64String(certificate.RawData), certBase64.InnerText);
    }

    [Fact]
    public void Hebrew_survives_the_signing_round_trip()
    {
        // UserType is the Hebrew literal תז. If canonicalization or serialization mangled
        // it the server would answer 2594, and we would be chasing a signature problem
        // that was really an encoding one.
        using var certificate = TestCertificate();
        var signed = XmlDsigSigner.Sign(Payload, certificate, MirrorServer);

        Assert.Contains("תז", signed);

        var publicKey = certificate.GetRSAPublicKey()!;
        Assert.True(XmlDsigSigner.Verify(signed, publicKey));
    }

    [Theory]
    [InlineData(0)]  // mirror-server
    [InlineData(4)]  // x509-leaf
    [InlineData(6)]  // sha256
    [InlineData(7)]  // exclusive-c14n
    [InlineData(8)]  // enveloped
    public void Every_variant_produces_a_verifiable_signature(int index)
    {
        // A variant that fails to verify locally would waste a slot in the live run, and
        // each slot costs a smart-card operation measured in seconds.
        using var certificate = TestCertificate();
        var variant = SignatureVariant.Matrix[index];

        var signed = XmlDsigSigner.Sign(Payload, certificate, variant);

        var publicKey = certificate.GetRSAPublicKey()!;
        Assert.True(XmlDsigSigner.Verify(signed, publicKey), $"variant '{variant.Name}' did not verify");
    }

    [Fact]
    public void Variant_ids_are_unique_and_map_to_distinct_request_ids()
    {
        // The RequestId is the probe's second signal channel: a rejection that echoes an
        // id tells us which variant reached the parser. Collisions would destroy that.
        var ids = SignatureVariant.Matrix.Select(v => v.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());

        var requestIds = SignatureVariant.Matrix.Select(v => v.RequestId).ToList();
        Assert.Equal(requestIds.Count, requestIds.Distinct().Count());
        Assert.All(requestIds, id => Assert.InRange(id, 900_000_000, int.MaxValue));
    }

    [Fact]
    public void The_matrix_starts_by_mirroring_the_server()
    {
        // Ordering is the whole search strategy. The server answers 2627 to everything, so
        // the highest-prior variant has to run first — and it is the one whose shape the
        // server demonstrably produces itself.
        var first = SignatureVariant.Matrix[0];

        Assert.Equal("mirror-server", first.Name);
        Assert.Equal(SignatureShape.Enveloping, first.Shape);
        Assert.Equal(KeyInfoStyle.RsaKeyValue, first.KeyInfo);
        Assert.False(first.UseSha256);
        Assert.False(first.UseExclusiveC14N);
        Assert.True(first.WrapInSignaturePackage);
    }

    [Theory]
    [InlineData(MessageEncoding.HtmlEscaped, "&lt;")]
    [InlineData(MessageEncoding.CData, "<![CDATA[")]
    public void Message_encodings_are_distinguishable(MessageEncoding encoding, string marker)
    {
        Assert.Contains(marker, XmlDsigSigner.EncodeForMessage("<a>ת</a>", encoding));
    }

    [Fact]
    public void Base64_encoding_round_trips_hebrew()
    {
        var encoded = XmlDsigSigner.EncodeForMessage("<a>תז</a>", MessageEncoding.Base64);
        var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));

        Assert.Equal("<a>תז</a>", decoded);
    }
}
