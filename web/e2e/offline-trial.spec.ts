// The offline unlock trial (roadmap 3.10, PR 4), with the browser's own simulated passkey: whether the parts work together, never
// whether a real device does (that is what the trial is for: Documents/offline-trial-steps.md). It needs a host with the trial switched
// on: DEMO_OFFLINE_TRIAL=1 scripts/run-local-demo.sh, which is the default in CI.
import type { BrowserContext, Page } from '@playwright/test';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';
import { expect, test } from './test';

// A browser makes no passkey for a number: http://localhost, and not the 127.0.0.1 of the other tests.
const site = new URL(process.env.E2E_BASE ?? 'http://127.0.0.1:8080');
if (site.hostname === '127.0.0.1') site.hostname = 'localhost';
const origin = site.origin;
const trial = `${origin}/app/offline-trial`;

test.beforeEach(async ({ request }) => {
  const status = await request.get(`${origin}/app/offline/trial.json`);
  test.skip(status.status() === 404 && !process.env.CI, 'the trial is off: start the demo with DEMO_OFFLINE_TRIAL=1');
  expect(status.status()).toBe(200);
});

/** The session of the other tests' address, carried to this one: a two-step code works only once. */
async function carrySession(context: BrowserContext) {
  const cookies = await context.cookies(process.env.E2E_BASE ?? 'http://127.0.0.1:8080');
  await context.addCookies(cookies.map((cookie) => ({ ...cookie, domain: site.hostname })));
}

/** A device that checks its user and gives a passkey's secret, as Windows Hello or Face ID should. */
async function addPasskeyDevice(page: Page) {
  const browser = await page.context().newCDPSession(page);
  await browser.send('WebAuthn.enable');
  await browser.send('WebAuthn.addVirtualAuthenticator', {
    options: {
      protocol: 'ctap2',
      ctap2Version: 'ctap2_1',
      transport: 'internal',
      hasResidentKey: true,
      hasUserVerification: true,
      hasPrf: true,
      isUserVerified: true,
      automaticPresenceSimulation: true,
    },
  });
}

/** What the trial can leave in a browser. */
const leftOnDevice = (page: Page) =>
  page.evaluate(async () => ({
    workers: (await navigator.serviceWorker.getRegistrations()).length,
    stores: await caches.keys(),
    databases: (await indexedDB.databases()).map(({ name }) => name),
  }));
const nothing = { workers: 0, stores: [], databases: [] };

const results = (page: Page) => page.getByRole('textbox', { name: 'Everything this page saw' });

test('a passkey opens the sentence with no connection, and opening the app still counts as using it', async ({
  page,
  context,
}) => {
  const noErrors = watchForErrors(page, [], { cutsConnection: true });
  await signInAsAdmin(page);
  await carrySession(context);
  await addPasskeyDevice(page);

  // The idle clock without the worker, to compare with.
  await page.goto(trial);
  await page.getByRole('link', { name: 'Open this page again' }).click();
  await expect(page.getByText(/^Opening the page without the app’s worker counted as activity/)).toBeVisible();

  const otherTab = await context.newPage();
  await otherTab.goto(trial);
  await expect(otherTab.getByRole('button', { name: 'Set up this device' })).toBeVisible();

  await page.getByRole('button', { name: 'Set up this device' }).click();
  await page.getByRole('button', { name: 'Make the passkey' }).click();
  await page.getByRole('textbox', { name: 'A sentence, nothing real' }).fill('The quick brown fox');
  await page.getByRole('button', { name: 'Lock it' }).click();
  await page.getByRole('button', { name: 'Unlock' }).click();
  await expect(page.getByText('The quick brown fox')).toBeVisible();
  await expect(results(page)).toHaveValue(/unlock WORKED.*the server answers/);

  // A tab that was open before finds the trial, and doesn't start another in its place.
  await otherTab.getByRole('button', { name: 'Set up this device' }).click();
  await expect(otherTab.getByRole('button', { name: 'Unlock' })).toBeVisible();
  await otherTab.close();

  // With the worker: the person's own press must still reach the server as one (the worker's navigation preload).
  await page.getByRole('link', { name: 'Open this page again' }).click();
  await expect(page.getByText(/^Opening the page with the app’s worker counted as activity/)).toBeVisible();
  await expect(page.getByText('The quick brown fox')).toBeHidden();

  await context.setOffline(true);
  await page.goto(trial);
  await expect(page.getByText('this device (not reached)', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Unlock' }).click();
  await expect(page.getByText('The quick brown fox')).toBeVisible();
  await expect(results(page)).toHaveValue(
    /unlock WORKED.*the signing key was kept and works.*the server can’t be reached/,
  );

  // What the page keeps is the build's own files, and no answer of the API.
  const kept = await page.evaluate(async () => {
    const paths: string[] = [];
    for (const name of await caches.keys())
      for (const request of await (await caches.open(name)).keys()) paths.push(new URL(request.url).pathname);
    return paths;
  });
  expect(kept).toContain('/app/index.html');
  expect(kept.filter((path) => path !== '/app/index.html' && !path.startsWith('/app/assets/'))).toEqual([]);

  // Back online: everything goes, and nothing answers for the server any more.
  await context.setOffline(false);
  await page.goto(trial);
  await page.getByRole('button', { name: 'Remove the trial from this device' }).click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Remove it' }).click();
  await expect(page.getByText(/^The trial is off this device\./)).toBeVisible();
  expect(await leftOnDevice(page)).toEqual(nothing);

  // Set up again on the same page: the browser gives the removed worker back without installing it, so its files must come again.
  await page.getByRole('button', { name: 'Set up this device' }).click();
  await expect(page.getByRole('heading', { name: '1. Make a passkey' })).toBeVisible();
  await context.setOffline(true);
  await page.goto(trial);
  await expect(page.getByText('this device (not reached)', { exact: true })).toBeVisible();
  noErrors();
});

test('a set-up that the browser’s store refuses says why, and leaves nothing on the device', async ({
  page,
  context,
}) => {
  await signInAsAdmin(page);
  await carrySession(context);
  await page.addInitScript(() => {
    IDBObjectStore.prototype.put = () => {
      throw new DOMException('A key can’t be kept.', 'DataCloneError');
    };
  });
  await page.goto(trial);
  await page.getByRole('button', { name: 'Set up this device' }).click();
  await expect(page.getByRole('alert')).toContainText('DataCloneError: A key can’t be kept.');
  await expect(results(page)).toHaveValue(/could not be set up\. DataCloneError/);
  expect(await leftOnDevice(page)).toEqual(nothing);
});

test('nobody but an administrator sets it up, and the rest of the app has no worker', async ({ page, context }) => {
  await signInAsVisitor(page);
  expect(await page.evaluate(async () => (await navigator.serviceWorker.getRegistrations()).length)).toBe(0);
  await expect(page.locator('link[rel="manifest"]')).toHaveCount(0);
  await carrySession(context);
  await page.goto(trial);
  await expect(page.getByText(/Only an administrator can set up the trial/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Set up this device' })).toBeHidden();
});
