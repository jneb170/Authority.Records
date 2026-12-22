// The maintenance notices and whether this browser session dismissed each: the one an administrator scheduled for the
// agency (GET /api/v1/agency/maintenance-notice, roadmap 2.9) and the one Super set for every agency of the installation
// (GET /api/v1/installation/maintenance-notice, roadmap 1.6, D32). A banner shows until its notice's time.
import { useEffect, useRef } from 'react';
import { queryOptions, useQueryClient } from '@tanstack/react-query';
import { useRouterState } from '@tanstack/react-router';
import { api, unwrap } from '../api/client';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { utcInstant } from '../time/zonedTime';
import type { components } from '../api/schema.gen';

export type MaintenanceNotice = components['schemas']['MaintenanceNoticeDto'];
export type InstallationNotice = components['schemas']['InstallationNoticeDto'];

export const maintenanceNoticeQuery = queryOptions({
  queryKey: ['agency', 'maintenance-notice'] as const,
  // 204 (no notice) arrives as undefined; a query must return a value.
  queryFn: async (): Promise<MaintenanceNotice | null> =>
    (await unwrap(() => api.GET('/api/v1/agency/maintenance-notice'))) ?? null,
  staleTime: 60_000,
});

/** The notice for every agency, as anyone with an agency's permissions reads it (config.read). */
export const installationNoticeQuery = queryOptions({
  queryKey: ['installation', 'maintenance-notice'] as const,
  queryFn: async (): Promise<MaintenanceNotice | null> =>
    (await unwrap(() => api.GET('/api/v1/installation/maintenance-notice'))) ?? null,
  staleTime: 60_000,
});

/** The same notice as Super set it, whom the read above refuses: Super works in no agency (super.jurisdictions). */
export const installationNoticeSettingQuery = queryOptions({
  queryKey: ['installation', 'maintenance-notice', 'setting'] as const,
  queryFn: async (): Promise<InstallationNotice | null> =>
    (await unwrap(() => api.GET('/api/v1/installation/maintenance-notice/setting'))) ?? null,
  staleTime: 60_000,
});

/**
 * Asks again for the notices when the user opens another page, if the answer is over a minute old, as the classic pages do.
 * The banners stay mounted across pages and a query otherwise asks again only when its tab is shown again, so somebody who
 * works all day in one tab would not be told. Never on a timer: an idle tab must not keep the session alive (CJIS AC-11).
 * Not for a session the server refuses both: each refusal is logged, and would be again on every page.
 */
export function useNoticesOnNavigate(user: CurrentUser) {
  const mayRead = hasPermission(user, Permissions.configRead) || hasPermission(user, Permissions.superJurisdictions);
  const queryClient = useQueryClient();
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  const askedOn = useRef(pathname);
  useEffect(() => {
    if (askedOn.current === pathname) return;
    askedOn.current = pathname;
    if (!mayRead) return;
    // The key of Super's own read begins with the installation's, so this asks for whichever of the two is on screen.
    for (const { queryKey } of [maintenanceNoticeQuery, installationNoticeQuery])
      void queryClient.refetchQueries({ queryKey, type: 'active', stale: true });
  }, [pathname, mayRead, queryClient]);
}

/** Where a dismissal is kept: one place for each notice, so dismissing one leaves the other. The classic pages use the same. */
export const dismissedKeys = {
  agency: 'authority.maintenanceNotice.dismissed',
  installation: 'authority.installationNotice.dismissed',
} as const;
export type NoticeOf = keyof typeof dismissedKeys;

/** What identifies a notice, so a new or rescheduled one shows again after an older one was dismissed. */
export function noticeId(notice: Pick<MaintenanceNotice, 'message' | 'atUtc'>): string {
  // Whole seconds in UTC, as the classic pages write it, so one dismissal covers both shells.
  return `${new Date(notice.atUtc).toISOString().slice(0, 19)}Z|${notice.message}`;
}

/** Whether the maintenance time has come: a tab left open past it stops showing the banner. */
export function hasPassed(notice: Pick<MaintenanceNotice, 'atUtc'>, now: number = Date.now()): boolean {
  return utcInstant(notice.atUtc) <= now;
}

export function isDismissed(of: NoticeOf, notice: MaintenanceNotice): boolean {
  try {
    return window.sessionStorage.getItem(dismissedKeys[of]) === noticeId(notice);
  } catch {
    return false;
  }
}

export function dismiss(of: NoticeOf, notice: MaintenanceNotice): void {
  try {
    window.sessionStorage.setItem(dismissedKeys[of], noticeId(notice));
  } catch {
    // Storage blocked: the banner stays until the page is reloaded.
  }
}
