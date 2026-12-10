namespace Ahabal.Core.Soap;

/// <summary>Whether an operation can be called at all today.</summary>
public enum OperationStatus
{
    /// <summary>Proven working against the live server.</summary>
    Available,

    /// <summary>
    /// Rejects every unsigned payload with 2627. Requires either an XMLDSig-signed
    /// message or a software-house registration we do not have. See docs/SIGNING-LOG.md.
    /// </summary>
    RequiresSignedPayload,
}

/// <param name="Service">The .asmx endpoint name.</param>
/// <param name="Operation">The SOAP operation, which is also the SOAPAction suffix.</param>
/// <param name="ParamName">
/// The name of the single string parameter. This is NOT uniform across services — the
/// biggest single trap in this API. Three different names are in use.
/// </param>
/// <param name="RequestRoot">
/// The inner document's root element. Must be the full Get&lt;Operation&gt;Request form:
/// GetProcessList needs GetProcessListRequest, not GetProcessRequest. Getting this wrong
/// yields the misleading error 5533 "parameter .../RequestId not found".
/// </param>
public sealed record Operation(
    string Service,
    string Name,
    string ParamName,
    string? RequestRoot,
    OperationStatus Status);

/// <summary>
/// The complete operation table, transcribed from the live-tested reference in
/// docs/CLAUDE_HANDOFF.md §6. All seven WSDLs agree that every operation takes exactly
/// one string and returns one string named {Operation}Result, so the WSDLs tell us
/// nothing beyond the names — this table is the real contract.
/// </summary>
public static class Operations
{
    public static readonly Operation GetDecisionList =
        new("DecisionSI", "GetDecisionList", "strRequestXML", "GetDecisionRequest", OperationStatus.Available);

    public static readonly Operation GetProcessList =
        new("DecisionSI", "GetProcessList", "strRequestXML", "GetProcessListRequest", OperationStatus.Available);

    public static readonly Operation GetDocument =
        new("DocumentSI", "GetDocument", "requestXML", "GetDocumentRequest", OperationStatus.Available);

    public static readonly Operation GetProtocolList =
        new("ProtocolListSI", "GetProtocolList", "strRequestXML", "GetProtocolRequest", OperationStatus.Available);

    public static readonly Operation GetPleaList =
        new("PleasListSI", "GetPleaList", "message", "GetPleaListRequest", OperationStatus.RequiresSignedPayload);

    public static readonly Operation GetCaseSubmission =
        new("CaseSubmissionSI", "GetCaseSubmission", "message", "GetCaseSubmissionRequest", OperationStatus.RequiresSignedPayload);

    public static readonly Operation SubmitDocInSubmissionTask =
        new("CaseSubmissionSI", "SubmitDocInSubmissionTask", "message", "SubmitDocInSubmissionTaskRequest", OperationStatus.RequiresSignedPayload);

    public static readonly Operation GetSystemTable =
        new("SystemTableSI", "GetSystemTable", "message", "GetSystemTableRequest", OperationStatus.RequiresSignedPayload);

    public static readonly Operation GetSittingsByCaseId =
        new("MeetingSI", "GetSittingsByCaseID", "message", "GetSittingsByCaseIDRequest", OperationStatus.RequiresSignedPayload);

    public static readonly IReadOnlyList<Operation> All =
    [
        GetDecisionList, GetProcessList, GetDocument, GetProtocolList,
        GetPleaList, GetCaseSubmission, SubmitDocInSubmissionTask,
        GetSystemTable, GetSittingsByCaseId,
    ];
}
