/**
 * How current a case is, in words a person can act on.
 *
 * The application is local-first: every screen draws from disk and refreshes behind you.
 * That is what makes it quick, and it has one honest cost — what you are reading may not
 * be what the court holds right now. A timestamp alone does not carry that. "29.08.2026,
 * 11:36" is a fact about a file; "עודכן היום" and "לא עודכן מעולם" are facts about whether
 * to trust the screen.
 *
 * The state drives the styling and the words carry the meaning, never the other way round
 * (SC 1.4.1) — so the label is complete on its own, read aloud or seen without colour.
 */
export type UpdateState =
  | "syncing"
  /** The lists are in and the case's documents are coming down this moment. */
  | "downloading"
  /** The lists are in, but some of what they name is not on this machine yet. */
  | "partial"
  | "today"
  | "recent"
  | "stale"
  | "never"
  | "off"
  | "blocked";

/** What `updateStatus` needs to know about the case's files. The server's DocumentCoverage. */
export interface CaseDocuments {
  known: number;
  local: number;
  failed: number;
  portalCollected: boolean | null;
}

export interface UpdateStatus {
  state: UpdateState;
  /** Ready to read as it is: "עודכן היום, 11:36". */
  label: string;
  /** What a screen reader should hear in place of the mark's colour. */
  meaning: string;
}

const DAY = 24 * 60 * 60 * 1000;

function time(at: Date): string {
  return new Intl.DateTimeFormat("he-IL", { hour: "2-digit", minute: "2-digit" }).format(at);
}

function date(at: Date): string {
  return new Intl.DateTimeFormat("he-IL", {
    day: "2-digit",
    month: "2-digit",
    year: "numeric",
  }).format(at);
}

/** Midnight-to-midnight, not 24 hours: "today" means today, not "in the last day". */
function daysApart(from: Date, to: Date): number {
  const a = new Date(from.getFullYear(), from.getMonth(), from.getDate()).getTime();
  const b = new Date(to.getFullYear(), to.getMonth(), to.getDate()).getTime();
  return Math.round((b - a) / DAY);
}

/** When the lists last landed, as the end of a sentence: "היום, 11:36", "לפני 3 ימים". */
function whenWords(at: Date, now: Date): string {
  const days = daysApart(at, now);
  if (days <= 0) return `היום, ${time(at)}`;
  if (days === 1) return `אתמול, ${time(at)}`;
  if (days < 7) return `לפני ${days} ימים`;
  return `ב־${date(at)}`;
}

