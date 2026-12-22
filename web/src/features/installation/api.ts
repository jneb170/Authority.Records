// The maintenance notice for every agency of the installation (roadmap 1.6, D32;
// Modules.Records.UI/Api/InstallationApiEndpoints.cs), as Super sets it. The banners read it through
// layout/maintenanceNotice.ts, which holds both queries.
import type { QueryClient } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import {
  installationNoticeQuery,
  installationNoticeSettingQuery,
  type InstallationNotice,
} from '../../layout/maintenanceNotice';

/** `expectedVersion` is the version of the notice being replaced, null when there was none: another there now is a 409. */
export const setInstallationNotice = (message: string, atUtc: string, expectedVersion: string | null) =>
  unwrap(() =>
    api.PUT('/api/v1/installation/maintenance-notice/setting', { body: { message, atUtc, expectedVersion } }),
  );

export const clearInstallationNotice = (expectedVersion: string) =>
  unwrap(() =>
    api.DELETE('/api/v1/installation/maintenance-notice/setting', { params: { query: { expectedVersion } } }),
  );

/** What is set now, asked of the server whatever this tab last read. */
export const readInstallationNotice = (client: QueryClient) =>
  client.fetchQuery({ ...installationNoticeSettingQuery, staleTime: 0 });

/** After a change: this page and the banner at once, and what the banner of anyone else's permissions reads. */
export const noticeChanged = (client: QueryClient, notice: InstallationNotice | null) => {
  client.setQueryData(installationNoticeSettingQuery.queryKey, notice);
  void client.invalidateQueries({ queryKey: installationNoticeQuery.queryKey, exact: true });
};
