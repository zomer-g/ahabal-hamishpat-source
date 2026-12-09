import { describe, expect, it } from "vitest";

import { summarise, updateStatus } from "./freshness";

/**
 * How current a case is, said in words rather than left to a timestamp.
 *
 * The distinction these tests protect is the one between "this case has nothing in it" and
 * "this case has not been fetched yet". They look identical on a card that shows an empty
 * list and a date, and only one of them means the court file is quiet.
 */
describe("updateStatus", () => {
  const now = new Date("2026-08-29T14:00:00+03:00");

  it("says what is happening now rather than when it last happened", () => {
    const status = updateStatus("2026-08-01T09:00:00+03:00", now, true);

    expect(status.state).toBe("syncing");
    expect(status.label).toBe("מתעדכן עכשיו");
  });

  it("never lets a case that was never fetched read as a case with nothing in it", () => {
    const status = updateStatus(null, now);

    expect(status.state).toBe("never");
    expect(status.label).toBe("טרם עודכן");
    // The label alone has to carry it: the mark's colour is not available to a screen
    // reader, and not everyone separates amber from green.
    expect(status.meaning).toContain("טרם נמשך");
  });

  it("counts days from midnight, not in twenty-four hour blocks", () => {
    // 09:00 this morning is "today" though it is five hours ago; 23:00 last night is
    // "yesterday" though it is fifteen. A lawyer means the calendar day.
    expect(updateStatus("2026-08-29T09:00:00+03:00", now).state).toBe("today");
    expect(updateStatus("2026-08-28T23:00:00+03:00", now).label).toContain("אתמול");
  });

  it("carries the time for today and yesterday, and a count for the days after", () => {
    expect(updateStatus("2026-08-29T09:05:00+03:00", now).label).toContain("09:05");
    expect(updateStatus("2026-08-26T09:00:00+03:00", now).label).toBe("עודכן לפני 3 ימים");
  });

  it("falls back to a date once a week has passed, and stops looking current", () => {
    const status = updateStatus("2026-08-01T09:00:00+03:00", now);

    expect(status.state).toBe("stale");
    expect(status.label).toContain("01.08.2026");
  });

  it("never puts a freshness stamp over a case nothing could fetch", () => {
    // The bug this exists for: a case ממשק בתי תוכנה refuses and נט המשפט could not open
    // was marked updated, so the card read "עודכן היום" over an empty case file. That is
    // the failure the whole application is built to avoid, wearing a success badge.
    const status = updateStatus(
      "2026-08-29T13:00:00+03:00",
      now,
      false,
      "שני המקורות לא מסרו את התיק.",
    );

    expect(status.state).toBe("blocked");
    expect(status.label).toBe("לא ניתן לעדכן");
    // "Not yet" invites waiting. This does not, and it says why.
    expect(status.meaning).toContain("שני המקורות");
  });

  it("lets a case that started working again stop saying it cannot be updated", () => {
    // The problem is cleared on the next successful attempt; with it gone the date rules
    // again. A problem nobody clears is how a fixed case goes on reporting a fault.
    expect(updateStatus("2026-08-29T13:00:00+03:00", now, false, null).state).toBe("today");
  });

  it("says what is happening now even over a recorded problem", () => {
    expect(updateStatus(null, now, true, "שני המקורות לא מסרו את התיק.").state).toBe("syncing");
  });

  it("does not say a switched-off case is waiting to be fetched", () => {
    // "טרם עודכן" in warning colours says "wait". A case the newest-20 limit switched off is
    // waiting for nothing, and a list of 180 of them read as 180 syncs about to happen.
    const status = updateStatus(null, now, false, null, false);

    expect(status.state).toBe("off");
    expect(status.label).not.toContain("טרם");
    expect(status.meaning).toContain("עדכון אוטומטי כבוי");
  });

  it("keeps the date of a case switched off after it was fetched", () => {
    expect(updateStatus("2026-08-29T09:00:00+03:00", now, false, null, false).state).toBe("today");
  });

  it("treats an unreadable timestamp as never fetched rather than as a date", () => {
    // Better to under-claim than to render "Invalid Date" where a freshness promise goes.
    expect(updateStatus("not a date", now).state).toBe("never");
  });
});

