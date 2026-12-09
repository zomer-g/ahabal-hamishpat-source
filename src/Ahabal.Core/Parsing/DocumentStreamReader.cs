using System.Xml;

using Ahabal.Core.Models;
using Ahabal.Core.Soap;

namespace Ahabal.Core.Parsing;

/// <summary>
/// Extracts a document's bytes from a GetDocument response without ever holding the
/// whole thing in memory.
///
/// Why this is not a convenience: a 16 MB PDF comes back as roughly 22 MB of XML, and
/// that XML is itself nested inside a SOAP envelope as an HTML-escaped string. The naive
/// path — ReadAsStringAsync, XmlDocument, Convert.FromBase64String — costs a ~250 MB
/// transient spike per document, on a desktop app a lawyer may leave open all day.
///
/// Instead there are two nested streaming readers and no large allocation anywhere:
///
///   network stream
///     -> XmlReader over the SOAP envelope
///          -> ReadValueChunk on the result element, exposed as a TextReader
///               -> XmlReader over the inner document (entities decoded as it goes)
///                    -> ReadElementContentAsBase64 straight into the output stream
/// </summary>
public static class DocumentStreamReader
{
    private const int ChunkSize = 8192;

    /// <summary>
    /// Reads a GetDocument response and writes the primary document's bytes to
    /// <paramref name="output"/>, returning its metadata.
    /// </summary>
    public static async Task<DocumentMetadata> ExtractAsync(
        Stream soapResponse,
        Stream output,
        CancellationToken cancellationToken = default)
    {
        using var inner = OpenInnerReader(soapResponse);
        var (parts, first) = await ReadInnerAsync(
            inner, index => index == 0 ? output : null, cancellationToken).ConfigureAwait(false);

        return parts.Count > 0 ? parts[0].Metadata : first;
    }

    /// <summary>
    /// Reads a GetDocument response asked for with GetAttachments, writing every file in
    /// it — the document and each of its attachments — to the stream
    /// <paramref name="openPart"/> hands back for it.
    /// </summary>
    /// <remarks>
    /// The streams are flushed here and left open; the caller opened them and closes them.
    /// Return null from <paramref name="openPart"/> to skip a file without buffering it —
    /// a document already on disk need not be written a second time to reach its
    /// attachments.
    ///
    /// Which file is which is read from the response's own <c>isAttachment</c> flags, paired
    /// with the files by order. Where the two lists do not line up, nothing is paired and
    /// the first file is taken as the document, which is what a response without
    /// attachments has always looked like.
    /// </remarks>
    public static async Task<IReadOnlyList<DocumentPart>> ExtractPartsAsync(
        Stream soapResponse,
        Func<int, Stream?> openPart,
        CancellationToken cancellationToken = default)
    {
        using var inner = OpenInnerReader(soapResponse);
        var (parts, _) = await ReadInnerAsync(inner, openPart, cancellationToken).ConfigureAwait(false);
        return parts;
    }

    /// <summary>
    /// Wraps the SOAP stream so the caller reads the inner document directly. Exposed
    /// separately so tests can drive the inner reader from a fixture.
    /// </summary>
    private static XmlReader OpenInnerReader(Stream soapResponse)
    {
        var outer = XmlReader.Create(soapResponse, new XmlReaderSettings
        {
            IgnoreWhitespace = true,
            IgnoreComments = true,
            DtdProcessing = DtdProcessing.Prohibit,
            CloseInput = true,
        });

        // Descend positionally: Envelope > Body > {Operation}Response > {Operation}Result.
        // Never by name — response element names are not predictable across services.
        if (!outer.ReadToFollowing("Body", "http://schemas.xmlsoap.org/soap/envelope/"))
            throw new InvalidOperationException("SOAP response has no Body element.");

        if (!AdvanceToFirstChildElement(outer) || !AdvanceToFirstChildElement(outer))
            throw new InvalidOperationException("SOAP Body carried no result element.");

        // ReadValueChunk only works from a text node, so step off the element start tag
        // onto its content. A self-closing result element means an empty response body.
        if (outer.IsEmptyElement || !outer.Read() ||
            outer.NodeType is not (XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace))
        {
            throw new InvalidOperationException("SOAP result element carried no content.");
        }

        var text = new XmlValueChunkTextReader(outer);
        return XmlReader.Create(text, new XmlReaderSettings
        {
            IgnoreWhitespace = true,
            DtdProcessing = DtdProcessing.Prohibit,
            CloseInput = true,
        });
    }

