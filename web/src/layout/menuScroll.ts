// Where the side menu was scrolled to, kept for the tab: a page still served by the host (Blazor) is a full page load, and the
// menu would start again at its top each time one is opened or left. The host's menu keeps the same key
// (Modules.Records.UI/wwwroot/js/menu.js), since the two menus are the same list at the same size.
import { useLayoutEffect, type RefObject } from 'react';

export const menuScrollKey = 'ar.menuScroll';

/** Puts the menu back where the last page left it, and keeps where this one leaves it. */
export function useKeptMenuScroll(menu: RefObject<HTMLElement | null>, shown: boolean) {
  useLayoutEffect(() => {
    const el = menu.current;
    if (!shown || !el) return;
    try {
      el.scrollTop = Number(window.sessionStorage.getItem(menuScrollKey)) || 0;
    } catch {
      return; // Storage blocked: the menu starts at its top.
    }
    const keep = () => {
      try {
        window.sessionStorage.setItem(menuScrollKey, String(Math.round(el.scrollTop)));
      } catch {
        // Not kept.
      }
    };
    window.addEventListener('pagehide', keep);
    return () => window.removeEventListener('pagehide', keep);
  }, [menu, shown]);
}
