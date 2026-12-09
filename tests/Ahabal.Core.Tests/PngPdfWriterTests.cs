using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

using Ahabal.Core.Documents;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Assembling the portal's page images into a PDF.
///
/// The images here are built in the test rather than copied from a real document: every
/// page נט המשפט returns is privileged client material, and the shape is what matters —
/// 8-bit, non-interlaced, colour type 2, which is what a live recording measured across
/// three separate documents.
///
/// The central test is the round trip. This writer's whole claim is that it moves the
/// pixel bytes into the PDF without touching them, so the only proof worth having is
/// pulling them back out and finding the pixels that went in.
/// </summary>
public class PngPdfWriterTests
{
    // ---- building a PNG -------------------------------------------------------------

    /// <summary>A PNG in the shape the portal's viewer produces.</summary>
    private static byte[] Png(
        int width, int height, Func<int, int, (byte R, byte G, byte B)> pixel,
        int? pixelsPerMetre = 4528)
    {
        // Filter byte 0 (None) per scanline, then the raw samples. The filter is what the
        // PDF predictor undoes, so the bytes have to carry it.
        var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = pixel(x, y);
                raw.WriteByte(r);
                raw.WriteByte(g);
                raw.WriteByte(b);
            }
        }

        var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }

        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8;    // bit depth
        header[9] = 2;    // colour type: truecolour
        header[10] = 0;   // compression
        header[11] = 0;   // filter method
        header[12] = 0;   // interlace: none
        WriteChunk(png, "IHDR", header);

        if (pixelsPerMetre is { } ppm)
        {
            var phys = new byte[9];
            BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(0), (uint)ppm);
            BinaryPrimitives.WriteUInt32BigEndian(phys.AsSpan(4), (uint)ppm);
            phys[8] = 1;  // unit: metre
            WriteChunk(png, "pHYs", phys);
        }

        // Deliberately split across two IDAT chunks: PNG is free to do that, and a reader
        // that takes only the first one produces a truncated image that still opens.
        var data = compressed.ToArray();
        var half = data.Length / 2;
        WriteChunk(png, "IDAT", data[..half]);
        WriteChunk(png, "IDAT", data[half..]);
        WriteChunk(png, "IEND", []);

        return png.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(Encoding.ASCII.GetBytes(type));
        stream.Write(data);
        // The CRC is not checked by this writer, and a real one adds nothing to the test.
        stream.Write([0, 0, 0, 0]);
    }

    /// <summary>An interlaced PNG — legal, common, and not embeddable as-is.</summary>
    private static byte[] InterlacedPng()
    {
        var png = Png(4, 4, (_, _) => (1, 2, 3));
        // IHDR's interlace byte: signature(8) + length(4) + type(4) + 12 fields in.
        png[8 + 4 + 4 + 12] = 1;
        return png;
    }

    // ---- reading the PDF back -------------------------------------------------------

    /// <summary>Pulls one object's stream bytes out of a PDF, by object number.</summary>
    private static byte[] StreamOf(byte[] pdf, int objectNumber)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var objectAt = text.IndexOf($"\n{objectNumber} 0 obj\n", StringComparison.Ordinal);
        Assert.True(objectAt >= 0, $"object {objectNumber} not found");

        var streamAt = text.IndexOf("stream\n", objectAt, StringComparison.Ordinal) + "stream\n".Length;

        var lengthAt = text.IndexOf("/Length ", objectAt, StringComparison.Ordinal) + "/Length ".Length;
        var length = int.Parse(new string([.. text[lengthAt..].TakeWhile(char.IsDigit)]));

        return pdf[streamAt..(streamAt + length)];
    }

    /// <summary>
    /// Undoes what the PDF predictor would undo, so the recovered pixels can be compared
    /// against the ones that went in.
    /// </summary>
    private static byte[] Inflate(byte[] zlib)
    {
        using var input = new MemoryStream(zlib);
        using var decompressor = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        decompressor.CopyTo(output);
        return output.ToArray();
    }

    // ---- the tests ------------------------------------------------------------------

    [Fact]
    public void Carries_the_pixels_through_untouched()
    {
        // A gradient rather than a flat fill: a flat image survives almost any bug, and
        // this one is a court document's text as far as the writer is concerned.
        (byte, byte, byte) Pixel(int x, int y) => ((byte)(x * 7), (byte)(y * 11), (byte)(x + y));

        var page = Png(16, 9, Pixel);

        using var output = new MemoryStream();
        PngPdfWriter.Write([page], output);
        var pdf = output.ToArray();

        // Object 5 is the first page's image: 1 catalog, 2 pages, 3 page, 4 content, 5 image.
        var recovered = Inflate(StreamOf(pdf, 5));

        var expected = new List<byte>();
        for (var y = 0; y < 9; y++)
        {
            expected.Add(0);   // the filter byte the predictor consumes
            for (var x = 0; x < 16; x++)
            {
                var (r, g, b) = Pixel(x, y);
                expected.AddRange([r, g, b]);
            }
        }

        // Byte for byte. This is the claim the whole writer rests on: the page that comes
        // out of the PDF is the page נט המשפט sent, not a re-encoding of it.
        Assert.Equal(expected, recovered);
    }

    [Fact]
    public void Joins_every_IDAT_chunk_rather_than_taking_the_first()
    {
        // The fixture splits its pixel data across two chunks, as real PNGs do. Reading
        // only the first yields a stream that still inflates — into half a page.
        var page = Png(32, 20, (x, y) => ((byte)x, (byte)y, 0xFF));

        using var output = new MemoryStream();
        PngPdfWriter.Write([page], output);

        var recovered = Inflate(StreamOf(output.ToArray(), 5));

        Assert.Equal(20 * (1 + 32 * 3), recovered.Length);
    }

    [Fact]
    public void Sizes_the_page_from_the_images_own_resolution()
    {
        // 4528 pixels per metre is 115 dpi, which is what the portal's viewer declares.
        // 977 x 1265 at 115 dpi is US Letter, and that is the page a lawyer should get.
        var page = Png(977, 1265, (_, _) => (0xFF, 0xFF, 0xFF));

        using var output = new MemoryStream();
        PngPdfWriter.Write([page], output);
        var text = Encoding.Latin1.GetString(output.ToArray());

        // 8.49 x 11.00 inches — US Letter, to within a point.
        Assert.Contains("/MediaBox [0 0 611.63 791.92]", text);
    }

    [Fact]
    public void Falls_back_to_96_dpi_when_the_image_does_not_say()
    {
        var page = Png(96, 192, (_, _) => (0, 0, 0), pixelsPerMetre: null);

        using var output = new MemoryStream();
        PngPdfWriter.Write([page], output);

        Assert.Contains("/MediaBox [0 0 72 144]", Encoding.Latin1.GetString(output.ToArray()));
    }

    [Fact]
    public void Writes_one_page_per_image_in_order()
    {
        var pages = new[]
        {
            Png(10, 10, (_, _) => (1, 1, 1)),
            Png(20, 20, (_, _) => (2, 2, 2)),
            Png(30, 30, (_, _) => (3, 3, 3)),
        };

        using var output = new MemoryStream();
        PngPdfWriter.Write(pages, output);
        var text = Encoding.Latin1.GetString(output.ToArray());

        Assert.Contains("/Count 3", text);
        Assert.Contains("/Kids [3 0 R 6 0 R 9 0 R]", text);
        Assert.Equal(3, text.Split("/Subtype /Image").Length - 1);
    }

    [Fact]
    public void Every_cross_reference_offset_lands_on_its_object()
    {
        // The xref table is the one part a reader trusts absolutely: it seeks to these
        // byte offsets. An off-by-one here produces a file that some readers open and
        // others reject, which is the worst way to find out.
        var pages = new[]
        {
            Png(8, 8, (_, _) => (9, 9, 9)),
            Png(8, 8, (_, _) => (7, 7, 7)),
        };

        using var output = new MemoryStream();
        PngPdfWriter.Write(pages, output);
        var pdf = output.ToArray();
        var text = Encoding.Latin1.GetString(pdf);

        var startxref = int.Parse(
            text[(text.LastIndexOf("startxref\n", StringComparison.Ordinal) + "startxref\n".Length)..]
                .Split('\n')[0].Trim());

        Assert.Equal("xref", text.Substring(startxref, 4));

        var lines = text[startxref..].Split('\n');
        var count = int.Parse(lines[1].Split(' ')[1]);
        Assert.Equal(9, count);   // the free entry, 1 catalog, 1 pages, and 3 per page

        for (var number = 1; number < count; number++)
        {
            // lines[0] is "xref", lines[1] the subsection header, lines[2] the free entry,
            // so object N's entry is at N + 2.
            var offset = int.Parse(lines[number + 2].Split(' ')[0]);
            Assert.Equal($"{number} 0 obj", text.Substring(offset, $"{number} 0 obj".Length));
        }
    }

    [Fact]
    public void Starts_with_a_pdf_header_and_ends_with_the_marker()
    {
        using var output = new MemoryStream();
        PngPdfWriter.Write([Png(4, 4, (_, _) => (0, 0, 0))], output);
        var text = Encoding.Latin1.GetString(output.ToArray());

        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
    }

    [Fact]
    public void Refuses_an_image_it_would_have_to_render_wrong()
    {
        // Both of these would embed without complaint and open showing the wrong thing.
        // A refusal that names the reason is the only honest outcome.
        var interlaced = Assert.Throws<UnsupportedImageException>(
            () => PngPdfWriter.Write([InterlacedPng()], new MemoryStream()));
        Assert.Contains("interlaced", interlaced.Message);

        var notPng = Assert.Throws<UnsupportedImageException>(
            () => PngPdfWriter.Write([Encoding.ASCII.GetBytes("<html>not an image</html>")], new MemoryStream()));
        Assert.Contains("אינו תמונת PNG", notPng.Message);
    }

    [Fact]
    public void Names_the_page_that_could_not_be_embedded()
    {
        // A twenty-page document that fails on page eleven has to say eleven. "A page
        // failed" sends the reader through the whole document looking for it.
        var pages = new[]
        {
            Png(4, 4, (_, _) => (0, 0, 0)),
            Png(4, 4, (_, _) => (0, 0, 0)),
            InterlacedPng(),
        };

        var error = Assert.Throws<UnsupportedImageException>(
            () => PngPdfWriter.Write(pages, new MemoryStream()));

        Assert.StartsWith("עמוד 3:", error.Message);
    }

    [Fact]
    public void A_truncated_page_is_an_error_and_not_a_short_document()
    {
        // The portal's answers are truncated when they are too large, and a half-arrived
        // page that quietly becomes a blank one is exactly the silent failure this
        // application exists to avoid.
        var page = Png(64, 64, (x, y) => ((byte)x, (byte)y, 0));

        var error = Assert.Throws<UnsupportedImageException>(
            () => PngPdfWriter.Write([page[..(page.Length / 2)]], new MemoryStream()));

        Assert.Contains("קטועה", error.Message);
    }

    [Fact]
    public void An_empty_document_is_refused_rather_than_written_blank()
    {
        Assert.Throws<UnsupportedImageException>(() => PngPdfWriter.Write([], new MemoryStream()));
    }
}
