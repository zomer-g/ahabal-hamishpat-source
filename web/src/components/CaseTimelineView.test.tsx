import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";

import { CaseTimelineView } from "./CaseTimelineView";
import type { CaseTimeline, TimelineItem, TimelineSourceStatus } from "../lib/api";

const COLLECTED = "2026-08-21T13:29:00+03:00";

function status(over: Partial<TimelineSourceStatus> = {}): TimelineSourceStatus {
  return {
    source: "api",
    collected: true,
    updatedAt: COLLECTED,
    problem: null,
    ...over,
  };
}

function item(over: Partial<TimelineItem> = {}): TimelineItem {
  return {
    id: "decision:1",
    kind: "decision",
    kindLabel: "החלטה",
    date: "2026-05-12T00:00:00+03:00",
    dateColumn: null,
    title: "החלטה בבקשה מס' 4",
    by: null,
    detail: null,
    source: "api",
    collectedAt: COLLECTED,
    document: null,
    alsoIn: null,
    alsoListedAs: null,
    fields: null,
    labels: null,
    ...over,
  };
}

function timeline(over: Partial<CaseTimeline> = {}): CaseTimeline {
  const items = over.items ?? [item()];

  return {
    caseDisplay: "80001-05-26",
    items,
    kinds: [{ kind: "decision", label: "החלטה", count: items.length }],
    api: status(),
    portalStatus: status({ source: "portal" }),
    withDocuments: 0,
    localCopies: 0,
    failedDocuments: 0,
    undated: 0,
    ...over,
  };
}

function show(data: CaseTimeline | null, loading = false) {
  return render(
    <MemoryRouter>
      <CaseTimelineView caseKey="80001-05-2026" timeline={data} loading={loading} />
    </MemoryRouter>,
  );
}

/**
 * The merged case file, and the ways a single list could mislead.
 *
 * A list assembled from two sources has a failure mode neither of them has on its own: the
 * rows that did arrive look like the whole answer. Everything here is about that — a
 * source that failed has to say so above the rows, an empty list has to say which kind of
 * empty it is, and every row has to keep saying which system it came from.
 */
