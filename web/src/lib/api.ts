/**
 * Typed access to the local API.
 *
 * The auth token is deliberately absent from this file. WebView2 attaches it to every
 * request in native code, so page script never holds it and cannot leak it. During
 * `npm run dev` there is no host at all and the calls simply fail — that is expected;
 * the SPA is exercised against the real host via the desktop shell.
 */

export interface Coded {
  code: number | null;
  label: string | null;
  /** Label when we know it, otherwise the raw number. Never a guess. */
  display: string;
  isKnown: boolean;
}

export interface TrackedCase {
  storageKey: string;
  display: string;
  nickname: string | null;
  /**
   * Which נט המשפט identity this case is reachable under, when it is known.
   *
   * A case appears in exactly one identity's list, so this is what decides who the portal
   * has to be acting as before the case can be opened at all. Absent for a case typed in
   * by hand, which is looked for as whichever identity is pinned.
   */
  portalIdentity?: string | null;
  portalIdentityLabel?: string | null;
  number: number | null;
  month: number | null;
  year: number | null;
  caseId: number | null;
  /**
   * The matter this case belongs to in the CRM, when the lawyer has said which.
   *
   * A cross-link and nothing else: the client, their ת.ז. and everything personal about
   * them stay in the CRM. Null for every case until someone sets it — nothing here can
   * derive it, and guessing would join a court file to the wrong client.
   */
  crmCaseId?: number | null;
  /** Marked by the lawyer; puts the case at the top of the list. Display only. */
  favorite?: boolean;
  addedAt: string;
  lastSyncedAt: string | null;
  /**
   * Why the last attempt to update this case brought nothing back.
   *
   * Null when it did. Not the same claim as lastSyncedAt and never collapsed into it: a
   * case both sources refused has been attempted, not updated.
   */
  lastSyncProblem: string | null;
  /**
   * Whether the automatic passes may update this case.
   *
   * Governs the startup run and the background sweep only. Opening a case and asking for
   * it is explicit and is always obeyed.
   */
  syncEnabled: boolean;
}

export interface Decision {
  decisionId: number;
  caseId: number | null;
  decisionNumber: string | null;
  name: string;
  signedAt: string | null;
  signedBy: string | null;
  type: Coded;
  privilege: Coded;
  isInstruction: boolean;
  isInProtocol: boolean;
  isCancelled: boolean;
  documentId: number | null;
}

export interface ProcessEntity {
  entityId: number;
  caseId: number | null;
  processGroupId: number | null;
  processNumber: number | null;
  entityType: Coded;
  displayName: string;
  date: string | null;
  isProcessOpening: boolean;
  documentType: Coded;
  documentId: number | null;
}

export interface Protocol {
  decisionId: number;
  caseId: number | null;
  sittingType: Coded;
  signedAt: string | null;
  signedBy: string | null;
  privilege: Coded;
  documentId: number | null;
}

export interface Hearing {
  id: string;
  source: "sittings" | "protocol" | "manual";
  startsAt: string;
  /** True when only the date is trustworthy — see Hearing.TimeIsApproximate on the server. */
  timeIsApproximate: boolean;
  sittingType: Coded;
  judge: string | null;
  documentId: number | null;
  caseStorageKey: string | null;
}

export interface HearingsResponse {
  items: Hearing[];
  source: string;
  /** One sentence naming which source the data came from, and what it therefore omits. */
  sourceNote: string;
  complete: boolean;
}

export interface DraftFile {
  id: string;
  /** The name from the user's machine. Storage names by id; this is for display. */
  originalName: string;
  sizeBytes: number;
  addedAt: string;
  contentType: string | null;
}

export interface SubmissionDraft {
  id: string;
  caseStorageKey: string | null;
  caseDisplay: string | null;
  submissionTaskId: string | null;
  documentTypeName: string | null;
  party: string | null;
  description: string | null;
  files: DraftFile[];
  createdAt: string;
  updatedAt: string;
  completedAs: string | null;
  completedAt: string | null;
}

export interface CaseSnapshot {
  caseDisplay: string;
  hasData: boolean;
  /** When the lists were last pulled from the server. Null means never. */
  syncedAt: string | null;
  decisions: Decision[];
  processes: ProcessEntity[];
  protocols: Protocol[];
  /** A sync already in flight, so a revisit joins it instead of starting another. */
  activeJobId: string | null;
  /** False when the lawyer has switched automatic updating off for this case. */
  syncEnabled: boolean;
  /**
   * Why the three API-fed lists are empty, when נט המשפט will not serve this case through
   * ממשק בתי תוכנה at all. Null when there is no such problem.
   */
  apiProblem: string | null;
  /**
   * How many of the documents the lists name are on this machine. Absent when the case could
   * not be counted — which is said as the lists say it, never as complete.
   */
  documents?: DocumentCoverage | null;
}

/**
 * How much of a case is on this machine: the documents its stored lists name, and how many of
 * them have been downloaded. Counted from disk.
 *
 * "עודכן" used to mean only that the lists had landed, while the files behind them were still
 * on נט המשפט. These are the numbers that let a screen say both facts.
 */
export interface DocumentCoverage {
  /** Documents named by the lists, from both sources. */
  known: number;
  /** Of those, how many are on this machine. */
  local: number;
  /** Of the rest, how many were tried and could not be downloaded. */
  failed: number;
  /** Whether נט המשפט's own screens were read for this case; null where they are not collected. */
  portalCollected: boolean | null;
  missing: number;
  complete: boolean;
}

/** The file behind a timeline entry, when it has one. */
export interface TimelineDocument {
  /** Which source serves it. The two are not interchangeable — see hasTextLayer. */
  source: "api" | "portal";
  documentId: number | null;
  /** The portal row's document postback argument. */
  key: string | null;
  folder: PortalFolder | null;
  target: string | null;
  argument: string | null;
  /** False for anything assembled from page images: nothing in it can be searched. */
  hasTextLayer: boolean;
  local: boolean;
  /** Why the last fetch failed, when one did. */
  problem: string | null;
  /** The document's attachments (נספחים) already on this machine. API documents only. */
  attachments?: TimelineAttachment[];
  /**
   * False until ממשק בתי תוכנה has answered for the attachments. An empty list means
   * "none" only when this is true — before that it means "not asked yet".
   */
  attachmentsChecked?: boolean;
  /** Why the last request for the attachments failed, when it did. */
  attachmentsProblem?: string | null;
  /** A portal document's attachments, as its folder screen listed them — fetched or not. */
  portalAttachments?: TimelinePortalAttachment[];
  /** Whether the screen's list was read at all. An empty list means "none" only when true. */
  portalAttachmentsRead?: boolean;
}

/** One attachment (נספח) of a portal document, as its folder screen lists it. */
export interface TimelinePortalAttachment {
  number: number;
  description: string | null;
  /** dd.mm.yyyy, as the screen gave it. */
  date: string | null;
  /** The postback argument that opens it, and its key in the archive. Null when it cannot be opened. */
  key: string | null;
  target: string | null;
  /** False when נט המשפט does not offer it for viewing. */
  published: boolean;
  local: boolean;
  problem: string | null;
  /** What it is when it is not a נספח — "תמליל הדיון" for a protocol's transcript. */
  label?: string | null;
}

