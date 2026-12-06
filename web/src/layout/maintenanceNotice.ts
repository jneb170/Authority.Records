// The maintenance notice an administrator scheduled (GET /api/v1/agency/maintenance-notice, roadmap 2.9) and whether
// this browser session dismissed it. The notice is per agency; the banner shows until its time.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../api/client';
import { utcInstant } from '../time/zonedTime';
import type { components } from '../api/schema.gen';

export type MaintenanceNotice = components['schemas']['MaintenanceNoticeDto'];

export const maintenanceNoticeQuery = queryOptions({
  queryKey: ['agency', 'maintenance-notice'] as const,
  // 204 (no notice) arrives as undefined; a query must return a value.
  queryFn: async (): Promise<MaintenanceNotice | null> =>
    (await unwrap(() => api.GET('/api/v1/agency/maintenance-notice'))) ?? null,
  staleTime: 60_000,
});

const dismissedKey = 'authority.maintenanceNotice.dismissed';

/** What identifies a notice, so a new or rescheduled one shows again after an older one was dismissed. */
export function noticeId(notice: MaintenanceNotice): string {
  // Whole seconds in UTC, as the classic pages write it, so one dismissal covers both shells.
  return `${new Date(notice.atUtc).toISOString().slice(0, 19)}Z|${notice.message}`;
}

/** Whether the maintenance time has come: a tab left open past it stops showing the banner. */
export function hasPassed(notice: MaintenanceNotice, now: number = Date.now()): boolean {
  return utcInstant(notice.atUtc) <= now;
}

export function isDismissed(notice: MaintenanceNotice): boolean {
  try {
    return window.sessionStorage.getItem(dismissedKey) === noticeId(notice);
  } catch {
    return false;
  }
}

export function dismiss(notice: MaintenanceNotice): void {
  try {
    window.sessionStorage.setItem(dismissedKey, noticeId(notice));
  } catch {
    // Storage blocked: the banner stays until the page is reloaded.
  }
}
