import { useEffect, useId, useRef, useState } from "react";
import { Link, useNavigate } from "react-router-dom";

import { ErrorState, LoadingState } from "../components/Feedback";
import { HDate } from "../components/Num";
import { NationalIdCost } from "../components/NationalIdCost";
import { forgetAuthMode } from "../hooks/useAuthMode";
import {
  api,
  type AppLocationInfo,
  type AppSettings,
  type AuthMode,
  type AuthStatus,
  type DataLocation,
  type SetupMode,
} from "../lib/api";
import { setupChanged } from "../lib/setupGate";
import { syncOffNote } from "../lib/syncLimit";

type Certificate = Awaited<ReturnType<typeof api.certificates>>[number];

type Step = "welcome" | "mode" | "card" | "signin" | "collect" | "done";

/**
 * The steps each installation walks, in order — what "שלב 2 מתוך 3" counts.
 *
 * The quick installation is the one a lawyer gets by pressing "התקנה" without reading, so it
 * holds only what the program cannot decide for them: the certificate (when there are two)
 * and the scan, whose PIN prompts must be announced before they appear. Where the archive
 * goes and how to connect take their defaults — the card, and a local folder — and the
 * screen that asked whether to fetch the cases' contents now is replaced by fetching them,
 * which is what that screen's primary button did anyway.
 *
 * Choosing national identity from the card screen joins the longer road, because that choice
 * has a cost that has to be read and agreed to.
 */
function flowFor(setupMode: SetupMode | null, mode: AuthMode, leftCard: boolean): Step[] {
  const connect: Step = mode === "nationalId" ? "signin" : "card";

  if (setupMode === "quick") {
    return mode === "nationalId" || leftCard ? ["mode", "signin", "collect"] : ["card", "collect"];
  }

  return ["welcome", "mode", connect, "collect"];
}

function progressOf(flow: Step[], step: Step): string | null {
  const at = flow.indexOf(step);
  return at === -1 ? null : `שלב ${at + 1} מתוך ${flow.length}`;
}

/**
 * Marks the wizard as dealt with for this session, however it was left.
 *
 * Set by finishing as well as by skipping, and that is the fix rather than a detail. The
 * gate that forces this screen asks one question — "is a certificate configured?" — and
 * every route obeys it. So any path that leaves the wizard without one puts the reader
 * straight back on step 1: a card the store would not save, a "continue without a card",
 * a run where the reader simply wanted to see the case list first. There is no way out of
 * that but restarting the application, and nothing on screen says so.
 *
 * Once someone has been through the wizard, sending them back is worse than showing them an
 * empty case list — the case list explains its own state, and the wizard is one click away
 * in settings.
 */
const SETTLED = "ahabal.first-run.settled";

export function markFirstRunSettled(): void {
  try {
    window.sessionStorage.setItem(SETTLED, "1");
  } catch {
    /* nothing to do; the gate simply asks again on the next render */
  }
}

export function firstRunWasSettled(): boolean {
  try {
    return window.sessionStorage.getItem(SETTLED) === "1";
  } catch {
    // Storage can be unavailable. Asking again is the safe failure: the application does
    // nothing useful without a certificate, so the setup screen is never the wrong answer.
    return false;
  }
}

/**
 * The first four minutes.
 *
 * Everything here already existed and was reachable — the certificate picker was on the
 * settings screen, the identity scan was a button halfway down the case list, the ת״ז was
 * a text field to be typed by hand. What did not exist was an order. The application opened
 * on an empty dashboard that explained ממשק בתי תוכנה to someone who had not yet connected
 * anything, and left them to find four controls on three screens in the right sequence.
 *
 * So this is not new capability. It is the same steps, in the order they have to happen,
 * with the choices the software can make for itself already made:
 *
 * - One certificate that can authenticate means no picker. The card usually carries two
 *   that differ only in what they are for, and picking the wrong one fails an hour later
 *   as a network error that never mentions certificates.
 * - The ת״ז is read out of the certificate rather than typed. A mismatch between the two
 *   produces server errors that explain nothing, and the certificate already knows.
 * - The second PIN prompt is announced before it appears, not after. An unexplained second
 *   request for a card code reads as a malfunction, and someone who cancels it out of
 *   caution loses the collection and is never told why.
 */