/** One attachment (נספח) of a document, as the archive holds it. */
export interface TimelineAttachment {
  /** Which נספח it is, from 1. Also how it is asked for. */
  number: number;
  title: string | null;
  fileName: string;
  sizeBytes: number;
}

/** One thing that happened in a case, from whichever source knows about it. */
export interface TimelineItem {
  id: string;
  /** decision · process · protocol · plea · motion */
  kind: string;
  kindLabel: string;
  /** Null when no column could be read as a date. Never defaulted. */
  date: string | null;
  /** Which portal column the date was read from, for a portal row. */
  dateColumn: string | null;
  title: string;
  by: string | null;
  detail: string | null;
  source: "api" | "portal";
  collectedAt: string | null;
  document: TimelineDocument | null;
  /** The transcript of a protocol row נט המשפט shows without a document of its own. */
  transcripts?: TimelinePortalAttachment[];
  /** Whether that was read. An empty list means "none" only when true. */
  transcriptsRead?: boolean;
  /** Set on the surviving entry when both sources listed the same thing. */
  alsoIn: string | null;
  /**
   * The other lists this same file appears on.
   *
   * A decision is normally also an entity inside a process, and both name the same
   * document — so it arrives twice and is folded on the document id, which is an identity
   * rather than a resemblance.
   */
  alsoListedAs: string | null;
  /** The portal row exactly as drawn, under נט המשפט's own column ids. */
  fields: Record<string, string> | null;
  labels: Record<string, string> | null;
}

export interface TimelineKind {
  kind: string;
  label: string;
  count: number;
}

/**
 * What one source has to say for itself.
 *
 * Carried beside the entries and always carried: a merged list cannot show that half of it
 * is missing, because the rows that did arrive look like the whole answer.
 */
export interface TimelineSourceStatus {
  source: "api" | "portal";
  collected: boolean;
  updatedAt: string | null;
  problem: string | null;
}

export interface CaseTimeline {
  caseDisplay: string;
  items: TimelineItem[];
  kinds: TimelineKind[];
  api: TimelineSourceStatus;
  portalStatus: TimelineSourceStatus;
  withDocuments: number;
  localCopies: number;
  failedDocuments: number;
  undated: number;
}

/** Something that appeared in a case after this machine had already seen the case. */
export interface WhatsNewItem {
  id: string;
  kind: string;
  kindLabel: string;
  title: string;
  date: string | null;
  source: "api" | "portal";
  firstSeenAt: string;
  caseStorageKey: string;
  caseDisplay: string;
  caseName: string | null;
}

export interface WhatsNew {
  acknowledgedAt: string | null;
  /**
   * Whether any case has ever been read at all.
   *
   * "Nothing new since Tuesday" and "nothing has ever been synced" are both a count of
   * zero, and only the first one means the case files are quiet.
   */
  everSynced: boolean;
  count: number;
  items: WhatsNewItem[];
}

/**
 * The smart card, as the minute's look at the reader last saw it.
 *
 * Read from memory on the server: asking for it never touches the card, the reader or נט
 * המשפט. The only call that opens a PIN dialog is `api.card.unlock`, and only a button makes it.
 */
export interface CardState {
  /** False in demo mode, and before the shell has started watching the reader. */
  monitoring: boolean;
  certificateConfigured: boolean;
  cardInReader: boolean;
  /** A card is in, and the certificate chosen in settings is available from it. */
  certificateOnCard: boolean;
  unlocked: boolean;
  /** The chosen card is in, its code has not been entered, and nothing is asking for it now. */
  needsUnlock: boolean;
  /** "לא עכשיו" was pressed. Holds until the card is taken out and put back. */
  dismissed: boolean;
  /** The PIN dialogs are open right now. */
  unlocking: boolean;
  checkedAt: string | null;
  readerProblem: string | null;
  unlockProblem: string | null;
  /**
   * The first code was taken and ממשק בתי תוכנה is open — the cases sync from it — while the
   * site's half is still closed. Absent from a host older than this field.
   */
  courtUnlocked?: boolean;
  /** The last unlock stopped on something only the settings screen can supply. */
  unlockFixInSettings?: boolean;
}

/** The diagnostic recording behind the settings screen. */
export interface DiagnosticsState {
  recording: boolean;
  startedAt: string | null;
  /** When the recording switches itself off, if nobody does first. */
  endsAt: string | null;
  file: string | null;
  folder: string;
  files: { name: string; path: string; bytes: number; modified: string; current: boolean }[];
}

/** Something the application announced, kept so it can be read after the Windows notification is gone. */
export interface AppNotification {
  id: string;
  /** `watchDecisions` today. */
  kind: string;
  createdAt: string;
  title: string;
  caseDisplay: string | null;
  caseName: string | null;
  /** Where the event can be followed up inside the application. */
  route: string | null;
  /** A line per thing the event was about, at most five. */
  items: string[];
  /** How many things it was about — possibly more than `items` holds. */
  count: number;
  /** Null until somebody marks it as read. Never set by a clock. */
  readAt: string | null;
}

export interface NotificationList {
  unread: number;
  /** Newest first, at most 200. */
  items: AppNotification[];
}

export interface ArchivedDocument {
  documentId: number;
  fileName: string;
  title: string | null;
  source: string | null;
  sizeBytes: number;
  downloadedAt: string;
  lastError: string | null;
  attachments?: ArchivedAttachment[];
  attachmentsCheckedAt?: string | null;
  attachmentsError?: string | null;
}

export interface ArchivedAttachment {
  number: number;
  documentId: number | null;
  fileName: string;
  title: string | null;
  sizeBytes: number;
}

export interface ArchiveState {
  lastSyncedAt: string | null;
  downloadedCount: number;
  failedCount: number;
  sizeBytes: number;
  folder: string;
  documents: ArchivedDocument[];
}

export interface SyncJob {
  id: string;
  caseStorageKey: string;
  stage: string;
  completed: number;
  total: number;
  currentItem: string | null;
  /**
   * What the portal half is doing, reported separately from the API half.
   *
   * The two run at the same time, and one line written by both would flicker between a
   * document count and a screen name several times a second, saying nothing.
   */
  portalStage: string | null;
  /**
   * `paused`: never started, because the card it needs is not in the reader. Not a failure of
   * the case — nothing is recorded against it — and `error` says why.
   */
  status: "running" | "done" | "cancelled" | "failed" | "paused";
  error: string | null;
  /**
   * Something worth knowing about a job that nonetheless succeeded.
   *
   * An error is work that did not happen; a note is work that happened differently. A case
   * the API refuses but the portal serves is the case in point, and reporting it as a
   * failure paints a working case red.
   */
  note: string | null;
  startedAt: string;
  finishedAt: string | null;
  percent: number;
}

export interface ListResponse<T> {
  items: T[];
  /** The server answered 1868 — a valid query that matched nothing. Not an error. */
  empty: boolean;
}

/** A service that rejects every payload with 2627. Rendered as a "טרם זמין" panel. */
export interface LockedFeatureInfo {
  locked: true;
  service?: string;
  operation?: string;
  reason: string;
}

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
    readonly code?: string,
    readonly detail?: string,
  ) {
    super(message);
    this.name = "ApiError";
  }
}

