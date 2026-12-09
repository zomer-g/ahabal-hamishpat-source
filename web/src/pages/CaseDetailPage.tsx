import { useEffect, useId, useRef, useState } from "react";
import { Link, useParams, useSearchParams } from "react-router-dom";

import { ArchivePanel } from "../components/ArchivePanel";
import { useTabActive, useTabTitle } from "../components/OpenTabs";
import { CaseTimelineView } from "../components/CaseTimelineView";
import { SOURCE_NAMES } from "../lib/sources";
import { EmptyState, ErrorState, LoadingState } from "../components/Feedback";
import { LawyerLetterhead } from "../components/LawyerLetterhead";
import { MotionExportPanel } from "../components/MotionExportPanel";
import { CaseNo, HDate } from "../components/Num";
import { PortalSource } from "../components/PortalSource";
import { SittingsCalendar } from "../components/SittingsCalendar";
import { Tabs, type TabDefinition } from "../components/Tabs";
import { useApi } from "../hooks/useApi";
import { useCaseData } from "../hooks/useCaseData";
import { useCaseTimeline } from "../hooks/useCaseTimeline";
import { usePortalCase } from "../hooks/usePortalCase";
import { api, type CaseTimeline, type Hearing, type PortalCaseDetail } from "../lib/api";

/**
 * Three tabs, named for what a lawyer came to do.
 *
 * There were eight, and they were divided by which court system the data came from:
 * החלטות · הליכים · פרוטוקולים · עותק מקומי · כתבי טענות · דיונים · בקשות והחלטות · ייצוא.
 * That division is real — the first three arrive through ממשק בתי תוכנה and the next three
 * are read off נט המשפט's website because the API refuses them — and it is the
 * architecture, not the work. It also produced two tabs called "החלטות" and "בקשות
 * והחלטות", and a "הליכים" tab that in practice held the documents the parties had filed,
 * which is what "כתבי טענות" means.
 *
 * Nothing was dropped in the collapse: everything those tabs showed is inside these,
 * filtered rather than separated.
 */
const TABS: TabDefinition[] = [
  { id: "documents", label: "מסמכים" },
  { id: "hearings", label: "דיונים" },
  { id: "export", label: "הגשה וייצוא" },
];

/**
 * The storage key carries a four-digit year (12345-05-2026) so that 1926 and 2026 can
 * never collide on disk. What a lawyer recognises is the two-digit form (12345-05-26),
 * so every visible use goes through this.
 */
function toDisplay(storageKey: string): string {
  return storageKey.replace(/-(\d{2})(\d{2})$/, "-$2");
}

export default function CaseDetailPage() {
  const { caseKey = "" } = useParams();
  const [params, setParams] = useSearchParams();
  const display = toDisplay(caseKey);
  const shared = useCaseData();
  const isOnScreen = useTabActive();

  // The case data is shared by every open case, and describes only the one on screen. A case
  // in a hidden tab must not read another case's snapshot or freshness as its own: switching
  // to it would flash the other case's state, and a sync of the other case finishing would
  // re-read this one's files. So it keeps the last thing it was told about *itself*.
  const mine = shared.caseKey === caseKey;
  const snapshot = mine ? shared.snapshot : null;
  const freshness = mine ? shared.freshness : ({ kind: "none" } as const);
  const { open } = shared;

  // In the URL rather than in component state, so a hearing can be linked to directly and
  // so the browser's back button steps between tabs the way it looks like it should.
  const requested = params.get("tab") ?? "";
  const active = TABS.some((t) => t.id === requested) ? requested : "documents";

  // Re-read once the sync that fills it has finished — however it finished. The portal
  // half writes its own file and never fails the job, so an API sync that failed can still
  // have left fresh hearings, pleas and motions on disk.
  const ended =
    freshness.kind === "synced"
      ? freshness.at
      : freshness.kind === "failed"
        ? `failed:${freshness.message}`
        : null;
  const lastEnded = useRef<string | null>(null);
  if (mine) lastEnded.current = ended;
  const syncEnded = mine ? ended : lastEnded.current;

  const portal = usePortalCase(display, syncEnded);
  const { timeline, loading, error } = useCaseTimeline(caseKey, syncEnded);

  // Opening a case loads the local snapshot and kicks off a background refresh. The
  // screen never waits on the server to draw itself.
  //
  // Only while this case is on screen. Each open case is a tab that stays mounted, and the
  // shared data can follow one case at a time — so bringing a tab forward is what makes its
  // case the current one, and refreshes it, as opening it did before there were tabs.
  //
  // The first time only does it ask the server. Switching back to a tab is looking at the
  // case again, and a sync with נט המשפט on every glance between two open cases is network
  // traffic nobody asked for.
  const opened = useRef<string | null>(null);
  useEffect(() => {
    if (!caseKey || !isOnScreen) return;
    open(caseKey, { refresh: opened.current !== caseKey });
    opened.current = caseKey;
  }, [caseKey, open, isOnScreen]);

  useTabTitle(portal.entry?.caseName ?? `תיק ${display}`);

  return (
    <>
      <Breadcrumbs display={display} />

      {/*
        The name comes from נט המשפט, because ממשק בתי תוכנה has no field for it. When it is
        there it belongs in the heading — a case number is not what a lawyer recognises.
      */}
      {portal.entry?.caseName ? (
        <>
          <h1>{portal.entry.caseName}</h1>
          <p className="prose text-muted">
            תיק <CaseNo value={display} />
            {portal.entry.court && <> · {portal.entry.court}</>}
            {portal.entry.status && <> · {portal.entry.status}</>}
            <br />
            <PortalSource at={portal.entry.collectedAt} />
          </p>
        </>
      ) : (
        <>
          <h1>
            תיק <CaseNo value={display} />
          </h1>
          <p className="prose text-muted">
            שם התיק, בית המשפט והצדדים נאספים מ{SOURCE_NAMES.portal} וטרם נאספו עבור תיק זה.{" "}
            <Link to="/how-it-works">למה יש שני מקורות</Link>
          </p>
        </>
      )}

      <div className="case-actions">
        <PriorityUpdateButton />
        <CaseFolderButton caseKey={caseKey} />
      </div>

      <CrmLink caseKey={caseKey} />

      {error && <ErrorState>{error}</ErrorState>}

      <Tabs tabs={TABS} active={active} onChange={(id) => setParams({ tab: id })}>
        {active === "documents" && (
          <DocumentsPanel caseKey={caseKey} timeline={timeline} loading={loading} />
        )}
        {active === "hearings" && (
          <HearingsPanel caseKey={caseKey} detail={portal.detail} notice={portal.notice} />
        )}
        {active === "export" && (
          <ExportPanel caseKey={caseKey} hasApiData={!!snapshot?.hasData} />
        )}
      </Tabs>
    </>
  );
}

