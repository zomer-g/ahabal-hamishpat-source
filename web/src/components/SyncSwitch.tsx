import { useState } from "react";

import { api } from "../lib/api";

/**
 * Whether this case updates by itself.
 *
 * A toggle button rather than a checkbox in a form: there is nothing to submit, and the
 * change takes effect on the next background pass either way. `aria-pressed` is what
 * carries the state to a screen reader — the fill and the wording only repeat it.
 *
 * It governs the passes nobody asked for. Opening the case and pressing "update now" keeps
 * working with it off, which is the difference between a setting and a trap.
 */
export function SyncSwitch({
  storageKey,
  enabled,
  onChanged,
  compact = false,
  caseLabel,
}: {
  storageKey: string;
  enabled: boolean;
  onChanged: (enabled: boolean) => void;
  /**
   * One word for a table cell whose column header already says "עדכון אוטומטי". The
   * accessible name keeps the full phrase and adds the case, because a column of buttons all
   * named "פועל" tells a screen reader nothing about which case each one belongs to — and
   * it starts with the visible word, so speaking what is on screen still finds it (SC 2.5.3).
   */
  compact?: boolean;
  caseLabel?: string;
}) {
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  async function toggle() {
    setBusy(true);
    setFailed(null);
    try {
      const updated = await api.cases.setSyncEnabled(storageKey, !enabled);
      onChanged(updated.syncEnabled);
    } catch (e) {
      // Reported rather than silently reverted: a switch that springs back with no
      // explanation is read as a broken switch.
      setFailed(e instanceof Error ? e.message : "לא ניתן היה לשנות את ההגדרה.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <button
        type="button"
        className={enabled ? "sync-switch is-on" : "sync-switch"}
        aria-pressed={enabled}
        disabled={busy}
        onClick={toggle}
        aria-label={
          compact
            ? `${busy ? "משנה…" : enabled ? "פועל" : "כבוי"} — עדכון אוטומטי${caseLabel ? `, ${caseLabel}` : ""}`
            : undefined
        }
      >
        <span aria-hidden="true" className="sync-switch-dot" />
        {busy ? "משנה…" : compact ? (enabled ? "פועל" : "כבוי") : enabled ? "עדכון אוטומטי פועל" : "עדכון אוטומטי כבוי"}
      </button>

      {failed && (
        <span className="error-state" role="alert">
          {failed}
        </span>
      )}
    </>
  );
}
