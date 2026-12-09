/**
 * That the published record lags, said wherever it changes how a screen is read.
 *
 * נט המשפט states on its own public site that decisions and judgments appear there
 * **48 hours after they are signed**. Everything the watch feature shows comes from that
 * record, so "nothing new" from it is never evidence that nothing happened — and a lawyer who
 * reads it as evidence will conclude a decision has not been given on a day it has.
 *
 * A component rather than a paragraph copied twice, because the list and each case's own
 * screen both need it and the two must not be able to drift into saying different things
 * about the same limitation.
 */
export function PublicDelayNotice() {
  return (
    <p className="notice">
      <strong>המידע הפומבי מתעכב.</strong> נט המשפט מצהיר שהחלטות ופסקי דין מתפרסמים באתר{" "}
      <strong>בחלוף 48 שעות מרגע חתימתם</strong>. לכן "אין חדש" כאן אינו אומר שלא ניתנה
      החלטה — רק שהיא טרם פורסמה.
    </p>
  );
}
