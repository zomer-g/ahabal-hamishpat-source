import { useEffect, useId, useState, type ReactNode } from "react";
import { Link } from "react-router-dom";

import { SOURCE_NAMES } from "../lib/sources";
import { isValidIsraeliId } from "../lib/israeliId";
import { EmptyState, ErrorState, LoadingState } from "../components/Feedback";
import { IdentityPicker } from "../components/IdentityPicker";
import { LawyerLetterhead } from "../components/LawyerLetterhead";
import { PublicAccessSettings } from "../components/PublicAccessSettings";
import { ClaudeSkillSection } from "../components/ClaudeSkillSection";
import { DiagnosticsSettings } from "../components/DiagnosticsSettings";
import { UpdateSettings } from "../components/UpdateSettings";
import { HDate } from "../components/Num";
import { useApi } from "../hooks/useApi";
import { forgetAuthMode, useAuthMode } from "../hooks/useAuthMode";
import { NationalIdCost } from "../components/NationalIdCost";
import { api, type AppSettings, type AuthMode, type AuthStatus } from "../lib/api";

/**
 * The full explanation, folded away until it is wanted.
 *
 * Every setting here had a paragraph under it, and every paragraph was worth writing: they
 * record why a default is what it is, and what it costs to change. Shown all at once they
 * turned the screen into a document — six checkboxes and about eight hundred words, most
 * of it read by nobody. The one-line summary stays visible; the reasoning is one click
 * away and still there.
 */
function Explain({ children }: { children: ReactNode }) {
  return (
    <details className="explain">
      <summary>למה?</summary>
      <div className="field-help">{children}</div>
    </details>
  );
}

/**
 * Settings.
 *
 * Two tiers. What is visible is what someone might reasonably need to change: the card,
 * how the screen looks, and whether court documents are kept on this machine. Everything
 * else works correctly on its defaults and is folded into "הגדרות מתקדמות" — which is not
 * hiding it, it is admitting that a lawyer opening this screen is almost always here for
 * one of the first three.
 */
export default function SettingsPage() {
  const { state } = useApi(() => api.settings.get(), []);
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (state.status === "ready") setSettings(state.data);
  }, [state]);

  // Applied immediately so the choice is visible while making it, not only after saving.
  useEffect(() => {
    if (!settings) return;
    const root = document.documentElement;
    root.dataset.theme = settings.theme;
    root.dataset.textScale = String(settings.textScale);
    if (settings.reduceMotion) root.dataset.motion = "off";
    else delete root.dataset.motion;
  }, [settings]);

  async function save() {
    if (!settings) return;
    setError(null);
    try {
      await api.settings.put(settings);
      setSaved(`ההגדרות נשמרו ב־${new Date().toLocaleTimeString("he-IL")}`);
    } catch (e) {
      setError(e instanceof Error ? e.message : "שמירת ההגדרות נכשלה.");
    }
  }

  if (state.status === "loading") return <LoadingState>טוען הגדרות…</LoadingState>;
  if (state.status === "error") return <ErrorState>{state.message}</ErrorState>;
  if (!settings) return null;

  const change = (patch: Partial<AppSettings>) => setSettings({ ...settings, ...patch });

  return (
    <>
      <h1>הגדרות</h1>

      <AuthModeSection />
      {/* A certificate means nothing to an installation that works without a card, and a
          picker for one would suggest that it does. */}
      {settings.authMode !== "nationalId" && (
        <CertificateSection settings={settings} onChange={change} />
      )}
      <PresentationSection settings={settings} onChange={change} />
      <LocalDataSection settings={settings} />
      {/* Visible rather than folded into "מתקדם", because it is the only thing in this
          application that contacts a server on its own. A switch for that belongs where
          someone finds it without going looking. */}
      <UpdateSettings settings={settings} onChange={change} />

      {/* Beside the update log, deliberately. They are the two places this program contacts a
          server without being asked at that moment, and they owe the same account of it. */}
      <section className="card">
        <h2>פניות לאתר הציבורי</h2>
        <p className="prose">
          תיקים ברשימת "תיקים במעקב" נבדקים מדי פעם מול המידע הפומבי של נט המשפט. הבדיקה
          נעשית בדפדפן <strong>שאינו נושא תעודה כלל</strong> — היא אינה יכולה לבקש קוד
          כרטיס, ואינה מיוחסת לכם באתר. רשימה ריקה פירושה אפס פניות.
        </p>
        <PublicAccessSettings />
      </section>

      <ClaudeSkillSection />

      <IntegrationSection settings={settings} onChange={change} />
      {/* Its own section, not folded into "מתקדם": it is what support will ask a lawyer to
          find, over the phone, and "open settings, יומן אבחון" has to be enough. */}
      <DiagnosticsSettings />
      <AdvancedSection settings={settings} onChange={change} />

      {error && <ErrorState>{error}</ErrorState>}

      <div className="wizard-actions">
        <button type="button" className="btn-primary" onClick={save}>
          שמרו הגדרות
        </button>
      </div>

      {/* Polite: a save confirmation must not interrupt what the user is doing (SC 2.2.4). */}
      <p role="status" aria-live="polite" className="save-status">
        {saved}
      </p>
    </>
  );
}