export function updateStatus(
  lastSyncedAt: string | null | undefined,
  now: Date,
  syncing = false,
  problem: string | null = null,
  /** False when automatic updating is switched off for this case. */
  syncEnabled = true,
  /**
   * How many of the documents the lists name are on this machine. Without it the mark says
   * only what the lists say, as it always did.
   */
  documents: CaseDocuments | null = null,
  /** True while a background job is downloading this case's documents. */
  downloading = false,
): UpdateStatus {
  // What is happening right now outranks when it last happened.
  if (syncing) {
    return {
      state: "syncing",
      label: "מתעדכן עכשיו",
      meaning: "התיק מתעדכן ברגע זה מנט המשפט",
    };
  }

  // Tried, and nothing came back. Outranks the date, because the date is about a previous
  // attempt and this is about the last one — and a case both sources refuse must never sit
  // under "עודכן היום" with nothing in it. "Not yet" invites waiting; this does not.
  if (problem) {
    return { state: "blocked", label: "לא ניתן לעדכן", meaning: problem };
  }

  // Never fetched, and nothing will fetch it by itself. "טרם עודכן" in warning colours says
  // "wait", and a case switched off is not waiting for anything — so it gets a neutral mark
  // that says what happened. A case switched off *after* a sync keeps its date below: when
  // it was last fetched is still the useful fact about it.
  if (!lastSyncedAt && !syncEnabled) {
    return {
      state: "off",
      label: "לא נמשך",
      meaning:
        "עדכון אוטומטי כבוי לתיק הזה ותוכנו לא נמשך מנט המשפט. פתחו את התיק כדי לעדכן אותו, או הפעילו עדכון אוטומטי",
    };
  }

  if (!lastSyncedAt) {
    return {
      state: "never",
      // Not "אין מידע": the case is tracked and its contents simply have not been fetched
      // yet, which is a different thing from a case with nothing in it.
      label: "טרם עודכן",
      meaning: "התיק נמצא ברשימה אך תוכנו טרם נמשך מנט המשפט",
    };
  }

  const at = new Date(lastSyncedAt);
  if (Number.isNaN(at.getTime())) {
    return { state: "never", label: "טרם עודכן", meaning: "מועד העדכון אינו קריא" };
  }

  // The lists landing is not the case being here. The documents behind them come down
  // afterwards, about a minute each, and a case added a minute ago used to read "עודכן היום"
  // while every file in it was still on נט המשפט — which is how a lawyer opened a case marked
  // updated and found nothing in it. So a case with files still to come says so, in place of
  // the date, and the date moves into what it means.
  if (documents) {
    const missing = Math.max(documents.known - documents.local, 0);
    const notRead = documents.portalCollected === false;
    const listed = `רשימות התיק עודכנו ${whenWords(at, now)}`;

    if (downloading && (missing > 0 || notRead)) {
      return {
        state: "downloading",
        label:
          documents.known > 0
            ? `מוריד מסמכים · ${documents.local} מתוך ${documents.known}`
            : "מוריד מסמכים",
        meaning: `${listed}; המסמכים יורדים למחשב ברגע זה`,
      };
    }

    if (missing > 0) {
      const waiting = missing - documents.failed;
      return {
        state: "partial",
        label: `עודכן חלקית · ${documents.local} מתוך ${documents.known} מסמכים במחשב`,
        meaning: [
          `${listed}, אך ${missing} מסמכים טרם ירדו למחשב`,
          documents.failed > 0 ? `${documents.failed} מהם לא ירדו וינוסו שוב` : null,
          waiting > 0 ? `${waiting} ממתינים להורדה` : null,
          notRead ? "דיונים, כתבי טענות ובקשות טרם נאספו מנט המשפט" : null,
        ]
          .filter(Boolean)
          .join(" · "),
      };
    }

    if (notRead) {
      return {
        state: "partial",
        label: "עודכן חלקית · דיונים, כתבי טענות ובקשות טרם נאספו",
        meaning: `${listed}, אך דיונים, כתבי טענות ובקשות טרם נאספו מנט המשפט`,
      };
    }
  }

  // Everything the lists name is on disk — said, because it is the claim "עודכן" now makes.
  const all =
    documents && documents.known > 0 ? ` · כל ${documents.known} המסמכים במחשב` : "";

  const days = daysApart(at, now);

  if (days <= 0) {
    return { state: "today", label: `עודכן היום, ${time(at)}`, meaning: `עודכן היום${all}` };
  }

  if (days === 1) {
    return { state: "recent", label: `עודכן אתמול, ${time(at)}`, meaning: `עודכן אתמול${all}` };
  }

  if (days < 7) {
    return {
      state: "recent",
      label: `עודכן לפני ${days} ימים`,
      meaning: `עודכן לפני ${days} ימים${all}`,
    };
  }

  return {
    // Past a week the exact date is more useful than a count, and the mark stops
    // suggesting the screen is current.
    state: "stale",
    label: `עודכן ב־${date(at)}`,
    meaning: `לא עודכן יותר משבוע${all}`,
  };
}

/** One line over a list of cases: how many are current and how many were never fetched. */
export function summarise(statuses: UpdateStatus[]): string {
  const count = (state: UpdateState) => statuses.filter((s) => s.state === state).length;

  const parts = [
    `${statuses.length} תיקים`,
    count("syncing") > 0 ? `${count("syncing")} מתעדכנים עכשיו` : null,
    count("downloading") > 0 ? `${count("downloading")} מורידים מסמכים` : null,
    count("partial") > 0 ? `${count("partial")} עודכנו חלקית` : null,
    count("today") > 0 ? `${count("today")} עודכנו היום` : null,
    count("stale") > 0 ? `${count("stale")} לא עודכנו יותר משבוע` : null,
    count("blocked") > 0 ? `${count("blocked")} לא ניתן לעדכן` : null,
    count("never") > 0 ? `${count("never")} טרם עודכנו` : null,
    count("off") > 0 ? `${count("off")} לא נמשכו (עדכון אוטומטי כבוי)` : null,
  ].filter(Boolean);

  return parts.join(" · ");
}
