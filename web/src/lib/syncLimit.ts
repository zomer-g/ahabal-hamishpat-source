/** How many newly added cases are updated automatically — the server's CaseStore.DefaultSyncLimit. */
export const DEFAULT_SYNC_LIMIT = 20;

/**
 * The sentence a scan adds when it left some cases without automatic updating.
 *
 * Never silent. A case that simply stopped being updated, with nothing on screen to say why, is
 * a case the lawyer goes on trusting as current. So the scan says how many, why, and where the
 * switch is.
 */
export function syncOffNote(syncOff: string[] | undefined): string {
  if (!syncOff || syncOff.length === 0) return "";

  return (
    ` כדי שהסנכרון לא יימשך שעות, רק ${DEFAULT_SYNC_LIMIT} התיקים החדשים ביותר יתעדכנו אוטומטית.` +
    ` ב‑${syncOff.length} תיקים ישנים יותר העדכון האוטומטי כבוי — אפשר להפעיל אותו לכל תיק ברשימת התיקים.`
  );
}
