/**
 * What to call each of the two systems, everywhere, in the same two words.
 *
 * The application used to call these four things — "ממשק בתי תוכנה", "הפורטל", "האתר",
 * "נט המשפט עצמו" — spread across a dozen screens. Every name was accurate. Together they
 * left a reader unable to tell that there were two sources rather than four, or why the
 * distinction was being made at them at all.
 *
 * The official terms are not banned; they are introduced once, on the "how it works"
 * screen, where learning them is the point. Everywhere else uses these.
 */
export const SOURCE_NAMES: Record<string, string> = {
  /** ממשק בתי תוכנה — a contract. Its documents are the filed PDFs, with a text layer. */
  api: "הממשק הרשמי",

  /** secure.court.gov.il — a web page, which can be redesigned without notice. */
  portal: "אתר נט המשפט",
};

export function sourceName(source: string): string {
  return SOURCE_NAMES[source] ?? source;
}

/**
 * A source name behind ל, ב or כ.
 *
 * Those three swallow a following definite ה: "ל" + "הממשק הרשמי" is "לממשק הרשמי", never
 * "להממשק הרשמי". Interpolating the name straight after the letter produced the second
 * form on four screens — correct-looking to anyone reading the code and plainly wrong to
 * anyone reading the page. מ and ש keep the ה ("מהממשק", "שהממשק"), so they need nothing.
 *
 * A function rather than a set of hard-coded strings, so a name that changes stays
 * grammatical everywhere it is used.
 */
export function sourceWith(prefix: "ל" | "ב" | "כ", source: string): string {
  const name = sourceName(source);
  return prefix + (name.startsWith("ה") ? name.slice(1) : name);
}