/** Thrown for 423 so callers can branch to the locked-feature panel. */
export class LockedError extends ApiError {
  constructor(readonly info: LockedFeatureInfo) {
    super(info.reason, 423);
    this.name = "LockedError";
  }
}

/** Thrown for 503 — the smart card is missing, locked, or not yet configured. */
export class CardError extends ApiError {
  constructor(message: string) {
    super(message, 503);
    this.name = "CardError";
  }
}

/**
 * Thrown for 409 `notInThisMode` — something only the card's API gives, asked of an
 * installation that works through national identity.
 *
 * Deliberately not a CardError: that one tells the lawyer to insert a card, and this
 * installation chose to work without one. It reaches `useApi` as a plain error carrying its
 * own sentence, which says the item is not available in this mode.
 */
export class ModeUnavailableError extends ApiError {
  constructor(message: string) {
    super(message, 409, "notInThisMode");
    this.name = "ModeUnavailableError";
  }
}

/** How an installation reaches נט המשפט. */
export type AuthMode = "card" | "nationalId";

/** What the last national-identity sign-in window in this run showed. */
export interface NationalIdSession {
  /** "SignedIn" · "SignInRequired" · "Unknown". */
  state: string;
  /** One sentence, from the server, that can be shown as it is. */
  reason: string;
  landingRoot: string | null;
  checkedAt: string;
  /** True only on a verified root with the identity selector present. */
  signedIn: boolean;
}

export interface AuthStatus {
  /** The saved choice. */
  mode: AuthMode | null;
  setupComplete: boolean;
  /** The mode this run's portal engine was built for. */
  runningMode: AuthMode | null;
  /** The saved choice differs from the engine that is running. */
  restartRequired: boolean;
  signedInAt: string | null;
  /** The sign-in window is open. */
  signingIn: boolean;
  /** Null until a sign-in window has closed in this run. */
  session: NationalIdSession | null;
  /** נט המשפט asked for the sign-in again since the last one. */
  signInRequired: boolean;
  /** The last window that came back, from any run — history, never a session. */
  lastSignIn: { at: string; state: string; reason: string; landingRoot: string | null } | null;
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response;
  try {
    response = await fetch(`/api${path}`, {
      ...init,
      headers: { "Content-Type": "application/json", ...init?.headers },
    });
  } catch {
    throw new ApiError("לא ניתן להתחבר לשירות המקומי של התוכנה.", 0);
  }

  if (response.status === 204) return undefined as T;

  const body = await response.json().catch(() => null);

  if (!response.ok) {
    if (response.status === 423) throw new LockedError(body as LockedFeatureInfo);
    if (response.status === 409 && body?.code === "notInThisMode") {
      throw new ModeUnavailableError(body.error ?? "לא זמין כשהתוכנה עובדת בהזדהות לאומית.");
    }
    if (response.status === 503) throw new CardError(body?.error ?? "הכרטיס החכם אינו זמין.");
    throw new ApiError(
      body?.error ?? `הבקשה נכשלה (${response.status}).`,
      response.status,
      body?.code,
      body?.detail,
    );
  }

  return body as T;
}

