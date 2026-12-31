// What every interface screen shows the same way (the owner's note "Status, test mode and withheld data"): a connection's
// status as a word, a shape and a colour, in that order of importance; which way data goes and with whom; and the
// test-mode banner, which sits above the page's heading and cannot be closed. Violet is test mode's alone: the banner's and the Testing mark's.
import {
  Archive,
  ArrowDownRight,
  ArrowUpDown,
  ArrowUpRight,
  Circle,
  CircleDashed,
  Diamond,
  Pause,
  PowerOff,
} from 'lucide-react';
import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import type { Connection, ConnectionStatus, Direction } from './api';
import { directionLabels, directionText, inTestMode, statusLabels } from './labels';
import type { MappingStatus } from './mappingApi';
import type { RuleStatus } from './rules';
import styles from './interfaces.module.css';

const statusIcons = { Setup: CircleDashed, Test: Diamond, Live: Circle, Paused: Pause, Retired: Archive } as const;

const statusStyles: Record<ConnectionStatus, string | undefined> = {
  Setup: styles.setup,
  Test: styles.test,
  Live: styles.live,
  Paused: styles.paused,
  Retired: styles.retired,
};

export function ConnectionStatusMark({ status }: { status: ConnectionStatus }) {
  const Icon = statusIcons[status];
  return (
    <span className={`${styles.mark} ${statusStyles[status]}`}>
      <Icon aria-hidden="true" {...(status === 'Live' || status === 'Paused' ? { fill: 'currentColor' } : {})} />
      {statusLabels[status]}
    </span>
  );
}

const versionMarks: Record<
  MappingStatus | RuleStatus,
  [label: string, style: string | undefined, icon: typeof Circle]
> = {
  Draft: ['Draft', styles.setup, CircleDashed],
  Live: ['Live', styles.live, Circle],
  Earlier: ['Earlier', styles.retired, Archive],
  Discarded: ['Discarded', styles.retired, Archive],
  TurnedOff: ['Turned off', styles.retired, PowerOff],
};

/** Where a version of a mapping or a rule stands, shown as a connection's status is. */
export function VersionMark({ status }: { status: MappingStatus | RuleStatus }) {
  const [label, style, Icon] = versionMarks[status];
  return (
    <span className={`${styles.mark} ${style}`}>
      <Icon aria-hidden="true" {...(status === 'Live' ? { fill: 'currentColor' } : {})} />
      {label}
    </span>
  );
}

/** What every page under a connection opens with: the test-mode banner while nothing on it is real, and the way back to it. */
export function UnderConnection({ connection, children }: { connection: Connection; children?: ReactNode }) {
  return (
    <>
      {inTestMode(connection.status) && <TestModeBanner />}
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <Link to="/admin/interfaces" search={{}}>
          Interfaces
        </Link>{' '}
        /{' '}
        <Link to="/admin/interfaces/connections/$connectionId" params={{ connectionId: connection.id }}>
          {connection.name}
        </Link>
      </nav>
      {children}
    </>
  );
}

const directionIcons: Record<Direction, typeof ArrowUpDown> = {
  Inbound: ArrowDownRight,
  Outbound: ArrowUpRight,
  Both: ArrowUpDown,
  Asks: ArrowUpDown,
  Unspecified: ArrowUpDown,
};

/** "In, from Northline CAD into Authority Records": the way data goes, with both ends named. */
export function DirectionLine({ direction, otherSystem }: { direction: Direction; otherSystem: string }) {
  const Icon = directionIcons[direction];
  return (
    <span className={styles.direction}>
      <Icon aria-hidden="true" />
      <span>
        <strong>{directionLabels[direction]}</strong>, {directionText(direction, otherSystem)}
      </span>
    </span>
  );
}

export function TestModeBanner() {
  return (
    <p className={styles.testBanner}>
      <span className={styles.testChip}>Test mode</span>
      <span className={styles.testText}>Nothing here reaches live records.</span>
    </p>
  );
}
