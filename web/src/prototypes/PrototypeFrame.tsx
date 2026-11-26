import { Briefcase, FileText, Gavel, Home, MapPin, Search, Settings, ShieldCheck, Ticket, Users } from 'lucide-react';
import type { ReactNode } from 'react';
import { AppFrame, NavSectionList, frameStyles as styles } from '../layout/AppFrame';
import { agency, user } from './fixtures';

const operations = [
  ['Home', Home],
  ['Incidents', FileText],
  ['Cases', Briefcase],
  ['Arrests', Gavel],
  ['Citations', Ticket],
  ['Names', Users],
  ['Locations', MapPin],
] as const;
const admin = [
  ['Configuration', Settings],
  ['Users and roles', ShieldCheck],
] as const;

/** The app frame with the prototypes' invented user and navigation. */
export function PrototypeFrame({ children }: { children: ReactNode }) {
  const links = (entries: typeof operations | typeof admin) =>
    entries.map(([label, Icon]) => (
      <li key={label}>
        <a href="?" className={styles.navLink} aria-current={label === 'Incidents' ? 'page' : undefined}>
          <Icon aria-hidden="true" />
          <span>{label}</span>
        </a>
      </li>
    ));
  return (
    <AppFrame
      nav={
        <>
          <NavSectionList title="Operations">{links(operations)}</NavSectionList>
          <NavSectionList title="Administration">{links(admin)}</NavSectionList>
        </>
      }
      header={
        <>
          <div className={styles.agency}>
            <span className={styles.agencyLabel}>Agency</span>
            <span className={styles.agencyName}>{agency}</span>
          </div>
          <div className={styles.search} role="search">
            <Search aria-hidden="true" />
            <label htmlFor="global-search" className="sr-only">
              Search records
            </label>
            <input id="global-search" type="search" placeholder="Search names, incidents, cases" />
            <kbd aria-hidden="true">/</kbd>
          </div>
          <div className={styles.user}>
            <span className={styles.avatar} aria-hidden="true">
              {user.initials}
            </span>
            <span className={styles.userText}>
              <span className={styles.userName}>{user.name}</span>
              <span className={styles.userRole}>{user.role}</span>
            </span>
          </div>
        </>
      }
    >
      {children}
    </AppFrame>
  );
}
