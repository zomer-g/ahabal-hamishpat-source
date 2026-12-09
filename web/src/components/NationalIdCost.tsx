import { useId } from "react";

/**
 * What working without a card costs, said before the choice is made — and agreed to.
 *
 * Shared by the wizard and the settings screen, so the two can never describe the trade
 * differently. Every line is something the lawyer will notice later and should not be
 * surprised by: a missing field, a document they cannot search, a sync that stops to ask
 * them to sign in again.
 *
 * The checkbox is not ceremony. The wizard is clicked through — Next, Next, Next — and a
 * choice that loses the decisions' classification and every document's text layer must not
 * be made by momentum.
 */
export function NationalIdCost({
  accepted,
  onAccept,
}: {
  accepted: boolean;
  onAccept: (accepted: boolean) => void;
}) {
  const acceptId = useId();

  return (
    <div className="confirm-box">
      <h2>מה משתנה כשעובדים בלי כרטיס</h2>
      <p className="prose">
        במצב הזה התוכנה אינה פונה לממשק בתי תוכנה, וכל המידע נמשך מאתר נט המשפט בלבד.
        המשמעות:
      </p>

      <ul className="prose check-list">
        <li>
          <strong>אין סוג החלטה ואין חותם.</strong> ההחלטות מופיעות בין הבקשות וההחלטות, בלי
          הסיווג שהממשק נותן.
        </li>
        <li>
          <strong>אין הליכים.</strong>
        </li>
        <li>
          <strong>פרוטוקולים ומסמכים נשמרים כתמונות של עמודים</strong>, בלי שכבת טקסט — אי
          אפשר לחפש בהם, להעתיק מהם או להקריא אותם בקורא מסך.
        </li>
        <li>
          <strong>הסנכרון איטי יותר.</strong> כל מסמך נפתח באתר ונמשך עמוד אחרי עמוד, כמה
          שניות לכל מסמך.
        </li>
        <li>
          <strong>ייתכן חוסר יציבות.</strong> האתר מגביל את קצב הפניות ולפעמים ממלא רשימות
          באיחור; סנכרון שנכשל כך ינוסה שוב מאוחר יותר.
        </li>
        <li>
          <strong>נכנסים שוב בכל פתיחה של התוכנה</strong>, וגם כשהכניסה פגה בזמן העבודה. משך
          הכניסה עוד לא נמדד. התוכנה לא תפתח את חלון הכניסה לבד — היא תבקש.
        </li>
        <li>
          <strong>כניסה בכרטיס חכם דרך שירות ההזדהות אינה זמינה</strong> בחלון של התוכנה.
          נכנסים בסיסמה ו‑SMS, במפתח גישה או בתעודה ביומטרית.
        </li>
      </ul>

      <label className="confirm-label" htmlFor={acceptId}>
        <input
          id={acceptId}
          type="checkbox"
          checked={accepted}
          onChange={(e) => onAccept(e.target.checked)}
        />
        <span>קראתי, ואני רוצה לעבוד בהזדהות לאומית בלבד</span>
      </label>
    </div>
  );
}