    private static bool AdvanceToFirstChildElement(XmlReader reader)
    {
        var depth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == depth + 1) return true;
            if (reader.Depth <= depth && reader.NodeType == XmlNodeType.EndElement) return false;
        }
        return false;
    }

    /// <summary>What the response's ResponseData said about one of its files.</summary>
    private sealed class Listed
    {
        public long DocumentId;
        public string? Description;
        public int? DocumentType;
        public DateTimeOffset? IncludedDate;
        public string? FileName;
        public bool IsAttachment;
        public int? Ordinal;
    }

    /// <summary>
    /// Single forward pass over the inner document, capturing metadata and streaming each
    /// base64 payload out as it is encountered.
    /// </summary>
    /// <returns>
    /// The files written, and the first listed document's metadata on its own — which is all
    /// there is to report for a response that carried no file.
    /// </returns>
    private static async Task<(List<DocumentPart> Parts, DocumentMetadata First)> ReadInnerAsync(
        XmlReader reader, Func<int, Stream?> openPart, CancellationToken cancellationToken)
    {
        // ResponseData lists the files, and the signature envelopes after it carry them. The
        // envelope's own fields — extension, origin name — come just before its content.
        var listed = new List<Listed>();
        string? extension = null, originName = null;
        var contents = new List<(string? Extension, string? OriginName, long Written)>();

        // The header must be checked before trusting anything else in the document —
        // 1868 in particular is a valid "no such document", not a malformed response.
        string? messageId = null, messageDesc = null;

        var buffer = new byte[ChunkSize];

        Listed Current()
        {
            if (listed.Count == 0) listed.Add(new Listed());
            return listed[^1];
        }

        // ReadElementContentAs* already leaves the reader on the following node, so the
        // loop must not call Read() again after a handled element — doing so skips every
        // second element, which silently drops fields rather than failing loudly.
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();

            switch (reader.LocalName)
            {
                case "MessageId":
                    messageId = reader.ReadElementContentAsString().Trim();
                    break;

                case "MessageDesc":
                    messageDesc = reader.ReadElementContentAsString().Trim();
                    break;

                // One per file. Entered rather than read whole, so its fields land below.
                case "Document":
                    listed.Add(new Listed());
                    reader.Read();
                    break;

                case "DocumentID" when Current().DocumentId == 0:
                    _ = long.TryParse(reader.ReadElementContentAsString(), out Current().DocumentId);
                    break;

                case "DocumentDesc":
                    Current().Description = NullIfEmpty(reader.ReadElementContentAsString());
                    break;

                case "DocumentType":
                    Current().DocumentType = int.TryParse(reader.ReadElementContentAsString(), out var dt) ? dt : null;
                    break;

                case "IncludedDate":
                    Current().IncludedDate = DateTimeOffset.TryParse(reader.ReadElementContentAsString(), out var d) ? d : null;
                    break;

                // Named FileURL, but it is a stored file name. Captured for display only.
                case "FileURL":
                    Current().FileName = NullIfEmpty(reader.ReadElementContentAsString());
                    break;

                case "isAttachment":
                    Current().IsAttachment = reader.ReadElementContentAsString().Trim() == "True";
                    break;

                case "AttachmentOrdinalNumber":
                    Current().Ordinal = int.TryParse(reader.ReadElementContentAsString(), out var o) ? o : null;
                    break;

                case "DocumentOriginName":
                    originName = NullIfEmpty(reader.ReadElementContentAsString());
                    break;

                case "DocumentExtension":
                    extension = NullIfEmpty(reader.ReadElementContentAsString());
                    break;

                // A payload. Each one is a file of its own, written wherever the caller
                // wants that file — or nowhere, read past without being kept.
                case "DocumentContent":
                {
                    var index = contents.Count;
                    var target = openPart(index);
                    long written = 0;

                    if (target is null)
                    {
                        reader.Skip();
                    }
                    else
                    {
                        int read;
                        while ((read = reader.ReadElementContentAsBase64(buffer, 0, buffer.Length)) > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                            written += read;
                        }

                        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }

                    contents.Add((extension, originName, written));
                    extension = null;
                    originName = null;
                    break;
                }

                default:
                    reader.Read();
                    break;
            }
        }

        var header = new ResponseHeader(null, messageId ?? string.Empty, messageDesc);
        ResponseUnwrapper.ThrowIfError(header);

        if (contents.Count == 0 && !header.IsEmptyResult)
            throw new InvalidOperationException("GetDocument response contained no DocumentContent element.");

        // Paired by order only when the counts agree. A list that does not line up with
        // the files cannot say which of them is the attachment, and guessing would file an
        // attachment as the document itself.
        var paired = listed.Count == contents.Count;

        // And the flags are trusted only when they flag something. Several files with none
        // marked as an attachment would otherwise all be "the document", and every
        // attachment among them would be dropped as a duplicate of it.
        var flagged = paired && listed.Any(l => l.IsAttachment);

        var parts = new List<DocumentPart>(contents.Count);
        for (var i = 0; i < contents.Count; i++)
        {
            var about = paired ? listed[i] : (i == 0 ? listed.FirstOrDefault() : null);
            var (ext, origin, written) = contents[i];

            parts.Add(new DocumentPart(
                i,
                ToMetadata(about, ext, origin, written),
                IsAttachment: flagged ? listed[i].IsAttachment : i > 0,
                Ordinal: about?.Ordinal));
        }

        return (parts, ToMetadata(listed.FirstOrDefault(), extension, originName, 0));
    }

    private static DocumentMetadata ToMetadata(Listed? about, string? extension, string? originName, long written) => new()
    {
        DocumentId = about?.DocumentId ?? 0,
        Description = about?.Description,
        DocumentType = Codes.CodeTables.Bundled.Lookup(Codes.CodeTable.DocumentType, about?.DocumentType),
        IncludedDate = about?.IncludedDate,
        FileName = about?.FileName,
        IsAttachment = about?.IsAttachment ?? false,
        Extension = extension,
        OriginName = originName,
        SizeBytes = written,
    };

    private static string? NullIfEmpty(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    /// <summary>
    /// Presents an XML element's text content as a TextReader, pulling it in chunks
    /// rather than materialising it. This is what lets the inner document be parsed
    /// without ever building a 22 MB string.
    /// </summary>
    private sealed class XmlValueChunkTextReader(XmlReader reader) : TextReader
    {
        private readonly char[] _buffer = new char[ChunkSize];
        private int _length;
        private int _position;
        private bool _finished;
        private bool _bomChecked;

        public override int Read(char[] buffer, int index, int count)
        {
            if (_position >= _length && !Fill()) return 0;

            var available = Math.Min(count, _length - _position);
            Array.Copy(_buffer, _position, buffer, index, available);
            _position += available;
            return available;
        }

        public override int Read()
        {
            if (_position >= _length && !Fill()) return -1;
            return _buffer[_position++];
        }

        public override int Peek()
        {
            if (_position >= _length && !Fill()) return -1;
            return _buffer[_position];
        }

        private bool Fill()
        {
            if (_finished) return false;

            _position = 0;
            _length = reader.ReadValueChunk(_buffer, 0, _buffer.Length);

            if (_length == 0)
            {
                _finished = true;
                return false;
            }

            // Every recorded response carries a BOM at the start of the escaped inner
            // document. XmlReader will not accept it mid-stream, so drop it once.
            if (!_bomChecked)
            {
                _bomChecked = true;
                if (_buffer[0] == '﻿') _position = 1;
            }

            return _position < _length || Fill();
        }
    }
}