type SectionProps = {
  settings: AppSettings;
  onChange: (patch: Partial<AppSettings>) => void;
};

const MODE_LABEL: Record<AuthMode, string> = {
  card: "כרטיס חכם — ממשק בתי תוכנה ואתר נט המשפט",
  nationalId: "הזדהות לאומית — אתר נט המשפט בלבד, בלי כרטיס",
};

/**
 * How this installation reaches נט המשפט, and the one way to change it.
 *
 * Saved on its own route rather than with the form below. The form saves whatever it holds,
 * and switching the engine every source runs through is not something a "שמרו הגדרות" press
 * should be able to do by accident. Switching to national identity asks for the same
 * agreement to its cost that the wizard does.
 */
function AuthModeSection() {
  const [status, setStatus] = useState<AuthStatus | null>(null);
  const [target, setTarget] = useState<AuthMode | null>(null);
  const [accepted, setAccepted] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    api.auth
      .get()
      .then((found) => !cancelled && setStatus(found))
      .catch((e: unknown) => {
        if (!cancelled) setError(e instanceof Error ? e.message : "לא ניתן לקרוא את מצב העבודה.");
      });
    return () => {
      cancelled = true;
    };
  }, []);

  if (!status) {
    return error ? (
      <section className="card settings-section">
        <h2>מצב עבודה</h2>
        <ErrorState>{error}</ErrorState>
      </section>
    ) : null;
  }

  const current: AuthMode = status.mode ?? "card";
  const other: AuthMode = current === "card" ? "nationalId" : "card";

  async function switchMode() {
    if (!target) return;
    setError(null);
    try {
      const saved = await api.auth.setMode(target);
      forgetAuthMode();
      setStatus(await api.auth.get());
      setTarget(null);
      setAccepted(false);
      setNotice(
        saved.restartRequired
          ? "המצב נשמר. הוא ייכנס לתוקף אחרי שתסגרו את התוכנה ותפתחו אותה מחדש."
          : "המצב נשמר.",
      );
    } catch (e) {
      setError(e instanceof Error ? e.message : "שמירת המצב נכשלה.");
    }
  }

  const sessionText = status.signingIn
    ? "חלון הכניסה פתוח"
    : status.signInRequired
      ? "הכניסה פגה — היכנסו מהפס שבראש המסך"
      : status.session?.signedIn
        ? "מחוברים"
        : "לא מחוברים — היכנסו מהפס שבראש המסך";

  return (
    <section className="card settings-section">
      <h2>מצב עבודה</h2>

      <dl className="review">
        <dt>התחברות לנט המשפט</dt>
        <dd>{MODE_LABEL[current]}</dd>
        {status.runningMode === "nationalId" && (
          <>
            <dt>כניסה</dt>
            <dd>{sessionText}</dd>
          </>
        )}
      </dl>

      {status.restartRequired && (
        <p className="notice">
          נבחר מצב שונה מזה שהתוכנה פועלת בו כעת. הוא ייכנס לתוקף אחרי שתסגרו את התוכנה ותפתחו
          אותה מחדש.
        </p>
      )}

      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}
      {error && <ErrorState>{error}</ErrorState>}

      {target === null ? (
        <div className="wizard-actions">
          <button type="button" className="btn-secondary" onClick={() => setTarget(other)}>
            {other === "nationalId" ? "עברו להזדהות לאומית, בלי כרטיס" : "עברו לכרטיס חכם"}
          </button>
        </div>
      ) : (
        <>
          {target === "nationalId" && (
            <NationalIdCost accepted={accepted} onAccept={setAccepted} />
          )}
          {target === "card" && (
            <p className="prose">
              במצב הכרטיס התוכנה פונה גם לממשק בתי תוכנה. צריך לבחור תעודה בהגדרות, והכרטיס
              יבקש קוד בכל סנכרון.
            </p>
          )}
          <div className="wizard-actions">
            <button
              type="button"
              className="btn-primary"
              onClick={() => void switchMode()}
              disabled={target === "nationalId" && !accepted}
            >
              אישור המעבר
            </button>
            <button
              type="button"
              className="btn-secondary"
              onClick={() => {
                setTarget(null);
                setAccepted(false);
              }}
            >
              ביטול
            </button>
          </div>
        </>
      )}
    </section>
  );
}