export const api = {
  health: () =>
    request<{
      version: string;
      trackedCases: number;
      demo: boolean;
      /** "card" · "nationalId" · null while nothing has been chosen. */
      authMode: string | null;
      /**
       * Whether this installation's way into נט המשפט is set up — a certificate in card mode, a
       * completed sign-in in national-identity mode. Decided on the server.
       */
      setupComplete: boolean;
    }>("/health"),

  features: () =>
    request<
      { service: string; operation: string; available: boolean; reason: string | null }[]
    >("/features"),

  cases: {
    list: () => request<TrackedCase[]>("/cases"),

    /** How much of each case is on this machine, by storage key. Disk only. */
    coverage: () => request<Record<string, DocumentCoverage>>("/cases/coverage"),

    add: (
      caseNumber: string,
      nickname?: string,
      identity?: { value: string; label: string } | null,
    ) =>
      request<TrackedCase>("/cases", {
        method: "POST",
        body: JSON.stringify({
          caseNumber,
          nickname,
          portalIdentity: identity?.value ?? null,
          portalIdentityLabel: identity?.label ?? null,
        }),
      }),

    /**
     * Links the case to its matter in the CRM, or clears the link.
     *
     * Typed in, because nothing here can derive it: a court case number says nothing about
     * which client's matter it belongs to, and the CRM is the only system that knows.
     */
    setCrmCaseId: (storageKey: string, crmCaseId: number | null) =>
      request<TrackedCase>(`/cases/${encodeURIComponent(storageKey)}/crm-case-id`, {
        method: "PUT",
        body: JSON.stringify({ crmCaseId }),
      }),

    /** Sets which נט המשפט identity this case is opened under. */
    setIdentity: (storageKey: string, identity: { value: string; label: string } | null) =>
      request<TrackedCase>(`/cases/${encodeURIComponent(storageKey)}/identity`, {
        method: "PUT",
        body: JSON.stringify({
          portalIdentity: identity?.value ?? null,
          portalIdentityLabel: identity?.label ?? null,
        }),
      }),

    /**
     * The case, in the shape a motion is drafted from.
     *
     * Text rather than JSON: the template's own line-by-line shape is what reads it, and
     * round-tripping it through a structure would only invite a second formatter.
     */
    exportMotion: async (storageKey: string): Promise<string> => {
      const response = await fetch(
        `/api/cases/${encodeURIComponent(storageKey)}/export/motion`,
      );

      if (!response.ok) {
        const body = await response.json().catch(() => null);
        throw new ApiError(body?.error ?? "הייצוא נכשל.", response.status);
      }

      return response.text();
    },

    /** The same, as a URL — so "save as" hands the file over without JS touching it. */
    exportMotionUrl: (storageKey: string) =>
      `/api/cases/${encodeURIComponent(storageKey)}/export/motion`,

    remove: (storageKey: string) =>
      request<void>(`/cases/${encodeURIComponent(storageKey)}`, { method: "DELETE" }),

    decisions: (key: string) =>
      request<ListResponse<Decision>>(`/cases/${encodeURIComponent(key)}/decisions`),

    processes: (key: string) =>
      request<ListResponse<ProcessEntity>>(`/cases/${encodeURIComponent(key)}/processes`),

    protocols: (key: string) =>
      request<ListResponse<Protocol>>(`/cases/${encodeURIComponent(key)}/protocols`),

    hearings: (key: string) =>
      request<HearingsResponse>(`/cases/${encodeURIComponent(key)}/hearings`),

    /** Everything the case screen needs, straight off the disk. Milliseconds. */
    snapshot: (key: string) =>
      request<CaseSnapshot>(`/cases/${encodeURIComponent(key)}/snapshot`),

    /**
     * Everything in the case, from both sources, in one order.
     *
     * The merge is the server's because its rules are the part that can be wrong: which
     * column a date was read from, when two entries are the same entry, what happens to a
     * row nothing could date. Those are decisions about a court file, and they belong
     * where they can be tested rather than spread across a screen.
     */
    timeline: (key: string) =>
      request<CaseTimeline>(`/cases/${encodeURIComponent(key)}/timeline`),

    archive: (key: string) =>
      request<ArchiveState>(`/cases/${encodeURIComponent(key)}/archive`),

    /**
     * Turns automatic updating on or off for one case.
     *
     * The switch governs the passes nobody asked for. "Update now" keeps working either
     * way — a switch that also disabled the button in front of you would be a trap.
     */
    setFavorite: (storageKey: string, favorite: boolean) =>
      request<TrackedCase>(`/cases/${encodeURIComponent(storageKey)}/favorite`, {
        method: "PUT",
        body: JSON.stringify({ favorite }),
      }),

    setSyncEnabled: (storageKey: string, enabled: boolean) =>
      request<TrackedCase>(`/cases/${encodeURIComponent(storageKey)}/sync-enabled`, {
        method: "PUT",
        body: JSON.stringify({ enabled }),
      }),

    /**
     * Updates every case that is switched on, now.
     *
     * Separate from the startup setting: that describes future launches, and says nothing
     * about the button someone has just pressed.
     */
    syncAll: () =>
      request<{ started: boolean; id?: string; total?: number; reason?: string }>(
        "/cases/sync-all",
        { method: "POST" },
      ),

    /**
     * Which of the card's identities can see a case number.
     *
     * `live: false` reads only the case lists already on the disk — instant, no card, no
     * navigation, no PIN — and answers most numbers, because most of them came off a list
     * this machine has already collected.
     *
     * `live: true` runs the expensive half: switch identity, re-read the list, once per
     * identity. It costs a PIN and about a minute and a half, so it happens only when
     * somebody presses the button that says so.
     */
    probe: (caseNumber: string, live: boolean) =>
      request<CaseProbe>("/cases/probe", {
        method: "POST",
        body: JSON.stringify({ caseNumber, live }),
      }),

    /** Returns immediately; the sync itself runs for minutes. Poll via jobs.get. */
    sync: (key: string, force = false, priority = false) =>
      request<SyncJob>(
        `/cases/${encodeURIComponent(key)}/sync?force=${force}` + (priority ? "&priority=true" : ""),
        { method: "POST" },
      ),

    openArchive: (key: string) =>
      request<{ folder: string }>(`/cases/${encodeURIComponent(key)}/archive/open`, { method: "POST" }),

    deleteArchive: (key: string) =>
      request<void>(`/cases/${encodeURIComponent(key)}/archive`, { method: "DELETE" }),

    pleas: (key: string) => request<never>(`/cases/${encodeURIComponent(key)}/pleas`),
    sittings: (key: string) => request<never>(`/cases/${encodeURIComponent(key)}/sittings`),
    submissions: (key: string) => request<never>(`/cases/${encodeURIComponent(key)}/submissions`),
  },

  /**
   * What has arrived since the lawyer last said they had read it.
   *
   * Read entirely from disk. The syncs record what they brought in as they finish; this
   * only collects and orders it, so opening the screen never reaches נט המשפט.
   */
  whatsNew: {
    get: () => request<WhatsNew>("/whats-new"),

    /** Marks everything currently listed as read. */
    ack: () => request<{ acknowledgedAt: string }>("/whats-new/ack", { method: "POST" }),
  },

  card: {
    status: () => request<CardState>("/card"),

    /**
     * Opens both PIN dialogs, one after the other, and syncs every case once the card is open.
     *
     * Resolves when the dialogs have been answered or abandoned, which can take a minute.
     * Rejects with a CardError when the chosen card is not in the reader.
     */
    unlock: () => request<CardState>("/card/unlock", { method: "POST" }),

    /** "לא עכשיו" — until the card is taken out and put back. */
    dismiss: () => request<CardState>("/card/dismiss", { method: "POST" }),
  },

  /**
   * A diagnostic recording: switched on by the lawyer, run while the problem happens, sent to
   * whoever is helping. Local only — nothing here contacts a server.
   */
  diagnostics: {
    status: () => request<DiagnosticsState>("/diagnostics"),
    start: () => request<DiagnosticsState>("/diagnostics/start", { method: "POST" }),
    stop: () => request<DiagnosticsState>("/diagnostics/stop", { method: "POST" }),
    /** Opens Explorer on the newest recording, selected. */
    open: () => request<{ file: string }>("/diagnostics/open", { method: "POST" }),
  },

  notifications: {
    list: () => request<NotificationList>("/notifications"),

    /** Marks one as read, or every one when no id is given. Returns the list as it now stands. */
    markRead: (id?: string) =>
      request<NotificationList>("/notifications/read", {
        method: "POST",
        body: JSON.stringify(id ? { id } : {}),
      }),
  },

  /**
   * Cases followed through the published record, with no card and no identity.
   *
   * Separate from `cases` throughout, and additively: nothing here changes what an existing
   * endpoint returns, because a consumer that asked for the practice's own cases did not ask
   * for cases the lawyer has no standing in.
   */
  watched: {
    list: () => request<WatchedCase[]>("/watched"),

    add: (caseNumber: string, nickname?: string, note?: string) =>
      request<WatchedCase>("/watched", {
        method: "POST",
        body: JSON.stringify({ caseNumber, nickname, note }),
      }),

    remove: (storageKey: string) =>
      request<void>(`/watched/${encodeURIComponent(storageKey)}`, { method: "DELETE" }),

    setEnabled: (storageKey: string, enabled: boolean) =>
      request<{ storageKey: string; enabled: boolean }>(
        `/watched/${encodeURIComponent(storageKey)}/enabled`,
        { method: "PUT", body: JSON.stringify({ enabled }) },
      ),

    /** Returns immediately; the check runs as a job and shows in the status strip. */
    check: (storageKey: string) =>
      request<SyncJob>(`/watched/${encodeURIComponent(storageKey)}/check`, { method: "POST" }),

    checkAll: () =>
      request<{ started?: boolean; reason?: string }>("/watched/check-all", { method: "POST" }),

    decisions: (storageKey: string) =>
      request<WatchedDecisions>(`/watched/${encodeURIComponent(storageKey)}/decisions`),

    /**
     * Fetches one published decision to this machine. Returns immediately.
     *
     * The route re-runs the case search, clicks the row and pulls the pages four at a time,
     * so it is a job like every other document fetch and shows in the status strip.
     */
    fetchDocument: (storageKey: string, decisionId: string) =>
      request<SyncJob>(
        `/watched/${encodeURIComponent(storageKey)}/decisions/${encodeURIComponent(decisionId)}/fetch`,
        { method: "POST" },
      ),

    /**
     * Where the bytes of an already-fetched decision are served from.
     *
     * A URL rather than a fetch, because the viewer opens it directly. It never reaches the
     * site: a document that is not on this machine answers 404, not a download.
     */
    documentUrl: (storageKey: string, decisionId: string) =>
      `/api/watched/${encodeURIComponent(storageKey)}/decisions/${encodeURIComponent(decisionId)}/content`,

    /**
     * Every anonymous look this machine has taken at the public site.
     *
     * The half of the obligation that survives nobody watching the screen: a watch runs on a
     * timer, at moments chosen by the clock, so a banner alone cannot be the whole of it.
     */
    log: (limit = 100) =>
      request<{ file: string; entries: PublicAccessEntry[] }>(`/watched/log?limit=${limit}`),
  },

  /** The Claude skill shipped inside the application. Disk only. */
  claudeSkill: {
    status: () => request<ClaudeSkillStatus>("/claude-skill"),
    install: () => request<ClaudeSkillStatus>("/claude-skill/install", { method: "POST" }),
    remove: () => request<ClaudeSkillStatus>("/claude-skill", { method: "DELETE" }),
  },

  jobs: {
    /**
     * Every sync this launch has run, with its status.
     *
     * Read by the case list so it can notice a sync finishing. It used to read `/api/cases`
     * once when the screen mounted and never again, so a sync that completed while the list
     * was open left every card saying "טרם עודכן" under a banner announcing it had finished.
     */
    list: () => request<SyncJob[]>("/jobs"),

    get: (id: string) => request<SyncJob>(`/jobs/${encodeURIComponent(id)}`),

    /**
     * What is running, what is not yet current, and when the last sync ended — in one call.
     *
     * The single source the status strip and the case cards both read, so that they cannot
     * disagree with each other about the same moment.
     */
    status: () => request<SyncStatus>("/sync/status"),
    cancel: (id: string) =>
      request<{ cancelled: boolean }>(`/jobs/${encodeURIComponent(id)}/cancel`, { method: "POST" }),
  },

  documents: {
    /** The viewer points an iframe at this; bytes never cross the JS bridge. */
    contentUrl: (documentId: number) => `/api/documents/${documentId}/content`,

    /** One attachment of a document, from the case's archive. Disk only. */
    attachmentUrl: (storageKey: string, documentId: number, number: number) =>
      `/api/cases/${encodeURIComponent(storageKey)}/documents/${documentId}/attachments/${number}/content`,

    /**
     * Whether the document is already on disk. Instant, and it decides whether the
     * viewer can mount straight away or has to warn about a minute-long fetch.
     */
    status: (documentId: number) =>
      request<{ local: boolean; fileName: string }>(`/documents/${documentId}/status`),
  },

  submissions: {
    list: () => request<SubmissionDraft[]>("/submissions/drafts"),

    save: (draft: SubmissionDraft) =>
      request<SubmissionDraft>(`/submissions/drafts/${encodeURIComponent(draft.id)}`, {
        method: "PUT",
        body: JSON.stringify(draft),
      }),

    /** The terminal step while CaseSubmissionSI is locked. */
    buildPackage: (id: string) =>
      request<{ directory: string; files: string[] }>(
        `/submissions/drafts/${encodeURIComponent(id)}/package`,
        { method: "POST" },
      ),


    /**
     * Attaches files. Sent as multipart rather than JSON: the picker and a drop both hand
     * over File objects, and a web page is never given a path to send.
     */
    addFiles: async (draftId: string, files: FileList): Promise<DraftFile[]> => {
      const body = new FormData();
      for (const file of Array.from(files)) body.append("files", file, file.name);

      // Content-Type is deliberately unset: the browser has to add the multipart
      // boundary itself, and setting the header by hand strips it.
      const response = await fetch(
        `/api/submissions/drafts/${encodeURIComponent(draftId)}/files`,
        { method: "POST", body },
      );

      const payload = await response.json().catch(() => null);
      if (!response.ok) {
        throw new ApiError(payload?.error ?? "צירוף הקבצים נכשל.", response.status);
      }
      return payload.files as DraftFile[];
    },

    removeFile: async (draftId: string, fileId: string): Promise<DraftFile[]> => {
      const result = await request<{ files: DraftFile[] }>(
        `/submissions/drafts/${encodeURIComponent(draftId)}/files/${encodeURIComponent(fileId)}`,
        { method: "DELETE" },
      );
      return result.files;
    },
  },

  portal: {
    /**
     * What the portal has already given us, read from disk.
     *
     * There is deliberately no "collect now" here. Collection runs as the second phase of
     * a case sync, because the portal rate-limits: eight automated runs in ninety minutes
     * ended with every navigation refused. A button that collected on demand would let a
     * user trip that without knowing they had.
     */
    snapshot: () => request<PortalSnapshot>("/portal/snapshot"),

    /**
     * The identities this card can act as.
     *
     * Read live, because the list belongs to נט המשפט and nothing on disk can be trusted
     * to still match it. It costs a navigation, so it is asked for when the picker is
     * opened rather than on every render.
     */
    identities: () =>
      request<{ identities: PortalIdentity[]; selected: string | null; collectedAt: string }>(
        "/portal/identities",
        { method: "POST" },
      ),

    /** Adds every case נט המשפט lists to the tracked set. */
    trackAll: () =>
      request<{ added: string[]; skipped: string[]; syncOff: string[]; total: number }>("/portal/track-all", {
        method: "POST",
      }),

    /**
     * Collects the case list of every identity the card carries, in one pass.
     *
     * A collection can only see one identity's list, so with three identities a lawyer had
     * to pin each one and sync again to find the rest. This walks all of them and stamps
     * each case with the identity it was listed under.
     */
    collectAllIdentities: () =>
      request<{
        identities: {
          value: string;
          label: string;
          outcome: string;
          listed: number;
          added: number;
          problem: string | null;
        }[];
        added: string[];
        /** Added, but left without automatic updating — beyond the newest twenty. */
        syncOff: string[];
        total: number;
      }>("/portal/collect-all-identities", { method: "POST" }),

    /**
     * Documents behind the portal's plea and motion lists.
     *
     * These arrive as page images and are assembled into a PDF on the way to disk — see
     * PngPdfWriter. Fetching is explicit, per document: the route runs a full navigation
     * through נט המשפט, and keeping court documents on a machine is the lawyer's decision
     * rather than a default.
     */
    documents: {
      status: (storageKey: string, key: string) =>
        request<PortalDocumentStatus>(
          `/portal/documents/status?storageKey=${encodeURIComponent(storageKey)}` +
            `&key=${encodeURIComponent(key)}`,
        ),

      fetch: (storageKey: string, doc: PortalDocumentRef) =>
        request<SyncJob>(
          `/portal/documents/fetch?storageKey=${encodeURIComponent(storageKey)}` +
            `&key=${encodeURIComponent(doc.key)}` +
            `&folder=${encodeURIComponent(doc.folder)}` +
            `&target=${encodeURIComponent(doc.target)}` +
            `&argument=${encodeURIComponent(doc.argument)}` +
            `&title=${encodeURIComponent(doc.title ?? "")}`,
          { method: "POST" },
        ),

      /** The viewer points an iframe here; bytes never cross the JS bridge. */
      contentUrl: (storageKey: string, key: string) =>
        `/api/portal/documents/content?storageKey=${encodeURIComponent(storageKey)}` +
        `&key=${encodeURIComponent(key)}`,
    },
  },

  settings: {
    get: () => request<AppSettings>("/settings"),
    put: (settings: AppSettings) =>
      request<{ saved: boolean; restartRequiredForPort: boolean }>("/settings", {
        method: "PUT",
        body: JSON.stringify(settings),
      }),

    /**
     * What the read surface is actually doing, as opposed to what was asked for.
     *
     * The two can disagree — a port held by another program, a feature switched on with no
     * key minted — and a setting that reads "on" over a surface answering nothing is exactly
     * the kind of silent failure this application refuses to ship.
     */
    localApi: () => request<LocalApiState>("/settings/local-api"),

    /**
     * Mints a new integration key, replacing any previous one.
     *
     * Generated on the server: page script is the one place in this application that keys
     * deliberately never reach. Replacing a key is how it is revoked, and the old value
     * stops being accepted the moment this returns.
     */
    mintLocalApiToken: () =>
      request<{ token: string }>("/settings/local-api/token", { method: "POST" }),

    revokeLocalApiToken: () =>
      request<{ revoked: boolean }>("/settings/local-api/token", { method: "DELETE" }),
  },

  /**
   * The update channel.
   *
   * `get` reads memory and two small files and contacts nobody, so a screen may poll it as
   * often as it likes — which matters, because every actual contact with the release host is
   * something the user is shown, and an indicator that appeared on a timer would be noise
   * rather than information.
   */
  updates: {
    get: () => request<UpdateSnapshot>("/updates"),

    /** Every contact this machine has made with the release host, newest first. */
    log: (limit = 50) =>
      request<{ file: string; entries: UpdateAccess[] }>(`/updates/log?limit=${limit}`),

    /** Contacts the server now. The one call here that does. */
    check: () => request<UpdateSnapshot>("/updates/check", { method: "POST" }),

    /** SC 2.2.3: the user decides when a transfer stops. Nothing installed is touched. */
    cancel: () => request<{ cancelled: boolean }>("/updates/cancel", { method: "POST" }),

    /** Throws away a downloaded version without installing it. */
    discard: () =>
      request<{ discarded: string | null; snapshot: UpdateSnapshot }>("/updates/staged", {
        method: "DELETE",
      }),

    /** Closes and reopens the application, installing the downloaded version on the way. */
    restart: () => request<{ restarting: boolean }>("/updates/restart", { method: "POST" }),

    /** The "what changed" note for the running version has been shown. Contacts nobody. */
    releaseNotesSeen: () =>
      request<{ seen: string }>("/updates/release-notes/seen", { method: "POST" }),
  },

  /**
   * The first four minutes: where the program sits, and where what it collects goes.
   *
   * Two questions that used to be one. The program can live in the Downloads folder and
   * still work; the archive must not follow it there, so the two are resolved separately
   * and asked separately.
   */
  /**
   * How this installation reaches נט המשפט, and the national-identity sign-in.
   *
   * Nothing here contacts נט המשפט except `signIn`, and that only opens a window the lawyer
   * signs in to themselves — never on its own, and never from a timer.
   */
  auth: {
    get: () => request<AuthStatus>("/auth"),

    /** Saves the choice. `restartRequired` says whether it waits for the next launch. */
    setMode: (mode: AuthMode) =>
      request<{ mode: AuthMode | null; setupComplete: boolean; restartRequired: boolean }>(
        "/auth/mode",
        { method: "POST", body: JSON.stringify({ mode }) },
      ),

    /**
     * Opens the sign-in window and returns at once; poll `get` for `signingIn` and `session`.
     * Rejects with a ModeUnavailableError when this run is not in national-identity mode.
     */
    signIn: () =>
      request<{ started: boolean; signingIn: boolean; reason: string | null }>("/auth/sign-in", {
        method: "POST",
      }),
  },

  setup: {
    dataLocation: () => request<DataLocation>("/setup/data-location"),

    /** Records where the archive goes. Takes effect on the next launch — see restartRequired. */
    setDataLocation: (root: string) =>
      request<{ saved: boolean; root: string; restartRequired: boolean }>(
        "/setup/data-location",
        { method: "PUT", body: JSON.stringify({ root }) },
      ),

    /**
     * The Windows folder picker.
     *
     * A dialog rather than a text field: a mistyped path is either refused, which reads as
     * the choice being ignored, or accepted and wrong — which puts a court archive somewhere
     * nobody looks.
     */
    pickFolder: (startAt?: string) =>
      request<{ cancelled: boolean; path: string | null }>("/setup/pick-folder", {
        method: "POST",
        body: JSON.stringify({ startAt: startAt ?? null }),
      }),

    appLocation: () => request<AppLocationInfo>("/setup/app-location"),

    /**
     * Which installation the setup program was asked for. Null for an install that did not
     * come from it (the old zip), whose wizard shows every step.
     */
    mode: () => request<{ mode: SetupMode | null }>("/setup/mode"),

    /** Copies the program to the recommended folder, makes shortcuts, and reopens it there. */
    install: () =>
      request<{ installed: boolean; executable: string }>("/setup/install", { method: "POST" }),
  },

  certificates: () =>
    request<
      {
        thumbprint: string;
        subject: string;
        issuer: string;
        notAfter: string;
        isExpired: boolean;
        daysUntilExpiry: number;
        idNumber: string | null;
        /** The person, from the subject's own name components — not the whole DN. */
        displayName: string;
        /** What the certificate is for: the only thing separating a card's two. */
        purpose: string;
        /** The tail of the thumbprint, to separate two that are otherwise identical. */
        shortThumbprint: string;
        /** False for the signing-only sibling, which cannot complete a TLS handshake. */
        supportsClientAuthentication: boolean;
      }[]
    >("/certificates"),
};