/**
 * Updates this case ahead of every other, documents and attachments included.
 *
 * The ordinary update brings the case's lists up to date and leaves its files to the
 * background sweep, which goes case by case — so a case asked for could wait behind fifteen
 * documents of another one. This one puts it at the front of that queue too.
 */
function PriorityUpdateButton() {
  const { refreshFirst, freshness } = useCaseData();
  const [asked, setAsked] = useState(false);
  const running = freshness.kind === "syncing";

  return (
    <div className="case-folder">
      <button
        type="button"
        className="btn-primary"
        disabled={running}
        onClick={() => {
          setAsked(true);
          refreshFirst();
        }}
      >
        עדכנו את התיק עכשיו, לפני כל השאר
      </button>
      <p role="status" aria-live="polite" className="save-status">
        {asked
          ? "התיק מתעדכן ראשון. אחר כך יורדו המסמכים והנספחים שלו, לפני אלה של תיקים אחרים."
          : "כולל הורדת כל המסמכים והנספחים של התיק, לפני תיקים אחרים."}
      </p>
    </div>
  );
}

/**
 * Opens the case's documents folder in Explorer.
 *
 * It used to sit inside the folded "העותק המקומי" panel, and only once a document from
 * ממשק בתי תוכנה had been downloaded — so a case whose files all came from נט המשפט's
 * website, which is every case when working without a card, never offered it at all. The
 * files are the point of the archive, and the way to them belongs under the heading.
 *
 * Always offered. When nothing has been saved yet the press says so, rather than the button
 * being missing and leaving the reader to wonder where the files went.
 */
function CaseFolderButton({ caseKey }: { caseKey: string }) {
  const [message, setMessage] = useState<string | null>(null);

  async function open() {
    setMessage(null);
    try {
      await api.cases.openArchive(caseKey);
      setMessage("התיקייה נפתחה בחלון נפרד.");
    } catch (e) {
      setMessage(e instanceof Error ? e.message : "לא ניתן לפתוח את התיקייה.");
    }
  }

  return (
    <div className="case-folder">
      <button type="button" className="btn-secondary" onClick={open}>
        פתחו את תיקיית התיק במחשב
      </button>
      <p role="status" aria-live="polite" className="save-status">
        {message}
      </p>
    </div>
  );
}

/**
 * Which matter this case belongs to in the CRM.
 *
 * Typed in, and folded away, because nothing here can work it out: a court case number says
 * nothing about which client's matter it belongs to, and guessing would join a court file to
 * the wrong client — an error that then looks like data in every system that reads the link.
 *
 * Only the number is kept. The client, their ת.ז. and everything else personal about them
 * stay in the CRM and are never copied to this machine.
 */