export function IdNumberField({ value, onChange }: { value: string; onChange: (value: string) => void }) {
  const id = useId();
  const helpId = useId();
  const trimmed = value.trim();
  const invalid = trimmed.length > 0 && !isValidIsraeliId(trimmed);

  return (
    <div className="field">
      <label htmlFor={id}>מספר זהות של עורך הדין</label>
      <input
        id={id}
        type="text"
        inputMode="numeric"
        autoComplete="off"
        dir="ltr"
        value={value}
        aria-describedby={helpId}
        aria-invalid={invalid || trimmed.length === 0}
        onChange={(e) => onChange(e.target.value.replace(/\D/g, "").slice(0, 9))}
      />
      <p id={helpId} className="field-help">
        {trimmed.length === 0 ? (
          <strong>
            בלי מספר הזהות התיקים אינם מסתנכרנים מממשק בתי תוכנה. הזינו את מספר הזהות של בעל
            הכרטיס, תשע ספרות, ולחצו "שמרו הגדרות".
          </strong>
        ) : invalid ? (
          <strong>המספר אינו תקין — בדקו את תשע הספרות, כולל ספרת הביקורת.</strong>
        ) : (
          "מספר הזהות נשלח לנט המשפט בכל בקשה, כפי שנדרש. הוא נשמר מוצפן במחשב הזה בלבד."
        )}
      </p>
    </div>
  );
}

