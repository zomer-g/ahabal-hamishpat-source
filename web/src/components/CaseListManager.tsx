import { useId, useRef, useState } from "react";
import { Link } from "react-router-dom";

import { newestFirst } from "../lib/caseOrder";
import { SOURCE_NAMES } from "../lib/sources";
import { syncOffNote } from "../lib/syncLimit";
import { CaseNo, HDate } from "./Num";
import { useAuthMode } from "../hooks/useAuthMode";
import { usePortalIdentities } from "../hooks/usePortalIdentities";
import { coreNumber, usePortalCaseNames } from "../hooks/usePortalCaseNames";
import {
  api,
  type CaseProbe as CaseProbeResult,
  type CardState,
  type IdentityProbe,
  type PortalIdentity,
  type TrackedCase,
} from "../lib/api";

/**
 * Everything about *managing* the tracked list, folded away from reading it.
 *
 * These controls used to be the top half of the case list screen: two scan buttons, a form
 * with three fields, and a seven-column table with an editable identity picker in it. All
 * of it is worth having and almost none of it is worth seeing every day — after the first
 * run, a lawyer opens this application to read a case, not to re-scan their identities.
 */
export function CaseListManager({
  cases,
  onChanged,
}: {
  cases: TrackedCase[];
  onChanged: () => void;
}) {
  return (
    <details className="manage-cases">
      <summary>ניהול רשימת התיקים — סריקה מחדש, הוספה ידנית, הסרה</summary>

      <TrackAllFromPortal onAdded={onChanged} />
      <AddCaseForm onAdded={onChanged} />

      {cases.length > 0 && <CaseTable cases={cases} onChanged={onChanged} />}
    </details>
  );
}

/**
 * What reaching נט המשפט costs, in this installation's terms: the card's code, or a
 * national-identity sign-in that is still valid. Components rather than strings, so each
 * sentence asks for the mode where it is said.
 */
function LiveCost() {
  const mode = useAuthMode();
  return (
    <strong>
      {mode === "nationalId" ? "הוא דורש כניסה בתוקף בהזדהות לאומית" : "הוא כרוך בהזנת קוד הכרטיס"}
    </strong>
  );
}

function LiveSearchLabel() {
  const mode = useAuthMode();
  return <>{mode === "nationalId" ? "חפשו בנט המשפט (דורש כניסה)" : "חפשו בנט המשפט (כרוך בקוד כרטיס)"}</>;
}

/**
 * Adds every case נט המשפט lists, in one action.
 *
 * The API has no case search — every one of its operations is keyed by a case number you
 * already know — so the tracked list would otherwise be something typed in by hand, number
 * by number. The portal's own list is the one place that knows which cases exist.
 */
function TrackAllFromPortal({ onAdded }: { onAdded: () => void }) {
  const [state, setState] = useState<"idle" | "working">("idle");
  const [result, setResult] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  const mode = useAuthMode();

  async function run(all: boolean) {
    setState("working");
    setResult(null);
    setFailed(false);

    try {
      if (all) {
        const { identities, added, syncOff } = await api.portal.collectAllIdentities();

        const perIdentity = identities
          .map(
            (i) =>
              `${i.label}: ${i.listed} תיקים` +
              (i.added ? `, ${i.added} חדשים` : "") +
              (i.problem ? ` (${i.problem})` : ""),
          )
          .join(" · ");

        setResult(
          `נסרקו ${identities.length} זהויות — ${perIdentity}.` +
            (added.length > 0
              ? ` סה"כ ${added.length} תיקים חדשים במעקב.`
              : " לא נמצאו תיקים חדשים.") +
            syncOffNote(syncOff),
        );
      } else {
        const { added, skipped, syncOff } = await api.portal.trackAll();

        setResult(
          added.length === 0
            ? `כל התיקים ש${SOURCE_NAMES.portal} מציג כבר נמצאים ברשימת המעקב.`
            : `נוספו ${added.length} תיקים: ${added.join(", ")}.` +
                // Never silently dropped. A number this application cannot key by is a
                // fact about the list, not a case that quietly does not exist.
                (skipped.length > 0
                  ? ` ${skipped.length} לא זוהו ולא נוספו: ${skipped.join(", ")}.`
                  : "") +
                syncOffNote(syncOff),
        );
      }

      onAdded();
    } catch (e: unknown) {
      setFailed(true);
      setResult(e instanceof Error ? e.message : "הפעולה נכשלה.");
    } finally {
      setState("idle");
    }
  }

  return (
    <section className="card">
      <h3>סריקה מחדש של התיקים שלכם</h3>
      <p className="prose">
        {SOURCE_NAMES.portal} יודע אילו תיקים יש לכם; {SOURCE_NAMES.api} אינו יודע. הסריקה
        עוברת על כל הזהויות שלכם בתורן — <strong>לכל זהות רשימת תיקים אחרת</strong> — ומסמנת
        כל תיק בזהות שתחתיה הוא מופיע.{" "}
        <strong>
          {mode === "nationalId"
            ? "היא דורשת כניסה בתוקף בהזדהות לאומית."
            : "היא כרוכה בהזנת קוד הכרטיס."}
        </strong>
      </p>
      <div className="wizard-actions">
        <button
          type="button"
          className="btn-primary"
          onClick={() => run(true)}
          disabled={state === "working"}
        >
          {state === "working" ? "סורק…" : "סרקו את כל הזהויות שלי"}
        </button>
        <button
          type="button"
          className="btn-secondary"
          onClick={() => run(false)}
          disabled={state === "working"}
        >
          {state === "working"
            ? "עובד…"
            : mode === "nationalId"
              ? "הוסיפו רק את מה שכבר נאסף (בלי לפנות לנט המשפט)"
              : "הוסיפו רק את מה שכבר נאסף (בלי קוד כרטיס)"}
        </button>
      </div>
      {result && (
        <p className={failed ? "error-state" : "notice"} role="status">
          {result}
        </p>
      )}
    </section>
  );
}