function CrmLink({ caseKey }: { caseKey: string }) {
  const fieldId = useId();
  const { state } = useApi(() => api.cases.list(), []);
  const [value, setValue] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);

  const tracked = state.status === "ready"
    ? state.data.find((c) => c.storageKey === caseKey)
    : undefined;

  const current = value ?? (tracked?.crmCaseId != null ? String(tracked.crmCaseId) : "");

  async function save() {
    const trimmed = current.trim();
    const parsed = trimmed === "" ? null : Number(trimmed);

    if (parsed !== null && !Number.isInteger(parsed)) {
      setSaved("מספר התיק ב‑CRM הוא מספר שלם.");
      return;
    }

    await api.cases.setCrmCaseId(caseKey, parsed);
    setSaved(parsed === null ? "הקישור הוסר." : "הקישור נשמר.");
  }

  if (state.status !== "ready") return null;

  return (
    <details className="crm-link">
      <summary>
        קישור לתיק ב‑CRM
        {tracked?.crmCaseId != null && (
          <>
            {" — "}
            <bdi className="num">{tracked.crmCaseId}</bdi>
          </>
        )}
      </summary>

      <div className="field">
        <label htmlFor={fieldId}>מספר התיק ב‑CRM</label>
        <input
          id={fieldId}
          type="number"
          className="num"
          min={1}
          value={current}
          onChange={(e) => setValue(e.target.value)}
        />
        <p className="field-help">
          מקשר בין תיק בית המשפט הזה לתיק הלקוח ב‑CRM. נשמר כאן המספר בלבד — פרטי הלקוח
          נשארים ב‑CRM. השאירו ריק כדי להסיר את הקישור.
        </p>
        <button type="button" onClick={save}>
          שמרו קישור
        </button>
        <p role="status" aria-live="polite" className="save-status">
          {saved}
        </p>
      </div>
    </details>
  );
}

/** SC 2.4.8 Location. */
function Breadcrumbs({ display }: { display: string }) {
  return (
    <nav aria-label="מיקום" className="breadcrumbs">
      <ol>
        <li>
          <Link to="/">התיקים שלי</Link>
        </li>
        <li aria-current="page">
          תיק <CaseNo value={display} />
        </li>
      </ol>
    </nav>
  );
}

/**
 * Everything filed in the case, in one list, plus the state of the local copy.
 *
 * The local copy used to be a tab of its own. It is not a kind of document — it is a fact
 * about the documents already listed here — so it is a line above the list and a panel
 * folded underneath it.
 */
function DocumentsPanel({
  caseKey,
  timeline,
  loading,
}: {
  caseKey: string;
  timeline: CaseTimeline | null;
  loading: boolean;
}) {
  return (
    <>
      {timeline && timeline.withDocuments > 0 && (
        <p className="prose local-summary">
          <bdi className="num">{timeline.localCopies}</bdi> מתוך{" "}
          <bdi className="num">{timeline.withDocuments}</bdi> המסמכים בתיק שמורים כבר במחשב
          ונפתחים מיד.
          {timeline.localCopies < timeline.withDocuments && (
            <> השאר יימשכו מנט המשפט כשתפתחו אותם, או ברקע אם ההשלמה מופעלת בהגדרות.</>
          )}
          {timeline.failedDocuments > 0 && (
            <>
              {" "}
              <bdi className="num">{timeline.failedDocuments}</bdi> הורדות נכשלו — הסיבה
              מופיעה בשורה של כל אחת.
            </>
          )}
        </p>
      )}

      <CaseTimelineView caseKey={caseKey} timeline={timeline} loading={loading} />

      {/*
        Folded away rather than removed. Everything it does — opening the folder in
        Explorer, deleting the local copies, the plain statement that these files are not
        encrypted — is about confidential material and had to stay reachable.
      */}
      <details className="archive-details">
        <summary>העותק המקומי במחשב — קבצים, תיקייה ומחיקה</summary>
        <ArchivePanel caseKey={caseKey} autoSync={false} />
      </details>
    </>
  );
}

/**
 * The case's hearings, from whichever source can see them.
 *
 * There were two calendars: one built from the portal's sittings list, and one built from
 * the protocols the API returns. They were on different screens, each with a paragraph
 * explaining what the other one showed. They are not two kinds of hearing — one source
 * simply sees further than the other, and which one is answering is a caption rather than
 * a navigation decision.
 *
 * The portal's list is used wherever it exists, because it covers both past hearings and
 * ones that have not sat yet. A protocol only exists because a hearing already happened,
 * so that source can never show the next one — which is the hearing a lawyer opens this
 * screen to find.
 */
