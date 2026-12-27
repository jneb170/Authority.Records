// What the trial does with this browser: put the app's worker on the device and take it off again, offer the app to the Home Screen,
// ask the server and the browser what the results say of them (roadmap 3.10, PR 4). The only place that registers the worker.
import { appPath, cachePrefix, pageSourceQuestion, type PageSource } from '../workerRules';

const workerPath = '/app/sw.js';
const statusPath = '/app/offline/trial.json';

/** How long the server has before it counts as out of reach: as the session's status read (auth/sessionLock.ts; D32). */
const serverLimitMs = 15_000;

/** Whether the trial is switched on at the server, or the server can't be reached. */
export type ServerAnswer = { state: 'on'; revision: string | null } | { state: 'off' } | { state: 'unreachable' };

/** "Can't be reached" is D32's: no connection, no answer in time, or a 502, 503 or 504. */
export async function askServer(limitMs = serverLimitMs): Promise<ServerAnswer> {
  try {
    const response = await fetch(statusPath, { cache: 'no-store', signal: AbortSignal.timeout(limitMs) });
    if ([502, 503, 504].includes(response.status)) return { state: 'unreachable' };
    if (!response.ok) return { state: 'off' };
    return { state: 'on', revision: ((await response.json()) as { revision?: string | null }).revision ?? null };
  } catch {
    return { state: 'unreachable' };
  }
}

export const canKeepApp = () => 'serviceWorker' in navigator;

/** Puts the app on the device, and waits until its files are there and the worker answers for this page. */
export async function keepApp(): Promise<void> {
  const registration = await navigator.serviceWorker.register(workerPath, { scope: appPath, updateViaCache: 'none' });
  const installing = registration.installing;
  await new Promise<void>((resolve, reject) => {
    if (registration.active) return resolve();
    const worker = installing ?? registration.waiting;
    if (!worker) return reject(new Error('The browser installed nothing.'));
    const check = () => {
      if (worker.state === 'activated') resolve();
      // The switch was turned off meanwhile, or one of the app's files could not be fetched.
      else if (worker.state === 'redundant') reject(new Error('The browser could not keep the app’s files.'));
    };
    worker.addEventListener('statechange', check);
    check();
  });
}

/** Takes the worker and the app's files off the device. */
export async function dropApp(): Promise<void> {
  if (canKeepApp()) {
    const registration = await navigator.serviceWorker.getRegistration(appPath);
    await registration?.unregister();
  }
  if (typeof caches !== 'undefined') {
    const kept = (await caches.keys()).filter((name) => name.startsWith(cachePrefix));
    await Promise.all(kept.map((name) => caches.delete(name)));
  }
}

export const answeredByWorker = () => canKeepApp() && navigator.serviceWorker.controller !== null;

/** Where the page now open came from. Undefined without a worker, and where the worker can't say any more. */
export async function pageSource(limitMs = 2_000): Promise<PageSource | undefined> {
  const worker = canKeepApp() ? navigator.serviceWorker.controller : null;
  if (!worker) return undefined;
  const { port1, port2 } = new MessageChannel();
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve(undefined), limitMs);
    port1.onmessage = (event: MessageEvent<PageSource | null>) => {
      clearTimeout(timer);
      port1.close();
      resolve(event.data ?? undefined);
    };
    worker.postMessage(pageSourceQuestion, [port2]);
  });
}

/** Whether the page runs as the installed app (or from the Home Screen) rather than in a browser's tab. */
export const runsInstalled = () =>
  window.matchMedia('(display-mode: standalone)').matches ||
  // Safari's own, from before it knew the display mode.
  (navigator as { standalone?: boolean }).standalone === true;

const headTags: readonly { tag: 'link' | 'meta'; attributes: Record<string, string> }[] = [
  { tag: 'link', attributes: { rel: 'manifest', href: '/app/offline/manifest.webmanifest' } },
  { tag: 'link', attributes: { rel: 'apple-touch-icon', href: '/app/offline/apple-touch-icon.png' } },
  { tag: 'meta', attributes: { name: 'apple-mobile-web-app-capable', content: 'yes' } },
  { tag: 'meta', attributes: { name: 'mobile-web-app-capable', content: 'yes' } },
  { tag: 'meta', attributes: { name: 'apple-mobile-web-app-title', content: 'AR trial' } },
];