describe("CaseTimelineView", () => {
  it("shows entries from both sources in one list, each marked with its source", () => {
    show(
      timeline({
        items: [
          item({ id: "plea:1", kind: "plea", kindLabel: "כתב טענות", title: "כתב תשובה", source: "portal" }),
          item(),
        ],
      }),
    );

    expect(screen.getByText("כתב תשובה")).toBeInTheDocument();
    expect(screen.getByText("החלטה בבקשה מס' 4")).toBeInTheDocument();
    expect(screen.getByText("אתר נט המשפט")).toBeInTheDocument();
    expect(screen.getByText("הממשק הרשמי")).toBeInTheDocument();
  });

  it("keeps the source in every row after it stopped being a column", async () => {
    // The mark was quietened deliberately — two sources is a fact about how this program is
    // built, not about the case, and a bordered chip in a column of its own was the loudest
    // thing in the table. Quietened, not dropped: "כל שדה מסומן במקורו" holds because the
    // API is a contract and the portal is a page that can be redesigned without notice, and
    // a lawyer relying on a date is entitled to know which of the two said it.
    show(
      timeline({
        items: [item({ id: "plea:1", title: "כתב תשובה", source: "portal" }), item()],
      }),
    );

    // No column any more…
    expect(screen.queryByRole("columnheader", { name: "מקור" })).toBeNull();

    // …and still one mark per row, in words rather than colour (SC 1.4.1).
    expect(screen.getByText("אתר נט המשפט")).toBeInTheDocument();
    expect(screen.getByText("הממשק הרשמי")).toBeInTheDocument();
  });

  it("puts when a row was collected one click away, for an API row too", async () => {
    // The expansion used to exist only for portal rows, because its only job was to show the
    // portal's own columns. Now it also carries the provenance the row no longer spells out —
    // and an API row needs that as much as a portal one does: in a file assembled from two
    // systems at different moments, when a fact was read is part of the fact.
    show(timeline({ items: [item()] }));

    await userEvent.click(screen.getByRole("button", { name: "מתי נאסף" }));

    expect(screen.getByText(/נאסף מהממשק הרשמי/)).toBeInTheDocument();
  });

  it("reports a source that failed above the rows, not instead of them", () => {
    show(
      timeline({
        portalStatus: status({ source: "portal", problem: "מסך כתבי הטענות לא נטען." }),
      }),
    );

    // The entry that did arrive is still there. Hiding it would replace "possibly
    // incomplete" with "nothing at all".
    expect(screen.getByText("החלטה בבקשה מס' 4")).toBeInTheDocument();
    expect(screen.getByText(/מסך כתבי הטענות לא נטען/)).toBeInTheDocument();
  });

  it("tells a case that was never synced apart from one that is genuinely empty", () => {
    const { unmount } = show(
      timeline({
        items: [],
        kinds: [],
        api: status({ collected: false, updatedAt: null }),
        portalStatus: status({ source: "portal", collected: false, updatedAt: null }),
      }),
    );

    expect(screen.getByText(/התיק טרם סונכרן/)).toBeInTheDocument();
    unmount();

    show(timeline({ items: [], kinds: [] }));

    // Both sources answered. This is the only empty that means the case has nothing in it.
    expect(screen.getByText(/שני המקורות נקראו והחזירו רשימה ריקה/)).toBeInTheDocument();
  });

  it("never reports an unreadable case as an empty one", () => {
    show(
      timeline({
        items: [],
        kinds: [],
        api: status({ problem: "ממשק בתי תוכנה אינו מרשה גישה לתיק זה." }),
        portalStatus: status({ source: "portal", problem: "התיק לא נפתח." }),
      }),
    );

    expect(screen.getByText(/זה אינו אומר שהתיק ריק/)).toBeInTheDocument();
  });

  it("filters by kind without hiding that it is filtering", async () => {
    const user = userEvent.setup();

    show(
      timeline({
        items: [
          item({ id: "plea:1", kind: "plea", kindLabel: "כתב טענות", title: "כתב תשובה", source: "portal" }),
          item(),
        ],
        kinds: [
          { kind: "decision", label: "החלטה", count: 1 },
          { kind: "plea", label: "כתב טענות", count: 1 },
        ],
      }),
    );

    await user.click(screen.getByRole("button", { name: /כתב טענות/ }));

    expect(screen.getByText("כתב תשובה")).toBeInTheDocument();
    expect(screen.queryByText("החלטה בבקשה מס' 4")).not.toBeInTheDocument();

    // The count says what is being hidden, so a filtered list is never mistaken for the
    // whole case file.
    expect(screen.getByText(/מתוך/)).toBeInTheDocument();
  });

  it("searches columns the merge deliberately never read", async () => {
    const user = userEvent.setup();

    show(
      timeline({
        items: [
          item({
            id: "plea:1",
            kind: "plea",
            kindLabel: "כתב טענות",
            title: "כתב תשובה",
            source: "portal",
            // A party name in a column this application has never catalogued is still the
            // thing a lawyer is looking for.
            fields: { PartyName: "עותר 1" },
            labels: { PartyName: "מגיש" },
          }),
          item(),
        ],
      }),
    );

    await user.type(screen.getByLabelText("חיפוש בתיק"), "עותר");

    expect(screen.getByText("כתב תשובה")).toBeInTheDocument();
    expect(screen.queryByText("החלטה בבקשה מס' 4")).not.toBeInTheDocument();
  });

  it("keeps the portal's own row reachable under the portal's own headers", async () => {
    const user = userEvent.setup();

    show(
      timeline({
        items: [
          item({
            id: "plea:1",
            kind: "plea",
            kindLabel: "כתב טענות",
            title: "כתב תשובה",
            source: "portal",
            dateColumn: "תאריך הגשה",
            fields: { PartyName: "עותר 1" },
            labels: { PartyName: "מגיש" },
          }),
        ],
      }),
    );

    await user.click(screen.getByRole("button", { name: /הצג את השורה/ }));

    expect(screen.getByText("מגיש")).toBeInTheDocument();
    expect(screen.getByText("עותר 1")).toBeInTheDocument();

    // Which column the date was read from is stated rather than asserted as a filing date.
    // Twice, deliberately: once for a screen reader on the date cell itself, and once
    // visibly here.
    expect(screen.getAllByText(/נקרא מעמודת «?תאריך הגשה/)).toHaveLength(2);
  });

  it("says an entry has no date rather than placing it on a guessed day", () => {
    show(timeline({ items: [item({ date: null })], undated: 1 }));

    expect(screen.getByText("ללא תאריך")).toBeInTheDocument();
  });

  it("warns that a portal document cannot be searched", () => {
    show(
      timeline({
        items: [
          item({
            id: "plea:1",
            source: "portal",
            document: {
              source: "portal",
              documentId: null,
              key: "83878714&515489919",
              folder: "Pleas",
              target: "_ctl0:btnDocument",
              argument: "83878714&515489919",
              hasTextLayer: false,
              local: true,
              problem: null,
            },
          }),
        ],
        withDocuments: 1,
        localCopies: 1,
      }),
    );

    expect(screen.getByText(/תמונות עמוד, ללא שכבת טקסט/)).toBeInTheDocument();
  });

  it("says why a download failed instead of offering the same button in silence", () => {
    show(
      timeline({
        items: [
          item({
            document: {
              source: "api",
              documentId: 5150,
              key: null,
              folder: null,
              target: null,
              argument: null,
              hasTextLayer: true,
              local: false,
              problem: "המסמך לא נמצא בשרת.",
            },
          }),
        ],
        withDocuments: 1,
        failedDocuments: 1,
      }),
    );

    expect(screen.getByText(/המסמך לא נמצא בשרת/)).toBeInTheDocument();
  });
  it("lists a document's attachments under it, each a link of its own", () => {
    show(
      timeline({
        items: [
          item({
            document: {
              source: "api",
              documentId: 5150,
              key: null,
              folder: null,
              target: null,
              argument: null,
              hasTextLayer: true,
              local: true,
              problem: null,
              attachments: [{ number: 1, title: "חוזה", fileName: "5150 - נספח 1 - חוזה.pdf", sizeBytes: 10 }],
              attachmentsChecked: true,
              attachmentsProblem: null,
            },
          }),
        ],
        withDocuments: 1,
        localCopies: 1,
      }),
    );

    const link = screen.getByRole("link", { name: /נספח 1: חוזה של החלטה בבקשה מס' 4/ });
    expect(link).toHaveAttribute("href", "/cases/80001-05-2026/doc/5150/attachment/1");
  });

  it("does not let attachments never asked for pass for a document without any", () => {
    show(
      timeline({
        items: [
          item({
            document: {
              source: "api",
              documentId: 5150,
              key: null,
              folder: null,
              target: null,
              argument: null,
              hasTextLayer: true,
              local: true,
              problem: null,
              attachments: [],
              attachmentsChecked: false,
              attachmentsProblem: null,
            },
          }),
        ],
        withDocuments: 1,
        localCopies: 1,
      }),
    );

    expect(screen.getByText(/הנספחים, אם יש, יימשכו בסנכרון הבא/)).toBeInTheDocument();
  });

  it("says when the attachments could not be fetched", () => {
    show(
      timeline({
        items: [
          item({
            document: {
              source: "api",
              documentId: 5150,
              key: null,
              folder: null,
              target: null,
              argument: null,
              hasTextLayer: true,
              local: true,
              problem: null,
              attachments: [],
              attachmentsChecked: false,
              attachmentsProblem: "שירות פנימי בנט המשפט לא הגיב.",
            },
          }),
        ],
        withDocuments: 1,
        localCopies: 1,
      }),
    );

    expect(screen.getByText(/הנספחים לא נמשכו: שירות פנימי בנט המשפט לא הגיב/)).toBeInTheDocument();
  });

  it("offers a transcript on a sitting that has no protocol document", () => {
    show(
      timeline({
        items: [
          item({
            kind: "protocol",
            kindLabel: "פרוטוקול",
            title: "11 - 10",
            source: "portal",
            transcripts: [
              {
                number: 1,
                description: null,
                date: "04.12.2025",
                key: "5034",
                target: "_ctl0:btnGetTranscriptionDocument",
                published: true,
                local: true,
                problem: null,
                label: "תמליל הדיון",
              },
            ],
            transcriptsRead: true,
          }),
        ],
      }),
    );

    const link = screen.getByRole("link", { name: /תמליל הדיון של 11 - 10/ });
    expect(link.getAttribute("href")).toContain("key=5034&folder=Protocols&target=_ctl0%3AbtnGetTranscriptionDocument");
  });

  it("does not let an unread transcript pass for a sitting without one", () => {
    show(timeline({ items: [item({ kind: "protocol", source: "portal", transcriptsRead: false })] }));

    expect(screen.getByText(/טרם נבדק אם יש לדיון תמליל/)).toBeInTheDocument();
  });
});