export interface PortalHearing {
  caseNumber: string;
  caseName: string | null;
  court: string | null;
  sittingType: string | null;
  judge: string | null;
  status: string | null;
  videoConference: string | null;
  /** Null when the portal's date could not be read as one; rawDate then holds its text. */
  startsAt: string | null;
  rawDate: string;
  rawTime: string | null;
  collectedAt: string;
}

export interface PortalCase {
  caseNumber: string;
  caseName: string | null;
  caseType: string | null;
  subject: string | null;
  court: string | null;
  status: string | null;
  collectedAt: string;
}

export interface PortalRow {
  /** Cell values keyed by the grid's own column id. */
  fields: Record<string, string>;
  /** The Hebrew label for each column id. */
  labels: Record<string, string>;
  actions: Record<string, { target: string; argument: string }>;
}

/**
 * A list kept in the shape the portal drew it.
 *
 * Pleas and motions are not mapped onto fields chosen here: their columns have not been
 * catalogued, and a mapping written against columns nobody has read is how a "תאריך הגשה"
 * ends up labelled "תאריך החלטה" — a mislabelling that looks like data. The headers travel
 * with the rows, so what is shown is what נט המשפט called it.
 */
export interface PortalTable {
  what: string;
  headers: string[];
  rows: PortalRow[];
  total: number | null;
  problem: string | null;
  collectedAt: string;
}

