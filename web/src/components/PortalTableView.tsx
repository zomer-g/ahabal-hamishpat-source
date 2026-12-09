import { Link } from "react-router-dom";

import { PortalSource } from "./PortalSource";
import type { PortalFolder, PortalRow, PortalTable } from "../lib/api";

/**
 * The one control on these rows this application will press.
 *
 * The grid also renders buttons for viewing history, parties and details. Naming the
 * document button explicitly — here and again on the server — keeps "open a document" from
 * becoming "press whatever this row happens to offer" on a live court system.
 */
const DOCUMENT_BUTTON = "_ctl0:btnDocument";

/** The row's document postback, if it has one. */
function documentKey(row: PortalRow): string | null {
  const action = Object.values(row.actions).find((a) => a.target === DOCUMENT_BUTTON);
  return action?.argument || null;
}

/**
 * A readable name for the row's document, taken from the row itself.
 *
 * The columns differ between the two screens — a plea carries DocumentDesc, a motion
 * EntityName — so this takes the longest text the row holds rather than naming a column
 * that exists on only one of them. It is used for the file name and the page title, never
 * as data.
 */
function rowTitle(row: PortalRow): string | null {
  const values = Object.entries(row.fields)
    .filter(([id]) => !id.match(/^\d+$/))
    .map(([, value]) => value?.trim())
    .filter((v): v is string => !!v && v.length > 2 && !/^\d{2}\/\d{2}\/\d{4}$/.test(v));

  return values.sort((a, b) => b.length - a.length)[0] ?? null;
}

/**
 * Renders a portal list in the shape the portal drew it.
 *
 * The column headers come from נט המשפט rather than from this application. That is a
 * deliberate limit, not laziness: these screens' columns have not been catalogued the way
 * the hearings report's were, and inventing labels for them is how a "תאריך הגשה" ends up
 * displayed as "תאריך החלטה" — a mislabelling that reads as data and would be believed.
 * Showing the portal's own words means a column we do not understand is still correct.
 */
/**
 * Anything made only of digits and separators — a date, a time, a case number, an id.
 *
 * Matched by shape rather than by column, because these tables carry נט המשפט's own
 * columns and this application has deliberately never catalogued what they mean.
 */
const NUMERIC = /^[\d\s./:\-–]+$/;

/**
 * One cell of a portal table.
 *
 * A date rendered as ordinary text in an RTL table gets `overflow-wrap: anywhere` — which
 * is there so a long Hebrew document title cannot force the whole table to scroll — and
 * splits "21/10/2025" across two lines as "21/10/202" and "5". A wrapped date is a misread
 * date, which in a case file is a correctness problem rather than an untidy one. The `num`
 * class already exists for exactly this; these cells simply never reached it.
 *
 * `bdi` for the same reason it is used everywhere else here: Latin digits and slashes
 * inside a right-to-left table reorder without it.
 */
function PortalValue({ value }: { value: string | undefined }) {
  const text = value?.trim();
  if (!text) return null;

  return NUMERIC.test(text) ? <bdi className="num">{text}</bdi> : <>{text}</>;
}

export function PortalTableView({
  table,
  emptyText,
  caseKey,
  folder,
}: {
  table: PortalTable | null;
  emptyText: string;
  /**
   * The case these rows belong to. When given along with `folder`, rows that carry a
   * document button get a link to open it — the list stops being only an index of what
   * exists and becomes a way to read it.
   */
  caseKey?: string;
  folder?: PortalFolder;
}) {
  if (!table) return null;

  // A list that could not be read says so. Reporting it as empty would tell a lawyer the
  // case has no pleas, which is the failure that does not look like one.
  if (table.problem && table.rows.length === 0) {
    return (
      <p className="notice" role="status">
        {table.problem}
      </p>
    );
  }

  if (table.rows.length === 0) {
    return (
      <>
        <p className="prose">{emptyText}</p>
        <PortalSource at={table.collectedAt} />
      </>
    );
  }

  // Column order is taken from the first row rather than from the headers array, because
  // the row's keys are the grid's column ids and are what the values are stored under.
  const columns = Object.keys(table.rows[0].fields).filter((id) =>
    table.rows.some((row) => row.fields[id]?.trim()),
  );

  const label = (id: string) => table.rows[0].labels[id]?.trim() || id;

  // Only offered where the case is known and at least one row actually carries a document.
  // A column of empty cells reads as documents that are missing rather than absent.
  const canOpen =
    !!caseKey && !!folder && table.rows.some((row) => documentKey(row) !== null);

  return (
    <>
      {table.problem && (
        <p className="notice" role="status">
          {table.problem}
        </p>
      )}

      <div className="table-scroll">
        <table>
          <caption className="sr-only">
            {table.what} — {table.rows.length} שורות
          </caption>
          <thead>
            <tr>
              {columns.map((id) => (
                <th key={id} scope="col">
                  {label(id)}
                </th>
              ))}
              {canOpen && <th scope="col">מסמך</th>}
            </tr>
          </thead>
          <tbody>
            {table.rows.map((row, index) => {
              const key = documentKey(row);
              const title = rowTitle(row);

              return (
                <tr key={index}>
                  {columns.map((id) => (
                    <td key={id}>
                      <PortalValue value={row.fields[id]} />
                    </td>
                  ))}
                  {canOpen && (
                    <td>
                      {key ? (
                        // SC 2.4.9 Link Purpose (Link Only): the name carries the document's
                        // own title, so a screen-reader link list is usable on its own.
                        <Link
                          to={
                            `/cases/${encodeURIComponent(caseKey!)}/portal-doc` +
                            `?key=${encodeURIComponent(key)}` +
                            `&folder=${encodeURIComponent(folder!)}` +
                            `&title=${encodeURIComponent(title ?? "")}`
                          }
                        >
                          פתח מסמך{title ? `: ${title}` : ""}
                        </Link>
                      ) : (
                        <span className="text-muted">אין מסמך</span>
                      )}
                    </td>
                  )}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>

      <p className="prose text-muted">
        {table.total != null && table.rows.length < table.total
          ? `${table.rows.length} מתוך ${table.total} שורות. `
          : ""}
        <PortalSource at={table.collectedAt} />
      </p>
    </>
  );
}
