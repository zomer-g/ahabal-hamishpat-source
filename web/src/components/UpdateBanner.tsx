import { useCallback, useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";

import type { BannerContent } from "./AppBanners";
import { api, type UpdateSnapshot } from "../lib/api";

/**
 * The strip that says, while it is happening, that this program is talking to a server.
 *
 * This application reaches נט המשפט only when the lawyer asks it to. The update check is the
 * single exception — it runs by itself, once a day, as the window comes up — and a program
 * that quietly phones home is not a thing to ship to someone whose machine holds a smart
 * card and privileged court files. So the exception carries an obligation, and this is it:
 * while a socket to the release host is open, the address is on screen, above whatever the
 * lawyer was reading.
 *
 * The banner is the half of that for someone who is looking. The other half is the log at
 * `%LOCALAPPDATA%\Ahabal\updates\access.log`, shown in full on the settings screen, because
 * the check runs at the moment nobody is.
 *
 * It follows the freshness banner's rules for the same reasons: never colour alone (SC
 * 1.4.1) — each state has its own wording and its own icon — and a polite live region, so a
 * screen reader is told rather than interrupted.
 *
 * Returns the row's content rather than the row, because only one row is ever drawn and
 * `AppBanners` is the one place that chooses whose it is. This band wins whenever it has
 * anything to say — the obligation above is not something another band may crowd out.
 */
export function useUpdateBanner(): BannerContent | null {
  const [snapshot, setSnapshot] = useState<UpdateSnapshot | null>(null);
  const [dismissed, setDismissed] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const poll = useCallback(async () => {
    try {
      setSnapshot(await api.updates.get());
    } catch {
      // The local host being unreachable is a different problem, reported by the rest of
      // the application. It must not turn this strip into a second copy of that message.
    }
  }, []);

  // A poll, not a subscription. It reads memory and two small files and contacts nobody —
  // the one place in this component that reaches a server is the button below — so a
  // two-second tick costs nothing and is what makes the download counter move.
  const active = snapshot?.contacting != null || snapshot?.phase === "downloading";
  const interval = active ? 700 : 5000;

  const saved = useRef(poll);
  saved.current = poll;

  useEffect(() => {
    void saved.current();
    const timer = window.setInterval(() => void saved.current(), interval);
    return () => window.clearInterval(timer);
  }, [interval]);

  if (!snapshot) return null;

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await action();
    } finally {
      setBusy(false);
      void poll();
    }
  };

  // ---- in flight: the reason this component exists ----------------------------------
  //
  // Rendered from `contacting` rather than from the phase, and that is the whole point. The
  // phase is what the program thinks it is doing; `contacting` is set for exactly as long as
  // a request is open. Only the second one is an indicator.
  if (snapshot.contacting) {
    const downloading = snapshot.phase === "downloading";

    return {
      tone: "working",
      mark: "◐",
      spin: true,
      actions: (
        <button
          type="button"
          className="freshness-action"
          disabled={busy}
          onClick={() => void run(api.updates.cancel)}
        >
          עצור
        </button>
      ),
      text: (
        <>
          <strong>{downloading ? "מוריד גרסה חדשה" : "בודק אם קיימת גרסה חדשה"}</strong>
          {" · "}פונה כעת אל <bdi className="num">{hostOf(snapshot.contacting)}</bdi>
          {downloading && snapshot.bytesTotal > 0 && (
            <>
              {" — "}
              {/* One isolate around the whole pair: the slash between two isolated runs is
                  neutral, so the bidi algorithm would order them right-to-left and draw
                  "12/75" as "75/12". */}
              <bdi className="num">
                {megabytes(snapshot.bytesReceived)}/{megabytes(snapshot.bytesTotal)} MB
              </bdi>
            </>
          )}
        </>
      ),
    };
  }

  // ---- downloaded and waiting for a restart ------------------------------------------
  if (snapshot.stagedVersion && dismissed !== snapshot.stagedVersion) {
    return {
      tone: "done",
      mark: "↑",
      actions: (
        <>
          <button
            type="button"
            className="freshness-action"
            disabled={busy}
            onClick={() => void run(api.updates.restart)}
          >
            הפעל מחדש והתקן עכשיו
          </button>
          {/* Dismissible, unlike the failure below. The version is downloaded and nothing is
              waiting on the lawyer, so a strip that could not be put away would be nagging
              about work already done. It returns on the next launch — and while it stands it
              is holding the one row, which is a second reason not to make it permanent. */}
          <button
            type="button"
            className="freshness-action"
            onClick={() => setDismissed(snapshot.stagedVersion)}
          >
            לא עכשיו
          </button>
        </>
      ),
      text: (
        <>
          <strong>
            גרסה <bdi className="num">{snapshot.stagedVersion}</bdi> הורדה ואומתה
          </strong>
          {" · "}תותקן בהפעלה הבאה של התוכנה
        </>
      ),
    };
  }

  // ---- the check did not complete ----------------------------------------------------
  //
  // Shown, and deliberately not dismissible in the way a success is. A check that could not
  // reach the host has established nothing about whether this installation is current, and
  // an update mechanism that has quietly stopped working looks exactly like one with nothing
  // to report.
  if (snapshot.lastOutcome === "Failed" && snapshot.lastProblem) {
    return {
      tone: "failed",
      mark: "!",
      actions: (
        <Link className="freshness-action" to="/settings#updates">
          פרטים
        </Link>
      ),
      text: (
        <>
          <strong>לא ניתן היה לבדוק אם קיימת גרסה חדשה</strong>
          {" · "}
          {snapshot.lastProblem}
        </>
      ),
    };
  }

  // Everything else — up to date, never asked, no channel in this build — is a settings-screen
  // fact rather than something to put above every case the lawyer opens.
  return null;
}

/** The host on its own, so the strip names who is being contacted without a URL across it. */
function hostOf(url: string): string {
  try {
    return new URL(url).host;
  } catch {
    return url;
  }
}

function megabytes(bytes: number): string {
  return (bytes / (1024 * 1024)).toFixed(1);
}
