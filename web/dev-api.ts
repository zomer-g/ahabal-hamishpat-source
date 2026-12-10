import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";

import type { IncomingMessage } from "node:http";

import type { Connect, Plugin } from "vite";

/**
 * A local API for `npm run dev`, so the interface can be looked at without a smart card.
 *
 * The SPA is normally served by the Kestrel host inside the WPF shell, and every screen
 * reads from it. Under `vite dev` there is no host at all, so every call failed and the
 * whole application rendered as a column of error states — which made design review of a
 * Windows-only, card-only program impossible without a card, a reader and a build.
 *
 * **This is fixture data and it is dev-only.** The plugin is not part of `vite build`; the
 * shipped bundle talks to the real host and nothing else. Nothing here re-implements a
 * rule: the merged timeline below is a recorded response, not a second copy of the merge,
 * so it cannot drift from the server's logic by disagreeing with it — only by going stale,
 * which is visible the moment a real build is run.
 *
 * Every case, party and judge here is invented.
 */

const here = dirname(fileURLToPath(import.meta.url));

const portal = JSON.parse(
  readFileSync(join(here, "..", "tests", "fixtures", "PortalSnapshot.demo.json"), "utf8"),
);

const COLLECTED = "2026-08-21T13:29:00+03:00";

const CASES = [
  {
    storageKey: "12345-05-2026",
    display: "12345-05-26",
    nickname: null as string | null,
    portalIdentity: "1" as string | null,
    portalIdentityLabel: 'עו"ד' as string | null,
    number: 12345,
    month: 5,
    year: 2026,
    caseId: 83410590,
    // Linked to a matter in the CRM; the second case below deliberately is not, because
    // both states have to be reviewable.
    crmCaseId: 4210,
    addedAt: "2026-08-01T09:00:00+03:00",
    lastSyncedAt: null as string | null,
    lastSyncProblem: null as string | null,
    syncEnabled: true,
  },
  {
    storageKey: "67890-03-2026",
    display: "67890-03-26",
    nickname: null as string | null,
    portalIdentity: "1" as string | null,
    portalIdentityLabel: 'עו"ד' as string | null,
    number: 67890,
    month: 3,
    year: 2026,
    caseId: 83878714,
    crmCaseId: null as number | null,
    addedAt: "2026-08-01T09:00:00+03:00",
    lastSyncedAt: "2026-09-08T08:14:00+03:00" as string | null,
    // A case both sources refused, because that is the one state the strip must never
    // summarise as "כל התיקים מעודכנים" — and with every fixture case healthy it could not
    // be looked at under `npm run dev` at all.
    lastSyncProblem:
      'שני המקורות לא מסרו את התיק. ממשק בתי תוכנה: התיק חסוי למשתמש (שגיאה 2483). ' +
      'אתר נט המשפט: התיק לא נאסף.' as string | null,
    syncEnabled: true,
  },
];

const SETTINGS = {
  certificateThumbprint: null as string | null,
  userId: null,
  theme: "default",
  textScale: 100,
  reduceMotion: false,
  collectFromPortal: true,
  fetchDocumentsInBackground: true,
  portalIdentity: null,
  portalIdentityLabel: null,
  syncOnStartup: false,
  lawyerName: null,
  lawyerLicence: null,
  lawyerAddress: null,
  lawyerPhone: null,
  lawyerFax: null,
  // Off, as on a real installation. The section is reviewable in both states by pressing
  // the button below, which is the point of having it here.
  localApiEnabled: false,
  localApiPort: 8714,
  localApiToken: null as string | null,
  autoCheckForUpdates: true,
  updateFeedUrl: null as string | null,
};

/**
 * The update channel, walkable without a release host.
 *
 * Its screens are the ones hardest to review on a real build, because every state past
 * "up to date" needs a published version that does not exist yet — and the state that
 * matters most, a request actually in flight, lasts under a second. So "בדוק עכשיו" here
 * steps through the sequence a real check goes through, holding each stage long enough to
 * be looked at.
 */
const UPDATE_LOG: { at: string; url: string; outcome: string; bytes: number }[] = [
  {
    at: new Date(Date.now() - 86_400_000).toISOString(),
    url: "https://github.com/zomer-g/ahabal-releases/releases/latest/download/manifest.json",
    outcome: "נבדק — הגרסה בשרת 0.1.0, המותקנת 0.1.0",
    bytes: 412,
  },
];

let updateStage = 0;

/** Whether the "what changed" band has been put away in this dev session. */
let releaseNotesSeen = false;

/**
 * The national-identity mode, faked, so the wizard's mode and sign-in steps and the strip's
 * sign-in row can be reviewed here. The "window" stays open for four seconds and comes back
 * signed in; nothing is contacted.
 */
let devAuthMode: "card" | "nationalId" = "card";
let devSignInClosesAt = 0;
let devSignedIn = false;

/**
 * Fake sync jobs, so `npm run dev` can reproduce the one bug the case list had that no unit
 * test would have caught: the list read /api/cases once when it mounted and never again, so
 * a sync finishing behind it left every card reading "טרם עודכן" under a banner saying the
 * opposite.
 */
const FAKE_JOBS: Record<string, Record<string, unknown>> = {};

/**
 * The public watch list, in the four states the screen has to tell apart.
 *
 * Read once and never checked; read and holding decisions; read and genuinely empty; and a
 * check that failed. The fourth is the one that matters most and the one a healthy fixture
 * would never produce on its own — a case the site would not serve must never look like a
 * case with nothing in it.
 */
