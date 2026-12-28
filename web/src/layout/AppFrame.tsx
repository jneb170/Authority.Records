import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useRef,
  useState,
  useSyncExternalStore,
  type ReactNode,
} from 'react';
import { Dialog, Modal } from 'react-aria-components';
import { Menu, X } from 'lucide-react';
import { focusAfterDialog, focusWhenPresent } from '../components/focusAfterDialog';
import { ActionSlot, GuideSlot, ModalOverlay, NoticeSlot, SectionSlot } from './actionSlot';
import { useMenuAtCurrentEntry } from './menuPlace';
import styles from './AppFrame.module.css';

export interface AppFrameProps {
  /** The primary navigation's content (sections of links). The frame supplies the <nav> landmark. */
  nav: ReactNode;
  /** The header's content after the Menu button: agency, search, user. */
  header: ReactNode;
  /** A banner under the header (the demo notice). */
  banner?: ReactNode;
  /** What stands beside the banner and the page, at their right: a panel that sets its own width (Recent). */
  side?: ReactNode;
  /** A skip link to it, after the one to the page. */
  sideSkipLink?: ReactNode;
  children: ReactNode;
  /** The current route's path. The drawer closes when it changes (a link was followed). */
  currentPath?: string;
}

/**
 * Where the sidebar becomes a drawer (roadmap 1.23 D12): the phone and the upright tablet. The same width as the
 * stylesheet's query (`AppFrame.module.css`); a media query's rem is the browser's default font size, as there.
 */
export const DRAWER_QUERY = '(max-width: 52rem)';

/** Whether a media query matches, kept current. False where the browser has no `matchMedia` (a component test). */
export function useMediaQuery(query: string): boolean {
  // One subscription per query, not one per render.
  const subscribe = useCallback(
    (changed: () => void) => {
      if (typeof window.matchMedia !== 'function') return () => {};
      const list = window.matchMedia(query);
      list.addEventListener('change', changed);
      return () => list.removeEventListener('change', changed);
    },
    [query],
  );
  return useSyncExternalStore(
    subscribe,
    () => typeof window.matchMedia === 'function' && window.matchMedia(query).matches,
  );
}

/**
 * The frame every screen sits in: skip link, header, primary navigation and the main landmark, as in the Blazor
 * MainLayout. At 52 rem and below the navigation is a modal drawer behind the Menu button (D12). Structure only; every
 * visual choice comes from the tokens.
 */
const NavDrawer = createContext<{ close: () => void }>({ close: () => {} });

/** Closes the navigation drawer; a navigation link calls it when followed (even to the page already open). */
export const useCloseNavDrawer = () => useContext(NavDrawer).close;