export interface PortalSitting {
  date: string;
  startTime: string | null;
  finishTime: string | null;
  sittingType: string | null;
  status: string | null;
  judges: string | null;
  pleaMotionNumber: string | null;
  postponedReason: string | null;
  hasProtocol: boolean;
  /** Null when the portal's date would not parse; `date` then holds its text. */
  startsAt: string | null;
  collectedAt: string;
}

/** What one identity's case list had to say about a number. */
export interface IdentityProbe {
  value: string;
  label: string;
  /** The case is in this identity's list. */
  found: boolean;
  /**
   * Why this identity could not be asked.
   *
   * Separate from `found`, because "asked, not there" and "could not ask" are different
   * facts and only the second one might change on a retry. Collapsing them is how "the case
   * does not exist" gets said about a screen that failed to load.
   */
  problem: string | null;
}

/** Where a case number lives: which of the card's identities can see it, if any. */
export interface CaseProbe {
  /** The number as a lawyer writes it, once normalised. */
  display: string;
  /** The same number as the archive stores it, with a four-digit year. */
  storageKey: string;
  alreadyTracked: boolean;
  /** A live search actually ran, rather than only the disk being read. */
  searched: boolean;
  perIdentity: IdentityProbe[];
  /**
   * The one identity that can see it — set only when exactly one can.
   *
   * Null when two of them list it. That is not a tie to break: נט המשפט warns that choosing
   * a standing "עשויה להשפיע/לשנות את זהותך באתר", so a wrong guess does not fail, it
   * succeeds as somebody else.
   */
  identity: string | null;
  identityLabel: string | null;
}

