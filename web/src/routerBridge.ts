// How React Aria's links and row links (which call `navigate` with the href they were given) reach this app's router.
// A path under /app is a screen here: the router takes it without the prefix. Any other path is a classic Blazor page
// (a row that opens its record's classic page): the router would answer it as not found, so it is a full page load.
export interface BridgeRouter {
  navigate: (options: { href: string }) => unknown;
}

export function navigateBridge(router: BridgeRouter, load: (url: string) => void = (u) => window.location.assign(u)) {
  return (to: string) => {
    if (to === '/app' || to.startsWith('/app/') || to.startsWith('/app?') || to.startsWith('/app#'))
      void router.navigate({ href: to.replace(/^\/app/, '') || '/' });
    else if (to.startsWith('/') && !to.startsWith('//')) load(to);
    else void router.navigate({ href: to });
  };
}
