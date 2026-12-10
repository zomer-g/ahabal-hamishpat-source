using System.Text.Json;

using Ahabal.Core.Portal;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The page-method envelope, and the viewer's image encoding.
///
/// Every payload here is copied from a recording of the live portal, so these fail if נט
/// המשפט stops answering the way it actually answered — not if it stops matching something
/// I imagined.
/// </summary>
public class PortalPageMethodTests
{
    private sealed class Answering(string body) : RecordingBrowser
    {
        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(JsonSerializer.Serialize(new
            {
                status = 200,
                contentType = "application/json",
                body,
                length = body.Length,
            }));
    }

    [Fact]
    public async Task Unwraps_a_grid_answer_that_is_json_inside_a_json_string()
    {
        // How every Init*Grid method answers: "d" is a string that holds the array.
        var browser = new Answering(
            """{"d":"[{\"MeetingDate\":\"14/09/2026\",\"StartTime\":\"13:00\"}]"}""");

        var result = await new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.AllSittings);

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.Equal("14/09/2026", result[0].GetProperty("MeetingDate").GetString());
    }

    [Fact]
    public async Task Leaves_a_number_alone()
    {
        // GetNumberOfImages answers {"d":8} — not doubly encoded. Unwrapping unconditionally
        // would throw here, and unwrapping never would hand the caller a quoted array.
        var browser = new Answering("""{"d":8}""");

        var result = await new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.NumberOfImages);

        Assert.Equal(8, result.GetInt32());
    }

    [Fact]
    public async Task Leaves_a_plain_string_alone()
    {
        // GetNGCSPath answers a path, which is a string that is not JSON.
        var browser = new Answering("""{"d":"/Ngcs.Web.Secured"}""");

        var result = await new PortalPageMethods(browser)
            .CallAsync("Viewer/NGCSViewerPage.aspx/GetNGCSPath");

        Assert.Equal("/Ngcs.Web.Secured", result.GetString());
    }

    [Fact]
    public async Task Keeps_an_object_answer_as_an_object()
    {
        var browser = new Answering("""{"d":{"jsonDrafts":"[]","jsonRequests":"[]"}}""");

        var result = await new PortalPageMethods(browser).CallAsync("LawyerHomePage.aspx/X");

        Assert.Equal(JsonValueKind.Object, result.ValueKind);
    }

    [Fact]
    public async Task Asks_for_the_whole_answer_and_not_a_sample_of_it()
    {
        // The probe's limit is 4000 characters, which is right for "does this endpoint
        // exist" and wrong for a batch of page images: a live fetch came back cut off
        // mid-base64 and failed to parse at exactly character 4000.
        var browser = new CapturingBrowser();

        await new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.Images);

        var slice = browser.LastScript!
            [browser.LastScript!.IndexOf("text.slice(0, ", StringComparison.Ordinal)..];

        var limit = int.Parse(new string([.. slice["text.slice(0, ".Length..].TakeWhile(char.IsDigit)]));

        Assert.True(limit > 1_000_000, $"page methods asked for only {limit} characters");
    }

    private sealed class CapturingBrowser : RecordingBrowser
    {
        public string? LastScript { get; private set; }

        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            LastScript = script;
            return Task.FromResult(
                """{"status":200,"contentType":"application/json","body":"{\"d\":[]}","length":8,"truncated":false}""");
        }
    }

    [Fact]
    public async Task A_truncated_answer_says_so_rather_than_failing_as_bad_json()
    {
        // The distinction matters to whoever reads the message: one is a portal that sent
        // something malformed, the other is a document that arrived and was cut on the way
        // in. Only the second is ours to fix.
        var browser = new TruncatingBrowser();

        var error = await Assert.ThrowsAsync<PortalUnavailableException>(
            () => new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.Images));

        Assert.Contains("גדולה מדי", error.Message);
        Assert.Contains("900,000", error.Message);
    }

    private sealed class TruncatingBrowser : RecordingBrowser
    {
        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(
                """{"status":200,"contentType":"application/json","body":"{\"d\":[\"<img src=","length":900000,"truncated":true}""");
    }

    [Fact]
    public async Task A_non_200_is_a_failure_and_not_an_empty_result()
    {
        var browser = new RefusingBrowser();

        await Assert.ThrowsAsync<PortalUnavailableException>(
            () => new PortalPageMethods(browser).CallAsync(PortalPageMethods.Methods.SubmissionTasks));
    }

    private sealed class RefusingBrowser : RecordingBrowser
    {
        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult("""{"status":403,"contentType":"text/html","body":"Request Rejected","length":16}""");
    }

    [Fact]
    public void Decodes_the_viewer_image_despite_its_malformed_media_type()
    {
        // The portal writes "image/.png", with a stray dot. Matching on the media type
        // exactly finds nothing; the base64 marker is what to anchor on.
        const string png = "iVBORw0KGgo=";
        var html = $"<img class='picCenter' style='width: inherit;' src='data:image/.png;base64,{png}'>";

        var bytes = PortalPageMethods.DecodeImage(html);

        Assert.NotNull(bytes);
        Assert.Equal(Convert.FromBase64String(png), bytes);
    }

    [Fact]
    public void An_image_tag_with_no_data_returns_nothing_rather_than_an_empty_page()
    {
        Assert.Null(PortalPageMethods.DecodeImage("<img src='/images/spacer.gif'>"));
        Assert.Null(PortalPageMethods.DecodeImage(""));
        Assert.Null(PortalPageMethods.DecodeImage(null));
    }

    [Fact]
    public async Task Fetches_a_document_in_the_batches_the_viewer_itself_uses()
    {
        var browser = new PagedDocumentBrowser(pages: 6);

        var fetched = await new PortalPageMethods(browser)
            .FetchDocumentPagesAsync("31b2bf2ce5ad4f11b845913458eff1d3");

        Assert.Equal(6, fetched.Count);

        // Six pages in fours: 0-3 then 4-5. The last batch must be clamped, not asked for
        // indexes the document does not have.
        Assert.Equal([(0, 3), (4, 5)], browser.RequestedRanges);
    }

    /// <summary>Answers the two viewer methods the way the live portal does.</summary>
    private sealed class PagedDocumentBrowser(int pages) : RecordingBrowser
    {
        public List<(int From, int To)> RequestedRanges { get; } = [];

        public override Task<string> EvaluateAsyncScript(
            string script, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            string body;

            if (script.Contains("GetNumberOfImages", StringComparison.Ordinal))
            {
                body = $"{{\"d\":{pages}}}";
            }
            else
            {
                var from = Number(script, "fromIndex");
                var to = Number(script, "toIndex");
                RequestedRanges.Add((from, to));

                var images = Enumerable.Range(from, to - from + 1)
                    .Select(_ => "<img src='data:image/.png;base64,iVBORw0KGgo='>");

                body = JsonSerializer.Serialize(new { d = images });
            }

            return Task.FromResult(JsonSerializer.Serialize(new
            {
                status = 200,
                contentType = "application/json",
                body,
                length = body.Length,
            }));
        }

        /// <summary>
        /// Reads an argument out of the generated script.
        ///
        /// Matched on the bare name rather than on a quoted key: the body is embedded as a
        /// JSON string literal, and .NET's default encoder writes its quotes as ",
        /// so nothing that expects \" or " around the name will find it.
        /// </summary>
        private static int Number(string script, string name)
        {
            var at = script.IndexOf(name, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{name} was not passed to the page method");

            // From after the colon, not from after the name. The encoder writes the closing
            // quote as ", whose own digits would otherwise be read as the value.
            var colon = script.IndexOf(':', at);
            var digits = new string([.. script[(colon + 1)..].TakeWhile(char.IsDigit)]);
            return int.Parse(digits);
        }
    }
}
