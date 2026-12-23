import { Fragment, useId, useMemo, useState } from "react";
import { Link } from "react-router-dom";

import { EmptyState, LoadingState } from "./Feedback";
import { HDate } from "./Num";
import { useAuthMode } from "../hooks/useAuthMode";
import { SOURCE_NAMES, sourceName } from "../lib/sources";
import type {
  CaseTimeline,
  PortalFolder,
  TimelineItem,
  TimelinePortalAttachment,
  TimelineSourceStatus,
} from "../lib/api";

/**
 * Anything made only of digits and separators — a date, a time, a case number, an id.
 *
 * Matched by shape rather than by column, because these rows carry נט המשפט's own columns
 * and this application has deliberately never catalogued what they mean. Without it a date
 * inside an RTL block wraps as "21/10/202" and "5", which is a misread date rather than an
 * untidy one.
 */
const NUMERIC = /^[\d\s./:\-–]+$/;

/**
 * Everything in a case, in one list.
 *
 * The case file used to be split across five tabs, and the split was by *where the data
 * came from* — decisions and protocols through ממשק בתי תוכנה, pleas and motions read off
 * the website because the API refuses them. That is a true fact about the court's systems
 * and a bad way to organise a screen: it asks a lawyer to learn the architecture in order
 * to read their own case, and it means nothing anywhere shows what happened most recently.
 *
 * The merge is done on the server, where its rules are tested. This renders the result and
 * adds the two things a single list needs to stay honest:
 *
 * - Every row says which source told us, because they are not equivalent — one is a
 *   contract, the other is a web page that can be redesigned without notice.
 * - A source that failed says so *above* the rows rather than contributing none of them.
 *   A merged list cannot show that half of it is missing; the rows that did arrive look
 *   like the whole answer.
 */
export function CaseTimelineView({
  caseKey,
  timeline,
  loading,
}: {
  caseKey: string;
  timeline: CaseTimeline | null;
  loading: boolean;
}) {
  const [kind, setKind] = useState<string>("all");
  const [query, setQuery] = useState("");
  const searchId = useId();

  const items = timeline?.items ?? [];

  const shown = useMemo(() => {
    const needle = query.trim().toLowerCase();

    return items.filter((item) => {
      if (kind !== "all" && item.kind !== kind) return false;
      if (!needle) return true;

      // Searches what is on screen plus what the portal printed but the merge did not
      // read — a party name in a column this application has never catalogued is still
      // the thing a lawyer is looking for.
      return [
        item.title,
        item.kindLabel,
        item.by,
        item.detail,
        ...Object.values(item.fields ?? {}),
      ]
        .filter(Boolean)
        .some((value) => value!.toLowerCase().includes(needle));
    });
  }, [items, kind, query]);

  if (loading && !timeline) return <LoadingState>טוען את תוכן התיק מהמחשב…</LoadingState>;
  if (!timeline) return null;

  const filtered = kind !== "all" || query.trim() !== "";

  return (
    <>
      <SourceNotices api={timeline.api} portal={timeline.portalStatus} />

      {items.length === 0 ? (
        <NothingHere api={timeline.api} portal={timeline.portalStatus} />
      ) : (
        <>
          <div className="filters">
            <div className="chips" role="group" aria-label="סינון לפי סוג">
              <Chip
                label="הכל"
                count={items.length}
                active={kind === "all"}
                onClick={() => setKind("all")}
              />
              {timeline.kinds.map((k) => (
                <Chip
                  key={k.kind}
                  label={k.label}
                  count={k.count}
                  active={kind === k.kind}
                  onClick={() => setKind(k.kind)}
                />
              ))}
            </div>

            <div className="field filter-search">
              <label htmlFor={searchId}>חיפוש בתיק</label>
              <input
                id={searchId}
                type="search"
                value={query}
                onChange={(e) => setQuery(e.target.value)}
                autoComplete="off"
                // Everything here is already on this machine, so the search is instant and
                // reaches nothing. Said plainly, because a search box in an application
                // that talks to a court system reads as a search of the court system.
                placeholder="שם מסמך, שופט, צד"
              />
              <p className="field-help">
                חיפוש מקומי במה שכבר נאסף לתיק הזה. אינו פונה לנט המשפט.
              </p>
            </div>
          </div>

          {/* SC 4.1.3: the result of filtering is announced, not only shown. */}
          <p role="status" aria-live="polite" className="filter-count">
            {filtered ? (
              <>
                <bdi className="num">{shown.length}</bdi> מתוך{" "}
                <bdi className="num">{items.length}</bdi> פריטים
              </>
            ) : (
              <>
                <bdi className="num">{items.length}</bdi> פריטים בתיק
                {timeline.undated > 0 && (
                  <>
                    {" · "}
                    <bdi className="num">{timeline.undated}</bdi> ללא תאריך, בסוף הרשימה
                  </>
                )}
              </>
            )}
          </p>

          {shown.length === 0 ? (
            <EmptyState>
              אין פריטים שמתאימים לסינון הזה.{" "}
              <button
                type="button"
                className="link-button"
                onClick={() => {
                  setKind("all");
                  setQuery("");
                }}
              >
                הצג את הכל
              </button>
            </EmptyState>
          ) : (
            <ItemTable caseKey={caseKey} items={shown} />
          )}
        </>
      )}
    </>
  );
}

