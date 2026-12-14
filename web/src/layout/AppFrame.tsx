import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { Menu, X } from 'lucide-react';
import { ActionSlot } from './actionSlot';
import styles from './AppFrame.module.css';

export interface AppFrameProps {
  /** The primary navigation's content (sections of links). The frame supplies the <nav> landmark. */
  nav: ReactNode;
  /** The header's content after the Menu button: agency, search, user. */
  header: ReactNode;
  /** A banner under the header (the demo notice). */
  banner?: ReactNode;
  children: ReactNode;
  /** The current route's path. The phone drawer closes when it changes (a link was followed). */
  currentPath?: string;
}

/**
 * The frame every screen sits in: skip link, header, primary navigation and the main landmark, as in the Blazor
 * MainLayout. On phone width the navigation is a drawer behind the Menu button. Structure only; every visual choice
 * comes from the tokens.
 */
const NavDrawer = createContext<{ close: () => void }>({ close: () => {} });

/** Closes the phone navigation drawer; a navigation link calls it when followed (even to the page already open). */
export const useCloseNavDrawer = () => useContext(NavDrawer).close;

export function AppFrame({ nav, header, banner, children, currentPath }: AppFrameProps) {
  const [navOpen, setNavOpen] = useState(false);
  // The action slot (roadmap 1.23 D14): main's last child, stuck to the bottom; StickyActions renders into it.
  const [slot, setSlot] = useState<HTMLDivElement | null>(null);
  useSlotHeight(slot);
  const [openedAt, setOpenedAt] = useState(currentPath);
  if (openedAt !== currentPath) {
    // Adjusting state while rendering, as React recommends for "reset when a prop changes".
    setOpenedAt(currentPath);
    setNavOpen(false);
  }
  return (
    <div className={styles.frame}>
      <a className={styles.skipLink} href="#main-content" onClick={focusMain}>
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
          <NavDrawer.Provider value={{ close: () => setNavOpen(false) }}>{nav}</NavDrawer.Provider>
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
            {navOpen ? <X aria-hidden="true" /> : <Menu aria-hidden="true" />}
          </button>
          {header}
        </header>
        {banner}
        <main id="main-content" tabIndex={-1} className={styles.main}>
          <ActionSlot.Provider value={slot}>{children}</ActionSlot.Provider>
          <div id="main-actions" ref={setSlot} className={styles.actions} />
        </main>
      </div>
    </div>
  );
}

/**
 * Keeps the slot's height in `--main-actions-height` on the root element, which the page's `scroll-padding-bottom`
 * reads (D15): a field brought into view by Tab, or by the error summary, stops above the bar, not under it. The slot
 * is empty, and takes no height, until something is rendered into it.
 */
function useSlotHeight(slot: HTMLElement | null) {
  useEffect(() => {
    if (!slot || typeof ResizeObserver === 'undefined') return;
    const root = document.documentElement;
    const observer = new ResizeObserver(() => {
      root.style.setProperty('--main-actions-height', `${Math.ceil(slot.getBoundingClientRect().height)}px`);
    });
    observer.observe(slot);
    return () => {
      observer.disconnect();
      root.style.removeProperty('--main-actions-height');
    };
  }, [slot]);
}

/** The skip link moves focus into main, not just the scroll position (WCAG 2.4.1, as skipLink.js does in Blazor). */
function focusMain(event: React.MouseEvent) {
  const main = document.getElementById('main-content');
  if (main) {
    event.preventDefault();
    main.focus();
  }
}

export interface FrameNavLinkProps {
  icon: ReactNode;
  label: string;
  current?: boolean;
}

/** Styles for links in the frame's navigation, for screens that render their own link element. */
export const frameStyles = styles;

export function NavSectionList({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div className={styles.navSection}>
      <h2 className={styles.navTitle}>{title}</h2>
      <ul className={styles.navList}>{children}</ul>
    </div>
  );
}
