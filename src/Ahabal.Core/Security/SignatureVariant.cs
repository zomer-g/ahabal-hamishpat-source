namespace Ahabal.Core.Security;

/// <summary>Where the payload sits relative to the signature.</summary>
public enum SignatureShape
{
    /// <summary>
    /// Payload inside &lt;Object Id="SignedDoc"&gt;, Reference URI="#SignedDoc".
    /// This is what the server itself produces in every GetDocument response, so it is
    /// the strongest prior and the first thing to try.
    /// </summary>
    Enveloping,

    /// <summary>Signature as a child of the request root, Reference URI="".</summary>
    Enveloped,
}

/// <summary>How the signer identifies itself to the server.</summary>
public enum KeyInfoStyle
{
    /// <summary>
    /// Bare &lt;RSAKeyValue&gt; — modulus and exponent only, no certificate.
    /// What the server's own envelope uses.
    /// </summary>
    RsaKeyValue,

    /// <summary>&lt;X509Data&gt; carrying the leaf certificate.</summary>
    X509Leaf,

    /// <summary>Both, for a server that might look in either place.</summary>
    Both,
}

/// <summary>How the signed document is packed into the SOAP string parameter.</summary>
public enum MessageEncoding
{
    /// <summary>HTML-escaped, exactly as the three working services expect.</summary>
    HtmlEscaped,

    /// <summary>Wrapped in CDATA.</summary>
    CData,

    /// <summary>Base64 of the UTF-8 bytes.</summary>
    Base64,
}

/// <summary>
/// One point in the experiment matrix for the locked services.
///
/// The server answers <c>2627</c> to everything, so a single attempt tells us nothing.
/// What makes the search tractable is that variants are enumerable and the response
/// carries more signal than the error code alone — see docs/SIGNING-LOG.md.
/// </summary>
/// <param name="Id">
/// Stable index. It becomes the RequestId (900000000 + Id) so that a response echoing an
/// id identifies exactly which variant reached the parser.
/// </param>
public sealed record SignatureVariant(
    int Id,
    string Name,
    SignatureShape Shape,
    KeyInfoStyle KeyInfo,
    MessageEncoding Encoding,
    bool UseSha256 = false,
    bool UseExclusiveC14N = false,
    bool WrapInSignaturePackage = true,
    bool IncludeCertificateElement = true,
    bool ResetPayloadNamespace = true)
{
    /// <summary>
    /// Deterministic per variant, so an echoed RequestId names the variant. The server
    /// echoing our id back is what proved 2627 is not a parse failure.
    /// </summary>
    public int RequestId => 900_000_000 + Id;

    /// <summary>
    /// The ordered matrix, most-likely first.
    ///
    /// Stage 1 mirrors the server's own signature block byte-for-byte in shape. Everything
    /// after it changes exactly one thing, so a result can be attributed. Note this
    /// deliberately starts with inclusive c14n, SHA-1 and a bare RSAKeyValue — all three
    /// are the opposite of what a modern implementation would reach for by default, and
    /// all three are what the recorded envelope actually uses.
    /// </summary>
    public static IReadOnlyList<SignatureVariant> Matrix { get; } =
    [
        // --- S1: mirror the server ---
        new(1, "mirror-server", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue, MessageEncoding.HtmlEscaped),

        // --- S2: the wrapper around the signature ---
        new(2, "no-signature-package", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue,
            MessageEncoding.HtmlEscaped, WrapInSignaturePackage: false),
        new(3, "no-certificate-element", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue,
            MessageEncoding.HtmlEscaped, IncludeCertificateElement: false),

        // --- S3: namespace handling on the payload ---
        new(4, "keep-payload-namespace", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue,
            MessageEncoding.HtmlEscaped, ResetPayloadNamespace: false),

        // --- S4: how the signer is identified ---
        new(5, "x509-leaf", SignatureShape.Enveloping, KeyInfoStyle.X509Leaf, MessageEncoding.HtmlEscaped),
        new(6, "keyvalue-and-x509", SignatureShape.Enveloping, KeyInfoStyle.Both, MessageEncoding.HtmlEscaped),

        // --- S5: algorithms. Also catches a KSP that refuses SHA-1 outright ---
        new(7, "sha256", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue,
            MessageEncoding.HtmlEscaped, UseSha256: true),

        // --- S6: canonicalization and shape ---
        new(8, "exclusive-c14n", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue,
            MessageEncoding.HtmlEscaped, UseExclusiveC14N: true),
        new(9, "enveloped", SignatureShape.Enveloped, KeyInfoStyle.RsaKeyValue, MessageEncoding.HtmlEscaped),
        new(10, "enveloped-x509", SignatureShape.Enveloped, KeyInfoStyle.X509Leaf, MessageEncoding.HtmlEscaped),

        // --- S7: how the signed document is packed into `message` ---
        new(11, "cdata", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue, MessageEncoding.CData),
        new(12, "base64", SignatureShape.Enveloping, KeyInfoStyle.RsaKeyValue, MessageEncoding.Base64),
    ];
}
