import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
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
  useHeightProperty(slot, '--main-actions-height');
  const headerRef = useRef<HTMLElement>(null);
  const [headerEl, setHeaderEl] = useState<HTMLElement | null>(null);
  useHeightProperty(headerEl, '--main-header-height');
  useFocusClearOfEdges(headerRef, slot);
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
        <header
          ref={(el) => {
            headerRef.current = el;
            setHeaderEl(el);
          }}
          className={styles.header}
        >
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
 * Keeps an element's measured height in a custom property on the root element, which the page's scroll padding reads
 * (D15): the slot's in `--main-actions-height`, so a field brought into view by Tab, or by the error summary, stops
 * above the bar, not under it (the slot is empty, and takes no height, until something is rendered into it); the
 * header's in `--main-header-height`, which is taller than its `--header-height` minimum where its controls are 44 px.
 */
function useHeightProperty(el: HTMLElement | null, property: string) {
  useEffect(() => {
    if (!el || typeof ResizeObserver === 'undefined') return;
    const root = document.documentElement;
    const observer = new ResizeObserver(() => {
      root.style.setProperty(property, `${Math.ceil(el.getBoundingClientRect().height)}px`);
    });
    observer.observe(el);
    return () => {
      observer.disconnect();
      root.style.removeProperty(property);
    };
  }, [el, property]);
}

/**
 * Nothing stuck hides the focus (D15, rule R6). The page's scroll padding keeps a control scrolled into view clear of
 * the header and the slot, but a browser moving focus by Tab scrolls only a control that is out of view, and one partly
 * under the bar counts as in view: so when focus lands on a control the header or the slot covers, it is scrolled to
 * the nearest edge, which the scroll padding then holds clear. A control in the header or the slot is left alone.
 */
function useFocusClearOfEdges(header: React.RefObject<HTMLElement | null>, slot: HTMLElement | null) {
  useEffect(() => {
    const clear = (el: HTMLElement) => {
      if (document.activeElement !== el) return;
      const box = el.getBoundingClientRect();
      const top = header.current?.getBoundingClientRect().bottom ?? 0;
      const bottom = slot && slot.offsetHeight > 0 ? slot.getBoundingClientRect().top : window.innerHeight;
      if (box.top < top || box.bottom > bottom) el.scrollIntoView({ block: 'nearest' });
    };
    let frame = 0;
    const onFocus = (event: FocusEvent) => {
      const el = event.target;
      if (!(el instanceof HTMLElement) || header.current?.contains(el) || slot?.contains(el)) return;
      // Only what is in the page's own flow: a dialog's content and the drawer have no sticky edge over them.
      if (!el.closest('main')) return;
      clear(el);
      // And once more after the frame: a component may scroll on focus itself (React Aria does), after this event.
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => clear(el));
    };
    document.addEventListener('focusin', onFocus);
    return () => {
      cancelAnimationFrame(frame);
      document.removeEventListener('focusin', onFocus);
    };
  }, [header, slot]);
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
