using System.Text;

using Ahabal.Core.Models;
using Ahabal.Core.Parsing;
using Ahabal.Core.Soap;
using Ahabal.Core.Storage;
using Ahabal.Core.Timeline;
using Ahabal.Core.Transport;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// A document's attachments (נספחים).
///
/// Every document used to be fetched with GetAttachments=false, so a motion arrived without
/// its exhibits and nothing said so: the case looked complete. What is pinned here is less
/// that attachments arrive than that their absence is never mistaken for "none" — a Bridge
/// failure, a response that cannot be paired, and a document never asked about each say so.
/// </summary>
public class AttachmentTests
{
    private const string WithAttachments = "GetDocument.attachments.xml";
    private const string Bridge = "GetDocument.bridge_2681.xml";

    private static NetHamishpatClient Client(string fixture) =>
        new(new FixtureSoapTransport(Fixtures.Directory).Use(Operations.GetDocument.Name, fixture),
            new ClientOptions("012345678"));

    [Fact]
    public async Task Separates_the_document_from_its_attachments()
    {
        var outputs = new List<MemoryStream>();

        var parts = await Client(WithAttachments).DownloadDocumentPartsAsync(500000001, _ =>
        {
            var stream = new MemoryStream();
            outputs.Add(stream);
            return stream;
        });

        Assert.Equal(3, parts.Count);
        Assert.False(parts[0].IsAttachment);
        Assert.True(parts[1].IsAttachment);
        Assert.True(parts[2].IsAttachment);

        Assert.Equal("נספח א - חוזה", parts[1].Metadata.Description);
        Assert.Equal(500000002, parts[1].Metadata.DocumentId);
        Assert.Equal(1, parts[1].Ordinal);
        Assert.Equal("docx", parts[2].Metadata.Extension);

        Assert.Equal("%PDF-1.4 main document", Encoding.ASCII.GetString(outputs[0].ToArray()));
        Assert.Equal("%PDF-1.4 attachment one", Encoding.ASCII.GetString(outputs[1].ToArray()));
        Assert.Equal("PK attachment two", Encoding.ASCII.GetString(outputs[2].ToArray()));
    }

    [Fact]
    public async Task The_plain_download_still_returns_only_the_document()
    {
        using var output = new MemoryStream();
        var meta = await Client(WithAttachments).DownloadDocumentAsync(500000001, output);

        Assert.Equal("%PDF-1.4 main document", Encoding.ASCII.GetString(output.ToArray()));
        Assert.Equal(500000001, meta.DocumentId);
        Assert.Equal("בקשה למתן צו", meta.Description);
        Assert.False(meta.IsAttachment);
    }

    [Fact]
    public async Task A_part_the_caller_skips_is_read_past_and_not_written()
    {
        var written = new List<int>();

        var parts = await Client(WithAttachments).DownloadDocumentPartsAsync(500000001, index =>
        {
            if (index == 0) return null;
            written.Add(index);
            return new MemoryStream();
        });

        Assert.Equal(3, parts.Count);
        Assert.Equal([1, 2], written);
        Assert.Equal(0, parts[0].Metadata.SizeBytes);
    }

    [Fact]
    public async Task Without_a_list_that_lines_up_the_first_file_is_the_document()
    {
        // One listed document, two files. Pairing by order would be a guess, so nothing is
        // paired: the first is the document and the rest are attachments without titles.
        var inner =
            "<GetDocumentResponse><ResponseHeader><RequestId>1</RequestId><MessageId /><MessageDesc /></ResponseHeader>" +
            "<ResponseData><Documents><Document><DocumentID>7</DocumentID><DocumentDesc>מסמך</DocumentDesc>" +
            "</Document></Documents></ResponseData><DocumentEnvelopes>" +
            Envelope("pdf", "AAAA") + Envelope("pdf", "BBBB") +
            "</DocumentEnvelopes></GetDocumentResponse>";

        await using var soap = Soap(inner);
        var parts = await DocumentStreamReader.ExtractPartsAsync(soap, _ => new MemoryStream());

        Assert.Equal(2, parts.Count);
        Assert.False(parts[0].IsAttachment);
        Assert.Equal("מסמך", parts[0].Metadata.Description);
        Assert.True(parts[1].IsAttachment);
        Assert.Null(parts[1].Metadata.Description);
    }

    [Fact]
    public async Task Files_none_of_which_is_flagged_do_not_all_pass_for_the_document()
    {
        var inner =
            "<GetDocumentResponse><ResponseHeader><RequestId>1</RequestId><MessageId /><MessageDesc /></ResponseHeader>" +
            "<ResponseData><Documents>" +
            "<Document><DocumentID>7</DocumentID><isAttachment>False</isAttachment></Document>" +
            "<Document><DocumentID>8</DocumentID><isAttachment>False</isAttachment></Document>" +
            "</Documents></ResponseData><DocumentEnvelopes>" +
            Envelope("pdf", "AAAA") + Envelope("pdf", "BBBB") +
            "</DocumentEnvelopes></GetDocumentResponse>";

        await using var soap = Soap(inner);
        var parts = await DocumentStreamReader.ExtractPartsAsync(soap, _ => new MemoryStream());

        Assert.False(parts[0].IsAttachment);
        Assert.True(parts[1].IsAttachment);
        Assert.Equal(8, parts[1].Metadata.DocumentId);
    }

