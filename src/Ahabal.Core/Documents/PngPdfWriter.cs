using System.Buffers.Binary;
using System.Text;

namespace Ahabal.Core.Documents;

/// <summary>Raised when a page image is not one this writer can carry into a PDF.</summary>
public sealed class UnsupportedImageException(string message) : Exception(message);

/// <summary>
/// Builds a PDF out of the page images נט המשפט's viewer returns.
///
/// The portal does not serve documents as files. It renders them to page images and hands
/// them over as base64 PNGs, a few at a time — so a plea or a motion arrives as pictures of
/// a document rather than as the document. Making those pictures into something a lawyer
/// can keep, print and open in five years means assembling them into a PDF.
///
/// **The images are copied in, not re-encoded.** PNG stores zlib-compressed scanlines with
/// a per-row filter byte, and PDF's /FlateDecode with /Predictor 15 is that exact scheme —
/// it was taken from PNG. So the concatenated IDAT bytes become the image stream verbatim:
/// no decode, no re-compress, no quality loss, and no imaging library. Re-encoding to JPEG
/// would have been fewer lines and would have softened the text of a court document, which
/// is the one thing that must survive.
///
/// This is why the writer is strict about what it accepts. The trick only holds for
/// non-interlaced images without an alpha channel; anything else is refused by name rather
/// than written out wrong. Every page image observed from this portal — measured across
/// three documents in a live recording — is 8-bit, non-interlaced, colour type 2.
/// </summary>
public static class PngPdfWriter
{
    /// <summary>Assumed resolution when a PNG does not declare one.</summary>
    private const double DefaultDpi = 96;

    /// <summary>
    /// Writes the pages, in order, as a one-image-per-page PDF.
    /// </summary>
    /// <exception cref="UnsupportedImageException">A page is not an embeddable PNG.</exception>
    public static void Write(IReadOnlyList<byte[]> pages, Stream output)
    {
        if (pages.Count == 0)
            throw new UnsupportedImageException("אין עמודים להרכיב למסמך.");

        var images = new List<PngImage>(pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            try
            {
                images.Add(PngImage.Parse(pages[i]));
            }
            catch (UnsupportedImageException ex)
            {
                throw new UnsupportedImageException($"עמוד {i + 1}: {ex.Message}");
            }
        }

        var pdf = new PdfBuilder(output);
        pdf.Write(images);
    }

    /// <summary>Convenience wrapper: the same, to a file.</summary>
    public static void WriteToFile(IReadOnlyList<byte[]> pages, string path)
    {
        using var file = File.Create(path);
        Write(pages, file);
    }

    /// <summary>
    /// The parts of a PNG this writer needs, with its pixel data left compressed.
    /// </summary>
    private sealed class PngImage
    {
        public required int Width { get; init; }
        public required int Height { get; init; }
        public required int BitDepth { get; init; }
        public required int ColourType { get; init; }

        /// <summary>The IDAT chunks joined, exactly as they appeared. This is the PDF stream.</summary>
        public required byte[] Data { get; init; }

        /// <summary>The palette, for colour type 3.</summary>
        public byte[]? Palette { get; init; }

        /// <summary>Pixels per metre, from pHYs. Null when the file does not say.</summary>
        public double? PixelsPerMetre { get; init; }

        /// <summary>Colour samples per pixel, which the PDF predictor needs.</summary>
        public int Colours => ColourType switch
        {
            0 => 1,   // greyscale
            2 => 3,   // truecolour
            3 => 1,   // palette index
            _ => throw new UnsupportedImageException($"סוג צבע {ColourType} אינו נתמך."),
        };

        /// <summary>Page size in PDF points, from the image's own declared resolution.</summary>
        public (double Width, double Height) PageSizePoints()
        {
            // pHYs is in pixels per metre; a PDF point is 1/72 inch.
            var dpi = PixelsPerMetre is { } ppm && ppm > 0 ? ppm * 0.0254 : DefaultDpi;

            // A wildly wrong resolution would produce a page measured in millimetres or in
            // metres. Clamped to a range real scans fall in, so a bad pHYs degrades to a
            // sensible page rather than an unusable one.
            if (dpi is < 30 or > 1200) dpi = DefaultDpi;

            return (Width / dpi * 72.0, Height / dpi * 72.0);
        }