const WATCHED = [
  {
    storageKey: "67001-11-2025",
    display: "67001-11-25",
    nickname: null as string | null,
    note: "עתירה בחופש המידע — לעקוב אחרי פסק הדין" as string | null,
    caseName: "זומר נ' פלוני ואח'" as string | null,
    court: "המחוזי ירושלים" as string | null,
    addedAt: "2026-09-01T09:00:00+03:00",
    lastCheckedAt: "2026-09-09T08:14:00+03:00" as string | null,
    lastProblem: null as string | null,
    decisionCount: 5,
    enabled: true,
  },
  {
    storageKey: "11223-04-2026",
    display: "11223-04-26",
    nickname: "התיק של העמותה" as string | null,
    note: null as string | null,
    caseName: "פלונית נ' רשות מקומית" as string | null,
    court: "המחוזי תל אביב-יפו" as string | null,
    addedAt: "2026-09-05T09:00:00+03:00",
    lastCheckedAt: "2026-09-09T08:14:00+03:00" as string | null,
    lastProblem: null as string | null,
    decisionCount: 0,
    enabled: true,
  },
  {
    storageKey: "99887-07-2026",
    display: "99887-07-26",
    nickname: null as string | null,
    note: null as string | null,
    caseName: null as string | null,
    court: null as string | null,
    addedAt: "2026-09-08T09:00:00+03:00",
    // No stamp, and that is the point: a check that failed is not a check.
    lastCheckedAt: null as string | null,
    lastProblem: "מסך התוצאות באתר הציבורי לא נטען." as string | null,
    decisionCount: 0,
    enabled: true,
  },
];

const WATCHED_DECISIONS: Record<string, unknown> = {
  "67001-11-2025": {
    storageKey: "67001-11-2025",
    display: "67001-11-25",
    caseName: "זומר נ' פלוני ואח'",
    court: "המחוזי ירושלים",
    headers: ["תאריך מתן החלטה", "בית משפט", "מספר תיק", "שם תיק", "סוג החלטה", "אופי החלטה"],
    collected: true,
    collectedAt: "2026-09-09T08:14:00+03:00",
    problem: null,
    decisions: [1, 2, 3, 4, 5].map((n) => ({
      id: `demo-${n}`,
      fields: {
        DecisionSignatureDate: `0${n}/09/2026`,
        CourtName: "המחוזי ירושלים",
        CaseDisplayIdentifier: "67001-11-25 עת\"מ",
        CaseName: "זומר נ' פלוני ואח'",
        DecisionTypeName: n === 5 ? "פסק דין" : "החלטה",
        DecisionAttributeName: "החלטה מהותית",
      },
      labels: {
        DecisionSignatureDate: "תאריך מתן החלטה",
        CourtName: "בית משפט",
        CaseDisplayIdentifier: "מספר תיק",
        CaseName: "שם תיק",
        DecisionTypeName: "סוג החלטה",
        DecisionAttributeName: "אופי החלטה",
      },
      firstSeenAt: `2026-09-0${n}T08:14:00+03:00`,
      // Every document state the decision screen has to draw: one already here, one whose last
      // fetch failed, and the rest waiting to be fetched.
      hasDocument: true,
      document: n === 5
        ? {
            fileName: "05.09.2026 פסק דין [demo-5].pdf",
            pages: 2,
            sizeBytes: 90_000,
            downloadedAt: "2026-09-12T20:37:16+03:00",
            sha256: null,
            hasTextLayer: false,
          }
        : null,
      problem:
        n === 2
          ? 'האתר הציבורי לא מסר את המסמך כרגע ("מסמך אינו זמין כעת."). זה קורה לסירוגין, גם במסמכים שנמסרו קודם. נסו שוב מאוחר יותר.'
          : null,
      retrying: n === 2,
    })),
  },
  // Read, and genuinely holding nothing. Distinct from the one below, which was never read.
  "11223-04-2026": {
    storageKey: "11223-04-2026",
    display: "11223-04-26",
    caseName: "פלונית נ' רשות מקומית",
    court: "המחוזי תל אביב-יפו",
    headers: [],
    collected: true,
    collectedAt: "2026-09-09T08:14:00+03:00",
    problem: null,
    decisions: [],
  },
  "99887-07-2026": {
    storageKey: "99887-07-2026",
    display: "99887-07-26",
    caseName: null,
    court: null,
    headers: [],
    collected: false,
    collectedAt: null,
    problem: "מסך התוצאות באתר הציבורי לא נטען.",
    decisions: [],
  },
};

/** When the fake document sweep that follows a sync stops. Zero means none is running. */
let sweepUntil = 0;

function startFakeSync(storageKey: string) {
  FAKE_JOBS[storageKey] = {
    id: `fake-${storageKey}`,
    caseStorageKey: storageKey,
    stage: "רשימות",
    completed: 1,
    total: 3,
    currentItem: null,
    portalStage: null,
    kind: "case",
    status: "running",
    error: null,
    note: null,
    startedAt: new Date().toISOString(),
    finishedAt: null,
    percent: 33,
  };

  setTimeout(() => {
    FAKE_JOBS[storageKey] = {
      ...FAKE_JOBS[storageKey],
      status: "done",
      percent: 100,
      finishedAt: new Date().toISOString(),
    };
    const target = CASES.find((c) => c.storageKey === storageKey);
    if (target) target.lastSyncedAt = new Date().toISOString();

    // The sweep follows a sync in the real thing, and it is the one state of the strip that
    // is quiet, unannounced to a screen reader, and cancellable. It never appeared under
    // `npm run dev` at all until the fixture grew one, so its wording could not be reviewed.
    sweepUntil = Date.now() + 15000;
  }, 6000);
}

/** Mutated by the fake folder picker, so choosing a data location is reviewable. */
const DEV_DEFAULT_ROOT = String.raw`C:\Users\<user>\AppData\Local\Ahabal`;
let DEV_DATA_ROOT: string = DEV_DEFAULT_ROOT;

