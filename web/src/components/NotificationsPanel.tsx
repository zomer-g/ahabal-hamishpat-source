import { useEffect, useRef, type KeyboardEvent, type RefObject } from "react";
import { Link } from "react-router-dom";

import { EmptyState, LoadingState } from "./Feedback";
import { HDate } from "./Num";
import type { AppNotification, NotificationList } from "../lib/api";

/**
 * The navigation's notifications toggle, with how many are unread.
 *
 * The count is said in words as well as drawn, so the button's name is "התראות 3 שלא נקראו"
 * rather than a number a screen reader announces with nothing to attach it to.
 */
export function NotificationsButton({
  unread,
  open,
  onToggle,
  buttonRef,
}: {
  unread: number;
  open: boolean;
  onToggle: () => void;
  buttonRef?: RefObject<HTMLButtonElement | null>;
}) {
  return (
    <button
      ref={buttonRef}
      type="button"
      className="nav-link nav-button"
      aria-expanded={open}
      // Only while the panel exists: a reference to an element that is not there is a
      // reference to nothing.
      aria-controls={open ? "notifications-panel" : undefined}
      onClick={onToggle}
    >
      התראות{" "}
      {unread > 0 && (
        <span className="nav-count">
          <bdi className="num">{unread}</bdi>
          {/* The space sits between the two, not inside the hidden span: a leading space in
              an element is dropped when the name is assembled, and the button was announced
              as "התראות 3שלא נקראו". */}{" "}
          <span className="sr-only">שלא נקראו</span>
        </span>
      )}
    </button>
  );
}

/**
 * Everything this installation has announced, to be read after the fact.
 *
 * A Windows notification is on screen for ten seconds. This is where the same announcement
 * can still be found the next morning — kept on disk, encrypted, and marked as read only when
 * the lawyer says so.
 *
 * A disclosure rather than a dialog. Nothing behind it is blocked, so there is no focus trap to
 * escape from: focus moves to its heading when it opens (SC 2.4.3), Escape and "סגירה" close it
 * and hand focus back to the button, and following a notification closes it on the way.
 */
export function NotificationsPanel({
  list,
  open,
  onClose,
  onFollow,
  onMarkRead,
}: {
  list: NotificationList | null;
  open: boolean;
  onClose: () => void;
  onFollow: () => void;
  onMarkRead: (id?: string) => Promise<void>;
}) {
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    if (open) heading.current?.focus();
  }, [open]);

  if (!open) return null;

  function onKeyDown(event: KeyboardEvent<HTMLElement>) {
    if (event.key !== "Escape") return;
    event.stopPropagation();
    onClose();
  }

  const unread = list?.unread ?? 0;

  return (
    <section
      id="notifications-panel"
      className="notifications-panel"
      aria-labelledby="notifications-heading"
      onKeyDown={onKeyDown}
    >
      <div className="container">
        <div className="notifications-head">
          <h2 id="notifications-heading" tabIndex={-1} ref={heading}>
            התראות
            {unread > 0 && (
              <>
                {" "}
                <span className="chip is-count">
                  <bdi className="num">{unread}</bdi>
                </span>{" "}
                <span className="sr-only">שלא נקראו</span>
              </>
            )}
          </h2>

          <div className="notifications-actions">
            <button
              type="button"
              className="btn-secondary btn-small"
              onClick={() => void onMarkRead()}
              disabled={unread === 0}
            >
              סמנו הכול כנקרא
            </button>
            <button type="button" className="btn-secondary btn-small" onClick={onClose}>
              סגירה
            </button>
          </div>
        </div>

        {!list ? (
          <LoadingState>טוען התראות…</LoadingState>
        ) : list.items.length === 0 ? (
          <EmptyState>
            אין עדיין התראות. כשתיק במעקב יקבל החלטה חדשה היא תופיע כאן — גם אחרי שההתראה של
            ווינדוס נעלמה.
          </EmptyState>
        ) : (
          <ol className="notifications-list">
            {list.items.map((item) => (
              <NotificationRow
                key={item.id}
                item={item}
                onFollow={() => {
                  if (!item.readAt) void onMarkRead(item.id);
                  onFollow();
                }}
                onMarkRead={() => void onMarkRead(item.id)}
              />
            ))}
          </ol>
        )}

        <p className="text-muted notifications-footnote">
          ההתראות נשמרות במחשב הזה בלבד, מוצפנות — עד 200 האחרונות. התראה שנקראה אינה נמחקת.
        </p>
      </div>
    </section>
  );
}

function NotificationRow({
  item,
  onFollow,
  onMarkRead,
}: {
  item: AppNotification;
  onFollow: () => void;
  onMarkRead: () => void;
}) {
  const unread = item.readAt === null;

  const caseLabel = item.caseDisplay ? (
    <>
      תיק <bdi className="num">{item.caseDisplay}</bdi>
      {item.caseName && <> · {item.caseName}</>}
    </>
  ) : null;

  return (
    <li className={`notification${unread ? " is-unread" : ""}`}>
      <p className="notification-title">
        {/* A word, not only the border beside it (SC 1.4.1). */}
        {unread && (
          <>
            <span className="chip is-static">חדש</span>{" "}
          </>
        )}
        <strong>{item.title}</strong>
      </p>

      <p className="notification-meta text-muted">
        <HDate value={item.createdAt} withTime />
        {caseLabel && <> · {caseLabel}</>}
      </p>

      {item.items.length > 0 && (
        <ul className="notification-items">
          {item.items.map((line, index) => (
            <li key={index}>{line}</li>
          ))}
        </ul>
      )}

      {item.count > item.items.length && (
        <p className="text-muted">
          ועוד <bdi className="num">{item.count - item.items.length}</bdi> בתוך התיק.
        </p>
      )}

      <p className="notification-actions">
        {/* SC 2.4.9: the link names its case, because every row has one and "פתחו את התיק"
            eight times over is eight links a list of links cannot tell apart. */}
        {item.route && (
          <Link to={item.route} onClick={onFollow}>
            {item.caseDisplay ? (
              <>
                פתחו את תיק <bdi className="num">{item.caseDisplay}</bdi>
              </>
            ) : (
              "פתחו"
            )}
          </Link>
        )}
        {unread && (
          <button type="button" className="btn-secondary btn-small" onClick={onMarkRead}>
            סמנו כנקרא{" "}
            <span className="sr-only">
              {"— "}
              {item.title}
              {item.caseDisplay && <>, תיק {item.caseDisplay}</>}
            </span>
          </button>
        )}
      </p>
    </li>
  );
}