/**
 * Adds a case by number, and works out for itself whose it is.
 *
 * The identity used to be a field: a `<select>` above the button, filled in by the lawyer
 * before the case existed. That asks them to know something this machine has already written
 * down — `PortalStore` keeps every collected case list scoped to the identity it came from,
 * precisely so that several can coexist — and getting it wrong has no visible consequence at
 * all. A case is listed under exactly one identity and is simply *absent* from the others, so
 * a case filed under the wrong one does not error. It reports itself as not existing, for
 * ever, and the number in the form was right all along.
 *
 * So the form looks first and asks second, in three steps that get more expensive:
 *
 *   1. **The disk.** Instant, no card, no PIN. Answers most numbers, because most of them
 *      came off a list already collected.
 *   2. **נט המשפט, on request.** Switch identity, re-read the list, once per identity — about
 *      a minute and a half and one card code. Never automatic: `docs/STATUS.md` §3 ruled out
 *      discovering identities during a sync and was right, because that meant paying this per
 *      case against a portal that rate-limits. Once, for one case, because somebody pressed
 *      the button that says so, is a different order of cost.
 *   3. **The answer, without guessing.** One identity → attached. Two → nothing is chosen and
 *      both are named.
 */
function AddCaseForm({ onAdded }: { onAdded: () => void }) {
  const numberId = useId();
  const nicknameId = useId();
  const helpId = useId();

  const [caseNumber, setCaseNumber] = useState("");
  const [nickname, setNickname] = useState("");
  const [probe, setProbe] = useState<CaseProbeResult | null>(null);
  const [chosen, setChosen] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [busy, setBusy] = useState<Busy>("idle");
  const numberRef = useRef<HTMLInputElement>(null);

  // Anything typed invalidates the answer to the previous number. Left standing, the form
  // would offer to add case B under the identity it had found for case A.
  function retype(value: string) {
    setCaseNumber(value);
    setProbe(null);
    setChosen(null);
    setError(null);
    setStatus(null);
  }

  async function look(live: boolean) {
    setError(null);
    setStatus(null);
    setBusy(live ? "searching" : "looking");

    try {
      const result = await api.cases.probe(caseNumber, live);
      setProbe(result);
      setChosen(result.identity);
    } catch (e) {
      // SC 3.3.1 / 3.3.3: name the field and say what is wrong, then put focus back on it.
      setError(e instanceof Error ? e.message : "לא ניתן היה לחפש את התיק.");
      numberRef.current?.focus();
    } finally {
      setBusy("idle");
    }
  }

  async function add(identity: IdentityProbe | null) {
    setError(null);
    setBusy("adding");

    try {
      const added = await api.cases.add(
        caseNumber,
        nickname || undefined,
        identity ? { value: identity.value, label: identity.label } : null,
      );

      setCaseNumber("");
      setNickname("");
      setProbe(null);
      setChosen(null);
      // Adding starts the case's sync — unless the card is out, in which case nothing reached
      // for it and nothing will until it is back. Said here, beside the case just added, so
      // the empty case it opens to is not read as a case with nothing in it.
      let card: CardState | null = null;
      try {
        card = await api.card.status();
      } catch {
        // Unknown is not "out": the line then says only that the case was added.
      }
      const paused =
        card?.monitoring && card.certificateConfigured && !card.certificateOnCard
          ? " התיק אינו מסתנכרן כרגע כי הכרטיס החכם אינו מחובר; הוא יסונכרן אחרי שיוכנס והקוד יוזן."
          : "";

      setStatus(
        (identity
          ? `התיק ${added.display} נוסף לרשימת המעקב, תחת ${identity.label}.`
          : `התיק ${added.display} נוסף לרשימת המעקב, בלי שיוך לזהות.`) + paused,
      );
      onAdded();
    } catch (e) {
      setError(e instanceof Error ? e.message : "לא ניתן היה להוסיף את התיק.");
      numberRef.current?.focus();
    } finally {
      setBusy("idle");
    }
  }

  return (
    <form
      onSubmit={(event) => {
        event.preventDefault();
        void look(false);
      }}
      className="card add-case-form"
      noValidate
    >
      <h3>הוספת תיק לפי מספר</h3>
      <p className="prose text-muted">
        לרוב אין בזה צורך — הסריקה שלמעלה מוסיפה את כל התיקים שלכם. שימושי לתיק שאינו מופיע
        ברשימה של אף אחת מהזהויות. אין צורך לדעת מראש תחת איזו זהות הוא נמצא —{" "}
        <strong>התוכנה מחפשת</strong>.
      </p>

      <div className="field">
        <label htmlFor={numberId}>מספר תיק</label>
        <input
          id={numberId}
          ref={numberRef}
          value={caseNumber}
          onChange={(e) => retype(e.target.value)}
          // SC 3.3.5 Help: the format guidance is always visible, not a placeholder that
          // vanishes the moment the user starts typing.
          aria-describedby={helpId}
          aria-invalid={error ? true : undefined}
          autoComplete="off"
          inputMode="numeric"
          dir="ltr"
        />
        <p id={helpId} className="field-help">
          בתבנית מספר‑חודש‑שנה, למשל <bdi className="num">12345-05-26</bdi>. אפשר להזין שנה
          בת שתי ספרות או ארבע.
        </p>
      </div>

      <div className="field">
        <label htmlFor={nicknameId}>כינוי לתיק (רשות)</label>
        <input
          id={nicknameId}
          value={nickname}
          onChange={(e) => setNickname(e.target.value)}
          autoComplete="off"
        />
        <p className="field-help">
          שם משלכם, שיוצג במקום שם התיק הרשמי. שימושי כשהתיק טרם נאסף ואין לו עדיין שם.
        </p>
      </div>

      {error && (
        <p className="error-state" role="alert">
          {error}
        </p>
      )}

      {probe === null ? (
        <button
          type="submit"
          className="btn-primary"
          disabled={busy !== "idle" || caseNumber.trim() === ""}
        >
          {busy === "looking" ? "מחפש…" : "חפשו את התיק"}
        </button>
      ) : (
        <ProbeResult
          probe={probe}
          chosen={chosen}
          onChoose={setChosen}
          busy={busy}
          onSearchLive={() => void look(true)}
          onAdd={(identity) => void add(identity)}
        />
      )}

      {/* One element, seen and heard. It used to be a visible notice plus an `sr-only` copy
          in a live region, which reads the same sentence to a screen reader twice — once as
          it arrives and again on the way past it. Announced without stealing focus (SC
          2.2.4). */}
      {status && (
        <p className="notice" role="status" aria-live="polite">
          {status}
        </p>
      )}
    </form>
  );
}

