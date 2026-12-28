// Where the side menu starts: at the page's own entry. A page still served by the host (Blazor) is a full page load, and the
// menu would start at its top each time one is opened or left, with the entry just followed out of view below. The host's
// menu does the same (Modules.Records.UI/wwwroot/js/menu.js), so the two behave as one.
import { useLayoutEffect, useRef } from 'react';

/** The ref of the menu's scroller: when it is first shown, an entry of the page that is out of view is brought to its middle. */
export function useMenuAtCurrentEntry(shown: boolean) {
  const menu = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    const el = menu.current;
    const entry = shown ? el?.querySelector('[aria-current="page"]') : null;
    if (!el || !entry) return;
    const view = el.getBoundingClientRect();
    const at = entry.getBoundingClientRect();
    if (at.top < view.top || at.bottom > view.bottom)
      el.scrollTop += at.top - view.top - (view.height - at.height) / 2;
  }, [shown]);
  return menu;
}