function updateSnapshot() {
  const host = "github.com";
  const manifest =
    "https://github.com/zomer-g/ahabal-releases/releases/latest/download/manifest.json";
  const zip =
    "https://github.com/zomer-g/ahabal-releases/releases/download/v0.2.0/ahabal-0.2.0-win-x64.zip";

  const base = {
    // The newest version the change history describes, so the "what changed" band has an entry
    // to show here.
    currentVersion: "0.4.5",
    feedHost: host,
    autoCheckEnabled: SETTINGS.autoCheckForUpdates,
    channelConfigured: true,
    channelProblem: null as string | null,
    lastCheckAt: UPDATE_LOG[0]?.at ?? null,
    offeredVersion: null as string | null,
    offeredNotes: null as string | null,
    offeredSizeBytes: 0,
    stagedVersion: null as string | null,
    stagedKeyFingerprint: null as string | null,
    applyProblem: null as string | null,
    appliedVersion: null as string | null,
    appliedAt: null as string | null,
    // Owed once, so the "what changed" band can be seen here and put away.
    releaseNotesSeenVersion: releaseNotesSeen ? "0.4.5" : null,
    releaseNotesPending: !releaseNotesSeen,
    lastProblem: null as string | null,
    bytesReceived: 0,
    bytesTotal: 0,
  };

  switch (updateStage) {
    case 1:
      return { ...base, phase: "checking", message: "בודק…", contacting: manifest,
        lastOutcome: "UpToDate" };
    case 2:
      return { ...base, phase: "downloading", message: "מוריד…", contacting: zip,
        lastOutcome: "Available", offeredVersion: "0.4.6", bytesReceived: 31_457_280,
        bytesTotal: 78_643_200 };
    case 3:
      return { ...base, phase: "staged", message: null, contacting: null,
        lastOutcome: "Available", offeredVersion: "0.4.6", stagedVersion: "0.4.6",
        stagedKeyFingerprint: "9f2a71c40b6e35d8",
        offeredNotes: "היומן מבחין בין דיון שבוטל לדיון שנדחה.", offeredSizeBytes: 78_643_200 };
    case 4:
      return { ...base, phase: "failed", message: null, contacting: null,
        lastOutcome: "Failed",
        lastProblem: `לא ניתן היה לפנות אל ${host}: אין חיבור לרשת.` };
    default:
      return { ...base, phase: "idle", message: null, contacting: null,
        lastOutcome: "UpToDate" };
  }
}

const apiDocument = (
  id: number,
  local: boolean,
  attachments: { number: number; title: string | null; fileName: string; sizeBytes: number }[] = [],
) => ({
  source: "api",
  documentId: id,
  key: null,
  folder: null,
  target: null,
  argument: null,
  hasTextLayer: true,
  local,
  problem: null,
  attachments,
  // Only a document on disk has had its attachments asked for.
  attachmentsChecked: local,
  attachmentsProblem: null,
});

/** A recorded /timeline response for the first demo case, both sources represented. */
const TIMELINE_A = {
  caseDisplay: "12345-05-26",
  items: [
    {
      id: "Pleas:#1",
      kind: "plea",
      kindLabel: "כתב טענות",
      date: "2026-06-12T00:00:00+03:00",
      dateColumn: "תאריך הגשה",
      title: "כתב תשובה",
      by: null,
      detail: null,
      source: "portal",
      collectedAt: COLLECTED,
      document: null,
      alsoIn: null,
      fields: { a: "כתב תשובה", b: "12/06/2026", c: 'עו"ד אלמוני', d: "התקבל" },
      labels: { a: "סוג כתב טענות", b: "תאריך הגשה", c: "שם המגיש", d: "סטטוס" },
    },
    {
      id: "protocol:5502",
      kind: "protocol",
      kindLabel: "פרוטוקול",
      date: "2026-06-02T00:00:00+03:00",
      dateColumn: null,
      title: "פרוטוקול קדם משפט",
      by: "כב' השופטת ישראלה ישראלי",
      detail: "קדם משפט",
      source: "api",
      collectedAt: COLLECTED,
      document: apiDocument(5502, false),
      alsoIn: null,
      fields: null,
      labels: null,
    },
    {
      id: "decision:4001",
      kind: "decision",
      kindLabel: "החלטה",
      date: "2026-05-24T00:00:00+03:00",
      dateColumn: null,
      title: "החלטה בבקשה לצו ביניים",
      by: "כב' השופטת ישראלה ישראלי",
      detail: "החלטה",
      source: "api",
      collectedAt: COLLECTED,
      document: apiDocument(4001, true, [
        { number: 1, title: "תצהיר המבקש", fileName: "4001 - נספח 1 - תצהיר המבקש.pdf", sizeBytes: 120000 },
      ]),
      alsoIn: null,
      fields: null,
      labels: null,
    },
    {
      id: "Motions:#0",
      kind: "motion",
      kindLabel: "בקשה או החלטה",
      date: "2026-05-20T00:00:00+03:00",
      dateColumn: "תאריך",
      title: "בקשה לצו ביניים",
      by: null,
      detail: null,
      source: "portal",
      collectedAt: COLLECTED,
      document: null,
      alsoIn: null,
      fields: { a: "3", b: "בקשה לצו ביניים", c: "20/05/2026", d: "נדחתה" },
      labels: { a: "מספר בקשה", b: "סוג בקשה", c: "תאריך", d: "החלטה" },
    },
    {
      id: "Pleas:#0",
      kind: "plea",
      kindLabel: "כתב טענות",
      date: "2026-05-11T00:00:00+03:00",
      dateColumn: "תאריך הגשה",
      title: "עתירה מנהלית",
      by: null,
      detail: null,
      source: "portal",
      collectedAt: COLLECTED,
      document: null,
      alsoIn: null,
      fields: { a: "עתירה מנהלית", b: "11/05/2026", c: 'עו"ד פלוני', d: "התקבל" },
      labels: { a: "סוג כתב טענות", b: "תאריך הגשה", c: "שם המגיש", d: "סטטוס" },
    },
    {
      id: "process:7100",
      kind: "process",
      kindLabel: "הליך",
      date: null,
      dateColumn: null,
      title: "פתיחת הליך",
      by: null,
      detail: null,
      source: "api",
      collectedAt: COLLECTED,
      document: null,
      alsoIn: null,
      fields: null,
      labels: null,
    },
  ],
  kinds: [
    { kind: "plea", label: "כתב טענות", count: 2 },
    { kind: "decision", label: "החלטה", count: 1 },
    { kind: "motion", label: "בקשה או החלטה", count: 1 },
    { kind: "protocol", label: "פרוטוקול", count: 1 },
    { kind: "process", label: "הליך", count: 1 },
  ],
  api: { source: "api", collected: true, updatedAt: COLLECTED, problem: null },
  portalStatus: { source: "portal", collected: true, updatedAt: COLLECTED, problem: null },
  withDocuments: 2,
  localCopies: 1,
  failedDocuments: 0,
  undated: 1,
};

