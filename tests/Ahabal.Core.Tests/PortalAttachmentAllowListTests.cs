using Ahabal.Core.Portal;
using Ahabal.Core.Storage;
using Ahabal.Server;

using Xunit;

namespace Ahabal.Core.Tests;

/// <summary>
/// The one widening of what the document route may press on a live court system.
/// </summary>
/// <remarks>
/// The motions screen's attachment button is accepted only with an argument the case's own
/// stored screen carried. Written through portal.json and read back, so the attachments are
/// also shown to survive the store. In the host-bound collection because syncs in the host
/// tests write the same file.
/// </remarks>
[Collection(HostBound.Name)]
public class PortalAttachmentAllowListTests
{
    private static readonly TrackedCase Case = new() { StorageKey = "56001-12-2022", Display = "56001-12-22" };

    private static T WithSnapshot<T>(Func<T> test)
    {
        var previous = PortalStore.Load();
        try
        {
            var row = new PortalRow
            {
                Fields = { ["EntityName"] = "בקשה של עד הגנה מתן הוראות / הבהרה" },
                Actions = { ["Doc"] = new PortalPostback("_ctl0:btnDocument", "7001") },
                Attachments =
                [
                    new PortalAttachment(1, 101, "זימון עד", "13/11/2025 14:49:55", "מסמך", true,
                        new PortalPostback(PortalAttachments.MotionAttachmentButton, "101&מסמך")),
                ],
            };

            var snapshot = PortalStore.Load();
            snapshot.CaseDetails["56001-12-22"] = new PortalCaseDetail
            {
                CaseNumber = "56001-12-22",
                Motions = new PortalTable { What = "בקשות והחלטות", Rows = [row] },
            };
            PortalStore.Save(snapshot);

            return test();
        }
        finally
        {
            PortalStore.Save(previous);
        }
    }

    [Fact]
    public void An_attachment_the_screen_listed_may_be_opened() =>
        Assert.True(WithSnapshot(() => ApiEndpoints.IsListedAttachment(
            Case, PortalCaseCollector.Folder.Motions, PortalAttachments.MotionAttachmentButton, "101&מסמך")));

    [Fact]
    public void An_argument_the_screen_never_listed_is_refused() =>
        Assert.False(WithSnapshot(() => ApiEndpoints.IsListedAttachment(
            Case, PortalCaseCollector.Folder.Motions, PortalAttachments.MotionAttachmentButton, "999&מסמך")));

    [Fact]
    public void The_attachment_button_is_refused_on_any_other_screen() =>
        Assert.False(WithSnapshot(() => ApiEndpoints.IsListedAttachment(
            Case, PortalCaseCollector.Folder.Pleas, PortalAttachments.MotionAttachmentButton, "101&מסמך")));

    [Fact]
    public void Another_control_is_refused_even_with_a_listed_argument() =>
        Assert.False(WithSnapshot(() => ApiEndpoints.IsListedAttachment(
            Case, PortalCaseCollector.Folder.Motions, "_ctl0:btnDetails", "101&מסמך")));

    [Fact]
    public void The_attachments_survive_the_store() =>
        Assert.Equal("זימון עד", WithSnapshot(() =>
            PortalStore.Load().CaseDetails["56001-12-22"].Motions!.Rows[0].Attachments![0].Description));
}
