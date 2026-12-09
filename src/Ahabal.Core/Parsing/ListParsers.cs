using System.Xml.Linq;

using Ahabal.Core.Codes;
using Ahabal.Core.Models;
using Ahabal.Core.Soap;

namespace Ahabal.Core.Parsing;

/// <summary>Turns the inner response documents into typed models.</summary>
public static class ListParsers
{
    public static ListResult<Decision> ParseDecisions(XDocument inner, CodeTables? codes = null)
    {
        var header = ResponseUnwrapper.ReadHeader(inner);
        ResponseUnwrapper.ThrowIfError(header);
        if (header.IsEmptyResult) return ListResult<Decision>.Empty;

        codes ??= CodeTables.Bundled;

        var items = inner.Descendants("Decision").Select(node =>
        {
            var caseNode = node.Child("CaseIdentification");
            return new Decision
            {
                DecisionId = node.Long("DecisionID") ?? 0,
                CaseId = caseNode.Long("CaseID"),
                DecisionNumber = node.Text("DecisionNumber"),
                Name = node.Text("DecisionName") ?? "(ללא כותרת)",
                SignedAt = node.Date("DecisionSignatureDate"),
                SignedBy = node.Text("DecisionSignatureUserName"),
                Type = codes.Lookup(CodeTable.DecisionType, node.Int("DecisionTypeID")),
                Privilege = codes.Lookup(CodeTable.Privilege, node.Int("PrivillageID")),
                IsInstruction = node.Bool("IsInstruction"),
                IsInProtocol = node.Bool("IsDecisionInProtocol"),
                IsCancelled = node.Bool("IsCanceledDecision"),
                DocumentId = node.Long("DocumentID"),
            };
        }).ToList();

        return new ListResult<Decision>(items, false);
    }

    public static ListResult<ProcessEntity> ParseProcessEntities(XDocument inner, CodeTables? codes = null)
    {
        var header = ResponseUnwrapper.ReadHeader(inner);
        ResponseUnwrapper.ThrowIfError(header);
        if (header.IsEmptyResult) return ListResult<ProcessEntity>.Empty;

        codes ??= CodeTables.Bundled;

        var items = inner.Descendants("EntityData").Select(node =>
        {
            var caseNode = node.Child("CaseIdentification");
            return new ProcessEntity
            {
                EntityId = node.Long("EntityID") ?? 0,
                CaseId = caseNode.Long("CaseID"),
                ProcessGroupId = node.Int("ProcessGroupID"),
                ProcessNumber = node.Int("ProcessNumber"),
                EntityType = codes.Lookup(CodeTable.EntityType, node.Int("EntityType")),
                DisplayName = node.Text("EntityDisplayName") ?? "(ללא שם)",
                Date = node.Date("EntityDate"),
                IsProcessOpening = node.Bool("IsProcessOpeningEntity"),
                DocumentType = codes.Lookup(CodeTable.DocumentType, node.Int("DocumentTypeID")),
                DocumentId = node.Long("DocumentID"),
            };
        }).ToList();

        return new ListResult<ProcessEntity>(items, false);
    }

    public static ListResult<Protocol> ParseProtocols(XDocument inner, CodeTables? codes = null)
    {
        var header = ResponseUnwrapper.ReadHeader(inner);
        ResponseUnwrapper.ThrowIfError(header);
        if (header.IsEmptyResult) return ListResult<Protocol>.Empty;

        codes ??= CodeTables.Bundled;

        // ProtocolListSI answers inside <Message Type="GetProtocol"> and names its items
        // <decision> in lower case, unlike DecisionSI's <Decision>. Match case-insensitively
        // rather than assuming either spelling is the stable one.
        var items = inner.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "decision", StringComparison.OrdinalIgnoreCase))
            .Select(node => new Protocol
            {
                DecisionId = node.Long("DecisionId") ?? node.Long("DecisionID") ?? 0,
                CaseId = node.Child("CaseIdentification").Long("CaseID"),
                SittingType = codes.Lookup(CodeTable.SittingType, node.Int("SittingTypeID")),
                SignedAt = node.Date("DecisionSignatureDate"),
                SignedBy = node.Text("DecisionSignatureUserName"),
                Privilege = codes.Lookup(CodeTable.Privilege, node.Int("PrivillageID")),
                DocumentId = node.Long("DocumentID"),
            })
            .ToList();

        return new ListResult<Protocol>(items, false);
    }
}
