import { useCallback, useEffect, useState } from "react";

import { api, type NotificationList } from "../lib/api";

export interface Notifications {
  /** The last answer, or null before the first one arrives. */
  list: NotificationList | null;
  reload: () => Promise<void>;
  /** Marks one as read, or every one when no id is given. */
  markRead: (id?: string) => Promise<void>;
}

/**
 * The notifications this installation has raised, for the button's count and the panel.
 *
 * Polled slowly. A notification is raised by a watch pass that runs every half hour at most, so
 * a count that catches up within fifteen seconds is as current as anything that could produce
 * it — and the panel reloads the moment it is opened regardless.
 */
export function useNotifications(): Notifications {
  const [list, setList] = useState<NotificationList | null>(null);

  const reload = useCallback(async () => {
    try {
      setList(await api.notifications.list());
    } catch {
      // Keeps what it had. A failed read is not the same answer as "no notifications".
    }
  }, []);

  const markRead = useCallback(async (id?: string) => {
    try {
      setList(await api.notifications.markRead(id));
    } catch {
      // The next poll says what is true.
    }
  }, []);

  useEffect(() => {
    void reload();
    const timer = window.setInterval(() => void reload(), 15000);
    return () => window.clearInterval(timer);
  }, [reload]);

  return { list, reload, markRead };
}