/**
 * A case followed through the published record, with no standing in it.
 *
 * Not a TrackedCase with a flag. A tracked case is read with the smart card under an
 * identity and holds the whole court file; this is read by a browser carrying no certificate
 * and holds only what נט המשפט publishes to everybody. Different guarantees, different list.
 */
export interface WatchedCase {
  storageKey: string;
  display: string;
  /** The reader's own name for it, shown before anything the site returns. */
  nickname: string | null;
  /** Why they are watching. Stays on this machine. */
  note: string | null;
  /** The site's own name for the case, once a read has produced one. */
  caseName: string | null;
  court: string | null;
  addedAt: string;
  /**
   * When the site last actually delivered this case.
   *
   * Null after a check that failed, deliberately: a stamp is a promise, and dating a case
   * nobody managed to read would put "checked today" over an empty file.
   */
  lastCheckedAt: string | null;
  lastProblem: string | null;
  decisionCount: number;
  enabled: boolean;
}

/** One recorded look at the public site. */
export interface PublicAccessEntry {
  at: string;
  caseNumber: string;
  outcome: string;
  decisions: number;
}

/** A published decision that has been fetched to this machine. */
export interface WatchedDecisionFile {
  fileName: string;
  pages: number;
  sizeBytes: number;
  downloadedAt: string;
  sha256: string | null;
  /**
   * Always false, and carried rather than inferred from the source's name.
   *
   * The public viewer returns rendered pictures of pages, so nothing in these files can be
   * searched, copied or read aloud — and a reader who assumes otherwise gets silence.
   */
  hasTextLayer: boolean;
}

/** One published decision, in the site's own column names. */
export interface WatchedDecision {
  id: string;
  fields: Record<string, string>;
  /** The Hebrew header the site drew over each column. */
  labels: Record<string, string>;
  /** When this machine first saw it — which is not when it was given. */
  firstSeenAt: string;
  /**
   * Whether the published row offered a document at all.
   *
   * Said rather than inferred from the file being absent: a decision published with nothing
   * attached and one nobody has fetched yet are different facts, and only one is worth a
   * button.
   */
  hasDocument: boolean;
  /** The file, once it is here. */
  document: WatchedDecisionFile | null;
  /** Why the last fetch failed, so the button can be offered again with a reason. */
  problem: string | null;
  /**
   * Whether a watch pass will try the failed document again by itself.
   *
   * Optional because an application older than the retry does not send it, and absent must
   * read as "no" — never as a promise that something will happen.
   */
  retrying?: boolean;
}

export interface WatchedDecisions {
  storageKey: string;
  display: string;
  caseName: string | null;
  court: string | null;
  headers: string[];
  /**
   * Whether this machine has ever read the case successfully.
   *
   * Never inferred from the count. Zero decisions and never having managed to look are the
   * same number and completely different facts.
   */
  collected: boolean;
  collectedAt: string | null;
  problem: string | null;
  decisions: WatchedDecision[];
}

/** Which kind of job is running. */
export type SyncKind =
  | "case"
  | "document"
  | "allCases"
  | "sweep"
  | "watch"
  | "watchAll"
  | "watchDocument";

/** What is running right now, in the words the strip shows. */
export interface RunningSync {
  jobId: string;
  kind: SyncKind;
  caseStorageKey: string | null;
  /**
   * The case this is about, as a lawyer writes it.
   *
   * The two background kinds walk every case and belong to none, so what they name here is
   * whichever one they have reached. That is why the strip has to say they are background
   * work: an unframed "תיק X" is read as a statement about the case on screen, and the case
   * on screen is very likely a different one.
   */
  caseDisplay: string | null;
  stage: string;
  portalStage: string | null;
  currentItem: string | null;
  completed: number;
  total: number;
}

/** The pass over every tracked case, while one is running. */
export interface PassProgress {
  completed: number;
  total: number;
  currentItem: string | null;
}

/**
 * The tracked list counted by how current it is.
 *
 * Three buckets and not two: "nobody has asked yet" and "somebody asked and נט המשפט would
 * not say" are different facts about a case, and only one of them is worth retrying.
 *
 * The first three count only cases that update by themselves; `off` counts the rest, so a
 * list of 180 cases left off by the newest-20 limit is not read as 180 cases waiting.
 */
export interface CaseTotals {
  total: number;
  synced: number;
  neverSynced: number;
  failed: number;
  /** Cases with automatic updating switched off, whatever state they are in. */
  off: number;
  /**
   * Of `synced`, the cases whose lists are in but some of whose documents are not yet on this
   * machine. A subset, not another bucket.
   */
  incomplete?: number;
}

/**
 * Everything the one status strip shows, from one poll.
 *
 * One endpoint rather than three, and that is the point of it. The strip, the case list and
 * each card used to read `/api/jobs`, `/api/jobs/sweep` and the case snapshot on three
 * different timers, so two of them could always be a poll apart — which is how the strip
 * came to say "מעודכן מהשרת · הסנכרון הסתיים בשעה 17:26" over cards that all read
 * "טרם עודכן", including the case the strip had just named.
 */
export interface SyncStatus {
  running: RunningSync | null;
  pass: PassProgress | null;
  /** Storage keys of every case something is running for, so a card can mark itself. */
  runningCases: string[];
  cases: CaseTotals;
  /** When the last case sync or pass ended — not the last document fetch or sweep. */
  lastFinishedAt: string | null;
  lastOutcome: "running" | "done" | "cancelled" | "failed" | null;
  lastProblem: string | null;
  /** Cases whose documents a background job is downloading this moment. */
  downloadingCases?: string[] | null;
}

/** Which portal folder screen a row came from. Matches the server's enum. */
/** Whether the Claude skill is installed, and where. */
export interface ClaudeSkillStatus {
  /** notInstalled · upToDate · outdated · notOurs (a folder of that name we did not write). */
  state: "notInstalled" | "upToDate" | "outdated" | "notOurs";
  path: string;
  name: string;
}

export type PortalFolder = "Pleas" | "Motions" | "Protocols" | "Decisions" | "Verdicts";

/** Everything needed to ask for one document behind a portal row. */
export interface PortalDocumentRef {
  /** The row's own document postback argument — the portal's identity for the document. */
  key: string;
  folder: PortalFolder;
  target: string;
  argument: string;
  title: string | null;
}

