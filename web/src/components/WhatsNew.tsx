import { useCallback, useEffect, useState } from "react";
import { Link } from "react-router-dom";

import { HDate } from "./Num";
import { api, type WhatsNew as WhatsNewData, type WhatsNewItem } from "../lib/api";

/**
 * What arrived since you last looked.
 *
 * This is the reason to open the application in the morning. Without it, finding out that
 * a decision was issued overnight means remembering what the case looked like yesterday —
 * which nobody does across twenty cases.
 *
 * It costs nothing to produce: the syncs already write their results to disk, and the
 * server notices which entries were not there before. Nothing here reaches נט המשפט, asks
 * for a PIN, or counts against the portal's rate limit.
 *
 * Two states are deliberately not the same. "Nothing new since Tuesday" is a quiet week;
 * "nothing has ever been synced" is an application that has not started working yet, and
 * showing the first message for the second state is how someone concludes their case files
 * are empty.
 */
export function WhatsNew() {
  const [data, setData] = useState<WhatsNewData | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try {
      setData(await api.whatsNew.get());
    } catch {
      // A panel that cannot read its own file says nothing rather than claiming there is
      // nothing new. The rest of the screen is unaffected either way.
      setData(null);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  if (!data) return null;

  if (data.count === 0) {
    // Nothing to say on a machine that has never synced anything: the screen below already
    // says the case list is empty, and a second "nothing new" underneath it would be noise.
    if (!data.everSynced) return null;

    return (
      <p className="whats-new-quiet" role="status">
        אין חדש בתיקים שלכם
        {data.acknowledgedAt ? (
          <>
            {" "}
            מאז <HDate value={data.acknowledgedAt} withTime />.
          </>
        ) : (
          " מאז הסנכרון הקודם."
        )}
      </p>
    );
  }

  // Grouped by case, because "three things happened" is less useful than "three things
  // happened in this case" when deciding what to open.
  const byCase = new Map<string, WhatsNewItem[]>();
  for (const item of data.items) {
    const bucket = byCase.get(item.caseStorageKey);
    if (bucket) bucket.push(item);
    else byCase.set(item.caseStorageKey, [item]);
  }

  async function markRead() {
    setBusy(true);
    try {
      await api.whatsNew.ack();
      await load();
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card whats-new" aria-labelledby="whats-new-heading">
      <div className="whats-new-head">
        <h2 id="whats-new-heading">
          חדש בתיקים שלכם{" "}
          <span className="chip is-count">
            <bdi className="num">{data.count}</bdi>
          </span>
        </h2>
        {/* Explicit rather than a timer. A panel that cleared itself would hide a decision
            from anyone who opened the application, was interrupted, and came back later. */}
        <button type="button" className="btn-secondary btn-small" onClick={markRead} disabled={busy}>
          {busy ? "מסמן…" : "סמנו שראיתי"}
        </button>
      </div>

      {[...byCase.entries()].map(([storageKey, items]) => (
        <section key={storageKey} className="whats-new-case">
          <h3>
            <Link to={`/cases/${encodeURIComponent(storageKey)}`}>
              {items[0].caseName ?? (
                <>
                  תיק <bdi className="num">{items[0].caseDisplay}</bdi>
                </>
              )}
            </Link>
          </h3>
          <ul className="whats-new-list">
            {items.map((item) => (
              <li key={`${storageKey}-${item.id}`}>
                <span className="chip is-static">{item.kindLabel}</span> {item.title}
                {item.date && (
                  <span className="text-muted">
                    {" · "}
                    <HDate value={item.date} />
                  </span>
                )}
              </li>
            ))}
          </ul>
        </section>
      ))}

      {data.count > data.items.length && (
        <p className="text-muted">
          מוצגים <bdi className="num">{data.items.length}</bdi> מתוך{" "}
          <bdi className="num">{data.count}</bdi>. השאר בתוך התיקים עצמם.
        </p>
      )}
    </section>
  );
}
