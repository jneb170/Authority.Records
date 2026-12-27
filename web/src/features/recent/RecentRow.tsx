// One record on a recent list (roadmap 5.1): its icon, what it is called, what tells it apart and when, as one link to its page.
// The root is a plain container that takes any property of a div, with the link inside it and room at its end, so that what
// makes a row draggable goes on the root without touching the link.
import type { ComponentProps, ReactNode } from 'react';
import { Briefcase, Car, FileText, Gavel, MapPin, Package, ScrollText, Ticket, User } from 'lucide-react';
import { Link } from '@tanstack/react-router';
import { recordRoute } from '../pins/api';
import type { RecentRecord } from './api';
import { recentDetail, recentTitle } from './recentList';
import styles from './recent.module.css';

const icons: Record<string, ReactNode> = {
  Incident: <FileText aria-hidden="true" />,
  Arrest: <Gavel aria-hidden="true" />,
  Citation: <Ticket aria-hidden="true" />,
  Case: <Briefcase aria-hidden="true" />,
  Warrant: <ScrollText aria-hidden="true" />,
  Name: <User aria-hidden="true" />,
  Location: <MapPin aria-hidden="true" />,
  PropertyItem: <Package aria-hidden="true" />,
  Vehicle: <Car aria-hidden="true" />,
};

export interface RecentRowProps extends Omit<ComponentProps<'div'>, 'children'> {
  item: RecentRecord;
  /** When the user last had it, in words; empty for a pinned record not opened lately. */
  when: string;
  onOpen?: () => void;
  /** A control for the record, at the row's end, outside the link. */
  end?: ReactNode;
}

export function RecentRow({ item, when, onOpen, end, className, ...root }: RecentRowProps) {
  return (
    <div {...root} className={[styles.row, className].filter(Boolean).join(' ')}>
      <Link to={recordRoute(item)} className={styles.link} onClick={onOpen} data-recent-link="">
        {icons[item.recordType]}
        <span className={styles.text}>
          <span className={styles.name}>{recentTitle(item)}</span>
          <span className={styles.detail}>{recentDetail(item)}</span>
        </span>
        {when && <span className={styles.when}>{when}</span>}
      </Link>
      {end}
    </div>
  );
}