function Chip({
  label,
  count,
  active,
  onClick,
}: {
  label: string;
  count: number;
  active: boolean;
  onClick: () => void;
}) {
  return (
    <button
      type="button"
      className={active ? "chip is-active" : "chip"}
      // aria-pressed rather than a class: the state has to survive being read aloud and
      // being seen without colour perception (SC 1.4.1).
      aria-pressed={active}
      onClick={onClick}
    >
      {label} <bdi className="num">{count}</bdi>
    </button>
  );
}

/**
 * Why a source may not be telling the whole story, said above the rows.
 *
 * Never instead of them. A collection that failed leaves whatever the last successful one
 * produced, and that is still the best information available — but showing it silently is
 * the failure this whole layer exists to prevent, dressed up as success.
 */
function SourceNotices({
  api,
  portal,
}: {
  api: TimelineSourceStatus;
  portal: TimelineSourceStatus;
}) {
  return (
    <>
      {api.problem && (
        <p className="notice" role="status">
          <strong>{SOURCE_NAMES.api}:</strong> {api.problem}
        </p>
      )}
      {portal.problem && (
        <p className="notice" role="status">
          <strong>{SOURCE_NAMES.portal}:</strong> {portal.problem} מה שמוצג להלן הוא מהאיסוף
          האחרון שהצליח.
        </p>
      )}
    </>
  );
}

/**
 * An empty case, with the reason it is empty.
 *
 * "Never collected", "collected and empty" and "the collection failed" are three different
 * answers and only the second one means the case has nothing in it. Telling a lawyer their
 * case is empty because a page did not load is the failure that does not look like one.
 */
function NothingHere({
  api,
  portal,
}: {
  api: TimelineSourceStatus;
  portal: TimelineSourceStatus;
}) {
  const mode = useAuthMode();

  // Without a card ממשק בתי תוכנה is never asked, and its note says so — it is not a failure
  // to read. The site is then the only source, and a site that answered with nothing is an
  // empty case, said as one.
  if (mode === "nationalId" && portal.collected && !portal.problem) {
    return (
      <EmptyState>אין פריטים בתיק הזה. {SOURCE_NAMES.portal} נקרא והחזיר רשימה ריקה.</EmptyState>
    );
  }

  if (!api.collected && !portal.collected) {
    return (
      <EmptyState>
        התיק טרם סונכרן. הסנכרון רץ ברקע ויעדכן את המסך כשיסתיים.
      </EmptyState>
    );
  }

  if (api.problem || portal.problem) {
    return (
      <EmptyState>
        לא ניתן היה לקרוא את תוכן התיק מהמקורות שלמעלה, ולכן אין מה להציג — זה אינו אומר
        שהתיק ריק.
      </EmptyState>
    );
  }

  return <EmptyState>אין פריטים בתיק הזה. שני המקורות נקראו והחזירו רשימה ריקה.</EmptyState>;
}