type Busy = "idle" | "looking" | "searching" | "adding";

/**
 * What the search found, and what may be done about it.
 *
 * The order the outcomes are tested in is load-bearing. "Already tracked" comes first, or the
 * form offers to add a case that is already there and the button silently does nothing. "More
 * than one identity" comes before "exactly one", so a tie can never fall through into a
 * choice.
 */
function ProbeResult({
  probe,
  chosen,
  onChoose,
  busy,
  onSearchLive,
  onAdd,
}: {
  probe: CaseProbeResult;
  chosen: string | null;
  onChoose: (value: string) => void;
  busy: Busy;
  onSearchLive: () => void;
  onAdd: (identity: IdentityProbe | null) => void;
}) {
  const working = busy !== "idle";
  const matches = probe.perIdentity.filter((p) => p.found);
  const picked = probe.perIdentity.find((p) => p.value === chosen) ?? null;

  if (probe.alreadyTracked) {
    return (
      <p className="notice" role="status">
        התיק <CaseNo value={probe.display} /> כבר נמצא ברשימת המעקב.
      </p>
    );
  }

  if (matches.length === 1) {
    return (
      <>
        <p className="notice" role="status">
          התיק <CaseNo value={probe.display} /> נמצא ברשימה של{" "}
          <strong>{matches[0].label}</strong>, ויתווסף תחת הזהות הזו.
        </p>
        <button
          type="button"
          className="btn-primary"
          disabled={working}
          onClick={() => onAdd(matches[0])}
        >
          {busy === "adding" ? "מוסיף…" : "הוסיפו תיק"}
        </button>
      </>
    );
  }

  if (matches.length > 1) {
    return (
      <>
        {/* Nothing is chosen for the lawyer here, and that is the point. Both identities
            really do list this case — someone who also represents an association appears in
            it twice — and entering it as the wrong one does not fail. It opens the case as
            somebody else and files everything collected afterwards under the wrong standing.
            נט המשפט warns about exactly this when it asks the same question itself. */}
        <p className="notice" role="status">
          התיק <CaseNo value={probe.display} /> מופיע ברשימה של{" "}
          <strong>יותר מזהות אחת</strong>. בחרו באיזו מהן לפתוח אותו — הבחירה קובעת באיזה מעמד
          התוכנה נכנסת לתיק, ולכן היא אינה נעשית אוטומטית.
        </p>
        <fieldset className="field">
          <legend>הזדהות שדרכה ייפתח התיק</legend>
          {matches.map((identity) => (
            <label key={identity.value} className="probe-choice">
              <input
                type="radio"
                name="probe-identity"
                value={identity.value}
                checked={chosen === identity.value}
                onChange={() => onChoose(identity.value)}
              />
              {identity.label}
            </label>
          ))}
        </fieldset>
        <button
          type="button"
          className="btn-primary"
          disabled={working || picked === null}
          onClick={() => picked && onAdd(picked)}
        >
          {busy === "adding" ? "מוסיף…" : "הוסיפו תיק"}
        </button>
      </>
    );
  }

  // Nothing found — and what that means depends entirely on whether anyone actually asked.
  return (
    <>
      <p className="notice" role="status">
        התיק <CaseNo value={probe.display} /> לא נמצא
        {probe.searched ? " באף אחת מהזהויות שלכם" : " ברשימות השמורות במחשב"}.
      </p>

      <ProbeBreakdown probe={probe} />

      {!probe.searched && (
        <p className="field-help">
          החיפוש עד כאן היה במה שכבר נאסף, בלי לפנות לנט המשפט. חיפוש חי עובר זהות‑זהות וקורא
          מחדש את רשימת התיקים של כל אחת — <LiveCost /> ואורך
          כדקה וחצי.
        </p>
      )}

      <div className="wizard-actions">
        {!probe.searched && (
          <button type="button" className="btn-primary" disabled={working} onClick={onSearchLive}>
            {busy === "searching" ? "מחפש בנט המשפט…" : <LiveSearchLabel />}
          </button>
        )}
        {/* Adding anyway stays possible, and stays unattributed. A number no list holds may
            still be a real case — a screen that would not load, or a case opened since the
            last collection — and the honest record of that is a tracked case with no identity
            rather than one stamped with a guess. */}
        <button
          type="button"
          className="btn-secondary"
          disabled={working}
          onClick={() => onAdd(null)}
        >
          {busy === "adding" ? "מוסיף…" : "הוסיפו בכל זאת, בלי לשייך לזהות"}
        </button>
      </div>
    </>
  );
}