export interface PortalDocumentStatus {
  local: boolean;
  fileName: string | null;
  pages: number;
  sizeBytes: number;
  downloadedAt: string | null;
  /** Why the last attempt failed. Shown instead of offering the same button silently. */
  lastError: string | null;
  /** A fetch already running for this document, so a revisit joins it. */
  activeJobId: string | null;
}

export interface PortalCaseDetail {
  /**
   * The case's protocols, when they had to come from נט המשפט.
   *
   * Normally null: ProtocolListSI answers, and it answers better. Filled only for a case
   * ממשק בתי תוכנה will not serve at all.
   */
  protocols?: PortalTable | null;
  caseNumber: string;
  sittings: PortalSitting[];
  pleas: PortalTable | null;
  motions: PortalTable | null;
  collectedAt: string;
  problem: string | null;
}

export interface PortalSnapshot {
  hasData: boolean;
  /** Why what follows may not be current — a page shape change, or a failed collection. */
  notice: string | null;
  casesCollectedAt: string | null;
  hearingsCollectedAt: string | null;
  cases: PortalCase[];
  hearings: PortalHearing[];
  /** Per-case detail, keyed by bare case number. */
  caseDetails: Record<string, PortalCaseDetail>;
  /** The identities this card can act as, as נט המשפט last listed them. */
  identities: PortalIdentity[];
  identitiesCollectedAt: string | null;
  source: "portal";
}

export interface AppSettings {
  /**
   * How this installation reaches נט המשפט: "card" · "nationalId" · null before a choice.
   * Read-only here — it changes through `api.auth.setMode`, which takes a restart.
   */
  authMode?: string | null;
  certificateThumbprint: string | null;
  userId: string | null;
  theme: string;
  textScale: number;
  reduceMotion: boolean;
  collectFromPortal: boolean;
  /** Keep filling the archive after a sync, without anyone waiting. */
  fetchDocumentsInBackground: boolean;
  /** Which identity to act as in נט המשפט, by the portal's own value for it. */
  portalIdentity: string | null;
  /** Its name, so the screen can say who it is acting as without asking נט המשפט. */
  portalIdentityLabel: string | null;
  /** Sync every tracked case when the application starts. */
  syncOnStartup: boolean;
  /**
   * The letterhead: who is filing, and how the court reaches them.
   *
   * Belongs to the lawyer rather than to any case, and heads every motion filed in every
   * one of them — so it is entered once here rather than typed into each export.
   */
  lawyerName: string | null;
  lawyerLicence: string | null;
  lawyerAddress: string | null;
  lawyerPhone: string | null;
  lawyerFax: string | null;
  /**
   * Whether another program on this machine may read the local query surface.
   *
   * Off by default. On, a second loopback port answers `/api/local/v1` — reads only — to a
   * consumer holding the key below.
   */
  localApiEnabled: boolean;
  /** The fixed port for it. Fixed because a consumer cannot be told a number that changes. */
  localApiPort: number;
  /**
   * The integration key, or null when none has been minted.
   *
   * Sent back to this screen because copying it into the consumer is the screen's whole
   * job. It never leaves this machine, and it is never written to the discovery file.
   */
  localApiToken: string | null;
  /**
   * Whether the application may ask the release host, by itself, whether a newer version
   * exists.
   *
   * On by default, and the only thing here that reaches a server nobody asked it to reach.
   * Every contact it makes is announced while it happens and written to a log that survives
   * nobody having watched — see the update section of the settings screen.
   */
  autoCheckForUpdates: boolean;
  /** Where to look, when the built-in address is not the right one. Null for a normal install. */
  updateFeedUrl: string | null;
}

/** What the integration surface is really doing, port and all. */
export interface LocalApiState {
  localApiEnabled: boolean;
  localApiPort: number;
  hasToken: boolean;
  /** False when the feature is on but the port was taken, or the setting is newer than the launch. */
  listening: boolean;
  url: string | null;
  /** Why it is not listening, when it is not. */
  problem: string | null;
  /** Where a consumer finds the port. The key is deliberately not in it. */
  discoveryFile: string;
}

/** Where the archive lives, and what is already in it. */
export interface DataLocation {
  root: string;
  defaultRoot: string;
  isDefault: boolean;
  /** The file that names the location. Lives at the default, because it is the fixed point. */
  pointerFile: string;
  existingBytes: number;
  /**
   * Whether anything has been collected here yet.
   *
   * What decides whether choosing a location is a free choice or a warning: this application
   * does not move a court archive, because the archive marks its documents read-only and a
   * move leaves the rest behind.
   */
  hasCollectedData: boolean;
}

/** Where the program is running from, and whether that is somewhere to stay. */
/** The installation chosen in the setup program. */
export type SetupMode = "quick" | "custom";

export interface AppLocationInfo {
  directory: string;
  /** True for Downloads, the Desktop, Temp — folders people empty, sync or tidy. */
  isTemporary: boolean;
  /** What is wrong with it, in words. Null when nothing is. */
  reason: string | null;
  recommendedDirectory: string;
  alreadyInstalled: boolean;
}

/** One recorded contact with the release host. */
export interface UpdateAccess {
  at: string;
  /** Exactly which address was fetched. Named, not described. */
  url: string;
  outcome: string;
  bytes: number;
}

/**
 * What the update mechanism is doing, and what it knows.
 *
 * `contacting` is the field the banner is built on: it holds an address for exactly as long
 * as a socket to the release host is open, and null the rest of the time. Everything else
 * here is read from disk and contacts nobody.
 */
export interface UpdateSnapshot {
  currentVersion: string;
  /** idle · checking · downloading · verifying · staged · failed · unconfigured */
  phase: string;
  message: string | null;
  /** Non-null only while a request is in flight. The live half of the indication. */
  contacting: string | null;
  /** Who would be contacted, so the screen can name them before it happens. */
  feedHost: string;
  autoCheckEnabled: boolean;
  /** False in demo mode, and in a build with no signing key compiled in. */
  channelConfigured: boolean;
  channelProblem: string | null;
  bytesReceived: number;
  bytesTotal: number;
  lastCheckAt: string | null;
  /** Never · UpToDate · Available · Failed. The last two are never collapsed. */
  lastOutcome: string;
  /**
   * Why the last check did not complete.
   *
   * Kept apart from the outcome on purpose: "no new version" and "nobody could be asked"
   * are both an absence of an update, and only one of them means this installation is
   * current.
   */
  lastProblem: string | null;
  offeredVersion: string | null;
  offeredNotes: string | null;
  offeredSizeBytes: number;
  /** Downloaded, verified and waiting for a restart. */
  stagedVersion: string | null;
  /** Which trusted key signed it, so the trust is inspectable rather than asserted. */
  stagedKeyFingerprint: string | null;
  applyProblem: string | null;
  appliedVersion: string | null;
  appliedAt: string | null;
  /** The last version whose "what changed" note was shown here. */
  releaseNotesSeenVersion: string | null;
  /**
   * Whether this installation is owed a "what changed" note for the version it is running.
   *
   * Decided on the server: an installation updated to this version is owed one; a fresh
   * install has nothing to compare against and is not.
   */
  releaseNotesPending: boolean;
}

/** One of the identities this card can act as in נט המשפט. */
export interface PortalIdentity {
  value: string;
  label: string;
  selected: boolean;
}