function ItemTable({ caseKey, items }: { caseKey: string; items: TimelineItem[] }) {
  const [open, setOpen] = useState<string | null>(null);

  return (
    <div className="table-scroll">
      <table className="timeline-table">
        <caption className="sr-only">כל הפריטים בתיק, משני המקורות, מהחדש לישן</caption>
        <thead>
          <tr>
            <th scope="col">תאריך</th>
            <th scope="col">סוג</th>
            <th scope="col">שם</th>
            <th scope="col">מסמך</th>
          </tr>
        </thead>
        <tbody>
          {items.map((item, index) => {
            const rowId = `tl-${index}`;
            const expanded = open === item.id;

            return [
              <tr key={item.id}>
                <td>
                  {item.date ? (
                    <>
                      <HDate value={item.date} />
                      {item.dateColumn && (
                        <span className="sr-only">
                          {" "}
                          (נקרא מעמודת {item.dateColumn} של {SOURCE_NAMES.portal})
                        </span>
                      )}
                    </>
                  ) : (
                    <span className="text-muted">ללא תאריך</span>
                  )}
                </td>
                <td>
                  {item.kindLabel}
                  {item.detail && item.detail !== item.kindLabel && (
                    <>
                      <br />
                      <span className="text-muted">{item.detail}</span>
                    </>
                  )}
                  {/* Said rather than hidden: the entry really is on both lists, and a
                      reader who went looking for it under the other one should not
                      conclude it is missing. */}
                  {item.alsoListedAs && (
                    <>
                      <br />
                      <span className="text-muted">מופיע גם כ{item.alsoListedAs}</span>
                    </>
                  )}
                </td>
                <th scope="row">
                  {item.title}
                  {item.by && (
                    <>
                      <br />
                      <span className="text-muted">{item.by}</span>
                    </>
                  )}
                  <br />
                  <SourceMark item={item} />
                  <br />
                  <button
                    type="button"
                    className="link-button"
                    aria-expanded={expanded}
                    aria-controls={rowId}
                    onClick={() => setOpen(expanded ? null : item.id)}
                  >
                    {expanded
                      ? "הסתר את פרטי השורה"
                      : item.fields
                        ? "הצג את השורה כפי שנט המשפט הציג אותה"
                        : "מתי נאסף"}
                  </button>
                </th>
                <td>
                  <DocumentCell caseKey={caseKey} item={item} />
                </td>
              </tr>,

              expanded ? (
                <tr key={`${item.id}-detail`} className="timeline-detail-row">
                  <td colSpan={4} id={rowId}>
                    <RowDetail item={item} />
                  </td>
                </tr>
              ) : null,
            ];
          })}
        </tbody>
      </table>
    </div>
  );
}

/**
 * Which of the two systems said this — quietly.
 *
 * It used to be a column of its own, with a bordered chip in every row, and it was the
 * loudest thing in the table. That two sources exist is a fact about how this program is
 * built, not a fact about the case, and a lawyer reading twenty entries does not need to be
 * told twenty times which half of the architecture each came from.
 *
 * It is not removed, though, and that is the line being walked. "כל שדה מסומן במקורו" is a
 * standing rule here for a real reason: the API is a contract and the portal is a page that
 * can be redesigned without notice, and someone relying on a hearing date is entitled to
 * know which of the two told them. So the mark stays in every row, in words rather than
 * colour (SC 1.4.1), at the muted-on-surface pair the contrast lint already holds to AAA —
 * and everything *about* the mark, including when it was collected, moves one click away.
 */
function SourceMark({ item }: { item: TimelineItem }) {
  return (
    <span className="src-quiet">
      <span className="sr-only">מקור המידע: </span>
      {sourceName(item.source)}
      {item.alsoIn && <> · גם ב{sourceName(item.alsoIn)}</>}
    </span>
  );
}