function CertificateSection({ settings, onChange }: SectionProps) {
  const { state } = useApi(() => api.certificates(), []);
  const selectId = useId();

  return (
    <section className="card settings-section">
      <h2>כרטיס חכם</h2>

      <p className="prose">
        התוכנה מתחברת לנט המשפט בתעודת עורך הדין שבכרטיס. רשימת התעודות נקראת ממאגר התעודות
        של ווינדוס בלבד — היא אינה נוגעת בכרטיס ואינה מבקשת קוד.
      </p>

      {state.status === "loading" && <LoadingState>מחפש תעודות…</LoadingState>}
      {state.status === "error" && <ErrorState>{state.message}</ErrorState>}

      {state.status === "ready" &&
        (state.data.length === 0 ? (
          <EmptyState>
            לא נמצאה תעודת עורך דין במאגר התעודות. ודאו שהכרטיס בקורא ושמנהל ההתקן שלו
            מותקן. <Link to="/setup">חזרה להגדרה הראשונית</Link>
          </EmptyState>
        ) : (
          <div className="field">
            <label htmlFor={selectId}>תעודה</label>
            <select
              id={selectId}
              value={settings.certificateThumbprint ?? ""}
              onChange={(e) => {
                const thumbprint = e.target.value || null;
                const chosen = state.data.find((c) => c.thumbprint === thumbprint);
                // The ת״ז travels with the certificate. It is sent in every request and
                // has to match what the certificate carries; a mismatch produces server
                // errors that never mention it.
                onChange({
                  certificateThumbprint: thumbprint,
                  userId: chosen?.idNumber ?? settings.userId,
                });
              }}
            >
              <option value="">— בחרו תעודה —</option>
              {/*
                Named by what tells them apart, not by their distinguished name. A card
                carries two certificates for the same person that differ only in what they
                are for, and the store can also hold a colleague's — three lines that read
                as "CN=…, OU=…, O=…, C=IL, SERIALNUMBER=…" and have to be diffed by eye.
              */}
              {state.data.map((c) => (
                <option key={c.thumbprint} value={c.thumbprint}>
                  {c.displayName}
                  {c.idNumber ? ` · ת.ז. ${c.idNumber}` : ""}
                  {` · ${c.purpose}`}
                  {` · ${c.shortThumbprint}`}
                  {c.isExpired ? " · פג תוקף" : ""}
                </option>
              ))}
            </select>

            {/*
              The signing-only sibling fails at the TLS layer with an error that never
              mentions certificates, so choosing it is caught here rather than an hour later.
            */}
            {state.data.some(
              (c) =>
                c.thumbprint === settings.certificateThumbprint &&
                !c.supportsClientAuthentication,
            ) && (
              <p className="notice" role="status">
                התעודה שנבחרה היא <strong>תעודת חתימה בלבד</strong> ואינה יכולה להתחבר לנט
                המשפט. בחרו את זו שמסומנת "מתחברת לנט המשפט".
              </p>
            )}

            {state.data
              .filter((c) => c.thumbprint === settings.certificateThumbprint)
              .map((c) => (
                <dl key={c.thumbprint} className="review">
                  <dt>מנפיק</dt>
                  <dd>{c.issuer}</dd>
                  <dt>בתוקף עד</dt>
                  <dd>
                    <HDate value={c.notAfter} />
                    {!c.isExpired && c.daysUntilExpiry < 60 && (
                      // Worth flagging early: an expired certificate fails at the TLS
                      // handshake, which surfaces as a connection error rather than
                      // anything that mentions the certificate.
                      <strong> — נותרו {c.daysUntilExpiry} ימים</strong>
                    )}
                  </dd>
                  <dt>מספר זהות</dt>
                  <dd>
                    {c.idNumber ? (
                      <bdi className="num">{settings.userId ?? c.idNumber}</bdi>
                    ) : (
                      <span className="text-muted">לא נקרא מהתעודה — הזינו אותו למטה</span>
                    )}
                  </dd>
                </dl>
              ))}

            {/* Typed by hand only where the certificate does not carry it. Where it does, it
                has to match the certificate, and a field to change it would be a way to break
                every request. Reported 4.11: the wizard said "enter it in settings", and there
                was nowhere here to enter it — the first PIN prompt was skipped for want of it,
                and the cases never synced. */}
            {state.data.some(
              (c) => c.thumbprint === settings.certificateThumbprint && !c.idNumber,
            ) && (
              <IdNumberField
                value={settings.userId ?? ""}
                onChange={(userId) => onChange({ userId: userId || null })}
              />
            )}
          </div>
        ))}
    </section>
  );
}

function PresentationSection({ settings, onChange }: SectionProps) {
  const themeId = useId();
  const scaleId = useId();

  return (
    <section className="card settings-section">
      <h2>תצוגה ונגישות</h2>

      <div className="field">
        <label htmlFor={themeId}>ערכת צבעים</label>
        <select
          id={themeId}
          value={settings.theme}
          onChange={(e) => onChange({ theme: e.target.value })}
        >
          <option value="default">רגילה</option>
          <option value="high-contrast">ניגודיות גבוהה</option>
        </select>
        <p className="field-help">
          שתי הערכות עומדות ביחס ניגודיות של 7:1 לפחות; הגבוהה מגדילה אותו עוד.
        </p>
      </div>

      <div className="field">
        <label htmlFor={scaleId}>גודל טקסט</label>
        <select
          id={scaleId}
          value={settings.textScale}
          onChange={(e) => onChange({ textScale: Number(e.target.value) })}
        >
          <option value={100}>רגיל</option>
          <option value={125}>גדול — 125%</option>
          <option value={150}>גדול מאוד — 150%</option>
        </select>
        <p className="field-help">התצוגה מסתדרת מחדש ואינה דורשת גלילה לרוחב.</p>
      </div>

      <div className="field">
        <label className="confirm-label">
          <input
            type="checkbox"
            checked={settings.reduceMotion}
            onChange={(e) => onChange({ reduceMotion: e.target.checked })}
          />
          <span>בטלו אנימציות ומעברים</span>
        </label>
        <p className="field-help">
          התוכנה מכבדת גם את הגדרת מערכת ההפעלה; הסימון כאן מבטל אנימציות בכל מקרה.
        </p>
      </div>
    </section>
  );
}

