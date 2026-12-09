import { useEffect, useState } from "react";

import { ErrorState, LoadingState } from "./Feedback";
import { api, type AppSettings } from "../lib/api";

const FIELDS = [
  ["lawyerName", 'שם עורך/ת הדין', 'למשל: עו"ד ישראלה ישראלי'],
  ["lawyerLicence", "מספר רישיון (מ.ר.)", "למשל: 12345"],
  ["lawyerAddress", "כתובת המשרד", "כפי שהיא מופיעה בכותרת"],
  ["lawyerPhone", "טלפון", ""],
  ["lawyerFax", "פקס", ""],
] as const;

/**
 * The letterhead: who is filing, and how the court reaches them.
 *
 * It belongs to the lawyer rather than to any case and heads every motion exported from
 * every one of them, so it is stored once with the rest of the settings — but it is *used*
 * on a case's export screen, and that is where someone discovers it is empty. So it renders
 * in both places from one implementation, and the two can never drift apart.
 *
 * Controlled when the settings screen renders it, because that screen owns the whole
 * settings object and saves it in one write. Left to manage itself on the export screen,
 * where nothing else is being edited. The distinction is not cosmetic: two components each
 * holding their own copy of the settings and each writing the whole object back is how a
 * certificate chosen a minute ago gets silently reverted by a form that never touched it.
 */
export function LawyerLetterhead({
  settings,
  onChange,
}: {
  settings?: AppSettings;
  onChange?: (patch: Partial<AppSettings>) => void;
}) {
  return settings && onChange ? (
    <Fields settings={settings} onChange={onChange} />
  ) : (
    <Standalone />
  );
}

function Fields({
  settings,
  onChange,
}: {
  settings: AppSettings;
  onChange: (patch: Partial<AppSettings>) => void;
}) {
  return (
    <>
      <p className="field-help">
        אלה נכנסים לכותרת של כל בקשה שמיוצאת מכל תיק, ולכן הם נשמרים פעם אחת. נט המשפט אינו
        מוסר את כתובת המשרד או את מספר הפקס — אין מאיפה לקחת אותם.
      </p>

      {FIELDS.map(([key, label, help]) => (
        <div className="field" key={key}>
          <label htmlFor={`${key}-field`}>{label}</label>
          <input
            id={`${key}-field`}
            value={settings[key] ?? ""}
            onChange={(e) => onChange({ [key]: e.target.value || null })}
            autoComplete="off"
          />
          {help && <p className="field-help">{help}</p>}
        </div>
      ))}
    </>
  );
}

/** The same fields, with their own load and save, for a screen that owns nothing else. */
function Standalone() {
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    let cancelled = false;

    api.settings
      .get()
      .then((current) => {
        if (!cancelled) setSettings(current);
      })
      .catch((e: unknown) => {
        if (!cancelled) {
          setError(e instanceof Error ? e.message : "לא ניתן לקרוא את ההגדרות.");
        }
      });

    return () => {
      cancelled = true;
    };
  }, []);

  async function save() {
    if (!settings) return;
    setBusy(true);
    setError(null);
    try {
      // Re-read before writing, and change only these five fields. Anything else that was
      // saved from another screen since this one loaded stays saved.
      const current = await api.settings.get();
      const patch = Object.fromEntries(FIELDS.map(([key]) => [key, settings[key]]));

      await api.settings.put({ ...current, ...patch });
      setSaved(`נשמר ב־${new Date().toLocaleTimeString("he-IL")}`);
    } catch (e) {
      setError(e instanceof Error ? e.message : "השמירה נכשלה.");
    } finally {
      setBusy(false);
    }
  }

  if (error) return <ErrorState>{error}</ErrorState>;
  if (!settings) return <LoadingState>טוען…</LoadingState>;

  return (
    <>
      <Fields
        settings={settings}
        onChange={(patch) => setSettings({ ...settings, ...patch })}
      />

      <div className="wizard-actions">
        <button type="button" className="btn-secondary" onClick={save} disabled={busy}>
          {busy ? "שומר…" : "שמרו את פרטי הכותרת"}
        </button>
      </div>

      {/* Polite: a save confirmation must not interrupt what the user is doing (SC 2.2.4). */}
      <p role="status" aria-live="polite" className="save-status">
        {saved}
      </p>
    </>
  );
}