/** What each identity said — one line each, including the ones that could not be asked. */
function ProbeBreakdown({ probe }: { probe: CaseProbeResult }) {
  if (probe.perIdentity.length === 0) {
    return <p className="field-help">רשימת הזהויות טרם נקראה במחשב הזה.</p>;
  }

  return (
    <ul className="probe-breakdown">
      {probe.perIdentity.map((identity) => (
        <li key={identity.value}>
          {identity.label} —{" "}
          {/* "asked, and it is not in this list" and "could not ask" are different answers,
              and only one of them is worth retrying. Said apart, always. */}
          <span className="text-muted">
            {identity.problem ?? "לא נמצא ברשימה שלה"}
          </span>
        </li>
      ))}
    </ul>
  );
}

/**
 * Sets which identity a case is opened under, in place.
 *
 * Editable in the list rather than behind a form, because it is a correction: the case is
 * already there and the only thing wrong with it is whose it is. A case is in exactly one
 * identity's list, so getting this wrong is what makes a real case report itself missing.
 */
function IdentityCell({
  tracked,
  identities,
  onChanged,
}: {
  tracked: TrackedCase;
  identities: PortalIdentity[];
  onChanged: () => void;
}) {
  const [saving, setSaving] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  // Nothing to choose from until the identities have been read once. Showing an empty
  // select would read as a card with no identities rather than a list not yet fetched.
  if (identities.length === 0) {
    return tracked.portalIdentityLabel ? (
      <span>{tracked.portalIdentityLabel}</span>
    ) : (
      <span className="text-muted">לפי ההגדרות</span>
    );
  }

  async function choose(value: string) {
    const chosen = identities.find((i) => i.value === value) ?? null;

    setSaving(true);
    setFailed(null);
    try {
      await api.cases.setIdentity(
        tracked.storageKey,
        chosen ? { value: chosen.value, label: chosen.label } : null,
      );
      onChanged();
    } catch (e: unknown) {
      setFailed(e instanceof Error ? e.message : "לא ניתן היה לשמור את הזהות.");
    } finally {
      setSaving(false);
    }
  }

  return (
    <>
      <select
        value={tracked.portalIdentity ?? ""}
        onChange={(e) => void choose(e.target.value)}
        disabled={saving}
        aria-label={`הזדהות עבור תיק ${tracked.display}`}
      >
        <option value="">לפי ההגדרות</option>
        {identities.map((identity) => (
          <option key={identity.value} value={identity.value}>
            {identity.label}
          </option>
        ))}
      </select>
      {failed && (
        <span className="error-state" role="alert">
          {failed}
        </span>
      )}
    </>
  );
}

