using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Xml;

namespace Ahabal.Core.Security;

/// <summary>
/// Builds the signed payload the four locked services appear to want.
///
/// The template is not guesswork: every GetDocument response carries a signature block
/// produced by the server itself, and this reproduces its shape. Three of its choices are
/// the opposite of what a modern implementation defaults to, and getting any of them
/// wrong is indistinguishable from getting everything wrong, because the server answers
/// 2627 either way:
///
///   * enveloping, not enveloped — payload inside &lt;Object Id="SignedDoc"&gt;
///   * inclusive c14n (REC-xml-c14n-20010315), not exclusive
///   * RSA-SHA1 with SHA-1 digests, not SHA-256
///   * bare &lt;RSAKeyValue&gt; in KeyInfo, with the certificate in a *sibling*
///     &lt;Certificate&gt;&lt;CertBase64&gt; element rather than in &lt;X509Data&gt;
///   * payload children carry xmlns='' to reset the namespace
///
/// See docs/SIGNING-LOG.md for the recovered template and the reasoning.
/// </summary>
public static class XmlDsigSigner
{
    public const string ObjectId = "SignedDoc";

    /// <summary>
    /// Signs <paramref name="payloadXml"/> and returns the document to place in the
    /// SOAP <c>message</c> parameter.
    /// </summary>
    /// <param name="certificate">
    /// The smart-card certificate, straight from the store. Its private key stays on the
    /// card — ComputeSignature delegates to the middleware, so the PIN cache applies and
    /// each call costs a card operation of a few seconds. Sign once per variant, never in
    /// a loop.
    /// </param>
    public static string Sign(string payloadXml, X509Certificate2 certificate, SignatureVariant variant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadXml);
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(variant);

        // Deliberately not disposed. The key handle returned here is bound to the
        // certificate, and disposing it severs that binding — subsequent calls then fail
        // with ObjectDisposedException. On a smart card the same mistake breaks the card
        // session, which is far harder to diagnose than a signing error. The certificate
        // owns its key for as long as the certificate lives.
        var rsa = certificate.GetRSAPrivateKey()
            ?? throw new InvalidOperationException(
                "The certificate has no accessible RSA private key. If it lives on a smart " +
                "card, the card must be in the reader and its middleware installed.");

        // PreserveWhitespace is mandatory. Canonicalization hashes the document as written,
        // so any reformatting — here or later — invalidates the digest silently.
        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(payloadXml);

        var signedXml = new SignedXml(document) { SigningKey = rsa };

        signedXml.SignedInfo!.CanonicalizationMethod = variant.UseExclusiveC14N
            ? SignedXml.XmlDsigExcC14NTransformUrl
            : SignedXml.XmlDsigC14NTransformUrl;

        signedXml.SignedInfo.SignatureMethod = variant.UseSha256
            ? SignedXml.XmlDsigRSASHA256Url
            : SignedXml.XmlDsigRSASHA1Url;

        var digestMethod = variant.UseSha256 ? SignedXml.XmlDsigSHA256Url : SignedXml.XmlDsigSHA1Url;

        if (variant.Shape == SignatureShape.Enveloping)
        {
            var payload = variant.ResetPayloadNamespace
                ? WithResetNamespace(document)
                : document.DocumentElement!;

            var dataObject = new DataObject { Id = ObjectId, Data = SingleNode(document, payload) };
            signedXml.AddObject(dataObject);
            signedXml.AddReference(new Reference($"#{ObjectId}") { DigestMethod = digestMethod });
        }
        else
        {
            var reference = new Reference(string.Empty) { DigestMethod = digestMethod };
            reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
            signedXml.AddReference(reference);
        }

        signedXml.KeyInfo = BuildKeyInfo(certificate, variant);
        signedXml.ComputeSignature();

        var signature = signedXml.GetXml();

        if (variant.Shape == SignatureShape.Enveloped)
        {
            document.DocumentElement!.AppendChild(document.ImportNode(signature, deep: true));
            return document.OuterXml;
        }

