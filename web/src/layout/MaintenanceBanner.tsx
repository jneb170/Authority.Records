// The maintenance banners: shown under the header to everyone signed in until the maintenance time, each dismissible for
// the browser session. One is the agency's own (roadmap 2.9), the other the one Super set for every agency (roadmap 1.6,
// D32); both show when both are set.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Wrench, X } from 'lucide-react';
import { useAgencySettings } from '../api/agency';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import { Button } from '../components/Button';
import { formatInstant, utcInstant } from '../time/zonedTime';
import {
  dismiss,
  hasPassed,
  installationNoticeQuery,
  installationNoticeSettingQuery,
  isDismissed,
  maintenanceNoticeQuery,
  type MaintenanceNotice,
  type NoticeOf,
} from './maintenanceNotice';
import { worksInAgency } from './noAgency';
import styles from './MaintenanceBanner.module.css';

/** The agency's own notice. */
export function MaintenanceBanner() {
  const { data: notice } = useQuery(maintenanceNoticeQuery);
  return <NoticeBanner of="agency" notice={notice} />;
}

/**
 * The notice for every agency. Read by whoever may read an agency's settings (every role by default, a jurisdiction
 * administrator with no agency active among them) and, through its own request, by Super. Anyone else is an account with no
 * agency left, whose pages are unavailable: nothing is asked for it.
 */
export function InstallationNoticeBanner({ user }: { user: CurrentUser }) {
  const reads = hasPermission(user, Permissions.configRead);
  const sets = !reads && hasPermission(user, Permissions.superJurisdictions);
  const { data: shown } = useQuery({ ...installationNoticeQuery, enabled: reads });
  const { data: set } = useQuery({ ...installationNoticeSettingQuery, enabled: sets });
  return <NoticeBanner of="installation" notice={reads ? shown : set} inAgency={worksInAgency(user)} />;
}

const wording: Record<NoticeOf, { title: string; dismiss: string }> = {
  agency: { title: 'Maintenance.', dismiss: 'Dismiss the maintenance notice' },
  installation: { title: 'System maintenance.', dismiss: 'Dismiss the system maintenance notice' },
};

function NoticeBanner({
  of,
  notice,
  inAgency = true,
}: {
  of: NoticeOf;
  notice: MaintenanceNotice | null | undefined;
  inAgency?: boolean;
}) {
  const [, rerender] = useState(0);
  const { data: settings } = useAgencySettings({ enabled: inAgency });
  // A notice whose time has passed is gone from the next read; this also hides it on the tab's next render.
  if (!notice || isDismissed(of, notice) || hasPassed(notice)) return null;
  const when = formatInstant(
    utcInstant(notice.atUtc),
    settings?.timeZoneId ?? 'UTC',
    settings?.timeDisplayFormat ?? '24h',
  );
  return (
    <div
      className={styles.banner}
      role="status"
      data-testid={`${of === 'agency' ? 'maintenance' : 'installation'}-banner`}
    >
      <Wrench aria-hidden="true" className={styles.icon} />
      <p className={styles.text}>
        <strong>{wording[of].title}</strong> {notice.message} <time dateTime={notice.atUtc}>({when})</time>
      </p>
      <Button
        variant="quiet"
        aria-label={wording[of].dismiss}
        onPress={() => {
          dismiss(of, notice);
          rerender((n) => n + 1);
        }}
      >
        <X aria-hidden="true" />
      </Button>
    </div>
  );
}