describe("summarise", () => {
  const now = new Date("2026-08-29T14:00:00+03:00");

  it("says how many cases are current and how many were never fetched", () => {
    const line = summarise([
      updateStatus("2026-08-29T09:00:00+03:00", now),
      updateStatus("2026-08-29T10:00:00+03:00", now),
      updateStatus(null, now),
      updateStatus("2026-07-01T10:00:00+03:00", now),
    ]);

    expect(line).toContain("4 תיקים");
    expect(line).toContain("2 עודכנו היום");
    expect(line).toContain("1 טרם עודכנו");
    expect(line).toContain("1 לא עודכנו יותר משבוע");
  });

  it("counts the cases nothing could fetch separately from the ones not yet tried", () => {
    // Two very different jobs for the reader: one needs looking into, the other needs
    // waiting or a button.
    const line = summarise([
      updateStatus(null, now, false, "שני המקורות לא מסרו את התיק."),
      updateStatus(null, now),
    ]);

    expect(line).toContain("1 לא ניתן לעדכן");
    expect(line).toContain("1 טרם עודכנו");
  });

  it("counts switched-off cases apart from the ones waiting", () => {
    const line = summarise([
      updateStatus(null, now, false, null, false),
      updateStatus(null, now, false, null, false),
      updateStatus(null, now),
    ]);

    expect(line).toContain("1 טרם עודכנו");
    expect(line).toContain("2 לא נמשכו (עדכון אוטומטי כבוי)");
  });

  it("mentions only the states that are actually present", () => {
    const line = summarise([updateStatus("2026-08-29T09:00:00+03:00", now)]);

    expect(line).toBe("1 תיקים · 1 עודכנו היום");
    expect(line).not.toContain("טרם");
  });
});

/**
 * The lists landing is not the case being here.
 *
 * Reported live: a case added a moment ago read "עודכן" almost at once, and opening it showed
 * none of its documents — they were still on נט המשפט, coming down one a minute behind the
 * lists. These hold the mark to both facts.
 */
describe("updateStatus — the documents behind the lists", () => {
  const now = new Date("2026-08-29T14:00:00+03:00");
  const today = "2026-08-29T13:00:00+03:00";
  const docs = (known: number, local: number, failed = 0, portalCollected: boolean | null = true) => ({
    known,
    local,
    failed,
    portalCollected,
  });

  it("does not say updated over a case whose documents are not on this machine", () => {
    const status = updateStatus(today, now, false, null, true, docs(12, 3));

    expect(status.state).toBe("partial");
    expect(status.label).toBe("עודכן חלקית · 3 מתוך 12 מסמכים במחשב");
    expect(status.label).not.toContain("היום");
    // The date is not lost; it moves into what the mark means.
    expect(status.meaning).toContain("רשימות התיק עודכנו היום");
    expect(status.meaning).toContain("9 מסמכים טרם ירדו");
  });

  it("says when the documents are coming down right now", () => {
    const status = updateStatus(today, now, false, null, true, docs(12, 3), true);

    expect(status.state).toBe("downloading");
    expect(status.label).toBe("מוריד מסמכים · 3 מתוך 12");
  });

  it("tells failed documents apart from ones still waiting", () => {
    const status = updateStatus(today, now, false, null, true, docs(10, 6, 2));

    expect(status.meaning).toContain("2 מהם לא ירדו וינוסו שוב");
    expect(status.meaning).toContain("2 ממתינים להורדה");
  });

  it("does not call a case updated before נט המשפט's own screens were read for it", () => {
    const status = updateStatus(today, now, false, null, true, docs(0, 0, 0, false));

    expect(status.state).toBe("partial");
    expect(status.label).toContain("טרם נאספו");
  });

  it("says updated, with the date, once every document is here", () => {
    const status = updateStatus(today, now, false, null, true, docs(12, 12));

    expect(status.state).toBe("today");
    expect(status.label).toContain("עודכן היום");
    expect(status.meaning).toContain("כל 12 המסמכים במחשב");
  });

  it("is dated by the lists, as before, when the documents could not be counted", () => {
    expect(updateStatus(today, now, false, null, true, null).state).toBe("today");
  });

  it("lets a sync in flight, a refusal and a never-fetched case outrank the count", () => {
    expect(updateStatus(today, now, true, null, true, docs(5, 0)).state).toBe("syncing");
    expect(updateStatus(today, now, false, "נכשל", true, docs(5, 0)).state).toBe("blocked");
    expect(updateStatus(null, now, false, null, true, docs(5, 0)).state).toBe("never");
  });

  it("counts partly-downloaded cases in the list's summary line", () => {
    const line = summarise([
      updateStatus(today, now, false, null, true, docs(4, 1)),
      updateStatus(today, now, false, null, true, docs(4, 4)),
    ]);

    expect(line).toContain("1 עודכנו חלקית");
    expect(line).toContain("1 עודכנו היום");
  });
});