        return variant.WrapInSignaturePackage
            ? WrapInPackage(signature, certificate, variant)
            : signature.OuterXml;
    }

    /// <summary>
    /// Re-parses the payload with <c>xmlns=''</c> on the root, matching the server's own
    /// envelope where every child of &lt;Object&gt; carries an explicit namespace reset.
    /// </summary>
    private static XmlElement WithResetNamespace(XmlDocument source)
    {
        var root = source.DocumentElement!;
        if (string.IsNullOrEmpty(root.NamespaceURI)) return root;

        var reset = new XmlDocument { PreserveWhitespace = true };
        reset.LoadXml(root.OuterXml);
        return reset.DocumentElement!;
    }

    private static XmlNodeList SingleNode(XmlDocument owner, XmlElement element)
    {
        var holder = owner.CreateElement("holder");
        holder.AppendChild(owner.ImportNode(element, deep: true));
        return holder.ChildNodes;
    }

    private static KeyInfo BuildKeyInfo(X509Certificate2 certificate, SignatureVariant variant)
    {
        var keyInfo = new KeyInfo();

        if (variant.KeyInfo is KeyInfoStyle.RsaKeyValue or KeyInfoStyle.Both)
        {
            // Not disposed, for the same reason as the private key above.
            var publicKey = certificate.GetRSAPublicKey()
                ?? throw new InvalidOperationException("The certificate has no RSA public key.");
            keyInfo.AddClause(new RSAKeyValue(publicKey));
        }

        if (variant.KeyInfo is KeyInfoStyle.X509Leaf or KeyInfoStyle.Both)
        {
            keyInfo.AddClause(new KeyInfoX509Data(certificate));
        }

        return keyInfo;
    }

    /// <summary>
    /// Wraps the signature in &lt;SignaturePackage&gt;, with the certificate alongside it
    /// rather than inside KeyInfo. That placement is unusual, and it is what the server's
    /// own responses do — most likely how it maps a signature back to a lawyer.
    /// </summary>
    private static string WrapInPackage(XmlElement signature, X509Certificate2 certificate, SignatureVariant variant)
    {
        var package = new XmlDocument { PreserveWhitespace = true };
        var root = package.CreateElement("SignaturePackage");
        package.AppendChild(root);

        root.AppendChild(package.ImportNode(signature, deep: true));

        if (variant.IncludeCertificateElement)
        {
            var certificateElement = package.CreateElement("Certificate");
            var base64 = package.CreateElement("CertBase64");
            base64.InnerText = Convert.ToBase64String(certificate.RawData);
            certificateElement.AppendChild(base64);
            root.AppendChild(certificateElement);
        }

        return package.OuterXml;
    }

    /// <summary>Packs the signed document into the SOAP string parameter.</summary>
    public static string EncodeForMessage(string signedXml, MessageEncoding encoding) => encoding switch
    {
        MessageEncoding.HtmlEscaped => System.Net.WebUtility.HtmlEncode(signedXml),
        MessageEncoding.CData => $"<![CDATA[{signedXml}]]>",
        MessageEncoding.Base64 => Convert.ToBase64String(new UTF8Encoding(false).GetBytes(signedXml)),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    /// <summary>
    /// Verifies a signature we produced. Used by the tests to prove the signer builds a
    /// cryptographically valid document, which is worth knowing independently of whether
    /// the court's server accepts it.
    /// </summary>
    public static bool Verify(string signedXml, RSA publicKey)
    {
        var document = new XmlDocument { PreserveWhitespace = true };
        document.LoadXml(signedXml);

        var node = document.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl)
            .Cast<XmlElement>()
            .FirstOrDefault();
        if (node is null) return false;

        var signedDocument = new SignedXml(document);
        signedDocument.LoadXml(node);
        return signedDocument.CheckSignature(publicKey);
    }
}
