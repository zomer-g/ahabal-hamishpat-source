import { useState } from "react";

import { api } from "../lib/api";

/**
 * Marks a case as a favourite, which puts it at the top of the list.
 *
 * A toggle button, like the update switch beside it: `aria-pressed` carries the state, and
 * the name says which case it is about, so a list of twenty stars read aloud is twenty
 * different buttons rather than twenty "כוכב". The shape repeats the state — a filled star
 * and an outline — so it does not depend on colour (SC 1.4.1).
 *
 * Display only. It does not touch whether or when the case is updated.
 */
export function FavoriteStar({
  storageKey,
  caseLabel,
  favorite,
  onChanged,
}: {
  storageKey: string;
  caseLabel: string;
  favorite: boolean;
  onChanged: (favorite: boolean) => void;
}) {
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  async function toggle() {
    setBusy(true);
    setFailed(null);
    try {
      const updated = await api.cases.setFavorite(storageKey, !favorite);
      onChanged(updated.favorite ?? false);
    } catch (e) {
      setFailed(e instanceof Error ? e.message : "לא ניתן היה לשנות את הסימון.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <button
        type="button"
        className={favorite ? "favorite-star is-on" : "favorite-star"}
        aria-pressed={favorite}
        aria-label={`מועדף: ${caseLabel}`}
        title={favorite ? "הסירו מהמועדפים" : "סמנו כמועדף — התיק יעלה לראש הרשימה"}
        disabled={busy}
        onClick={toggle}
      >
        <span aria-hidden="true">{favorite ? "★" : "☆"}</span>
      </button>

      {failed && (
        <span className="error-state" role="alert">
          {failed}
        </span>
      )}
    </>
  );
}