export default function FirstRunPage() {
  const navigate = useNavigate();
  const [step, setStep] = useState<Step | null>(null);
  const [mode, setMode] = useState<AuthMode>("card");
  const [setupMode, setSetupMode] = useState<SetupMode | null>(null);
  // Left the card screen for the choice of how to connect, before choosing anything — the
  // mode is still the card's, and the steps ahead are no longer.
  const [leftCard, setLeftCard] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);

  // Which installation this is decides where the wizard starts. Asked once; a host that
  // cannot answer is an install without the setup program, and gets every step.
  useEffect(() => {
    let cancelled = false;
    api.setup
      .mode()
      .then(({ mode: chosen }) => {
        if (cancelled) return;
        setSetupMode(chosen);
        setStep(chosen === "quick" ? "card" : "welcome");
      })
      .catch(() => !cancelled && setStep("welcome"));
    return () => {
      cancelled = true;
    };
  }, []);

  const flow = flowFor(setupMode, mode, leftCard);
  const progress = step ? progressOf(flow, step) : null;

  // SC 3.2.5 / 2.4.3: each step is a new view, so focus moves to its heading rather than
  // staying on the button that has just been replaced.
  useEffect(() => {
    heading.current?.focus();
  }, [step]);

  /**
   * The one way out of this screen, whichever button was pressed.
   *
   * Two things have to happen together, and leaving either out reproduces the trap. The
   * session is marked settled, so the gate stops forcing this screen even if setup did not
   * complete; and the shell is told its cached answer is stale, because it asks only once on
   * mount and would otherwise redirect straight back here. See lib/setupGate.
   */
  function leave() {
    markFirstRunSettled();
    setupChanged();
    navigate("/");
  }

  const skip = leave;

  /**
   * The end of the quick installation: the cases' contents start downloading, and the
   * wizard leaves for the list, where the download shows its own progress.
   *
   * Started rather than awaited, as on the last screen of the long road. A sync that would
   * not start is not a reason to keep anyone here — the list says what it holds and offers
   * the same update itself.
   */
  async function startSyncAndLeave() {
    try {
      await api.cases.syncAll();
    } catch {
      /* the list reports its own freshness, and offers the update itself */
    }
    leave();
  }

  if (step === null) {
    return (
      <div className="first-run">
        <LoadingState>מכין את ההגדרה הראשונית…</LoadingState>
      </div>
    );
  }

  return (
    <div className="first-run">
      {step === "welcome" && (
        <Welcome
          heading={heading}
          progress={progress}
          onNext={() => setStep("mode")}
          onSkip={skip}
        />
      )}
      {step === "mode" && (
        <ModeStep
          heading={heading}
          progress={progress}
          onNext={(chosen) => {
            setMode(chosen);
            setLeftCard(false);
            setStep(chosen === "nationalId" ? "signin" : "card");
          }}
          onSkip={skip}
        />
      )}
      {step === "card" && (
        <CardStep
          heading={heading}
          progress={progress}
          onNext={() => setStep("collect")}
          onSkip={skip}
          // Only on the quick road, where the card was assumed rather than chosen. On the
          // long one the choice was the previous screen.
          onNoCard={
            setupMode === "quick"
              ? () => {
                  setLeftCard(true);
                  setStep("mode");
                }
              : undefined
          }
        />
      )}
      {step === "signin" && (
        <SignInStep
          heading={heading}
          progress={progress}
          onNext={() => setStep("collect")}
          onSkip={skip}
        />
      )}
      {step === "collect" && (
        <CollectStep
          heading={heading}
          progress={progress}
          mode={mode}
          // The quick road ends here: scan, then the contents start downloading. The long
          // one has a last screen, for whoever chose to be asked.
          onDone={setupMode === "quick" ? () => void startSyncAndLeave() : () => setStep("done")}
          onSkip={skip}
        />
      )}
      {step === "done" && <DoneStep heading={heading} onFinish={leave} />}
    </div>
  );
}

type StepProps = {
  heading: React.RefObject<HTMLHeadingElement | null>;
  /** "שלב 2 מתוך 3", counted along the road this installation takes. */
  progress?: string | null;
};

function Progress({ text }: { text?: string | null }) {
  return text ? <p className="wizard-progress">{text}</p> : null;
}

/**
 * Step one: what this is, and the two places it will use.
 *
 * The locations are shown already decided rather than asked as questions. Watching real
 * first runs, the wizard is clicked through — Next, Next, Next — and a screen that stops to
 * ask something gets the same treatment as one that does not: the primary button. So the
 * defaults have to be the answers that are right when nobody read the screen, and the
 * alternatives have to be somewhere they cannot be pressed by momentum.
 */