export function LocalDataSection({ settings }: Pick<SectionProps, "settings">) {
  return (
    <section className="card settings-section">
      <h2>מסמכים במחשב</h2>

      <p className="prose">
        מסמכי בית משפט הם חומר חסוי. ההגדרות ורשימת התיקים מוצפנות במפתח של חשבון המשתמש שלכם
        בווינדוס. קובצי המסמכים, וקובץ המידע של כל תיק שלצידם (<bdi>תיק.md</bdi>,{" "}
        <bdi>case.json</bdi>), נשמרים כפי שהם, כדי שתוכלו לפתוח אותם בכל תוכנה.
      </p>

      {/* No checkbox here, on purpose. There used to be one, "שמרו עותקים מקומיים של
          מסמכים", and nothing read it: documents were saved whatever it said. What decides
          what lands on disk is the background-fetch switch below, so this says which way
          it is set rather than offering a second switch that does nothing. */}
      <p className="prose">
        {settings.fetchDocumentsInBackground
          ? "כל מסמך בתיקים שבמעקב נשמר במחשב: התוכנה משלימה אותם ברקע אחרי כל סנכרון, וגם כל מסמך שפותחים."
          : `ההשלמה ברקע כבויה. נשמרים במחשב המסמכים מ${SOURCE_NAMES.api} של כל תיק שמסנכרנים, וכל מסמך שפותחים. מה שכבר נשמר נשאר.`}{" "}
        את ההשלמה ברקע מפעילים ומכבים ב"הגדרות מתקדמות", למטה. מוחקים את המסמכים של תיק
        מהמחשב במסך התיק, בחלק "העותק המקומי במחשב". התוכנה אינה מוחקת מסמכים מעצמה.
      </p>
    </section>
  );
}

/**
 * Letting another program on this machine read what has been collected.
 *
 * Folded, and off until switched on. What it opens is the read surface and only that: a
 * second loopback port that answers `/api/local/v1` to a caller holding the key, for `GET`
 * requests, from the disk. It cannot sync, cannot reach נט המשפט, cannot touch the card and
 * cannot see the settings — including this key.
 *
 * The key is minted on the server and copied out of here by hand. It is deliberately absent
 * from the discovery file, which any program running as this user can read: a key in that
 * file is a key given to every program on the machine.
 */
