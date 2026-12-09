using System.Text;

using Ahabal.Core;
using Ahabal.Core.Models;
using Ahabal.Core.Transport;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Marks tests that measure allocation, so nothing else runs while they do.
/// </summary>
/// <remarks>
/// <c>GC.GetTotalAllocatedBytes</c> counts the whole process, not the calling test, and
/// xUnit runs classes in parallel — so any other test allocating at the same moment is
/// added to the reading. That made the streaming test's budget depend on what happened to
/// be scheduled beside it: it passed for as long as nothing else allocated much, and began
/// failing intermittently the moment a class that assembles multi-megabyte documents joined
/// the suite. The budget was never the problem, and raising it would only have hidden the
/// next regression.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public class AllocationSensitive
{
    public const string Name = "allocation-sensitive";
}

[Collection(AllocationSensitive.Name)]
public class DocumentStreamReaderTests
{
    private static NetHamishpatClient Client(FixtureSoapTransport? transport = null) =>
        new(transport ?? new FixtureSoapTransport(Fixtures.Directory), new ClientOptions("012345678"));

    [Fact]
    public async Task Extracts_a_real_pdf_from_the_signed_envelope()
    {
        using var output = new MemoryStream();
        var meta = await Client().DownloadDocumentAsync(500000001, output);

        var bytes = output.ToArray();

        // The magic bytes are the point: they prove the base64 was decoded correctly out of
        // an XMLDSig envelope nested inside an HTML-escaped SOAP string.
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        Assert.Equal("pdf", meta.Extension);
        Assert.Equal(500000001, meta.DocumentId);
        Assert.Equal(bytes.Length, meta.SizeBytes);
    }

    [Fact]
    public async Task Builds_a_safe_filename_from_the_document_id()
    {
        using var output = new MemoryStream();
        var meta = await Client().DownloadDocumentAsync(500000001, output);

        // FileURL and DocumentExtension are both server-controlled. The saved name is
        // rebuilt from the id rather than sanitised from the original, so no server value
        // can ever steer a path.
        Assert.Equal("500000001.pdf", meta.SafeFileName);
        Assert.DoesNotContain('/', meta.SafeFileName);
        Assert.DoesNotContain('\\', meta.SafeFileName);
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("pdf\\..\\..\\x")]
    [InlineData("verylongextension")]
    [InlineData("")]
    public void Hostile_extensions_fall_back_to_bin(string extension)
    {
        var meta = new DocumentMetadata { DocumentId = 7, Extension = extension };

        Assert.Equal("7.bin", meta.SafeFileName);
    }

    [Fact]
    public async Task Streams_a_large_document_without_buffering_it()
    {
        // A 16 MB PDF arrives as ~22 MB of XML. The naive read-it-all path costs a ~250 MB
        // transient spike per document; this asserts the streaming path holds up on a
        // payload of that order. The bar is deliberately generous — it is there to catch a
        // regression to whole-string parsing, not to pin an exact number.
        const int payloadBytes = 12 * 1024 * 1024;

        var soapPath = BuildLargeDocumentResponse(payloadBytes);
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var before = GC.GetTotalAllocatedBytes(precise: true);

            await using var input = File.OpenRead(soapPath);
            await using var sink = new CountingStream();
            var meta = await Ahabal.Core.Parsing.DocumentStreamReader.ExtractAsync(input, sink);

            var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;

            Assert.Equal(payloadBytes, sink.Length);
            Assert.Equal(payloadBytes, meta.SizeBytes);
            Assert.True(allocated < payloadBytes * 3L,
                $"streaming path allocated {allocated:N0} bytes for a {payloadBytes:N0} byte document; " +
                "that suggests the response is being buffered whole again");
        }
        finally
        {
            File.Delete(soapPath);
        }
    }

    /// <summary>Writes a synthetic GetDocument response of the requested payload size.</summary>
    private static string BuildLargeDocumentResponse(int payloadBytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ahabal-large-{Guid.NewGuid():N}.xml");

        var inner = new StringBuilder()
            .Append("<GetDocumentResponse><ResponseHeader><RequestId>1</RequestId>")
            .Append("<MessageId /><MessageDesc /></ResponseHeader>")
            .Append("<ResponseData><Documents><Document><DocumentID>500000001</DocumentID>")
            .Append("</Document></Documents></ResponseData>")
            .Append("<DocumentEnvelopes><DocumentEnvelope><SignaturePackage>")
            .Append("<Signature xmlns='http://www.w3.org/2000/09/xmldsig#'><Object Id='SignedDoc'>")
            .Append("<DocumentExtension xmlns=''>pdf</DocumentExtension>")
            .Append("<DocumentContent xmlns=''>")
            .ToString();

        var tail = "</DocumentContent></Object></Signature></SignaturePackage>" +
                   "</DocumentEnvelope></DocumentEnvelopes></GetDocumentResponse>";

        using var file = new StreamWriter(path, append: false, new UTF8Encoding(false));
        file.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
        file.Write("<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>");
        file.Write("<GetDocumentResponse xmlns=\"http://tempuri.org/\"><GetDocumentResult>");
        file.Write(System.Net.WebUtility.HtmlEncode(inner));

        // Base64 in 3-byte groups so each chunk encodes without padding in the middle.
        var block = new byte[3 * 1024];
        Random.Shared.NextBytes(block);
        var encodedBlock = Convert.ToBase64String(block);

        var remaining = payloadBytes;
        while (remaining > 0)
        {
            if (remaining >= block.Length)
            {
                file.Write(encodedBlock);
                remaining -= block.Length;
            }
            else
            {
                file.Write(Convert.ToBase64String(block, 0, remaining));
                remaining = 0;
            }
        }

        file.Write(System.Net.WebUtility.HtmlEncode(tail));
        file.Write("</GetDocumentResult></GetDocumentResponse></soap:Body></soap:Envelope>");

        return path;
    }

    /// <summary>Counts bytes without retaining them, so the sink is not what allocates.</summary>
    private sealed class CountingStream : Stream
    {
        private long _length;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;
        public override long Position { get => _length; set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _length += count;

        public override void Write(ReadOnlySpan<byte> buffer) => _length += buffer.Length;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _length += buffer.Length;
            return ValueTask.CompletedTask;
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