    [Fact]
    public async Task Files_each_attachment_beside_its_document()
    {
        var directory = NewDirectory();
        var document = new ArchivedDocument { DocumentId = 500000001, FileName = "500000001 - בקשה.pdf", Source = "הליך" };

        await CaseArchive.FetchAttachmentsAsync(Client(WithAttachments), document, directory, "1-01-26", default);

        Assert.NotNull(document.AttachmentsCheckedAt);
        Assert.Null(document.AttachmentsError);
        Assert.Equal(2, document.Attachments.Count);

        var first = document.Attachments[0];
        Assert.Equal(1, first.Number);
        Assert.Equal(500000002, first.DocumentId);
        Assert.Equal("500000001 - נספח 1 - נספח א - חוזה.pdf", first.FileName);
        Assert.Equal("%PDF-1.4 attachment one", File.ReadAllText(Path.Combine(directory, first.FileName)));
        Assert.NotNull(first.Sha256);

        Assert.EndsWith(".docx", document.Attachments[1].FileName);

        // The document itself was not rewritten, and nothing half-written is left behind.
        Assert.DoesNotContain(Directory.EnumerateFiles(directory), f => f.EndsWith(".partial"));
        Assert.Equal(2, Directory.EnumerateFiles(directory).Count());
    }

    [Fact]
    public async Task A_bridge_failure_is_not_recorded_as_no_attachments()
    {
        var directory = NewDirectory();
        var document = new ArchivedDocument { DocumentId = 500000001, FileName = "500000001.pdf" };

        await CaseArchive.FetchAttachmentsAsync(Client(Bridge), document, directory, "1-01-26", default);

        Assert.Null(document.AttachmentsCheckedAt);
        Assert.NotNull(document.AttachmentsError);
        Assert.Empty(document.Attachments);

        // So the next sync asks again.
        Assert.True(CaseArchive.NeedsAttachments(document));
        Assert.Empty(Directory.EnumerateFiles(directory));
    }

    [Fact]
    public void A_document_that_did_not_download_is_not_asked_for_attachments()
    {
        Assert.False(CaseArchive.NeedsAttachments(
            new ArchivedDocument { DocumentId = 1, FileName = "", LastError = "נכשל" }));

        Assert.False(CaseArchive.NeedsAttachments(
            new ArchivedDocument { DocumentId = 1, FileName = "1.pdf", AttachmentsCheckedAt = DateTimeOffset.Now }));
    }

    [Fact]
    public void The_timeline_carries_attachments_and_whether_they_were_asked_for()
    {
        var manifest = new ArchiveManifest
        {
            CaseStorageKey = "80001-05-2026",
            CaseDisplay = "80001-05-26",
            Documents =
            [
                new ArchivedDocument
                {
                    DocumentId = 10, FileName = "10.pdf", AttachmentsCheckedAt = DateTimeOffset.Now,
                    Attachments = [new ArchivedAttachment { Number = 1, FileName = "10 - נספח 1.pdf", Title = "חוזה" }],
                },
                new ArchivedDocument { DocumentId = 20, FileName = "20.pdf", AttachmentsError = "2681" },
            ],
        };

        var snapshot = new CaseSnapshot
        {
            CaseDisplay = "80001-05-26",
            SyncedAt = DateTimeOffset.Now,
            Decisions =
            [
                new Decision { DecisionId = 1, Name = "עם נספח", DocumentId = 10 },
                new Decision { DecisionId = 2, Name = "נכשל", DocumentId = 20 },
            ],
        };

        var result = CaseTimeline.Build("80001-05-26", snapshot, null, manifest);

        var with = result.Items.Single(i => i.Title == "עם נספח").Document!;
        Assert.True(with.AttachmentsChecked);
        Assert.Equal("חוזה", Assert.Single(with.Attachments).Title);

        var failed = result.Items.Single(i => i.Title == "נכשל").Document!;
        Assert.False(failed.AttachmentsChecked);
        Assert.Empty(failed.Attachments);
        Assert.Equal("2681", failed.AttachmentsProblem);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("")]
    public void The_folder_button_never_opens_anything_outside_the_case(string key)
    {
        Directory.CreateDirectory(CaseArchive.RootDirectory);

        Assert.Null(CaseArchive.OpenableFolderFor(key));
    }

    [Fact]
    public void The_folder_button_opens_the_documents_folder_when_it_holds_files()
    {
        const string key = "11111-01-2026";
        var documents = CaseArchive.DocumentsDirectoryFor(key);

        Assert.Null(CaseArchive.OpenableFolderFor(key));

        Directory.CreateDirectory(documents);
        Assert.Equal(Path.GetFullPath(CaseArchive.DirectoryFor(key)), CaseArchive.OpenableFolderFor(key));

        File.WriteAllText(Path.Combine(documents, "1.pdf"), "%PDF-");
        Assert.Equal(Path.GetFullPath(documents), CaseArchive.OpenableFolderFor(key));
    }

    private static string NewDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ahabal-attachments", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Envelope(string extension, string base64) =>
        "<DocumentEnvelope><SignaturePackage><Signature><Object>" +
        $"<DocumentExtension>{extension}</DocumentExtension><DocumentContent>{base64}</DocumentContent>" +
        "</Object></Signature></SignaturePackage></DocumentEnvelope>";

    private static MemoryStream Soap(string inner) => new(Encoding.UTF8.GetBytes(
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
        "<soap:Envelope xmlns:soap=\"http://schemas.xmlsoap.org/soap/envelope/\"><soap:Body>" +
        "<GetDocumentResponse xmlns=\"http://tempuri.org/\"><GetDocumentResult>" +
        System.Net.WebUtility.HtmlEncode(inner) +
        "</GetDocumentResult></GetDocumentResponse></soap:Body></soap:Envelope>"));
}