function IntegrationSection({ settings, onChange }: SectionProps) {
  const portId = useId();
  const { state } = useApi(() => api.settings.localApi(), []);
  const [token, setToken] = useState<string | null>(settings.localApiToken);
  const [copied, setCopied] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function mint() {
    setBusy(true);
    try {
      const result = await api.settings.mintLocalApiToken();
      setToken(result.token);
      onChange({ localApiToken: result.token });
      // The previous key stopped working the moment that returned, so say so rather than
      // leaving someone to discover it from a consumer that suddenly gets 403.
      setCopied("נוצר טוקן חדש. הטוקן הקודם, אם היה, אינו תקף יותר.");
    } finally {
      setBusy(false);
    }
  }

  async function revoke() {
    setBusy(true);
    try {
      await api.settings.revokeLocalApiToken();
      setToken(null);
      onChange({ localApiToken: null });
      setCopied("הטוקן בוטל. אף תוכנה אינה יכולה לקרוא יותר.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <details className="card settings-section">
      <summary>
        <h2>שיתוף נתונים עם תוכנות אחרות במחשב</h2>
      </summary>

      <p className="prose">
        כבוי כברירת מחדל. כשמפעילים אותו, תוכנה אחרת <strong>במחשב הזה בלבד</strong> יכולה
        לקרוא את מה שכבר נאסף — רשימות התיקים, המסמכים והדיונים — דרך{" "}
        <code>/api/local/v1</code>. היא <strong>אינה</strong> יכולה לסנכרן, לפנות לנט המשפט,
        לגעת בכרטיס או לראות את ההגדרות.
      </p>

      <div className="field">
        <label className="confirm-label">
          <input
            type="checkbox"
            checked={settings.localApiEnabled}
            onChange={(e) => onChange({ localApiEnabled: e.target.checked })}
          />
          <span>לאפשר קריאה מתוכנה אחרת במחשב</span>
        </label>
        <Explain>
          התוכנה מאזינה ממילא ב‑<bdi className="num">127.0.0.1</bdi> בפורט שמשתנה בכל הפעלה,
          ורק היא עצמה יודעת אותו. ההפעלה מוסיפה כתובת שנייה בפורט קבוע, שאפשר לתת אותה
          לתוכנה אחרת — ומאפשרת גישה אליה רק למי שמחזיק את הטוקן שכאן, רק בקריאה, ורק לנתיב
          אחד. שינוי הפורט נכנס לתוקף בהפעלה הבאה; כיבוי וביטול טוקן חלים מיד.
        </Explain>
      </div>

      <div className="field">
        <label htmlFor={portId}>פורט</label>
        <input
          id={portId}
          type="number"
          className="num"
          min={1024}
          max={65535}
          value={settings.localApiPort}
          onChange={(e) => onChange({ localApiPort: Number(e.target.value) })}
        />
        <p className="field-help">
          ברירת המחדל <bdi className="num">8714</bdi>. הפורט נכתב ל־
          <code>%LOCALAPPDATA%\Ahabal\local-api.json</code> כדי שתוכנה אחרת תמצא אותו.{" "}
          <strong>הטוקן אינו נכתב לשם</strong> — כל תוכנה במחשב יכולה לקרוא את הקובץ הזה.
        </p>
      </div>

      <div className="field">
        <span className="field-label">טוקן</span>
        {token ? (
          <>
            {/* Read-only rather than hidden: copying it into the consumer is the point, and
                it is already only visible to whoever is sitting at this machine. */}
            <input type="text" className="num" readOnly value={token} aria-label="טוקן קריאה" />
            <div className="wizard-actions">
              <button type="button" onClick={mint} disabled={busy}>
                צרו טוקן חדש
              </button>
              <button type="button" onClick={revoke} disabled={busy}>
                בטלו את הטוקן
              </button>
            </div>
          </>
        ) : (
          <>
            <p className="field-help">טרם נוצר טוקן, ולכן כל בקשה מבחוץ נדחית.</p>
            <button type="button" className="btn-primary" onClick={mint} disabled={busy}>
              צרו טוקן
            </button>
          </>
        )}
        <p role="status" aria-live="polite" className="save-status">
          {copied}
        </p>
      </div>

      {/*
        What is actually happening, not what was asked for. A port held by another program,
        or a switch turned on since the application started, both leave a screen that says
        "on" over a surface that answers nothing.
      */}
      {state.status === "ready" && (
        <p className={state.data.problem ? "notice" : "prose text-muted"} role="status">
          {state.data.problem ??
            (state.data.listening
              ? `מאזין ב־${state.data.url}.`
              : "אינו מאזין. אם הרגע הפעלתם — הפעילו מחדש את התוכנה.")}
        </p>
      )}
    </details>
  );
}

/**
 * Everything that works correctly on its default.
 *
 * Not hidden — folded. A lawyer who opens the settings screen is almost always here to
 * change the certificate or the text size, and meeting six more checkboxes on the way is
 * what made the screen read as a configuration file.
 */
function AdvancedSection({ settings, onChange }: SectionProps) {
  const mode = useAuthMode();

  return (
    <details className="card settings-section settings-advanced">
      <summary>
        <h2>הגדרות מתקדמות</h2>
      </summary>

      <p className="prose text-muted">
        כל אלה פועלים כראוי כפי שהם. שנו אותם אם יש לכם סיבה.
      </p>

      {/* Not a choice without a card: the site is then the only source, and switching it off
          would leave nothing to sync from. The server ignores the setting in that mode too. */}
      {mode !== "nationalId" && (
        <div className="field">
          <label className="confirm-label">
            <input
              type="checkbox"
              checked={settings.collectFromPortal}
              onChange={(e) => onChange({ collectFromPortal: e.target.checked })}
            />
            <span>לאסוף גם מ{SOURCE_NAMES.portal}</span>
          </label>
          <p className="field-help">
            מופעל. <strong>בלעדיו אין שמות תיקים, אין דיונים, אין כתבי טענות ואין בקשות.</strong>
          </p>
          <Explain>
            {SOURCE_NAMES.api} אינו מחזיר את שם התיק, ואין בו דרך לקבל דיון שטרם התקיים.
            שניהם נאספים מאתר נט המשפט. האיסוף עולה בהזנת קוד כרטיס נוספת, כי התוכנה ניגשת
            לנט המשפט בשתי דרכים נפרדות והכרטיס מבקש אישור לכל אחת. זה קורה פעם אחת בכל
            הפעלה של התוכנה, לא בכל תיק. <Link to="/how-it-works">הסבר מלא</Link>
          </Explain>
        </div>
      )}

      <IdentityPicker settings={settings} onChange={onChange} />

      <div className="field">
        <label className="confirm-label">
          <input
            type="checkbox"
            checked={settings.fetchDocumentsInBackground}
            onChange={(e) => onChange({ fetchDocumentsInBackground: e.target.checked })}
          />
          <span>להשלים מסמכים ברקע אחרי הסנכרון</span>
        </label>
        <p className="field-help">
          מופעל. בלעדיו מסמכי {SOURCE_NAMES.portal} נמשכים רק כשפותחים אותם, והפתיחה אורכת כדקה.
        </p>
        <Explain>
          העדכון עצמו קצר ומביא את הרשימות. אחרי שהוא מסתיים התוכנה ממשיכה בשקט ומורידה את
          המסמכים החסרים בכל התיקים — תחילה מ{SOURCE_NAMES.api}, כי משם מגיע קובץ שאפשר
          לחפש בתוכו, ואחר כך מ{SOURCE_NAMES.portal}, שם המסמכים מגיעים כתמונות של עמודים
          ומורכבים לקובץ. ההורדה מפנה את הדרך לכל פעולה שאתם מבקשים, ומתקדמת לאט כדי שנט
          המשפט לא יחסום אותה. משמעותה שמסמכי בית משפט מצטברים במחשב הזה בלי שביקשתם כל
          אחד מהם בנפרד.
        </Explain>
      </div>

      <div className="field">
        <label className="confirm-label">
          <input
            type="checkbox"
            checked={settings.syncOnStartup}
            onChange={(e) => onChange({ syncOnStartup: e.target.checked })}
          />
          <span>לסנכרן את כל התיקים בכל פתיחה של התוכנה</span>
        </label>
        <p className="field-help">
          כבוי. כשמופעל — החלטה שניתנה בלילה כבר על המחשב לפני שפותחים את התיק.
        </p>
        <Explain>
          זו כמות עבודה אמיתית — הרשימות ואז המסמכים של כל תיק במעקב — והתחלה שלה בלי
          שביקשתם, על מחשב שהרגע נדלק, היא החלטה שראוי שתקבלו ולא שתירשו. היא רצה מאחורי כל
          מה שאתם עושים, תיק אחד בכל פעם, ואפשר לעצור אותה מהבאנר.
        </Explain>
      </div>

      <fieldset className="field">
        <legend>פרטי עורך הדין לכותרת הבקשות</legend>
        {/* The same form that appears on a case's export tab, from one implementation.
            Controlled here, because this screen owns the whole settings object and writes
            it in one go — a second component writing its own copy back would revert
            whatever else was changed on the way. */}
        <LawyerLetterhead settings={settings} onChange={onChange} />
      </fieldset>
    </details>
  );
}