/**
 * Lets the browser install the app, while the trial's page is on show. By script and not in index.html, which every visitor gets
 * whatever the switch says; whether an iPhone's "Add to Home Screen" honours that is a line of the trial. Returns the way back.
 */
export function offerInstall(): () => void {
  const added = headTags.map(({ tag, attributes }) => {
    const element = document.createElement(tag);
    for (const [name, value] of Object.entries(attributes)) element.setAttribute(name, value);
    document.head.append(element);
    return element;
  });
  return () => added.forEach((element) => element.remove());
}

/** Whether the browser promises to keep what the page stored when the disk runs full; undefined where it has no such promise. */
export async function askToKeep(): Promise<boolean | undefined> {
  return navigator.storage?.persist ? navigator.storage.persist() : undefined;
}

/** What the browser says of itself and of passkeys, a line each. Nothing here names a person. */
export async function browserFacts(): Promise<{ label: string; value: string }[]> {
  const facts: { label: string; value: string }[] = [];
  const add = (label: string, value: string) => facts.push({ label, value });
  const yesNo = (value: boolean | undefined) =>
    value === undefined ? 'the browser does not say' : value ? 'yes' : 'no';

  add('Browser', await browserName());
  const passkeys = typeof PublicKeyCredential === 'undefined' ? undefined : PublicKeyCredential;
  add('Passkeys', yesNo(passkeys !== undefined));
  if (passkeys) {
    add(
      'Fingerprint, face or PIN on this device',
      yesNo(await passkeys.isUserVerifyingPlatformAuthenticatorAvailable().catch(() => undefined)),
    );
    const can = await passkeys.getClientCapabilities?.().catch(() => undefined);
    add('Passkey secrets (PRF), says the browser', yesNo(can?.['extension:prf']));
    add(
      'All it says of passkeys',
      can
        ? Object.keys(can)
            .filter((name) => can[name as keyof typeof can])
            .sort()
            .join(', ')
        : 'the browser does not say',
    );
  }
  add('Can keep the app (service worker)', yesNo(canKeepApp()));
  add('Storage kept when the disk is full', yesNo(await navigator.storage?.persisted?.()));
  const quota = (await navigator.storage?.estimate?.())?.quota;
  // No browser says that a window is private. One that is private usually has far less room than one that is not.
  add('Room for storage', quota === undefined ? 'the browser does not say' : `${(quota / 1024 ** 3).toFixed(1)} GB`);
  return facts;
}

interface ClientHints {
  getHighEntropyValues?: (names: string[]) => Promise<{
    platform?: string;
    platformVersion?: string;
    fullVersionList?: { brand: string; version: string }[];
  }>;
}

/** The browser and the system with their versions. Chrome and Edge leave them out of the old user agent text, which others only have. */
async function browserName(): Promise<string> {
  const hints = (navigator as { userAgentData?: ClientHints }).userAgentData;
  const values = await hints?.getHighEntropyValues?.(['platformVersion', 'fullVersionList']).catch(() => undefined);
  if (!values?.fullVersionList) return navigator.userAgent;
  const brands = values.fullVersionList.filter(({ brand }) => !/not.?a.?brand/i.test(brand.replace(/[^a-z]/gi, '')));
  const major = Number(values.platformVersion?.split('.')[0]);
  // Windows 11 reports 13 and later here, and Windows 10 reports less.
  const system =
    values.platform === 'Windows'
      ? `Windows ${major >= 13 ? '11' : '10 or older'}`
      : (values.platform ?? 'unknown system');
  return `${brands.map(({ brand, version }) => `${brand} ${version}`).join(', ')} on ${system} (${values.platformVersion || 'no version'})`;
}