function Welcome({
  heading,
  progress,
  onNext,
  onSkip,
}: StepProps & { onNext: () => void; onSkip: () => void }) {
  return (
    <section className="card wizard-step">
      <Progress text={progress} />
      <h1 tabIndex={-1} ref={heading}>
        ברוכים הבאים לאהבל המשפט
      </h1>

      <p className="prose">
        התוכנה מציגה את התיקים שלכם בנט המשפט על המחשב הזה — החלטות, כתבי טענות, בקשות,
        דיונים והמסמכים עצמם. היא מתחברת לנט המשפט בכרטיס החכם של עורך הדין, או — אם
        תבחרו — בהזדהות לאומית בלי כרטיס. כל מה שנאסף נשמר אצלכם.
      </p>

      <p className="prose">
        <strong>שום דבר לא יוצא מהמחשב</strong> מלבד התקשורת עם נט המשפט עצמו. ההגדרה
        אורכת ארבעה שלבים קצרים.
      </p>

      <AppLocationPanel />
      <DataLocationPanel />

      <div className="wizard-actions">
        <button type="button" className="btn-primary" onClick={onNext}>
          המשך
        </button>
        <button type="button" className="btn-secondary" onClick={onSkip}>
          דלגו — אסתכל קודם
        </button>
      </div>

      <p className="prose text-muted">
        אפשר לחזור להגדרה בכל רגע ממסך <strong>הגדרות</strong>.{" "}
        <Link to="/how-it-works">איך זה עובד</Link>
      </p>
    </section>
  );
}

/**
 * Shown only when the program is running from somewhere it should not stay.
 *
 * The package is a zip, so the usual first run is out of Downloads. That works, and it is a
 * bad place to leave it: Downloads is a folder people empty, and an automatic update
 * replaces files *where they are* — so the update mechanism would go on writing a 70MB
 * executable into it. Silent when the program is already installed properly, because a
 * notice that appears every launch is a notice nobody reads on the launch it matters.
 */
function AppLocationPanel() {
  const [info, setInfo] = useState<AppLocationInfo | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    api.setup
      .appLocation()
      .then((found) => !cancelled && setInfo(found))
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, []);

  if (!info || !info.isTemporary) return null;

  async function install() {
    setBusy(true);
    setError(null);
    try {
      // The window closes and the installed copy opens in its place, so nothing after this
      // renders. A failure is the only path that comes back.
      await api.setup.install();
    } catch (e) {
      setError(e instanceof Error ? e.message : "ההתקנה נכשלה.");
      setBusy(false);
    }
  }

  return (
    <div className="confirm-box">
      <h2>כדאי להעביר את התוכנה למקום קבוע</h2>
      <p className="prose">{info.reason}</p>
      <p className="prose">
        התוכנה תועתק אל <bdi className="num">{info.recommendedDirectory}</bdi>, ייווצרו
        קיצורי דרך בשולחן העבודה ובתפריט התחל, והיא תיפתח מחדש משם.{" "}
        <strong>התיקים שלכם לא מושפעים</strong> — הם נשמרים במקום נפרד, שמופיע למטה.
      </p>

      {error && <ErrorState>{error}</ErrorState>}

      <div className="wizard-actions">
        <button type="button" className="btn-primary" onClick={() => void install()} disabled={busy}>
          {busy ? "מעתיק…" : "העבירו את התוכנה ופתחו מחדש"}
        </button>
      </div>

      <p className="prose text-muted">
        אפשר גם להמשיך מכאן. התיקייה הנוכחית היא{" "}
        <bdi className="num">{info.directory}</bdi>.
      </p>
    </div>
  );
}

/**
 * Where the archive goes — decided, with a way to change it.
 *
 * Deliberately not derived from where the executable sits. A program unzipped into Downloads
 * would otherwise keep a court archive in Downloads, which is both the folder most likely to
 * be emptied and the one most likely to be synced somewhere the lawyer never chose.
 */
