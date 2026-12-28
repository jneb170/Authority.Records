// The screen somebody was on before they opened Help, so that Help can offer that screen's tasks first. Kept in memory
// only, as a path: nothing of a record, and gone with the page.
import type { AnyRouter } from '@tanstack/react-router';

export interface Screen {
  pathname: string;
  search: Readonly<Record<string, unknown>>;
}

let last: Screen | undefined;

const isHelp = (pathname: string) => pathname === '/help' || pathname.startsWith('/help/');

/** Notes each screen the router lands on, but Help's own (router.tsx). */
export function followScreens(router: AnyRouter): void {
  router.subscribe('onResolved', ({ toLocation }) => noteScreen(toLocation.pathname, toLocation.search));
}

export function noteScreen(pathname: string, search: unknown): void {
  if (!isHelp(pathname)) last = { pathname, search: (search ?? {}) as Readonly<Record<string, unknown>> };
}

/** The last screen that was not Help, if the person has opened one since the page loaded. */
export const cameFrom = (): Screen | undefined => last;

/** For tests. */
export function forgetScreen(): void {
  last = undefined;
}
