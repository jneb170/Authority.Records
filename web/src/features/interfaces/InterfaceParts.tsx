// What every interface screen shows the same way (the owner's note "Status, test mode and withheld data"): a connection's
// status as a word, a shape and a colour, in that order of importance; which way data goes and with whom; and the
// test-mode banner, which sits above the page's heading and cannot be closed. Violet is test mode's alone: the banner's and the Testing mark's.
import { Archive, ArrowDownRight, ArrowUpDown, ArrowUpRight, Circle, CircleDashed, Diamond, Pause } from 'lucide-react';
import type { ConnectionStatus, Direction } from './api';
import { directionLabels, directionText, statusLabels } from './labels';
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

const directionIcons: Record<Direction, typeof ArrowUpDown> = {
  Inbound: ArrowDownRight,
  Outbound: ArrowUpRight,
  Both: ArrowUpDown,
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
