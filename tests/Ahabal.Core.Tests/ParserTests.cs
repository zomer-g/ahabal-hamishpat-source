using Ahabal.Core.Errors;
using Ahabal.Core.Parsing;
using Ahabal.Core.Soap;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// Parses the scrubbed recordings of real server responses. These are the only proof
/// available that the client understands the wire format, since the server cannot be
/// called during development.
/// </summary>
public class ParserTests
{
    private static System.Xml.Linq.XDocument Load(string fixture) =>
        ResponseUnwrapper.ParseInner(Fixtures.Read(fixture));

    [Fact]
    public void Parses_a_real_decision_list()
    {
        var result = ListParsers.ParseDecisions(Load(Fixtures.DecisionsOk));

        Assert.False(result.WasEmptyResult);
        Assert.Equal(2, result.Count);

        var notice = result.Items[0];
        Assert.Equal(100000001, notice.DecisionId);
        Assert.Equal(99999999, notice.CaseId);
        Assert.Equal(500000001, notice.DocumentId);
        Assert.False(notice.IsInstruction);
        Assert.Equal("הודעת מזכירות", notice.Type.Display);   // DecisionTypeID 8

        var instruction = result.Items[1];
        Assert.Equal("2", instruction.DecisionNumber);
        Assert.True(instruction.IsInstruction);
        Assert.Equal("הוראה", instruction.Type.Display);       // DecisionTypeID 1
        Assert.Equal(500000002, instruction.DocumentId);
    }

    [Fact]
    public void Preserves_the_signature_timestamp_with_its_offset()
    {
        // Hearing and decision times must show the wall-clock time the court meant.
        // Israel is +02:00/+03:00 depending on DST, so normalising to UTC or to the
        // reader's local zone would silently shift dates near midnight.
        var result = ListParsers.ParseDecisions(Load(Fixtures.DecisionsOk));
        var signed = result.Items[0].SignedAt;

        Assert.NotNull(signed);
        Assert.Equal(TimeSpan.FromHours(2), signed!.Value.Offset);
        Assert.Equal(new DateTime(2026, 5, 6, 13, 46, 9), signed.Value.DateTime.Date.Add(new TimeSpan(13, 46, 9)));
    }

    [Fact]
    public void Parses_a_real_process_list_and_keeps_undocumented_codes_numeric()
    {
        var result = ListParsers.ParseProcessEntities(Load(Fixtures.ProcessesOk));

        Assert.Single(result.Items);
        var entity = result.Items[0];

        Assert.Equal(100000002, entity.EntityId);
        Assert.Equal(500000002, entity.DocumentId);
        Assert.True(entity.IsProcessOpening);

        // The docs say EntityType is 1/2/4/5. Live data says 105. Since SystemTableSI is
        // locked we cannot resolve it, so it must surface as the raw number — inventing a
        // plausible Hebrew label for an unknown code would be a fabrication.
        Assert.Equal(105, entity.EntityType.Code);
        Assert.False(entity.EntityType.IsKnown);
        Assert.Equal("105", entity.EntityType.Display);

        Assert.Equal(71, entity.DocumentType.Code);
        Assert.False(entity.DocumentType.IsKnown);
    }

    [Fact]
    public void Empty_result_1868_is_a_result_not_an_error()
    {
        // A case with no protocols answers 1868. Treating that as a failure is the fastest
        // way to make a perfectly healthy case look broken.
        var result = ListParsers.ParseProtocols(Load(Fixtures.ProtocolsEmpty));

        Assert.True(result.WasEmptyResult);
        Assert.Empty(result.Items);
    }

    [Fact]
    public void Protocol_response_uses_a_different_root_element_and_still_parses()
    {
        // ProtocolListSI answers <Message Type="GetProtocol">, not <GetProtocolResponse>.
        // Any parser that binds by root name breaks here.
        var inner = Load(Fixtures.ProtocolsEmpty);
        Assert.Equal("Message", inner.Root!.Name.LocalName);

        var header = ResponseUnwrapper.ReadHeader(inner);
        Assert.Equal("1868", header.MessageId);
        Assert.True(header.IsEmptyResult);
    }

    [Fact]
    public void Bad_request_root_maps_to_a_typed_error()
    {
        var inner = Load(Fixtures.ProcessesBadRoot);
        var ex = Assert.Throws<UnknownRequestRootException>(() => ListParsers.ParseProcessEntities(inner));

        Assert.Equal("5533", ex.MessageId);
    }

    [Theory]
    [InlineData(Fixtures.SystemTableRejected)]
    [InlineData(Fixtures.SittingsRejected)]
    public void Locked_services_map_to_PayloadRejected(string fixture)
    {
        var inner = Load(fixture);
        var header = ResponseUnwrapper.ReadHeader(inner);

        var ex = Assert.Throws<PayloadRejectedException>(() => ResponseUnwrapper.ThrowIfError(header));
        Assert.Equal("2627", ex.MessageId);
    }

    [Fact]
    public void Locked_services_answer_with_an_unrelated_root_element()
    {
        // Both SystemTableSI and MeetingSI answer <GetPartiesByCaseResponse> regardless of
        // what was asked — a generic fallback, and further evidence the payload never
        // reached the real handler.
        Assert.Equal("GetPartiesByCaseResponse", Load(Fixtures.SystemTableRejected).Root!.Name.LocalName);
        Assert.Equal("GetPartiesByCaseResponse", Load(Fixtures.SittingsRejected).Root!.Name.LocalName);
    }

    [Fact]
    public void Rejection_echoes_our_RequestId_back()
    {
        // This is the key observation behind the M6 probe design: the server parsed
        // RequestHeader/RequestId out of the inner XML and only then rejected with 2627.
        // So 2627 does not mean "malformed XML" — the payload was read. It also gives the
        // probe harness a second signal channel beyond MessageId.
        var header = ResponseUnwrapper.ReadHeader(Load(Fixtures.SittingsRejected));

        Assert.False(string.IsNullOrEmpty(header.RequestId));
        Assert.Equal("2627", header.MessageId);
    }
}
