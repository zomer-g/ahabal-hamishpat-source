/**
 * Enforces WCAG 2.1 SC 1.4.6 (Contrast Enhanced, 7:1) over the design tokens.
 *
 * The palette is inherited from over.org.il, which targets AA. Several of its pairs
 * land between 6.3:1 and 7.0:1 — close enough that nobody notices by eye, and far
 * enough to fail an audit. This script reads the real token values out of index.css
 * and fails the build on any declared pair under threshold, so a regression shows up
 * in CI rather than in a complaint.
 *
 * Run: npm run lint:contrast
 */
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";

const here = dirname(fileURLToPath(import.meta.url));
const cssPath = join(here, "..", "src", "index.css");
const css = readFileSync(cssPath, "utf8");

/** Pull `--name: value;` declarations out of the base :root block only. */
function readTokens(source) {
  const root = source.match(/:root\s*\{([\s\S]*?)\n\}/);
  if (!root) throw new Error("could not find the :root block in index.css");
  const tokens = {};
  for (const [, name, value] of root[1].matchAll(/--([\w-]+):\s*([^;]+);/g)) {
    tokens[name] = value.trim();
  }
  return tokens;
}

/** Resolve `var(--x)` chains down to a literal hex value. */
function resolve(tokens, value, depth = 0) {
  if (depth > 10) throw new Error(`circular var() reference near "${value}"`);
  const ref = value.match(/^var\(--([\w-]+)\)$/);
  return ref ? resolve(tokens, tokens[ref[1]], depth + 1) : value;
}

function toRgb(hex) {
  const h = hex.trim().replace("#", "");
  const full = h.length === 3 ? [...h].map((c) => c + c).join("") : h;
  if (!/^[0-9a-f]{6}$/i.test(full)) throw new Error(`not a hex colour: "${hex}"`);
  return [0, 2, 4].map((i) => parseInt(full.slice(i, i + 2), 16));
}