function CaseTable({ cases, onChanged }: { cases: TrackedCase[]; onChanged: () => void }) {
  const [removing, setRemoving] = useState<string | null>(null);
  const portalNames = usePortalCaseNames();
  const { identities } = usePortalIdentities();

  async function remove(tracked: TrackedCase) {
    // SC 3.3.4: removal is destructive from the user's point of view, so it is confirmed
    // and the confirmation names the specific case.
    const label = tracked.nickname ? `${tracked.nickname} (${tracked.display})` : tracked.display;
    if (!window.confirm(`להסיר את התיק ${label} מרשימת המעקב?`)) return;

    setRemoving(tracked.storageKey);
    try {
      await api.cases.remove(tracked.storageKey);
      onChanged();
    } finally {
      setRemoving(null);
    }
  }

  return (
    <div className="table-scroll">
      <table>
        <caption className="sr-only">תיקים במעקב</caption>
        <thead>
          <tr>
            <th scope="col">מספר תיק</th>
            <th scope="col">שם התיק</th>
            <th scope="col">זהות</th>
            <th scope="col">כינוי</th>
            <th scope="col">סונכרן לאחרונה</th>
            <th scope="col">פעולות</th>
          </tr>
        </thead>
        <tbody>
          {/* Newest first, as on the case cards. The store's order is the portal's, oldest on top. */}
          {[...cases].sort(newestFirst).map((tracked) => {
            const portal = portalNames.get(coreNumber(tracked.display));

            return (
              <tr key={tracked.storageKey}>
                <th scope="row">
                  {/* SC 2.4.9: the link text alone identifies the case — no bare "פתח". */}
                  <Link to={`/cases/${encodeURIComponent(tracked.storageKey)}`}>
                    תיק <CaseNo value={tracked.display} />
                  </Link>
                </th>
                <td>
                  {portal?.caseName ?? (
                    <span className="text-muted">טרם נאסף</span>
                  )}
                </td>
                <td>
                  <IdentityCell tracked={tracked} identities={identities} onChanged={onChanged} />
                </td>
                <td>{tracked.nickname ?? <span className="text-muted">—</span>}</td>
                <td>
                  {tracked.lastSyncedAt ? (
                    <HDate value={tracked.lastSyncedAt} withTime />
                  ) : (
                    <span className="text-muted">טרם סונכרן</span>
                  )}
                </td>
                <td>
                  <button
                    type="button"
                    className="btn-secondary btn-small"
                    onClick={() => remove(tracked)}
                    disabled={removing === tracked.storageKey}
                  >
                    הסירו תיק <CaseNo value={tracked.display} /> מהמעקב
                  </button>
                </td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}
