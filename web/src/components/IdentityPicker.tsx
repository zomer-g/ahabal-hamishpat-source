import { useId, useState } from "react";

import { useAuthMode } from "../hooks/useAuthMode";
import { api, type AppSettings, type PortalIdentity } from "../lib/api";

/**
 * Chooses which identity נט המשפט acts as.
 *
 * One smart card can be several people there — a lawyer, an association they represent,
 * the private person behind both — and the portal shows a different set of cases under
 * each. Until this existed the application collected under whichever identity the portal
 * happened to default to, and never said which one that was.
 *
 * The list is not stored and not guessed: it is read from the portal's own header when the
 * lawyer asks for it, because it is נט המשפט's list and nothing local can be trusted to
 * still match. Reading it costs a navigation, which is why it is behind a button rather
 * than loaded with the screen.
 */
export function IdentityPicker({
  settings,
  onChange,
}: {
  settings: AppSettings;
  onChange: (patch: Partial<AppSettings>) => void;
}) {
  const selectId = useId();
  const [identities, setIdentities] = useState<PortalIdentity[] | null>(null);
  const [state, setState] = useState<"idle" | "loading" | "failed">("idle");
  const [message, setMessage] = useState<string | null>(null);
  const mode = useAuthMode();

  async function load() {
    setState("loading");
    setMessage(null);
    try {
      const result = await api.portal.identities();
      setIdentities(result.identities);
      setState("idle");

      // Nothing is chosen for the user. If they have never picked, the portal's own
      // current identity is shown as the one in force — which is the truth — but it is
      // only written to settings when they choose it.
      if (!settings.portalIdentity && result.selected) {
        setMessage(
          `נט המשפט פועל כרגע כ"${
            result.identities.find((i) => i.value === result.selected)?.label ?? result.selected
          }". בחרו זהות כדי לקבע אותה.`,
        );
      }
    } catch (e: unknown) {
      setState("failed");
      setMessage(e instanceof Error ? e.message : "לא ניתן היה לקרוא את רשימת הזהויות.");
    }
  }

  return (
    <div className="field">
      <label htmlFor={selectId}>הזדהות בנט המשפט</label>

      {identities ? (
        <select
          id={selectId}
          value={settings.portalIdentity ?? ""}
          onChange={(e) => {
            const value = e.target.value;
            onChange({
              portalIdentity: value || null,
              portalIdentityLabel:
                identities.find((i) => i.value === value)?.label ?? null,
            });
          }}
        >
          <option value="">
            כפי שנט המשפט קובע (ללא קיבוע)
          </option>
          {identities.map((identity) => (
            <option key={identity.value} value={identity.value}>
              {identity.label}
            </option>
          ))}
        </select>
      ) : (
        <p className="prose">
          {settings.portalIdentityLabel ? (
            <>
              מקובע כרגע ל־<strong>{settings.portalIdentityLabel}</strong>.
            </>
          ) : (
            "לא נבחרה זהות, והתוכנה פועלת לפי מה שנט המשפט קובע."
          )}
        </p>
      )}

      <div className="wizard-actions">
        <button
          type="button"
          className="btn-secondary"
          onClick={load}
          disabled={state === "loading"}
        >
          {state === "loading"
            ? "קורא מנט המשפט…"
            : identities
              ? "רענן את רשימת הזהויות"
              : "קרא את הזהויות שלי מנט המשפט"}
        </button>
      </div>

      {message && (
        <p className={state === "failed" ? "error-state" : "notice"} role="status">
          {message}
        </p>
      )}

      <p className="field-help">
        {mode === "nationalId" ? "לאדם אחד" : "לכרטיס חכם אחד"} יכולות להיות כמה זהויות בנט
        המשפט — עורך הדין, תאגיד שהוא מייצג,
        והאדם הפרטי — ו<strong>לכל אחת רשימת תיקים אחרת</strong>. הבחירה כאן קובעת בשם מי
        התוכנה אוספת.
        <br />
        קריאת הרשימה פונה לנט המשפט ולכן{" "}
        {mode === "nationalId" ? "דורשת כניסה בתוקף בהזדהות לאומית" : "עשויה לבקש את קוד הכרטיס"}.
        הבחירה נאכפת בתחילת כל איסוף
        ומאומתת — אם נט המשפט לא החליף זהות, האיסוף נעצר ואומר זאת, במקום לשמור תיקים של
        זהות אחת תחת שם של אחרת.
      </p>
    </div>
  );
}
