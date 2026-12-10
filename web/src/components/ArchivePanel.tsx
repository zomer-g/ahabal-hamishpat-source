import { useCallback, useEffect, useId, useRef, useState } from "react";

import { HDate } from "./Num";
import { api, type ArchiveState, type SyncJob } from "../lib/api";

function formatSize(bytes: number): string {
  if (bytes === 0) return "0";
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/**
 * The offline copy of a case: sync control, progress, and what is on disk.
 *
 * Sync is slow in a way the UI has to be honest about — roughly 70 seconds per document,
 * so a full case runs for many minutes. That rules out a spinner and a hope: this shows
 * which document is being fetched, how many remain, and offers a cancel that keeps
 * everything already downloaded. SC 2.2.3 forbids time limits, and nothing here imposes
 * one; the user decides when to stop.
 */
export function ArchivePanel({
  caseKey,
  autoSync,
}: {
  caseKey: string;
  autoSync: boolean;
}) {
  const [archive, setArchive] = useState<ArchiveState | null>(null);
  const [job, setJob] = useState<SyncJob | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [expanded, setExpanded] = useState(false);
  const startedAutoSync = useRef(false);
  const headingId = useId();
  const barId = useId();

  const refresh = useCallback(async () => {
    try {
      setArchive(await api.cases.archive(caseKey));
    } catch (e) {
      setError(e instanceof Error ? e.message : "לא ניתן לקרוא את מצב הארכיון.");
    }
  }, [caseKey]);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  const startSync = useCallback(
    async (force = false) => {
      setError(null);
      try {
        setJob(await api.cases.sync(caseKey, force));
      } catch (e) {
        setError(e instanceof Error ? e.message : "לא ניתן להתחיל סנכרון.");
      }
    },
    [caseKey],
  );

  // Sync on entering the case, once. Only when there is something to do — re-running a
  // completed sync on every visit would spend minutes re-checking documents that court
  // procedure guarantees have not changed.
  useEffect(() => {
    if (!autoSync || startedAutoSync.current || !archive) return;
    startedAutoSync.current = true;
    if (archive.lastSyncedAt === null) void startSync();
  }, [autoSync, archive, startSync]);

  // Poll while a job runs. Two seconds is frequent enough to feel live against steps
  // that take over a minute each, and cheap enough to ignore.
  useEffect(() => {
    if (!job || job.status !== "running") return;

    const timer = setInterval(async () => {
      try {
        const latest = await api.jobs.get(job.id);
        setJob(latest);
        if (latest.status !== "running") void refresh();
      } catch {
        /* transient; the next tick retries */
      }
    }, 2000);

    return () => clearInterval(timer);
  }, [job, refresh]);

  const running = job?.status === "running";

  return (
    <section className="card archive-panel" aria-labelledby={headingId}>
      <h2 id={headingId}>עותק מקומי של התיק</h2>

      <p className="prose">
        התוכנה יכולה להוריד את כל מסמכי התיק למחשב שלכם, לקריאה גם בלי חיבור. הקבצים
        נשמרים לקריאה בלבד ואפשר לפתוח אותם בכל תוכנה.
      </p>

      {archive && (
        <dl className="review">
          <dt>סונכרן לאחרונה</dt>
          <dd>
            {archive.lastSyncedAt ? (
              <HDate value={archive.lastSyncedAt} withTime />
            ) : (
              <span className="text-muted">טרם סונכרן</span>
            )}
          </dd>
          <dt>מסמכים במחשב</dt>
          <dd>
            <bdi className="num">{archive.downloadedCount}</bdi>
            {archive.failedCount > 0 && (
              <span className="text-muted">
                {" · "}
                <bdi className="num">{archive.failedCount}</bdi> נכשלו ויינסו שוב בסנכרון הבא
              </span>
            )}
          </dd>
          <dt>נפח</dt>
          <dd>
            <bdi className="num">{formatSize(archive.sizeBytes)}</bdi>
          </dd>
        </dl>
      )}

      {running && job && (
        <div className="sync-progress">
          {/* A determinate bar, because we know the count. An indeterminate spinner over
              twenty minutes tells the user nothing about whether to wait. */}
          <label htmlFor={barId}>
            {job.stage}
            {job.total > 0 && (
              <>
                {" — "}
                <bdi className="num">{job.completed}</bdi> מתוך{" "}
                <bdi className="num">{job.total}</bdi>
              </>
            )}
          </label>
          <progress id={barId} value={job.completed} max={Math.max(job.total, 1)} />

          {job.currentItem && <p className="text-muted">מוריד: {job.currentItem}</p>}

          <p className="text-muted">
            כל מסמך אורך כדקה. אפשר לעזוב את המסך — ההורדה ממשיכה ברקע.
          </p>

          <button
            type="button"
            className="btn-secondary"
            onClick={async () => {
              await api.jobs.cancel(job.id);
              setJob({ ...job, status: "cancelled", stage: "בוטל" });
              void refresh();
            }}
          >
            עצור סנכרון
          </button>
        </div>
      )}

      {/* Announced without stealing focus (SC 2.2.4). */}
      <p role="status" aria-live="polite" className="sr-only">
        {running
          ? `${job?.stage}, ${job?.completed} מתוך ${job?.total}`
          : job?.status === "done"
            ? "הסנכרון הושלם"
            : job?.status === "cancelled"
              ? "הסנכרון בוטל. הקבצים שכבר הורדו נשמרו."
              : ""}
      </p>

      {/* Not started, because the card is not in the reader. Not a failure, and not drawn as
          one: nothing was asked of the card, and nothing on disk changed. */}
      {job?.status === "paused" && job.error && (
        <p className="notice" role="status">
          {job.error}
        </p>
      )}

      {job?.status === "failed" && job.error && (
        <p className="error-state" role="alert">
          הסנכרון נכשל: {job.error}
        </p>
      )}

      {error && (
        <p className="error-state" role="alert">
          {error}
        </p>
      )}

      {!running && (
        <div className="wizard-actions">
          <button type="button" className="btn-primary" onClick={() => startSync(false)}>
            {archive?.lastSyncedAt ? "סנכרן מסמכים חדשים" : "הורד את כל התיק"}
          </button>

          {archive && archive.downloadedCount > 0 && (
            <>
              <button
                type="button"
                className="btn-secondary"
                onClick={() => api.cases.openArchive(caseKey).catch(() => setError("לא ניתן לפתוח את התיקייה."))}
              >
                פתח את תיקיית התיק
              </button>
              <button
                type="button"
                className="btn-secondary"
                onClick={async () => {
                  if (!window.confirm("למחוק את כל העותקים המקומיים של תיק זה מהמחשב?")) return;
                  await api.cases.deleteArchive(caseKey);
                  void refresh();
                }}
              >
                מחק עותקים מקומיים
              </button>
            </>
          )}
        </div>
      )}

      {archive && archive.documents.length > 0 && (
        <details open={expanded} onToggle={(e) => setExpanded(e.currentTarget.open)}>
          <summary>
            רשימת הקבצים במחשב (<bdi className="num">{archive.documents.length}</bdi>)
          </summary>
          <div className="table-scroll">
            <table>
              <caption className="sr-only">מסמכים שהורדו למחשב</caption>
              <thead>
                <tr>
                  <th scope="col">מסמך</th>
                  <th scope="col">מקור</th>
                  <th scope="col">גודל</th>
                  <th scope="col">הורד</th>
                </tr>
              </thead>
              <tbody>
                {archive.documents.map((d) => (
                  <tr key={d.documentId}>
                    <th scope="row">
                      {d.lastError ? (
                        <span className="text-muted">
                          {d.title} — <span className="sync-failed">לא הורד</span>
                        </span>
                      ) : (
                        <bdi>{d.fileName}</bdi>
                      )}
                    </th>
                    <td>{d.source}</td>
                    <td>
                      <bdi className="num">{formatSize(d.sizeBytes)}</bdi>
                    </td>
                    <td>
                      <HDate value={d.downloadedAt} />
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </details>
      )}

      <p className="notice notice-source prose">
        <strong>שימו לב:</strong> הקבצים נשמרים במחשב כפי שהם, כדי שתוכלו לפתוח אותם בכל
        תוכנה גם בלי אהבל המשפט. כך גם קובץ המידע של התיק, שיושב בתיקיית התיק לצד תיקיית
        המסמכים: <bdi>תיק.md</bdi> לקריאה ו־<bdi>case.json</bdi> לתוכנות, עם כל פריט, התאריך, המקור
        והקובץ שלו. בשונה מההגדרות ומרשימת התיקים הם אינם מוגנים — זה המחיר של עותק שאפשר להשתמש
        בו. מדובר בחומר חסוי, ולכן כדאי שהמחשב יהיה מוצפן.
      </p>
    </section>
  );
}