        public static PngImage Parse(byte[] bytes)
        {
            ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

            if (bytes.Length < 8 || !bytes.AsSpan(0, 8).SequenceEqual(signature))
                throw new UnsupportedImageException("הקובץ שהתקבל אינו תמונת PNG.");

            int width = 0, height = 0, bitDepth = 0, colourType = 0, interlace = 0;
            byte[]? palette = null;
            double? pixelsPerMetre = null;
            var idat = new MemoryStream();
            var sawHeader = false;

            var offset = 8;
            while (offset + 8 <= bytes.Length)
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
                var type = Encoding.ASCII.GetString(bytes, offset + 4, 4);
                var dataStart = offset + 8;

                // A truncated response must not be read as a short document. The length
                // field is trusted only as far as the bytes actually present.
                if (length < 0 || dataStart + length > bytes.Length)
                    throw new UnsupportedImageException("תמונת העמוד הגיעה קטועה.");

                switch (type)
                {
                    case "IHDR":
                        width = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(dataStart, 4));
                        height = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(dataStart + 4, 4));
                        bitDepth = bytes[dataStart + 8];
                        colourType = bytes[dataStart + 9];
                        interlace = bytes[dataStart + 12];
                        sawHeader = true;
                        break;

                    case "PLTE":
                        palette = bytes.AsSpan(dataStart, length).ToArray();
                        break;

                    case "pHYs":
                        // Only the metre unit is meaningful; unit 0 means "aspect ratio only".
                        if (length >= 9 && bytes[dataStart + 8] == 1)
                            pixelsPerMetre = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(dataStart, 4));
                        break;