function DocumentCell({ caseKey, item }: { caseKey: string; item: TimelineItem }) {
  const doc = item.document;

  if (!doc) {
    // A sitting can have a transcript and no protocol document. The transcript is listed
    // here, or it would exist on disk and nowhere on the screen.
    return (
      <>
        <span className="text-muted">אין מסמך</span>
        {item.source === "portal" && item.kind === "protocol" && (
          <PortalAttachments
            caseKey={caseKey}
            title={item.title}
            folder="Protocols"
            attachments={item.transcripts ?? []}
            read={item.transcriptsRead ?? false}
          />
        )}
      </>
    );
  }

  // Offered again with the reason the last attempt failed. A button repeated in silence
  // invites the same wait and the same result.
  const problem = doc.problem ? (
    <>
      <br />
      <span className="text-muted doc-problem">ההורדה הקודמת נכשלה: {doc.problem}</span>
    </>
  ) : null;

  const state = doc.local ? (
    <>
      <br />
      <span className="text-muted">שמור במחשב — נפתח מיד</span>
    </>
  ) : (
    <>
      <br />
      <span className="text-muted">יימשך מנט המשפט בפתיחה</span>
    </>
  );

  // SC 2.4.9 Link Purpose (Link Only): the accessible name carries the document's own
  // title, so a screen-reader link list is usable on its own.
  const href =
    doc.source === "api"
      ? `/cases/${encodeURIComponent(caseKey)}/doc/${doc.documentId}`
      : `/cases/${encodeURIComponent(caseKey)}/portal-doc` +
        `?key=${encodeURIComponent(doc.key ?? "")}` +
        `&folder=${encodeURIComponent(doc.folder ?? "")}` +
        `&title=${encodeURIComponent(item.title)}`;

  return (
    <>
      <Link to={href}>פתח מסמך: {item.title}</Link>
      {!doc.hasTextLayer && (
        <>
          <br />
          {/* Not a detail. It is pictures of pages: nothing in it can be searched, copied
              or read aloud, and a reader who assumes otherwise gets silence. */}
          <span className="text-muted">תמונות עמוד, ללא שכבת טקסט</span>
        </>
      )}
      {state}
      {problem}
      {doc.source === "api" && doc.documentId !== null && (
        <Attachments caseKey={caseKey} documentId={doc.documentId} title={item.title} doc={doc} />
      )}
      {doc.source === "portal" &&
        (doc.folder === "Pleas" || doc.folder === "Motions" || doc.folder === "Protocols") && (
        <PortalAttachments
          caseKey={caseKey}
          title={item.title}
          folder={doc.folder}
          attachments={doc.portalAttachments ?? []}
          read={doc.portalAttachmentsRead ?? false}
        />
      )}
    </>
  );
}

/**
 * A document's attachments (נספחים), under the document they belong to.
 *
 * Silence means "none" only once ממשק בתי תוכנה has answered. Until then the row says they
 * have not been asked for, and a failed request says it failed — silence in either case
 * would read as a motion that was filed bare.
 */
function Attachments({
  caseKey,
  documentId,
  title,
  doc,
}: {
  caseKey: string;
  documentId: number;
  title: string;
  doc: NonNullable<TimelineItem["document"]>;
}) {
  const attachments = doc.attachments ?? [];

  if (attachments.length > 0) {
    return (
      <ul className="doc-attachments" aria-label={`נספחים של ${title}`}>
        {attachments.map((a) => (
          <li key={a.number}>
            <Link to={`/cases/${encodeURIComponent(caseKey)}/doc/${documentId}/attachment/${a.number}`}>
              נספח <bdi className="num">{a.number}</bdi>
              {a.title ? <>: {a.title}</> : null}
              {/* The space sits between the elements: one inside sr-only is dropped
                  from the accessible name (STATUS §0.4). */}{" "}
              <span className="sr-only">של {title}</span>
            </Link>
          </li>
        ))}
      </ul>
    );
  }

  if (doc.attachmentsProblem) {
    return (
      <>
        <br />
        <span className="text-muted doc-problem">
          הנספחים לא נמשכו: {doc.attachmentsProblem} ינוסה שוב בסנכרון הבא.
        </span>
      </>
    );
  }

  // Only a document already on disk has had its attachments asked for at all.
  if (!doc.local || doc.attachmentsChecked) return null;

  return (
    <>
      <br />
      <span className="text-muted">הנספחים, אם יש, יימשכו בסנכרון הבא</span>
    </>
  );
}

/**
 * A portal document's attachments, as its folder screen listed them.
 *
 * Listed before they are fetched — the screen names them, so the case says what exists. An
 * attachment נט המשפט does not offer for viewing is named and says so, rather than being
 * left out: leaving it out is a motion that looks as if it was filed without it. And a
 * screen whose list was not read says that too, never nothing.
 */
