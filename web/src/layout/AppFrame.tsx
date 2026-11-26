import { useState, type ReactNode } from 'react';
import {
  Briefcase,
  FileText,
  Gavel,
  Home,
  MapPin,
  Menu,
  Search,
  Settings,
  ShieldCheck,
  Ticket,
  Users,
} from 'lucide-react';
import styles from './AppFrame.module.css';

export interface NavEntry {
  label: string;
  href: string;
  icon: ReactNode;
  current?: boolean;
}

export const operationsNav: NavEntry[] = [
  { label: 'Home', href: '#', icon: <Home aria-hidden="true" /> },
  { label: 'Incidents', href: '#', icon: <FileText aria-hidden="true" /> },
  { label: 'Cases', href: '#', icon: <Briefcase aria-hidden="true" /> },
  { label: 'Arrests', href: '#', icon: <Gavel aria-hidden="true" /> },
  { label: 'Citations', href: '#', icon: <Ticket aria-hidden="true" /> },
  { label: 'Names', href: '#', icon: <Users aria-hidden="true" /> },
  { label: 'Locations', href: '#', icon: <MapPin aria-hidden="true" /> },
];

export const adminNav: NavEntry[] = [
  { label: 'Configuration', href: '#', icon: <Settings aria-hidden="true" /> },
  { label: 'Users and roles', href: '#', icon: <ShieldCheck aria-hidden="true" /> },
];

export interface AppFrameProps {
  agency: string;
  user: { name: string; role: string; initials: string };
  current: string;
  children: ReactNode;
}

/**
 * The frame every screen sits in: skip link, header, primary navigation and the main landmark.
 * Structure only; every visual choice comes from the tokens.
 */
export function AppFrame({ agency, user, current, children }: AppFrameProps) {
  // On phone width the navigation is a drawer behind the Menu button; on wider screens it is always shown.
  const [navOpen, setNavOpen] = useState(false);
  return (
    <div className={styles.frame}>
      <a className={styles.skipLink} href="#main-content">
        Skip to main content
      </a>
      <nav
        aria-label="Primary"
        className={[styles.sidebar, navOpen ? styles.sidebarOpen : ''].join(' ')}
        id="app-sidebar"
      >
        <div className={styles.sidebarInner}>
          <div className={styles.brand}>
            <span className={styles.brandMark} aria-hidden="true">
              AR
            </span>
            <span className={styles.brandName}>Authority Records</span>
          </div>
          <NavSection title="Operations" entries={operationsNav} current={current} />
          <NavSection title="Administration" entries={adminNav} current={current} />
        </div>
      </nav>
      <div className={styles.column}>
        <header className={styles.header}>
          <button
            type="button"
            className={styles.menuButton}
            aria-label="Menu"
            aria-controls="app-sidebar"
            aria-expanded={navOpen}
            onClick={() => setNavOpen((open) => !open)}
          >
            <Menu aria-hidden="true" />
          </button>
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
        </header>
        <main id="main-content" tabIndex={-1} className={styles.main}>
          {children}
        </main>
      </div>
    </div>
  );
}

function NavSection({ title, entries, current }: { title: string; entries: NavEntry[]; current: string }) {
  return (
    <div className={styles.navSection}>
      <h2 className={styles.navTitle}>{title}</h2>
      <ul className={styles.navList}>
        {entries.map((e) => (
          <li key={e.label}>
            <a href={e.href} className={styles.navLink} aria-current={e.label === current ? 'page' : undefined}>
              {e.icon}
              <span>{e.label}</span>
            </a>
          </li>
        ))}
      </ul>
    </div>
  );
}