                    case "IDAT":
                        // Appended, not replaced: PNG splits the pixel data across as many
                        // IDAT chunks as it likes, and the zlib stream only makes sense
                        // when they are joined back together in order.
                        idat.Write(bytes, dataStart, length);
                        break;
                }

                if (type == "IEND") break;
                offset = dataStart + length + 4;   // + CRC
            }

            if (!sawHeader) throw new UnsupportedImageException("לתמונת העמוד אין כותרת PNG תקינה.");
            if (idat.Length == 0) throw new UnsupportedImageException("תמונת העמוד אינה מכילה נתוני פיקסלים.");

            // These two would each produce a PDF that opens and shows the wrong thing,
            // which is worse than one that refuses to be written.
            if (interlace != 0)
            {
                throw new UnsupportedImageException(
                    "תמונת העמוד שמורה כ-interlaced, ולא ניתן להטמיע אותה ישירות.");
            }

            if (colourType is 4 or 6)
            {
                throw new UnsupportedImageException(
                    $"תמונת העמוד כוללת ערוץ שקיפות (סוג צבע {colourType}), שאינו נתמך בהטמעה ישירה.");
            }

            if (colourType is not (0 or 2 or 3))
                throw new UnsupportedImageException($"סוג צבע {colourType} אינו מוכר.");

            if (colourType == 3 && palette is null)
                throw new UnsupportedImageException("תמונת העמוד מוגדרת עם פלטה, אך הפלטה חסרה.");

            if (bitDepth is not (1 or 2 or 4 or 8 or 16))
                throw new UnsupportedImageException($"עומק סיביות {bitDepth} אינו תקין.");

            // A palette index cannot be 16-bit, and DeviceRGB/Gray at 16 bits is legal in
            // PDF 1.5 and up — but the portal has only ever sent 8.
            if (colourType == 3 && bitDepth == 16)
                throw new UnsupportedImageException("פלטה בעומק 16 סיביות אינה תקינה.");

            return new PngImage
            {
                Width = width,
                Height = height,
                BitDepth = bitDepth,
                ColourType = colourType,
                Data = idat.ToArray(),
                Palette = palette,
                PixelsPerMetre = pixelsPerMetre,
            };
        }
    }

    /// <summary>
    /// Writes the PDF file structure.
    /// </summary>
    /// <remarks>
    /// Hand-written rather than taken from a library, because the whole job is "wrap these
    /// bytes in a container" and a PDF that does only that is a few hundred lines with no
    /// dependency to keep current for the life of a desktop application that must also run
    /// offline.
    ///
    /// The one part that has to be exact is the cross-reference table: it holds the byte
    /// offset of every object, so anything that writes bytes without counting them produces
    /// a file that some readers open and others reject.
    /// </remarks>
    private sealed class PdfBuilder(Stream output)
    {
        private readonly List<long> _offsets = [];
        private long _position;

        public void Write(IReadOnlyList<PngImage> images)
        {
            // Objects are laid out as: 1 catalog, 2 pages, then three per page.
            const int firstPageObject = 3;

            WriteAscii("%PDF-1.4\n");
            // A comment of high bytes, which is how a reader is told the file is binary.
            WriteRaw([0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A]);

            BeginObject(1);
            WriteAscii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

            var kids = string.Join(
                " ",
                Enumerable.Range(0, images.Count).Select(i => $"{firstPageObject + i * 3} 0 R"));

            BeginObject(2);
            WriteAscii($"<< /Type /Pages /Kids [{kids}] /Count {images.Count} >>\nendobj\n");

            for (var i = 0; i < images.Count; i++)
            {
                var image = images[i];
                var pageObject = firstPageObject + i * 3;
                var contentObject = pageObject + 1;
                var imageObject = pageObject + 2;

                var (pageWidth, pageHeight) = image.PageSizePoints();

                BeginObject(pageObject);
                WriteAscii(
                    $"<< /Type /Page /Parent 2 0 R " +
                    $"/MediaBox [0 0 {Number(pageWidth)} {Number(pageHeight)}] " +
                    $"/Resources << /XObject << /Im0 {imageObject} 0 R >> /ProcSet [/PDF /ImageC] >> " +
                    $"/Contents {contentObject} 0 R >>\nendobj\n");

                // The image fills the page exactly; the transform is its size in points.
                var content = $"q\n{Number(pageWidth)} 0 0 {Number(pageHeight)} 0 0 cm\n/Im0 Do\nQ\n";
                var contentBytes = Encoding.ASCII.GetBytes(content);

                BeginObject(contentObject);
                WriteAscii($"<< /Length {contentBytes.Length} >>\nstream\n");
                WriteRaw(contentBytes);
                WriteAscii("endstream\nendobj\n");

                BeginObject(imageObject);
                WriteAscii(
                    "<< /Type /XObject /Subtype /Image " +
                    $"/Width {image.Width} /Height {image.Height} " +
                    $"/ColorSpace {ColourSpace(image)} " +
                    $"/BitsPerComponent {image.BitDepth} " +
                    "/Filter /FlateDecode " +
                    // Predictor 15 is PNG's own filtering. This is the line that lets the
                    // IDAT bytes be copied straight through.
                    $"/DecodeParms << /Predictor 15 /Colors {image.Colours} " +
                    $"/BitsPerComponent {image.BitDepth} /Columns {image.Width} >> " +
                    $"/Length {image.Data.Length} >>\nstream\n");
                WriteRaw(image.Data);
                WriteAscii("\nendstream\nendobj\n");
            }

            var xrefPosition = _position;
            var count = _offsets.Count + 1;

            WriteAscii($"xref\n0 {count}\n");
            // Entries are exactly twenty bytes each; readers seek by multiplying.
            WriteAscii("0000000000 65535 f \n");
            foreach (var offset in _offsets) WriteAscii($"{offset:D10} 00000 n \n");

            WriteAscii(
                $"trailer\n<< /Size {count} /Root 1 0 R >>\nstartxref\n{xrefPosition}\n%%EOF\n");

            output.Flush();
        }

        private static string ColourSpace(PngImage image)
        {
            if (image.ColourType == 3)
            {
                var palette = image.Palette!;
                var hex = Convert.ToHexString(palette);
                // /Indexed base hival lookup — hival is the last valid index, not the count.
                return $"[/Indexed /DeviceRGB {palette.Length / 3 - 1} <{hex}>]";
            }

            return image.ColourType == 0 ? "/DeviceGray" : "/DeviceRGB";
        }

        /// <summary>A number PDF will accept: fixed point, invariant culture, no exponent.</summary>
        private static string Number(double value) =>
            value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        private void BeginObject(int number)
        {
            // Offsets are recorded in object order, and objects are written in order, so the
            // list index is the object number minus one.
            if (_offsets.Count != number - 1)
                throw new InvalidOperationException($"אובייקט {number} נכתב מחוץ לסדר.");

            _offsets.Add(_position);
            WriteAscii($"{number} 0 obj\n");
        }

        private void WriteAscii(string text) => WriteRaw(Encoding.ASCII.GetBytes(text));

        private void WriteRaw(byte[] bytes)
        {
            output.Write(bytes, 0, bytes.Length);
            _position += bytes.Length;
        }
    }
}