function PortalAttachments({
  caseKey,
  title,
  folder,
  attachments,
  read,
}: {
  caseKey: string;
  title: string;
  folder: PortalFolder;
  attachments: TimelinePortalAttachment[];
  read: boolean;
}) {
  // A protocol's only companion is its transcript; everything else has נספחים.
  const protocol = folder === "Protocols";

  if (!read) {
    return (
      <>
        <br />
        <span className="text-muted">
          {protocol
            ? "טרם נבדק אם יש לדיון תמליל; זה ייבדק בסנכרון הבא"
            : "רשימת הנספחים טרם נקראה מנט המשפט; היא תיקרא בסנכרון הבא"}
        </span>
      </>
    );
  }

  if (attachments.length === 0) return null;

  return (
    <ul className="doc-attachments" aria-label={protocol ? `תמליל של ${title}` : `נספחים של ${title}`}>
      {attachments.map((a) => {
        // A transcript is called what it is; a נספח by its number.
        const label = a.label ? (
          <>
            {a.label}
            {a.description ? <>: {a.description}</> : null}
          </>
        ) : (
          <>
            נספח <bdi className="num">{a.number}</bdi>
            {a.description ? <>: {a.description}</> : null}
          </>
        );
        const named = a.label ?? `נספח ${a.number}`;

        if (!a.key || !a.target) {
          return (
            <li key={a.number}>
              {label} <span className="text-muted">— נט המשפט אינו מציג אותו לצפייה</span>
            </li>
          );
        }

        const href =
          `/cases/${encodeURIComponent(caseKey)}/portal-doc` +
          `?key=${encodeURIComponent(a.key)}` +
          `&folder=${encodeURIComponent(folder)}` +
          `&target=${encodeURIComponent(a.target)}` +
          `&title=${encodeURIComponent(`${named}${a.description ? ` (${a.description})` : ""} של ${title}`)}`;

        return (
          <li key={a.number}>
            <Link to={href}>
              {label}
              {/* The space sits between the elements: one inside sr-only is dropped
                  from the accessible name (STATUS §0.4). */}{" "}
              <span className="sr-only">של {title}</span>
            </Link>
            {/* Each attachment says where it is, as its document does. Silence here read as
                "on the computer" while nothing had been fetched (17.10). */}
            <br />
            {a.local ? (
              <span className="text-muted">שמור במחשב — נפתח מיד</span>
            ) : a.problem ? (
              <span className="text-muted doc-problem">
                ההורדה הקודמת נכשלה: {a.problem} ינוסה שוב בהשלמה הבאה.
              </span>
            ) : (
              <span className="text-muted">טרם הורד — יימשך מנט המשפט בפתיחה או בהשלמה ברקע</span>
            )}
          </li>
        );
      })}
    </ul>
  );
}

/**
 * Everything about the row that the row itself no longer says.
 *
 * Two things live here. The provenance in full — which source, collected when — because the
 * row above now carries only the source's name, and the age of a fact is part of the fact in
 * a case file assembled from two systems at different moments.
 *
 * And, for a portal entry, the row exactly as נט המשפט drew it. The merged row reads three
 * things out of it — a date, a title, and the document button — and everything else survives
 * here under the portal's own column names. That split is the whole safety argument for
 * merging at all: a mapping written against columns nobody has catalogued is how a
 * "תאריך הגשה" ends up displayed as a "תאריך החלטה", which is a mislabelling that reads as
 * data and would be believed.
 */
function RowDetail({ item }: { item: TimelineItem }) {
  const fields = Object.entries(item.fields ?? {}).filter(([, value]) => value?.trim());

  return (
    <div className="raw-row">
      {/* The provenance in full, which the row above now carries only as a word. Every entry
          has this, including one from the API with no portal row behind it: when a fact was
          read is part of the fact, and a case file assembled from two sources at different
          moments is exactly where that matters. */}
      <p className="text-muted">
        נאסף מ{sourceName(item.source)}
        {item.collectedAt && (
          <>
            {" · "}
            <HDate value={item.collectedAt} withTime />
          </>
        )}
        {item.alsoIn && <> · מופיע גם ב{sourceName(item.alsoIn)}</>}
      </p>
      {fields.length > 0 && (
        <p className="text-muted">
          השורה כפי ש{SOURCE_NAMES.portal} הציג אותה, בשמות העמודות שלו.
          {item.dateColumn && <> התאריך שלמעלה נקרא מעמודת «{item.dateColumn}».</>}
        </p>
      )}
      {/*
        Fragments rather than wrappers: .review is a two-column grid and the dt/dd pairs
        have to be its own children. A div around each pair collapses it into one column.
      */}
      {fields.length > 0 && (
        <dl className="review">
          {fields.map(([id, value]) => (
            <Fragment key={id}>
              <dt>{item.labels?.[id]?.trim() || id}</dt>
              <dd>{NUMERIC.test(value) ? <bdi className="num">{value}</bdi> : value}</dd>
            </Fragment>
          ))}
        </dl>
      )}
    </div>
  );
}