/**
 * The second case shows the state that matters most: ממשק בתי תוכנה refuses it outright,
 * and the screen has to say so above the rows נט המשפט did give rather than presenting a
 * shorter list as the whole answer.
 */
const TIMELINE_B = {
  ...TIMELINE_A,
  caseDisplay: "67890-03-26",
  items: TIMELINE_A.items.filter((i) => i.source === "portal"),
  kinds: [
    { kind: "plea", label: "כתב טענות", count: 2 },
    { kind: "motion", label: "בקשה או החלטה", count: 1 },
  ],
  api: {
    source: "api",
    collected: false,
    updatedAt: null,
    problem:
      'ממשק בתי תוכנה אינו מרשה גישה לתיק זה (שגיאה 5893). הבקשה נשלחה בזהות ת"ז 000000000, ' +
      "ואין בממשק בורר זהויות — התשובה היא שהמשתמש אינו רשום כמייצג בתיק.",
  },
  withDocuments: 0,
  localCopies: 0,
  undated: 0,
};

const TIMELINES: Record<string, unknown> = {
  "12345-05-2026": TIMELINE_A,
  "67890-03-2026": TIMELINE_B,
};

const WHATS_NEW = {
  acknowledgedAt: null,
  everSynced: true,
  count: 2,
  items: [
    {
      id: "decision:4001",
      kind: "decision",
      kindLabel: "החלטה",
      title: "החלטה בבקשה לצו ביניים",
      date: "2026-05-24T00:00:00+03:00",
      source: "api",
      firstSeenAt: COLLECTED,
      caseStorageKey: "12345-05-2026",
      caseDisplay: "12345-05-26",
      caseName: "כהן נ' הוועדה המקומית לתכנון ובנייה",
    },
    {
      id: "Pleas:#1",
      kind: "plea",
      kindLabel: "כתב טענות",
      title: "כתב תשובה",
      date: "2026-06-12T00:00:00+03:00",
      source: "portal",
      firstSeenAt: COLLECTED,
      caseStorageKey: "12345-05-2026",
      caseDisplay: "12345-05-26",
      caseName: "כהן נ' הוועדה המקומית לתכנון ובנייה",
    },
  ],
};

// The card, as the strip sees it. Starts "in the reader, code not entered", so the row and its
// button are what `npm run dev` opens on; pressing the button walks it to "open".
let demoCard = {
  monitoring: true,
  certificateConfigured: true,
  cardInReader: true,
  certificateOnCard: true,
  unlocked: false,
  needsUnlock: true,
  dismissed: false,
  unlocking: false,
  checkedAt: new Date().toISOString() as string | null,
  readerProblem: null as string | null,
  unlockProblem: null as string | null,
  courtUnlocked: false,
};

let devDiagnostics = {
  recording: false,
  startedAt: null as string | null,
  endsAt: null as string | null,
  file: null as string | null,
  folder: "C:\\Users\\demo\\AppData\\Local\\Ahabal\\logs\\diagnostics",
  files: [] as { name: string; path: string; bytes: number; modified: string; current: boolean }[],
};

// What the watch announced. One unread, one already read, so both shapes of a row are on screen.
const NOTIFICATIONS = [
  {
    id: "demo-n1",
    kind: "watchDecisions",
    createdAt: "2026-09-12T12:58:07+03:00",
    title: "2 החלטות חדשות בתיק במעקב",
    caseDisplay: "99887-07-26",
    caseName: "עמותה לדוגמה נ' משרד לדוגמה",
    route: "/watched/99887-07-2026",
    items: ["החלטה · 11/09/2026 · שופטת לדוגמה", "החלטה · 10/09/2026 · שופטת לדוגמה"],
    count: 2,
    readAt: null as string | null,
  },
  {
    id: "demo-n2",
    kind: "watchDecisions",
    createdAt: "2026-09-08T09:25:54+03:00",
    title: "החלטה חדשה בתיק במעקב",
    caseDisplay: "99887-07-26",
    caseName: "עמותה לדוגמה נ' משרד לדוגמה",
    route: "/watched/99887-07-2026",
    items: ["פסק דין · 06/09/2026 · שופטת לדוגמה"],
    count: 1,
    readAt: "2026-09-08T10:00:00+03:00" as string | null,
  },
];

function notificationList() {
  return {
    unread: NOTIFICATIONS.filter((n) => n.readAt === null).length,
    items: [...NOTIFICATIONS].sort((a, b) => b.createdAt.localeCompare(a.createdAt)),
  };
}

const DONE_JOB = {
  id: "demo",
  caseStorageKey: "",
  stage: "הושלם",
  completed: 1,
  total: 1,
  currentItem: null,
  portalStage: null,
  status: "done",
  error: null,
  note: null,
  startedAt: COLLECTED,
  finishedAt: COLLECTED,
  percent: 100,
};

function caseKeyFrom(path: string): string {
  return decodeURIComponent(path.split("/")[3] ?? "");
}

/** The request's JSON body, or undefined when there is none or it will not parse. */
async function readJson(request: IncomingMessage): Promise<unknown> {
  if (request.method !== "POST" && request.method !== "PUT") return undefined;

  const chunks: Buffer[] = [];
  for await (const chunk of request) chunks.push(chunk as Buffer);
  if (chunks.length === 0) return undefined;

  try {
    return JSON.parse(Buffer.concat(chunks).toString("utf8"));
  } catch {
    return undefined;
  }
}

/**
 * The bare NNNNN-MM-YY out of whatever the portal or a person wrote.
 *
 * The portal prints the proceeding type into the same field, and a lawyer may type a
 * four-digit year. The server has PortalCaseCollector.CoreNumber for this; keeping the same
 * rule here is what lets the fixture answer a search the way the real one would.
 */
function coreNumber(value: string): string {
  const match = /(\d{1,6})[-\u2010-\u2015/](\d{1,2})[-\u2010-\u2015/](\d{2,4})/.exec(value);
  if (!match) return value.trim();

  const year = match[3].length === 4 ? match[3].slice(2) : match[3];
  return `${match[1]}-${match[2].padStart(2, "0")}-${year}`;
}