function HearingsPanel({
  caseKey,
  detail,
  notice,
}: {
  caseKey: string;
  detail: PortalCaseDetail | null;
  notice: string | null;
}) {
  const sittings = detail?.sittings ?? [];

  if (sittings.length > 0) {
    return (
      <>
        {detail?.problem && (
          <p className="notice" role="status">
            {detail.problem} המידע שמוצג הוא מהאיסוף האחרון שהצליח.
          </p>
        )}
        <SittingsCalendar sittings={sittings} />
      </>
    );
  }

  return (
    <>
      {/*
        Why this is the fallback and not the answer. A collected case with no hearings is a
        real answer; an uncollected one carries whatever went wrong. The two must not read
        alike, so the reason is stated before the substitute is shown.
      */}
      {detail !== null && detail.problem === null ? (
        <p className="prose">{SOURCE_NAMES.portal} לא הציג דיונים בתיק הזה.</p>
      ) : (
        <p className="notice" role="status">
          {detail?.problem ??
            notice ??
            `רשימת הדיונים נאספת מ${SOURCE_NAMES.portal} וטרם נאספה עבור התיק הזה. היא תיאסף בסנכרון הבא.`}
        </p>
      )}

      <ProtocolHearings caseKey={caseKey} />
    </>
  );
}

/**
 * Hearings inferred from the protocols, which is all the API can offer.
 *
 * A protocol exists because a hearing sat, so every one of these is a real hearing that
 * really happened — and none of them is in the future. Said plainly above the list rather
 * than left to be discovered: a calendar whose next month is empty reads as "nothing
 * scheduled", which is not what is known here.
 */
function ProtocolHearings({ caseKey }: { caseKey: string }) {
  // Generated, not a fixed string: several cases can be open in tabs at once, and a fixed
  // id repeated in a hidden tab would hand this heading's name to the wrong section.
  const headingId = useId();
  const { state } = useApi(() => api.cases.hearings(caseKey), [caseKey]);

  if (state.status === "loading") return <LoadingState>טוען דיונים מהפרוטוקולים…</LoadingState>;

  // Nothing is shown rather than an error: the message above already says why the real
  // list is missing, and a second failure underneath it adds noise, not information.
  if (state.status !== "ready") return null;

  const hearings = state.data.items;

  return (
    <section className="card" aria-labelledby={headingId}>
      <h3 id={headingId}>דיונים שכבר התקיימו, לפי הפרוטוקולים</h3>
      <p className="prose text-muted">{state.data.sourceNote}</p>

      {hearings.length === 0 ? (
        <EmptyState>אין פרוטוקולים בתיק, ולכן אין דיון מתועד שאפשר להסיק ממנו.</EmptyState>
      ) : (
        <ul className="agenda-list">
          {hearings.map((hearing: Hearing) => (
            <li key={hearing.id} className="agenda-item">
              <span className="agenda-time">
                <HDate value={hearing.startsAt} />
              </span>
              <span className="agenda-title">
                {hearing.sittingType.display}
                {hearing.judge && <span className="text-muted"> · בפני {hearing.judge}</span>}
                {/* The time comes from a signature timestamp, not from a listing. Saying so
                    is the difference between a hearing time and a filing time. */}
                {hearing.timeIsApproximate && (
                  <span className="text-muted"> · השעה משוערת</span>
                )}
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * Filing and export, and the plain truth about which of the two is possible today.
 *
 * "הגשת מסמך" used to be a top-level item in the main navigation that always led to a
 * "טרם זמין" screen. A menu entry that always apologises teaches the reader that the menu
 * is not to be trusted, so it lives here — in the case it would apply to — until the
 * capability exists.
 */
function ExportPanel({ caseKey, hasApiData }: { caseKey: string; hasApiData: boolean }) {
  const filingId = useId();
  return (
    <>
      <MotionExportPanel caseKey={caseKey} />

      {/*
        The letterhead lives in the settings, because it heads every motion in every case.
        It is edited here because this is where anyone notices it is empty — the export
        above has a blank header until it is filled in.
      */}
      <details className="card letterhead-details">
        <summary>פרטי עורך הדין שבכותרת הייצוא</summary>
        <LawyerLetterhead />
      </details>

      <section className="card" aria-labelledby={filingId}>
        <h3 id={filingId}>הגשה לבית המשפט</h3>
        <p className="prose">
          הגשה דרך {SOURCE_NAMES.api} חסומה: שירות ההגשה דוחה כל בקשה בשגיאה{" "}
          <bdi className="num">2627</bdi>, גם בקשות תקינות. עד שזה ייפתר אפשר להרכיב כאן
          חבילת הגשה — המסמכים והפרטים בתיקייה אחת — ולהעלות אותה באתר נט המשפט.{" "}
          <Link to="/submit">הרכבת חבילת הגשה</Link>
        </p>
        {!hasApiData && (
          <p className="prose text-muted">
            שימו לב: {SOURCE_NAMES.api} לא החזיר מידע על התיק הזה, ולכן חלק משדות הייצוא
            שלמעלה יישארו ריקים.
          </p>
        )}
      </section>
    </>
  );
}