export function AppFrame({ nav, header, banner, side, sideSkipLink, children, currentPath }: AppFrameProps) {
  const narrow = useMediaQuery(DRAWER_QUERY);
  const [navOpen, setNavOpen] = useState(false);
  // The bar (roadmap 1.23 D14): main's last child, stuck to the bottom. SectionNav renders into its start (D18),
  // StickyActions into the rest; the demo's tour has the line after them.
  const [slot, setSlot] = useState<HTMLDivElement | null>(null);
  const [noticeSlot, setNoticeSlot] = useState<HTMLDivElement | null>(null);
  const [sectionSlot, setSectionSlot] = useState<HTMLDivElement | null>(null);
  const [actionSlot, setActionSlot] = useState<HTMLDivElement | null>(null);
  const [guideSlot, setGuideSlot] = useState<HTMLDivElement | null>(null);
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
  // A window widened past the breakpoint shows the sidebar: the drawer has nothing left to cover.
  if (navOpen && !narrow) setNavOpen(false);
  const close = () => setNavOpen(false);
  const menuRef = useRef<HTMLButtonElement>(null);
  const sidebarRef = useMenuAtCurrentEntry(!narrow);
  // Escape, Close or the scrim: the focus goes back to Menu. React Aria gives it back to what had it when the drawer
  // opened, which is the page itself where a tap does not focus a button (Safari), so it is put on Menu after that.
  const dismiss = () => {
    setNavOpen(false);
    focusAfterDialog(() => menuRef.current);
  };
  const brand = (
    <div className={styles.brand}>
      <span className={styles.brandMark} aria-hidden="true">
        AR
      </span>
      <span className={styles.brandName}>Authority Records</span>
    </div>
  );
  const navLinks = <NavDrawer.Provider value={{ close }}>{nav}</NavDrawer.Provider>;
  return (
    <div className={styles.frame}>
      <a className={styles.skipLink} href="#main-content" onClick={focusMain}>
        Skip to main content
      </a>
      {sideSkipLink}
      {!narrow && (
        <nav aria-label="Primary" className={styles.sidebar} id="app-sidebar">
          <div ref={sidebarRef} className={styles.sidebarInner}>
            {brand}
            {navLinks}
          </div>
        </nav>
      )}
      {narrow && navOpen && (
        <NavDrawerDialog brand={brand} onClose={dismiss}>
          {navLinks}
        </NavDrawerDialog>
      )}
      <div className={styles.column}>
        <header
          ref={(el) => {
            headerRef.current = el;
            setHeaderEl(el);
          }}
          className={styles.header}
        >
          {/* It only opens: the open drawer covers it, and has its own Close button (D12). */}
          <button
            ref={menuRef}
            type="button"
            className={styles.menuButton}
            aria-label="Menu"
            aria-haspopup="dialog"
            aria-expanded={navOpen}
            onClick={() => setNavOpen(true)}
          >
            <Menu aria-hidden="true" />
          </button>
          {header}
        </header>
        <div className={styles.body}>
          <div className={styles.page} data-page="">
            {banner}
            <main id="main-content" tabIndex={-1} className={styles.main}>
              <SectionSlot.Provider value={sectionSlot}>
                <ActionSlot.Provider value={actionSlot}>
                  <NoticeSlot.Provider value={noticeSlot}>
                    <GuideSlot.Provider value={guideSlot}>{children}</GuideSlot.Provider>
                  </NoticeSlot.Provider>
                </ActionSlot.Provider>
              </SectionSlot.Provider>
              <div id="main-actions" ref={setSlot} className={styles.bar}>
                <div ref={setNoticeSlot} className={styles.notice} />
                <div ref={setSectionSlot} className={styles.sections} />
                <div ref={setActionSlot} className={styles.actions} />
                <div ref={setGuideSlot} className={styles.guide} />
              </div>
            </main>
          </div>
          {side}
        </div>
      </div>
    </div>
  );
}

/**
 * The navigation as a modal drawer (D12), over the whole viewport, header included: React Aria contains the focus,
 * closes it on Escape or a press outside, makes the page behind inert and keeps it from scrolling; `onClose` gives the
 * focus back to the Menu button. The head (the brand and Close) stays in view while the links scroll. Opening it puts the
 * focus on the menu's first control. A link followed to another page
 * closes it, and that page's heading takes the focus, as after any navigation (useFocusOnNavigate).
 */
function NavDrawerDialog({ brand, onClose, children }: { brand: ReactNode; onClose: () => void; children: ReactNode }) {
  const navRef = useRef<HTMLElement>(null);
  useEffect(() => {
    // Before React Aria's dialog focuses itself (a parent's effect runs after its child's), or once the menu renders.
    const first = () => navRef.current?.querySelector<HTMLElement>('a[href], button');
    const control = first();
    if (control) control.focus();
    else focusWhenPresent(first);
  }, []);
  return (
    <ModalOverlay isOpen isDismissable onOpenChange={(open) => !open && onClose()} className={styles.drawerOverlay}>
      <Modal className={styles.drawer}>
        <Dialog aria-label="Menu" className={styles.drawerDialog}>
          <div className={styles.drawerHead}>
            {brand}
            <button type="button" className={styles.iconButton} aria-label="Close menu" onClick={onClose}>
              <X aria-hidden="true" />
            </button>
          </div>
          <nav ref={navRef} aria-label="Primary" id="app-sidebar" className={styles.drawerNav}>
            {children}
          </nav>
        </Dialog>
      </Modal>
    </ModalOverlay>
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