/** WCAG relative luminance. */
function luminance(hex) {
  const [r, g, b] = toRgb(hex).map((v) => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(a, b) {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

/**
 * Every foreground/background pairing the UI actually renders.
 * `large: true` relaxes the bar to 4.5:1 per SC 1.4.6 (>=18.66px bold or >=24px).
 * Adding a component means adding its pair here — that is the point.
 */
const PAIRS = [
  { what: "body text on page", fg: "text", bg: "bg" },
  { what: "body text on card", fg: "text", bg: "surface" },
  { what: "muted text on page", fg: "text-muted", bg: "bg" },
  { what: "muted text on card", fg: "text-muted", bg: "surface" },
  { what: "link on page", fg: "link", bg: "bg" },
  { what: "link on card", fg: "link", bg: "surface" },
  { what: "link hover on page", fg: "link-hover", bg: "bg" },
  { what: "link on primary-50 tint", fg: "link", bg: "primary-50" },
  { what: "primary button label", fg: "#ffffff", bg: "primary-800" },
  { what: "primary button label (hover)", fg: "#ffffff", bg: "primary-900" },
  { what: "navbar link", fg: "#ffffff", bg: "primary-800" },
  { what: "footer text", fg: "primary-100", bg: "primary-900" },
  { what: "skip link", fg: "#ffffff", bg: "primary-800" },
  { what: "success badge", fg: "success-text", bg: "success-bg" },
  { what: "warning badge", fg: "warning-text", bg: "warning-bg" },
  { what: "danger badge", fg: "danger-text", bg: "danger-bg" },
  { what: "input text", fg: "text", bg: "surface" },
  // Sitting status pills. A hearing that was cancelled or postponed is distinguished from
  // one that stands, and the pill is where that is said in words — so it has to be
  // readable at AAA, not merely tinted.
  { what: "sitting pill: scheduled", fg: "success-text", bg: "success-bg" },
  { what: "sitting pill: held", fg: "on-surface-accent", bg: "primary-50" },
  { what: "sitting pill: postponed", fg: "warning-text", bg: "warning-bg" },
  { what: "sitting pill: cancelled", fg: "danger-text", bg: "danger-bg" },
  { what: "sitting pill: unknown status", fg: "text", bg: "border" },
  // The cancelled sitting's card sits on the page tint, not on white.
  { what: "muted text on a cancelled sitting", fg: "text-muted", bg: "bg" },
  // The source mark on every row of a merged case file. Two systems feed that list and
  // they are not equivalent — one is a contract, the other a web page read by looking at
  // it — so the mark has to be readable, not merely tinted.
  { what: "source mark: הממשק הרשמי", fg: "on-surface-accent", bg: "primary-50" },
  { what: "source mark: אתר נט המשפט", fg: "text-muted", bg: "surface" },
  // The same mark once it was quietened down to a line under the entry's name, and the
  // compact badge that repeats on every row of a list. Toning them down is a design choice;
  // toning them below AAA would be dropping the provenance while appearing to keep it,
  // which is worse than removing it outright.
  { what: "quiet source mark in a timeline row", fg: "text-muted", bg: "surface" },
  { what: "compact source badge on a card", fg: "text-muted", bg: "surface" },
  { what: "compact source badge on the page", fg: "text-muted", bg: "bg" },
  // The filter chips over that list, in both states.
  { what: "filter chip (unselected)", fg: "text", bg: "surface" },
  { what: "filter chip (selected)", fg: "#ffffff", bg: "primary-800" },
  { what: "what's-new count", fg: "#ffffff", bg: "primary-800" },
  // The one line on the home screen someone reads before anything else.
  { what: "next hearing time", fg: "on-surface-accent", bg: "surface" },
  { what: "case card's next hearing", fg: "on-surface-accent", bg: "surface" },
  // The first-run wizard's step counter and its expanded portal row.
  { what: "wizard step counter", fg: "text-muted", bg: "surface" },
  { what: "portal row, expanded on the page tint", fg: "text", bg: "bg" },
  // How current each case is, on the landing page. "טרם עודכן" must be legible: it is the
  // one state a lawyer must not read as "this case is empty".
  { what: "update mark: never fetched / over a week", fg: "warning-text", bg: "warning-bg" },
  { what: "update mark: updated today", fg: "success-text", bg: "success-bg" },
  { what: "update mark: recent / fetching now", fg: "on-surface-accent", bg: "primary-50" },
  { what: "update mark: default", fg: "text-muted", bg: "surface" },
  // A case neither source would give. Read most often of all of them, because it is the
  // one that needs acting on.
  { what: "update mark: nothing could be fetched", fg: "danger-text", bg: "danger-bg" },
  // The landing page's agenda rows sit on the page tint inside a card.
  { what: "next hearing time in the agenda", fg: "on-surface-accent", bg: "bg" },
  { what: "hearing detail in the agenda", fg: "text-muted", bg: "bg" },
  // The per-case switch: whether this case updates by itself.
  { what: "sync switch (off)", fg: "text-muted", bg: "surface" },
  { what: "sync switch (on)", fg: "on-surface-accent", bg: "surface" },
  { what: "sync switch (hover)", fg: "on-surface-accent", bg: "primary-50" },
  // Choosing which identity to open a case as. The hover tint is the one place the option
  // text sits on something other than the card, and it is a choice with consequences —
  // picking wrong opens the case as somebody else — so it has to stay legible, not merely
  // highlighted.
  { what: "identity choice (hover)", fg: "text", bg: "primary-50" },
  // The first run's fork, whose secondary option is an outlined button carrying two lines.
  { what: "first-run choice: secondary", fg: "link", bg: "surface" },
  { what: "first-run choice: primary", fg: "#ffffff", bg: "primary-800" },
];

const THRESHOLD = { normal: 7, large: 4.5 };
const tokens = readTokens(css);
const colour = (ref) => (ref.startsWith("#") ? ref : resolve(tokens, tokens[ref] ?? ""));

let failed = 0;
const rows = [];

for (const pair of PAIRS) {
  const fg = colour(pair.fg);
  const bg = colour(pair.bg);
  const ratio = contrast(fg, bg);
  const need = pair.large ? THRESHOLD.large : THRESHOLD.normal;
  const ok = ratio >= need;
  if (!ok) failed++;
  rows.push(
    `${ok ? "PASS" : "FAIL"}  ${ratio.toFixed(2).padStart(6)}:1  (need ${need}:1)  ` +
      `${pair.what}  [${fg} on ${bg}]`,
  );
}

console.log(rows.join("\n"));

if (failed > 0) {
  console.error(`\ncontrast-lint: ${failed} pair(s) below the AAA threshold.`);
  process.exit(1);
}
console.log(`\ncontrast-lint: all ${PAIRS.length} pairs meet WCAG AAA.`);