function DataLocationPanel() {
  const [location, setLocation] = useState<DataLocation | null>(null);
  const [pending, setPending] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    api.setup
      .dataLocation()
      .then((found) => !cancelled && setLocation(found))
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, []);

  if (!location) return null;

  async function change() {
    setBusy(true);
    setError(null);
    try {
      const picked = await api.setup.pickFolder(location!.root);
      if (picked.cancelled || !picked.path) return;

      const saved = await api.setup.setDataLocation(picked.path);
      setPending(saved.restartRequired ? saved.root : null);
      setLocation({ ...location!, root: saved.root, isDefault: false });
    } catch (e) {
      setError(e instanceof Error ? e.message : "לא ניתן היה לשמור את המיקום.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="review-box">
      <dl className="review">
        <dt>התיקים והמסמכים יישמרו ב</dt>
        <dd>
          <bdi className="num">{pending ?? location.root}</bdi>
        </dd>
      </dl>

      {pending ? (
        // Stated rather than implied. The data root is resolved once at startup and is
        // already held by the case store, the archive, the log and the browser profile;
        // claiming the change is live would put the next screen's data in the old place.
        <p className="prose">
          <strong>המיקום החדש ייכנס לתוקף בהפעלה הבאה של התוכנה.</strong> עד אז ממשיכים
          לעבוד במיקום הקודם.
        </p>
      ) : (
        <p className="prose text-muted">
          זהו מקום מקומי במחשב שלכם, ולא תיקייה שמסתנכרנת לענן — מסמכי בית משפט הם חומר
          חסוי. אפשר לבחור מקום אחר, למשל כונן מוצפן או כונן עם יותר מקום פנוי.
        </p>
      )}

      {location.hasCollectedData && (
        <p className="prose text-muted">
          כבר נאספו כאן נתונים. שינוי מיקום <strong>אינו מעביר אותם</strong> — התוכנה תתחיל
          מחדש במקום החדש, והתיקייה הישנה תישאר כפי שהיא.
        </p>
      )}

      {error && <ErrorState>{error}</ErrorState>}

      <div className="wizard-actions">
        <button type="button" className="btn-secondary" onClick={() => void change()} disabled={busy}>
          {busy ? "…" : "בחרו מקום אחר"}
        </button>
      </div>
    </div>
  );
}

/**
 * How to reach נט המשפט: the card, or national identity alone.
 *
 * The card is the default and the primary button, because it is the complete mode — the
 * decisions' classification, proceedings, and documents with a text layer all come from
 * ממשק בתי תוכנה, which only the card can reach. National identity is a real choice for a
 * lawyer without a reader to hand, and its cost is laid out and agreed to before it is made.
 */
function ModeStep({
  heading,
  progress,
  onNext,
  onSkip,
}: StepProps & { onNext: (mode: AuthMode) => void; onSkip: () => void }) {
  const [mode, setMode] = useState<AuthMode>("card");
  const [accepted, setAccepted] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [restart, setRestart] = useState(false);
  const cardHelp = useId();
  const nationalHelp = useId();

  // Starts from whatever was chosen before, so returning to the wizard does not quietly
  // offer to switch an installation back to the card.
  useEffect(() => {
    let cancelled = false;
    api.auth
      .get()
      .then((status) => {
        if (!cancelled && status.mode) setMode(status.mode);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, []);

  async function save() {
    setSaving(true);
    setError(null);
    try {
      const saved = await api.auth.setMode(mode);
      forgetAuthMode();

      // Only when this run already built a browser for the other mode. Continuing would
      // walk the lawyer through steps that cannot work until the program is reopened.
      if (saved.restartRequired) {
        setRestart(true);
        return;
      }

      onNext(mode);
    } catch (e) {
      setError(e instanceof Error ? e.message : "שמירת הבחירה נכשלה.");
    } finally {
      setSaving(false);
    }
  }

  const canContinue = mode === "card" || accepted;

  return (
    <section className="card wizard-step">
      <Progress text={progress} />
      <h1 tabIndex={-1} ref={heading}>
        איך תתחברו לנט המשפט?
      </h1>

      <fieldset className="field">
        <legend>דרך ההתחברות</legend>
        <ul className="choice-list">
          <li>
            <label className="confirm-label">
              <input
                type="radio"
                name="auth-mode"
                value="card"
                checked={mode === "card"}
                onChange={() => setMode("card")}
                aria-describedby={cardHelp}
              />
              <span>
                <strong>כרטיס חכם</strong> — מומלץ
              </span>
            </label>
            <p className="field-help" id={cardHelp}>
              המצב המלא: ממשק בתי תוכנה ואתר נט המשפט. החלטות מסווגות, הליכים, ומסמכים
              ופרוטוקולים עם שכבת טקסט. הכרטיס צריך להיות בקורא, והקוד מוזן בכל סנכרון.
            </p>
          </li>
          <li>
            <label className="confirm-label">
              <input
                type="radio"
                name="auth-mode"
                value="nationalId"
                checked={mode === "nationalId"}
                onChange={() => setMode("nationalId")}
                aria-describedby={nationalHelp}
              />
              <span>
                <strong>הזדהות לאומית בלבד</strong> — בלי כרטיס
              </span>
            </label>
            <p className="field-help" id={nationalHelp}>
              הכול נמשך מאתר נט המשפט, אחרי כניסה בהזדהות לאומית. יש לזה מחיר — הוא מפורט
              כשבוחרים באפשרות הזאת.
            </p>
          </li>
        </ul>
      </fieldset>

      {mode === "nationalId" && <NationalIdCost accepted={accepted} onAccept={setAccepted} />}

      {error && <ErrorState>{error}</ErrorState>}

      {restart && (
        <p className="notice" role="status">
          הבחירה נשמרה. כדי לעבור אליה, <strong>סגרו את התוכנה ופתחו אותה מחדש</strong> — הדפדפן
          הפנימי לנט המשפט כבר הוקם בהפעלה הזאת עבור המצב הקודם.
        </p>
      )}

      <div className="wizard-actions">
        <button
          type="button"
          className="btn-primary"
          onClick={() => void save()}
          disabled={!canContinue || saving || restart}
        >
          {saving ? "שומר…" : "המשך"}
        </button>
        <button type="button" className="btn-secondary" onClick={onSkip}>
          דלגו
        </button>
      </div>
    </section>
  );
}

/**
 * The national-identity sign-in, in a window the lawyer drives.
 *
 * The button opens it; nothing else here does. The step then reads the session every few
 * seconds and moves on only once the server has read the page נט המשפט returned to as
 * signed in — a window that merely closed is not a sign-in.
 */
function SignInStep({
  heading,
  progress,
  onNext,
  onSkip,
}: StepProps & { onNext: () => void; onSkip: () => void }) {
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const fast = Boolean(status?.signingIn) || starting;

  useEffect(() => {
    let cancelled = false;
    const read = () =>
      api.auth
        .get()
        .then((found) => !cancelled && setStatus(found))
        .catch(() => undefined);

    void read();
    const timer = window.setInterval(() => void read(), fast ? 1000 : 4000);
    return () => {
      cancelled = true;
      window.clearInterval(timer);
    };
  }, [fast]);

  async function open() {
    setStarting(true);
    setError(null);
    try {
      await api.auth.signIn();
      setStatus(await api.auth.get());
    } catch (e) {
      setError(e instanceof Error ? e.message : "חלון הכניסה לא נפתח.");
    } finally {
      setStarting(false);
    }
  }

  const signedIn = status?.session?.signedIn === true && !status.signInRequired;

  return (
    <section className="card wizard-step">
      <Progress text={progress} />
      <h1 tabIndex={-1} ref={heading}>
        כניסה בהזדהות לאומית
      </h1>

      <p className="prose">
        כשתלחצו, ייפתח חלון של נט המשפט. לחצו בו על <strong>"הזדהות לאומית"</strong> והיכנסו
        כרגיל. החלון ייסגר מעצמו כשתחזרו לנט המשפט.
      </p>

      <div className="confirm-box">
        <h2>פרטי הכניסה נשארים שלכם</h2>
        <p className="prose">
          החלון מציג את שירות ההזדהות הלאומי עצמו. התוכנה אינה קוראת, ממלאת או שומרת את מה
          שמוקלד בו, ואינה מריצה בו דבר כל עוד הכניסה נמשכת.
        </p>
      </div>

      {error && <ErrorState>{error}</ErrorState>}

      {status?.signingIn && (
        <LoadingState>חלון הכניסה פתוח — היכנסו בו. הוא ייסגר מעצמו בסיום.</LoadingState>
      )}

      {status?.session && !status.signingIn && (
        <p className="notice" role="status">
          {signedIn ? "מחוברים לנט המשפט." : status.session.reason}
        </p>
      )}

      <div className="wizard-actions">
        {signedIn ? (
          <button type="button" className="btn-primary" onClick={onNext}>
            המשך
          </button>
        ) : (
          <button
            type="button"
            className="btn-primary"
            onClick={() => void open()}
            disabled={starting || Boolean(status?.signingIn)}
          >
            {status?.signingIn ? "ממתין לכניסה…" : "פתחו חלון כניסה"}
          </button>
        )}
        <button type="button" className="btn-secondary" onClick={onSkip}>
          דלגו
        </button>
      </div>
    </section>
  );
}

/**
 * The card, chosen for the lawyer wherever there is nothing to choose.
 */
function CardStep({
  heading,
  progress,
  onNext,
  onSkip,
  onNoCard,
}: StepProps & { onNext: () => void; onSkip: () => void; onNoCard?: () => void }) {
  const [certificates, setCertificates] = useState<Certificate[] | null>(null);
  const [chosen, setChosen] = useState<string | null>(null);
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    let cancelled = false;

    // Listing certificates reads the Windows store only. It does not touch the card and
    // does not ask for a PIN, so it is safe to do the moment this step opens.
    Promise.all([api.certificates(), api.settings.get()])
      .then(([found, current]) => {
        if (cancelled) return;
        setCertificates(found);
        setSettings(current);

        const usable = found.filter((c) => c.supportsClientAuthentication && !c.isExpired);

        // Exactly one usable certificate is not a choice, so it is not presented as one.
        setChosen(current.certificateThumbprint ?? (usable.length === 1 ? usable[0].thumbprint : null));
      })
      .catch((e: unknown) => {
        if (!cancelled) {
          setError(e instanceof Error ? e.message : "לא ניתן לקרוא את רשימת התעודות.");
        }
      });

    return () => {
      cancelled = true;
    };
  }, [attempt]);

  async function save() {
    if (!settings || !chosen) return;
    const certificate = certificates?.find((c) => c.thumbprint === chosen);

    setSaving(true);
    setError(null);
    try {
      await api.settings.put({
        ...settings,
        certificateThumbprint: chosen,
        // Read from the certificate rather than typed. It is sent in every request and has
        // to match what the certificate carries; a mismatch produces server errors that
        // never mention it, and the certificate already knows the answer.
        userId: certificate?.idNumber ?? settings.userId,
        lawyerName: settings.lawyerName ?? certificate?.displayName ?? null,
      });
      onNext();
    } catch (e) {
      setError(e instanceof Error ? e.message : "שמירת התעודה נכשלה.");
    } finally {
      setSaving(false);
    }
  }

  const usable = (certificates ?? []).filter((c) => c.supportsClientAuthentication);
  const selected = certificates?.find((c) => c.thumbprint === chosen);

  return (
    <section className="card wizard-step">
      <Progress text={progress} />
      <h1 tabIndex={-1} ref={heading}>
        הכרטיס החכם
      </h1>

      {onNoCard && (
        // The first screen of the quick road, so it says where the reader is: the program is
        // installed, and two short steps separate them from their cases.
        <p className="prose">
          התוכנה הותקנה. נותרו שני צעדים: לזהות את הכרטיס החכם שלכם, ולמשוך את רשימת התיקים
          מנט המשפט — ומיד אחר כך התוכנה תתחיל להוריד את תוכנם.
        </p>
      )}

      {error && <ErrorState>{error}</ErrorState>}
      {!certificates && !error && <LoadingState>מחפש תעודות במחשב…</LoadingState>}

      {certificates && usable.length === 0 && (
        <>
          <p className="prose">
            לא נמצאה תעודה שיכולה להתחבר לנט המשפט. בדרך כלל זה אומר אחד משלושה:
          </p>
          <ul className="prose check-list">
            <li>הכרטיס אינו בקורא, או שהקורא אינו מחובר.</li>
            <li>מנהל ההתקן של הכרטיס (Idopte) אינו מותקן.</li>
            <li>
              במאגר יש רק <strong>תעודת חתימה</strong>, שאינה יכולה לפתוח חיבור מאובטח.
            </li>
          </ul>
          <div className="wizard-actions">
            <button
              type="button"
              className="btn-primary"
              onClick={() => {
                setCertificates(null);
                setAttempt((a) => a + 1);
              }}
            >
              בדקו שוב
            </button>
            {onNoCard ? (
              <button type="button" className="btn-secondary" onClick={onNoCard}>
                אין לי כרטיס — התחברות בהזדהות לאומית
              </button>
            ) : (
              <button type="button" className="btn-secondary" onClick={onSkip}>
                המשיכו בלי כרטיס
              </button>
            )}
          </div>
        </>
      )}

      {certificates && usable.length === 1 && selected && (
        <>
          <p className="prose">נמצאה תעודה אחת שמתאימה להתחברות, והיא נבחרה עבורכם:</p>
          <CertificateCard certificate={selected} />
        </>
      )}

      {certificates && usable.length > 1 && (
        <>
          <p className="prose">
            במאגר יש יותר מתעודה אחת שיכולה להתחבר. בחרו את שלכם — התוכנה משתמשת בה כדי
            להזדהות מול נט המשפט.
          </p>
          <ul className="choice-list">
            {usable.map((certificate) => (
              <li key={certificate.thumbprint}>
                <label className="confirm-label">
                  <input
                    type="radio"
                    name="certificate"
                    value={certificate.thumbprint}
                    checked={chosen === certificate.thumbprint}
                    onChange={() => setChosen(certificate.thumbprint)}
                  />
                  <span>
                    {certificate.displayName}
                    {certificate.idNumber && (
                      <>
                        {" · ת.ז. "}
                        <bdi className="num">{certificate.idNumber}</bdi>
                      </>
                    )}
                    {certificate.isExpired && <strong> · פג תוקף</strong>}
                  </span>
                </label>
              </li>
            ))}
          </ul>
          {selected && <CertificateCard certificate={selected} />}
        </>
      )}

      {certificates && usable.length > 0 && (
        <div className="wizard-actions">
          <button type="button" className="btn-primary" onClick={save} disabled={!chosen || saving}>
            {saving ? "שומר…" : "זו התעודה שלי — המשך"}
          </button>
          {onNoCard ? (
            <button type="button" className="btn-secondary" onClick={onNoCard}>
              התחברות בהזדהות לאומית במקום
            </button>
          ) : (
            <button type="button" className="btn-secondary" onClick={onSkip}>
              דלגו
            </button>
          )}
        </div>
      )}
    </section>
  );
}

function CertificateCard({ certificate }: { certificate: Certificate }) {
  return (
    <dl className="review">
      <dt>על שם</dt>
      <dd>{certificate.displayName}</dd>
      <dt>מספר זהות</dt>
      <dd>
        {certificate.idNumber ? (
          <bdi className="num">{certificate.idNumber}</bdi>
        ) : (
          <span className="text-muted">לא מופיע בתעודה — יש להזין אותו בהגדרות</span>
        )}
      </dd>
      <dt>בתוקף עד</dt>
      <dd>
        <HDate value={certificate.notAfter} />
        {!certificate.isExpired && certificate.daysUntilExpiry < 60 && (
          // Worth flagging now: an expired certificate fails at the handshake, which
          // surfaces as a connection error that never mentions certificates.
          <strong> — נותרו {certificate.daysUntilExpiry} ימים</strong>
        )}
      </dd>
      <dt>מנפיק</dt>
      <dd>{certificate.issuer}</dd>
    </dl>
  );
}

/**
 * The collection, with the second PIN prompt announced before it happens.
 */
function CollectStep({
  heading,
  progress,
  mode,
  onDone,
  onSkip,
}: StepProps & { mode: AuthMode; onDone: () => void; onSkip: () => void }) {
  const [running, setRunning] = useState(false);
  const [report, setReport] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  async function collect() {
    setRunning(true);
    setError(null);
    setReport(null);

    try {
      // Walks every identity the card carries and stamps each case with the one it was
      // listed under. A case appears in exactly one identity's list, so a single-identity
      // collection would quietly leave the rest of the practice invisible.
      const { identities, added, syncOff } = await api.portal.collectAllIdentities();

      const perIdentity = identities
        .map(
          (i) =>
            `${i.label}: ${i.listed} תיקים` +
            (i.added ? `, ${i.added} חדשים` : "") +
            (i.problem ? ` (${i.problem})` : ""),
        )
        .join(" · ");

      setReport(
        `נסרקו ${identities.length} זהויות — ${perIdentity}.` +
          (added.length > 0
            ? ` סה"כ ${added.length} תיקים נוספו למעקב.`
            : " לא נמצאו תיקים חדשים.") +
          syncOffNote(syncOff),
      );
      onDone();
    } catch (e) {
      setError(e instanceof Error ? e.message : "משיכת התיקים נכשלה.");
    } finally {
      setRunning(false);
    }
  }

  return (
    <section className="card wizard-step">
      <Progress text={progress} />
      <h1 tabIndex={-1} ref={heading}>
        משיכת התיקים שלכם
      </h1>

      <p className="prose">
        עכשיו התוכנה תשאל את נט המשפט אילו תיקים יש לכם ותוסיף את כולם. אם יש לכם כמה
        זהויות — עורך דין, עמותה, אדם פרטי — היא תעבור על כולן, כי{" "}
        <strong>לכל זהות רשימת תיקים אחרת</strong>.
      </p>

      {/*
        Written for someone who has never heard of a TLS handshake or a PIN cache. The
        earlier wording explained the mechanism accurately and told a lawyer nothing they
        could use: what they need is that two prompts are coming, that it is normal, and
        that nobody but them will ever type the code.
      */}
      {mode === "card" ? (
        <div className="confirm-box">
          <h2>לפני שתלחצו: הכרטיס יבקש קוד פעמיים</h2>
          <p className="prose">
            התוכנה מתחברת לנט המשפט בשתי דרכים — אחת לשליפת תוכן התיקים, ואחת לאתר עצמו —
            וכל אחת מבקשת מהכרטיס לאשר בנפרד. הכרטיס הזה אינו זוכר את הקוד בין פעם לפעם, וכך
            הוא בנוי. <strong>שתי הבקשות הן דבר תקין ולא תקלה</strong>, והן יופיעו זו אחר זו.
          </p>
          <p className="prose">
            הקוד נשאר בכרטיס. התוכנה אינה רואה אותו, אינה שומרת אותו ולעולם לא תמלא אותו
            במקומכם.
          </p>
        </div>
      ) : (
        // No card, so no code — and no warning about one. What can interrupt this step
        // instead is the sign-in having ended, and it is said before it happens.
        <p className="prose">
          הסריקה נעשית באתר נט המשפט, בכניסה שכבר ביצעתם. אם הכניסה פגה בינתיים, תתבקשו
          להיכנס שוב — התוכנה לא תפתח את חלון הכניסה בעצמה.
        </p>
      )}

      {error && <ErrorState>{error}</ErrorState>}
      {report && <p className="notice" role="status">{report}</p>}

      {running && (
        <LoadingState>
          מתחבר לנט המשפט ואוסף את רשימת התיקים. זה עשוי לקחת דקה או שתיים — אל תסגרו את
          החלון.
        </LoadingState>
      )}

      <div className="wizard-actions">
        <button type="button" className="btn-primary" onClick={collect} disabled={running}>
          {running ? "מושך…" : "משכו את התיקים שלי"}
        </button>
        <button type="button" className="btn-secondary" onClick={onSkip} disabled={running}>
          לא עכשיו
        </button>
      </div>
    </section>
  );
}

/**
 * The last screen: one button that finishes, and one that disagrees with it.
 *
 * It used to be a fork — two large buttons of equal weight, "fetch everything now and from
 * now on" against "no, each case when I open it" — followed by a third button, "לתיקים שלי",
 * which finished the wizard. That reads correctly only to someone who read it. In practice
 * the wizard is clicked through, so people pressed the third button to get past the screen,
 * and the third button was the one that used to send them back to step 1.
 *
 * Now there is a default, the primary button applies it and leaves, and disagreeing takes a
 * deliberate second press. The default is a one-off fetch: it is what makes a fresh install
 * show ten cases with contents rather than ten cases reading "טרם עודכן", and it stops short
 * of the standing commitment — repeating on every launch — which is a decision about how
 * much privileged material accumulates on this machine and should be made on purpose.
 */
function DoneStep({ heading, onFinish }: StepProps & { onFinish: () => void }) {
  const [working, setWorking] = useState(false);
  const [everyLaunch, setEveryLaunch] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const everyLaunchId = useId();

  async function finish(fetchNow: boolean) {
    setWorking(true);
    setError(null);

    try {
      if (everyLaunch) {
        const settings = await api.settings.get();
        await api.settings.put({ ...settings, syncOnStartup: true });
      }

      // Started, not awaited to completion: it runs for minutes against a rate-limited
      // court system, and the whole promise of the screen is that work can begin now.
      if (fetchNow) await api.cases.syncAll();
    } catch (e) {
      // A failed sync must not trap anyone on the setup screen. The case list reports its
      // own freshness, and it is a better place to be than here.
      setError(e instanceof Error ? e.message : "המשיכה לא התחילה. אפשר להתחיל אותה מרשימת התיקים.");
      setWorking(false);
      return;
    }

    onFinish();
  }

  return (
    <section className="card wizard-step">
      <h1 tabIndex={-1} ref={heading}>
        הכול מוכן
      </h1>

      <p className="prose">
        התיקים שלכם ברשימה. כשתלחצו סיום, התוכנה תתחיל למשוך את <strong>תוכנם</strong> —
        החלטות, כתבי טענות, בקשות, דיונים והמסמכים — ברקע. אפשר להתחיל לעבוד מיד; מה
        שנמשך יופיע מעצמו.
      </p>

      <div className="field">
        <label className="confirm-label" htmlFor={everyLaunchId}>
          <input
            id={everyLaunchId}
            type="checkbox"
            checked={everyLaunch}
            onChange={(e) => setEveryLaunch(e.target.checked)}
          />
          <span>חזרו על כך בכל פתיחה של התוכנה</span>
        </label>
        <p className="field-help">
          כבוי כברירת מחדל. כשזה פועל, כל התיקים מתעדכנים בכל הפעלה — כלומר יותר חומר חסוי
          נצבר במחשב, ומוקדם יותר.
        </p>
      </div>

      {error && <ErrorState>{error}</ErrorState>}

      <p className="prose">
        בכל תיק תמצאו רשימה אחת של כל מה שיש בו, יומן דיונים, וייצוא לבקשה.{" "}
        <Link to="/how-it-works">איך זה עובד</Link>
      </p>

      <div className="wizard-actions">
        <button
          type="button"
          className="btn-primary"
          onClick={() => void finish(true)}
          disabled={working}
        >
          {working ? "מתחיל…" : "סיום — לתיקים שלי"}
        </button>
        <button
          type="button"
          className="btn-secondary"
          onClick={() => void finish(false)}
          disabled={working}
        >
          סיימו בלי למשוך עכשיו
        </button>
      </div>

      <p className="prose text-muted">
        אפשר לשנות את זה בכל רגע — בהגדרות, וגם לכל תיק בנפרד ברשימת התיקים.
      </p>
    </section>
  );
}
