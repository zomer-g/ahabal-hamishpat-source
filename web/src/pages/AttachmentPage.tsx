import { Link, useParams } from "react-router-dom";

import { CaseNo } from "../components/Num";
import { useTabTitle } from "../components/OpenTabs";
import { api } from "../lib/api";

/**
 * One attachment (נספח) of a document, from the case's archive.
 *
 * Simpler than the document viewer on purpose: an attachment is only ever served from
 * disk. The request that fetches it goes through the service that most often fails, so it
 * belongs to the sync and not to a viewer someone is waiting in front of.
 */
export default function AttachmentPage() {
  const { caseKey = "", documentId = "", number = "" } = useParams();
  const id = Number(documentId);
  const n = Number(number);
  const caseDisplay = caseKey.replace(/-(\d{2})(\d{2})$/, "-$2");
  useTabTitle(Number.isInteger(n) ? `נספח ${n} · ${caseDisplay}` : null);

  if (!Number.isInteger(id) || !Number.isInteger(n) || n < 1) {
    return (
      <>
        <h1>נספח</h1>
        <p className="error-state" role="alert">
          מזהה הנספח אינו תקין.
        </p>
      </>
    );
  }

  const url = api.documents.attachmentUrl(caseKey, id, n);

  return (
    <>
      <nav aria-label="מיקום" className="breadcrumbs">
        <ol>
          <li>
            <Link to="/">התיקים שלי</Link>
          </li>
          <li>
            <Link to={`/cases/${encodeURIComponent(caseKey)}`}>
              תיק <CaseNo value={caseDisplay} />
            </Link>
          </li>
          <li>
            <Link to={`/cases/${encodeURIComponent(caseKey)}/doc/${id}`}>
              מסמך <bdi className="num">{id}</bdi>
            </Link>
          </li>
          <li aria-current="page">
            נספח <bdi className="num">{n}</bdi>
          </li>
        </ol>
      </nav>

      <h1>
        נספח <bdi className="num">{n}</bdi> למסמך <bdi className="num">{id}</bdi>
      </h1>

      <div className="doc-toolbar">
        <a className="btn-secondary" href={url} download>
          שמור עותק של נספח <bdi className="num">{n}</bdi>
        </a>
        <span className="doc-badge">מהעותק המקומי</span>
      </div>

      <iframe
        className="doc-frame"
        src={url}
        title={`תצוגת נספח ${n} למסמך ${id}`}
      />
    </>
  );
}