/**
 * Resolves one request, or returns undefined to let vite serve the page itself.
 *
 * `body` is the parsed JSON of a POST or PUT, when there was one. Added for the case-number
 * search, which is the first fixture route whose answer depends on what was asked rather than
 * only on which route was called.
 */
function answer(method: string, path: string, body?: unknown): unknown | undefined {
  // demo: false, and that is the point. `demo` is read by exactly one thing — the gate that
  // forces the first-run wizard — so reporting true made the wizard unreachable except by
  // typing its route by hand, and made the gate itself untestable here. It gated every route
  // on an answer fetched once at mount, so finishing setup bounced straight back to step 1
  // with no way out but restarting. Reported false, `npm run dev` opens on the wizard exactly
  // as a fresh install does, and the loop is reviewable.
  const devSigningIn = Date.now() < devSignInClosesAt;
  const devSetupComplete =
    devAuthMode === "card" ? Boolean(SETTINGS.certificateThumbprint) : devSignedIn && !devSigningIn;

  if (path === "/api/auth/mode" && method === "POST") {
    const mode = (body as { mode?: string } | undefined)?.mode;
    if (mode === "card" || mode === "nationalId") devAuthMode = mode;
    return { mode: devAuthMode, setupComplete: devSetupComplete, restartRequired: false };
  }
  if (path === "/api/auth/sign-in" && method === "POST") {
    if (devAuthMode !== "nationalId") return undefined;
    devSignInClosesAt = Date.now() + 4000;
    devSignedIn = true;
    return { started: true, signingIn: true, reason: null };
  }
  if (path === "/api/auth") {
    const signedIn = devSignedIn && !devSigningIn;
    return {
      mode: devAuthMode,
      setupComplete: devSetupComplete,
      runningMode: devAuthMode,
      restartRequired: false,
      signedInAt: signedIn ? new Date().toISOString() : null,
      signingIn: devSigningIn,
      session: signedIn
        ? {
            state: "SignedIn",
            reason: "מחובר לנט המשפט בהזדהות לאומית.",
            landingRoot: "https://securesso.court.gov.il/Ngcs.Web.Secured/",
            checkedAt: new Date().toISOString(),
            signedIn: true,
          }
        : null,
      signInRequired: false,
      lastSignIn: null,
    };
  }

  if (path === "/api/health") {
    // A card installation that is set up, like SETTINGS below. The first-run gate reads
    // setupComplete; without it here the gate fell back to the certificate, which the fixture
    // leaves empty on purpose so the wizard can be reviewed.
    return {
      version: "dev",
      trackedCases: CASES.length,
      demo: false,
      authMode: devAuthMode,
      setupComplete: devSetupComplete,
    };
  }

  // The card's row and its one button. Nothing here pretends to open a PIN dialog; pressing the
  // button just moves the fixture to "open", which is what the strip needs to be reviewed.
  // No card monitor runs in a national-identity installation, exactly as on the real host — so
  // the strip shows the sign-in row here instead of a card row that would outrank it.
  if (path === "/api/card") {
    return devAuthMode === "nationalId"
      ? { ...demoCard, monitoring: false, checkedAt: null }
      : { ...demoCard, checkedAt: new Date().toISOString() };
  }
  // The first press opens only the court's half, so the strip for "the site did not open" can be
  // reviewed; the second opens the site too.
  if (path === "/api/card/unlock") {
    demoCard = demoCard.courtUnlocked
      ? { ...demoCard, unlocked: true, needsUnlock: false, unlockProblem: null }
      : {
          ...demoCard,
          courtUnlocked: true,
          unlockProblem:
            "הקוד הראשון התקבל, והתיקים מסתנכרנים מממשק בתי תוכנה. אתר נט המשפט לא נפתח: דפדפן הפורטל לא עלה (הדגמה). שם התיק והדיונים יתעדכנו אחרי שייפתח — אפשר לנסות שוב.",
        };
    return demoCard;
  }

  // The diagnostic recording. Nothing is written in `npm run dev`; the fixture only walks the
  // section between its two states.
  if (path === "/api/diagnostics" || path === "/api/diagnostics/start" || path === "/api/diagnostics/stop") {
    if (path.endsWith("/start")) {
      const now = new Date();
      devDiagnostics = {
        ...devDiagnostics,
        recording: true,
        startedAt: now.toISOString(),
        endsAt: new Date(now.getTime() + 3 * 24 * 3600 * 1000).toISOString(),
        file: `${devDiagnostics.folder}\\ahabal-diagnostic-dev.log`,
        files: [
          {
            name: "ahabal-diagnostic-dev.log",
            path: `${devDiagnostics.folder}\\ahabal-diagnostic-dev.log`,
            bytes: 4096,
            modified: now.toISOString(),
            current: true,
          },
        ],
      };
    }
    if (path.endsWith("/stop")) {
      devDiagnostics = {
        ...devDiagnostics,
        recording: false,
        startedAt: null,
        endsAt: null,
        file: null,
        files: devDiagnostics.files.map((f) => ({ ...f, current: false })),
      };
    }
    return devDiagnostics;
  }
  if (path === "/api/diagnostics/open") {
    return { file: devDiagnostics.files[0]?.path ?? "" };
  }
  if (path === "/api/card/dismiss") {
    demoCard = { ...demoCard, dismissed: true };
    return demoCard;
  }

  if (path === "/api/notifications") return notificationList();
  if (path === "/api/notifications/read") {
    const id = (body as { id?: string } | undefined)?.id;
    const at = new Date().toISOString();
    for (const n of NOTIFICATIONS) {
      if (!id || n.id === id) n.readAt ??= at;
    }
    return notificationList();
  }
  if (path === "/api/settings") {
    // A PUT that did not persist made the wizard impossible to review honestly: the gate
    // re-checks for a certificate on the way out, and a fixture that always answered "none"
    // reproduced the bounce it was meant to prove fixed.
    if (method === "PUT") {
      SETTINGS.certificateThumbprint = "DF7E751F00000000000000000000000000000000";
      return { saved: true, restartRequiredForPort: false };
    }
    // The mode rides along, read-only, as on the real host — it is what hides the certificate
    // section from an installation that has no card.
    return { ...SETTINGS, authMode: devAuthMode };
  }

  if (path === "/api/settings/local-api") {
    return {
      localApiEnabled: SETTINGS.localApiEnabled,
      localApiPort: SETTINGS.localApiPort,
      hasToken: SETTINGS.localApiToken !== null,
      listening: false,
      url: null,
      // The state worth reviewing: a switch turned on since launch, over a port that is
      // therefore not listening yet.
      problem: null,
      discoveryFile: "C:\\Users\\demo\\AppData\\Local\\Ahabal\\local-api.json",
    };
  }

  if (path === "/api/settings/local-api/token") {
    if (method === "DELETE") {
      SETTINGS.localApiToken = null;
      return { revoked: true };
    }
    SETTINGS.localApiToken = "ahl_" + "demo-key-not-a-real-one-0000000000000000".slice(0, 43);
    return { token: SETTINGS.localApiToken };
  }
  // One usable certificate, so the wizard's auto-selection — the step that matters most —
  // is reviewable without a card in a reader. Invented, like every other name here.
  if (path === "/api/certificates") {
    return [
      {
        thumbprint: "DEMO0000000000000000000000000000DF7E751F",
        subject: "CN=Israela Israeli ID_000000000, OU=Israela Israeli, O=25-000000000, C=IL",
        issuer: "CN=PersonalID Supervised Operational CA 2011, O=PersonalID Ltd., C=IL",
        notAfter: "2032-08-08T16:01:37+03:00",
        isExpired: false,
        daysUntilExpiry: 2170,
        idNumber: "000000000",
        displayName: "Israela Israeli",
        purpose: "מתחברת לנט המשפט",
        shortThumbprint: "DF7E751F",
        supportsClientAuthentication: true,
      },
    ];
  }
  // Mutated by the fake sync below, so the case list's freshness can be watched changing.
  if (path === "/api/cases") {
    // A POST adds and answers with the case it added, the way the host does. It used to fall
    // through to the list, so the add form's own confirmation read "התיק undefined נוסף" —
    // the sentence that names what happened, unreviewable under `npm run dev`.
    if (method !== "POST") return CASES;

    const asked = coreNumber(String((body as { caseNumber?: string })?.caseNumber ?? ""));
    const [number, month, year] = asked.split("-");
    const existing = CASES.find((c) => coreNumber(c.display) === asked);
    if (existing) return existing;

    const added = {
      storageKey: `${number}-${month}-20${year}`,
      display: asked,
      nickname: ((body as { nickname?: string })?.nickname ?? null) as string | null,
      portalIdentity: ((body as { portalIdentity?: string })?.portalIdentity ?? null) as string | null,
      portalIdentityLabel: ((body as { portalIdentityLabel?: string })?.portalIdentityLabel ?? null) as string | null,
      number: Number(number),
      month: Number(month),
      year: Number(`20${year}`),
      caseId: 0,
      crmCaseId: null as number | null,
      addedAt: new Date().toISOString(),
      lastSyncedAt: null as string | null,
      lastSyncProblem: null as string | null,
      syncEnabled: true,
    };

    CASES.push(added);
    return added;
  }
  if (path === "/api/portal/snapshot") return portal;
  if (path === "/api/whats-new") return WHATS_NEW;
  if (path === "/api/whats-new/ack") return { acknowledgedAt: new Date().toISOString() };
  // The one poll the strip and every card read from. Built from the same fake jobs and the
  // same case list the rest of this fixture serves, so that a sync started here moves both
  // halves of the screen together — which is the behaviour the endpoint exists to guarantee
  // and the thing worth being able to watch under `npm run dev`.
  if (path === "/api/sync/status") {
    const live = Object.values(FAKE_JOBS).filter((j) => j.status === "running");
    const ended = Object.values(FAKE_JOBS)
      .map((j) => j.finishedAt as string | null)
      .filter((at): at is string => at !== null)
      .sort();

    const sweeping = live.length === 0 && Date.now() < sweepUntil;

    return {
      // A case sync outranks the sweep, exactly as the server ranks them: one is what the
      // machine is doing this second for someone who is waiting, the other is filler.
      running: live.length
        ? {
            jobId: String(live[0].id),
            kind: "case",
            caseStorageKey: String(live[0].caseStorageKey),
            caseDisplay:
              CASES.find((c) => c.storageKey === live[0].caseStorageKey)?.display ?? null,
            stage: String(live[0].stage),
            portalStage: "אוסף מנט המשפט: התיקים שלי",
            currentItem: null,
            completed: Number(live[0].completed),
            total: Number(live[0].total),
          }
        : sweeping
          ? {
              jobId: "fake-sweep",
              kind: "sweep",
              caseStorageKey: null,
              caseDisplay: CASES[0].display,
              stage: "משלים מסמכים מנט המשפט",
              portalStage: null,
              currentItem: "כתב תשובה",
              completed: 19,
              total: 30,
            }
          : null,
      pass: null,
      runningCases: live.map((j) => String(j.caseStorageKey)),
      cases: {
        total: CASES.length,
        synced: CASES.filter((c) => c.syncEnabled && !c.lastSyncProblem && c.lastSyncedAt).length,
        neverSynced: CASES.filter((c) => c.syncEnabled && !c.lastSyncProblem && !c.lastSyncedAt).length,
        failed: CASES.filter((c) => c.syncEnabled && c.lastSyncProblem).length,
        off: CASES.filter((c) => !c.syncEnabled).length,
      },
      lastFinishedAt: ended.at(-1) ?? null,
      lastOutcome: ended.length > 0 ? "done" : null,
      lastProblem: null,
    };
  }

  // The two locations the first-run wizard asks about. The app-location fixture deliberately
  // reports a Downloads folder: the panel worth reviewing is the one that only appears when
  // the program sits somewhere it should not stay, and on a developer machine it never does.
  if (path === "/api/setup/data-location") {
    // The saved-but-not-yet-live state is the one worth reviewing: the data root is resolved
    // once at startup, so a change cannot take effect until the next launch, and the screen
    // has to say so rather than imply otherwise.
    if (method === "PUT") {
      return { saved: true, root: DEV_DATA_ROOT, restartRequired: DEV_DATA_ROOT !== DEV_DEFAULT_ROOT };
    }
    return {
      root: DEV_DATA_ROOT,
      defaultRoot: DEV_DEFAULT_ROOT,
      isDefault: DEV_DATA_ROOT === DEV_DEFAULT_ROOT,
      pointerFile: DEV_DEFAULT_ROOT + String.raw`\location.txt`,
      existingBytes: 0,
      hasCollectedData: false,
    };
  }
  // The quick installation by default, because it is the one a lawyer gets by pressing
  // "התקנה" without reading. AHABAL_DEV_SETUP_MODE=custom or =none shows the others.
  if (path === "/api/setup/mode") {
    const mode = process.env.AHABAL_DEV_SETUP_MODE ?? "quick";
    return { mode: mode === "none" ? null : mode };
  }
  if (path === "/api/setup/app-location") {
    return {
      directory: String.raw`C:\Users\<user>\Downloads\ahabal-0.1.1-win-x64`,
      isTemporary: true,
      reason:
        "התוכנה רצה מתיקיית ההורדות. זו תיקייה שמתרוקנת — בניקוי דיסק, בכלי תחזוקה, או ביד — " +
        "ועדכון אוטומטי כותב את הגרסה החדשה בדיוק לשם.",
      recommendedDirectory: String.raw`C:\Users\<user>\AppData\Local\Programs\Ahabal`,
      alreadyInstalled: false,
    };
  }
  if (path === "/api/setup/pick-folder") {
    DEV_DATA_ROOT = String.raw`D:\ארכיון תיקים`;
    return { cancelled: false, path: DEV_DATA_ROOT };
  }
  if (path === "/api/setup/install") {
    return { installed: true, executable: String.raw`C:\…\Programs\Ahabal\AhabalHaMishpat.exe` };
  }

  // Every state of the update strip, one press at a time: idle → checking → downloading →
  // staged → failed → idle. The real thing passes through the first three in seconds and
  // reaches the last two only when something has actually gone wrong or been published.
  if (path === "/api/updates") return updateSnapshot();
  if (path === "/api/updates/check") {
    updateStage = (updateStage + 1) % 5;
    return updateSnapshot();
  }
  if (path === "/api/updates/cancel") {
    updateStage = 0;
    return { cancelled: true };
  }
  if (path === "/api/updates/staged") {
    updateStage = 0;
    return { discarded: "0.4.6", snapshot: updateSnapshot() };
  }
  if (path === "/api/updates/restart") return { restarting: true };
  if (path === "/api/updates/release-notes/seen") {
    releaseNotesSeen = true;
    return { seen: "0.4.5" };
  }
  if (path.startsWith("/api/updates/log")) {
    return {
      file: String.raw`C:\Users\<user>\AppData\Local\Ahabal\updates\access.log`,
      entries: UPDATE_LOG,
    };
  }

  // The first-run wizard's own two calls, so the whole three-step flow — including the
  // "fetch everything now?" fork on the last step — can be walked without a smart card.
  if (path === "/api/portal/collect-all-identities") {
    return {
      identities: [
        { value: "1", label: 'עו"ד ישראלה ישראלי מ.ר. 12345', outcome: "Saved", listed: 2, added: 2, problem: null },
        { value: "2", label: 'עמותה לדוגמה (ע"ר)', outcome: "SavedEmpty", listed: 0, added: 0, problem: null },
      ],
      added: ["12345-05-26", "67890-03-26"],
      total: CASES.length,
    };
  }

  if (path === "/api/watched") {
    if (method !== "POST") return WATCHED;

    const asked = coreNumber(String((body as { caseNumber?: string })?.caseNumber ?? ""));
    const [number, month, year] = asked.split("-");
    const existing = WATCHED.find((w) => coreNumber(w.display) === asked);
    if (existing) return existing;

    const added = {
      storageKey: `${number}-${month}-20${year}`,
      display: asked,
      nickname: ((body as { nickname?: string })?.nickname ?? null) as string | null,
      note: ((body as { note?: string })?.note ?? null) as string | null,
      caseName: null as string | null,
      court: null as string | null,
      addedAt: new Date().toISOString(),
      lastCheckedAt: null as string | null,
      lastProblem: null as string | null,
      decisionCount: 0,
      enabled: true,
    };

    WATCHED.push(added);
    return added;
  }

  if (path === "/api/watched/log") {
    return {
      file: String.raw`C:\Users\<user>\AppData\Local\Ahabal\public\access.log`,
      entries: WATCHED.map((w, i) => ({
        at: new Date(Date.now() - i * 3_600_000).toISOString(),
        caseNumber: w.display,
        outcome: w.lastProblem ?? "נקרא",
        decisions: w.decisionCount,
      })),
    };
  }

  if (path === "/api/watched/check-all") return { started: true };

  if (path.startsWith("/api/watched/")) {
    const key = decodeURIComponent(path.split("/")[3] ?? "");

    if (path.endsWith("/decisions")) return WATCHED_DECISIONS[key] ?? WATCHED_DECISIONS["99887-07-2026"];
    if (path.endsWith("/check")) return { ...DONE_JOB, kind: "watch", caseStorageKey: key };
    // A fetch that finishes at once. The decision stays without a file, so the screen walks the
    // whole route — start, follow the job, read again — and lands back on the offer to fetch.
    if (path.endsWith("/fetch")) return { ...DONE_JOB, kind: "watchDocument", caseStorageKey: key };

    if (method === "DELETE") {
      const at = WATCHED.findIndex((w) => w.storageKey === key);
      if (at >= 0) WATCHED.splice(at, 1);
      return {};
    }

    if (path.endsWith("/enabled")) return { storageKey: key, enabled: true };
  }

  // Looking a case number up across the identities, out of the same stored lists the real
  // one reads. The demo snapshot deliberately holds a case under each identity and one under
  // both, so every answer the form can give — found under mine, found under the other one,
  // found under two, found nowhere — can be walked without a card.
  if (path === "/api/cases/probe") {
    const asked = coreNumber(String((body as { caseNumber?: string })?.caseNumber ?? ""));
    const live = Boolean((body as { live?: boolean })?.live);

    const identities: { value: string; label: string }[] = portal.identities ?? [];

    const holders = new Set(
      (portal.cases as { caseNumber: string; identity: string | null }[])
        .filter((c) => coreNumber(c.caseNumber) === asked)
        .map((c) => c.identity)
        .filter((i): i is string => i !== null),
    );

    const perIdentity = identities.map((i) => ({
      value: i.value,
      label: i.label,
      found: holders.has(i.value),
      problem: null as string | null,
    }));

    const matches = perIdentity.filter((p) => p.found);
    const one = matches.length === 1 ? matches[0] : null;

    return {
      display: asked,
      storageKey: asked.replace(/-(\d\d)$/, "-20$1"),
      alreadyTracked: CASES.some((c) => coreNumber(c.display) === asked),
      searched: live,
      perIdentity,
      identity: one?.value ?? null,
      identityLabel: one?.label ?? null,
    };
  }

  // A sync that takes a few seconds and then marks the case fresh, so the bug this guards
  // against — a case list that never re-reads after a sync finishes — is reproducible here.
  if (path === "/api/cases/sync-all") {
    CASES.forEach((c) => startFakeSync(c.storageKey));
    return { started: true, id: "demo", total: CASES.length };
  }
  if (path === "/api/jobs") return Object.values(FAKE_JOBS);
  if (path.startsWith("/api/jobs/")) return DONE_JOB;
  if (path === "/api/submissions/drafts") return [];

  if (path.startsWith("/api/cases/")) {
    const key = caseKeyFrom(path);

    if (path.endsWith("/timeline")) return TIMELINES[key] ?? TIMELINE_A;
    if (path.endsWith("/sync")) return DONE_JOB;

    // The cross-link to the CRM. Echoed back, which is what the case screen renders.
    if (path.endsWith("/crm-case-id")) {
      return CASES.find((c) => c.storageKey === key) ?? CASES[0];
    }

    // The per-case switch. Echoed back with the new value, which is what the card renders.
    if (path.endsWith("/sync-enabled")) {
      const tracked = CASES.find((c) => c.storageKey === key) ?? CASES[0];
      tracked.syncEnabled = !tracked.syncEnabled;
      return tracked;
    }

    if (path.endsWith("/snapshot")) {
      return {
        caseDisplay: CASES.find((c) => c.storageKey === key)?.display ?? key,
        hasData: true,
        syncedAt: COLLECTED,
        decisions: [],
        processes: [],
        protocols: [],
        activeJobId: null,
        syncEnabled: true,
        apiProblem: null,
      };
    }

    // Explorer cannot open from the dev server; the screen only needs the answer.
    if (path.endsWith("/archive/open")) {
      return { folder: "C:\\Users\\demo\\AppData\\Local\\Ahabal\\archive\\" + key + "\\מסמכים" };
    }

    if (path.endsWith("/archive")) {
      return {
        lastSyncedAt: COLLECTED,
        downloadedCount: 1,
        failedCount: 0,
        sizeBytes: 482000,
        folder: "C:\\Users\\demo\\AppData\\Local\\Ahabal\\archive",
        documents: [
          {
            documentId: 4001,
            fileName: "4001 - החלטה בבקשה לצו ביניים.pdf",
            title: "החלטה בבקשה לצו ביניים",
            source: "החלטה",
            sizeBytes: 482000,
            downloadedAt: COLLECTED,
            lastError: null,
          },
        ],
      };
    }

    if (path.endsWith("/hearings")) {
      return {
        items: [],
        source: "protocol",
        sourceNote:
          "הדיונים נגזרים מהפרוטוקולים בתיק, ולכן מוצגים רק דיונים שכבר התקיימו ותועדו.",
        complete: false,
      };
    }
  }

  return undefined;
}

