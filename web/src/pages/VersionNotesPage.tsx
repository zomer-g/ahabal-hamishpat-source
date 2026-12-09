import { Link } from "react-router-dom";

import { KIND_LABEL, releaseDate, releases, type ReleaseItem } from "../changelog/changelog";

/**
 * What changed in every version, newest first.
 *
 * Each version says in words whether it is bug fixes only or brings something new, because
 * that is the question a lawyer asks before deciding whether an update is worth reading about.
 * The entries come from the build itself (changelog.json), so this screen works offline and
 * never reaches the release host.
 */
export default function VersionNotesPage() {
  return (
    <>
      <nav aria-label="מיקום" className="breadcrumbs">
        <ol>
          <li>
            <Link to="/settings#updates">הגדרות</Link>
          </li>
          <li aria-current="page">מה השתנה בכל גרסה</li>
        </ol>
      </nav>

      <h1>מה השתנה בכל גרסה</h1>
      <p className="prose">
        כל גרסה מסומנת: <strong>{KIND_LABEL.fixes}</strong>, או <strong>{KIND_LABEL.features}</strong>{" "}
        — כשנוספה בה לפחות יכולת אחת.
      </p>

      {releases.map((release) => {
        const headingId = `version-${release.version}`;
        const features = release.items.filter((i) => i.type === "feature");
        const fixes = release.items.filter((i) => i.type === "fix");

        return (
          <section key={release.version} className="card" aria-labelledby={headingId}>
            <h2 id={headingId}>
              גרסה <bdi className="num">{release.version}</bdi>
            </h2>
            <p className="text-muted">
              <bdi className="num">{releaseDate(release)}</bdi> ·{" "}
              <span className="chip is-static">{KIND_LABEL[release.kind]}</span>
            </p>
            <p className="prose">{release.summary}</p>

            <Items title="חדש" items={features} />
            <Items title="תיקונים" items={fixes} />
          </section>
        );
      })}
    </>
  );
}

function Items({ title, items }: { title: string; items: ReleaseItem[] }) {
  if (items.length === 0) return null;

  return (
    <>
      <h3>{title}</h3>
      <ul>
        {items.map((item) => (
          <li key={item.text}>{item.text}</li>
        ))}
      </ul>
    </>
  );
}