export function devApi(): Plugin {
  return {
    name: "ahabal-dev-api",
    // Dev only. It is never part of a build, so the shipped bundle has no path to it.
    apply: "serve",

    /**
     * Lets the dev server's stylesheets through the page's own CSP.
     *
     * index.html declares `style-src 'self'`, which is correct and stays exactly as it is
     * in every build: the shipped page loads its CSS as a file. Under `vite dev` the same
     * CSS arrives as injected <style> elements, so the browser refused all of it and the
     * application rendered as unstyled markup — with nothing to say so except a console
     * message that reads like a dozen others.
     *
     * The relaxation applies only to the HTML this dev server hands out. `apply: "serve"`
     * keeps the plugin out of `vite build` entirely, so the production policy cannot
     * inherit it.
     */
    transformIndexHtml(html) {
      return html.replace(
        "style-src 'self';",
        "style-src 'self' 'unsafe-inline'; worker-src 'self' blob:;",
      );
    },

    configureServer(server) {
      const handler: Connect.NextHandleFunction = async (request, response, next) => {
        const path = (request.url ?? "").split("?")[0];
        if (!path.startsWith("/api/")) return next();

        // The motion export is plain text, because the template's own line-by-line shape
        // is what reads it.
        if (path.endsWith("/export/motion")) {
          response.setHeader("Content-Type", "text/plain; charset=utf-8");
          response.end(
            "‏— נתוני הדגמה —\nבית המשפט: המחוזי בחיפה\nמספר תיק: 12345-05-26\n" +
              "השדות שאין להם מקור יחיד ומפורש נותרים ריקים בכוונה.\n",
          );
          return;
        }

        const sent = await readJson(request);
        const body = answer(request.method ?? "GET", path, sent);

        if (body === undefined) {
          response.statusCode = 404;
          response.setHeader("Content-Type", "application/json; charset=utf-8");
          // Says which route is missing rather than failing as a blank 404, so a screen
          // added later shows up here as a name instead of a silent empty state.
          response.end(JSON.stringify({ error: `אין נתוני הדגמה עבור ${path}` }));
          return;
        }

        response.setHeader("Content-Type", "application/json; charset=utf-8");
        response.end(JSON.stringify(body));
      };

      server.middlewares.use(handler);
    },
  };
}
