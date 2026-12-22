// The interface engine's screens (roadmap 1G.0 PR 6), as the agency's administrator: from Interfaces to the catalog, a
// practice connection set up, tested, turned on, paused, turned on again and retired, each step asked first where it
// matters; a dispatch connection that cannot be tested until its set-up is done, with its agreement recorded; and (PR 7) one
// whose fields and codes are matched from a sample, tested and put live. A demo
// visitor holds interface.read alone (PR 10): they look and change nothing. Each test makes its own connection and
// retires it, so a run leaves on only the ones the demo is seeded with.
import { expect, test } from './test';
import { answer, matchDispatchFile, retire, setUp } from './interfaceHelpers';
import { signInAsAdmin, signInAsVisitor, watchForErrors } from './helpers';

test('sets up a practice connection, tests it, turns it on, pauses it and retires it', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Practice ${Date.now()}`;
  await setUp(page, 'Loopback (test bench)', name);

  const testMode = page.getByText('Nothing here reaches live records.');
  await expect(testMode).toBeVisible();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await expect(testMode).toBeVisible();

  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();
  await expect(testMode).toHaveCount(0);

  await answer(page, 'Pause', `Pause ${name}?`);
  await expect(page.getByText(`${name} is paused.`)).toBeVisible();
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  // The list says it is live, and its history has each step.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Interfaces' }).click();
  const row = page.getByRole('row').filter({ hasText: name });
  await expect(row).toContainText('Live');
  await row.click();
  await expect(page.getByRole('heading', { level: 1, name })).toBeVisible();
  await expect(page.getByRole('region', { name: 'History' })).toContainText('Paused');

  await retire(page, name);
  await expect(page.getByRole('button', { name: 'Turn on' })).toHaveCount(0);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('heading', { level: 1, name: 'Interfaces' })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: name })).toHaveCount(0);
  await page.getByRole('link', { name: 'Show retired connections' }).click();
  await expect(page.getByRole('row').filter({ hasText: name })).toContainText('Retired');
  noErrors();
});

test('says what a dispatch connection still needs, and records its agreement', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Dispatch ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  const steps = page.getByRole('region', { name: 'Set-up' });
  await expect(steps).toContainText('not matched yet');
  await expect(page.getByRole('button', { name: 'Start testing' })).toHaveCount(0);

  await page.getByRole('button', { name: 'Record an agreement' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Other party', { exact: true }).fill('Example County dispatch');
  await dialog.getByRole('button', { name: /What the other party is in law/ }).click();
  await page.getByRole('option', { name: 'Another criminal justice agency' }).click();
  await dialog.getByLabel('Who confirmed that').fill('City attorney');
  await dialog.getByLabel('Date signed').fill('2026-01-05');
  await dialog.getByRole('button', { name: 'Save agreement' }).click();
  await expect(page.getByText('The agreement is recorded.')).toBeVisible();
  await expect(page.getByRole('region', { name: 'Agreement' })).toContainText('Example County dispatch');
  await expect(page.getByText(/In, from Example County dispatch into Authority Records/)).toBeVisible();

  await retire(page, name);
  noErrors();
});

test('matches a dispatch file’s fields and codes with a sample, and puts the matching live', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Matching ${Date.now()}`;
  await setUp(page, 'Dispatch file import', name);

  await matchDispatchFile(page, name);

  // The connection's own steps follow: matched, answered, ready to test.
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await expect(page.getByRole('region', { name: 'Set-up' })).toContainText('version 1, live since');
  await page.getByRole('button', { name: 'Start testing' }).click();
  await expect(page.getByText(`${name} is in test.`, { exact: false })).toBeVisible();
  await retire(page, name);
  noErrors();
});

test('shows a demo visitor how the connections do, and lets them change nothing', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/admin/interfaces');
  await expect(page.getByRole('row').filter({ hasText: 'Northline CAD (simulated)' }).first()).toBeVisible();
  await expect(page.getByRole('link', { name: 'Add a connection' })).toHaveCount(0);
  await page.getByRole('row').filter({ hasText: 'Northline CAD upgrade' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Northline CAD upgrade' })).toBeVisible();
  for (const act of ['Turn on', 'Pause', 'Retire', 'Rename']) {
    await expect(page.getByRole('button', { name: act })).toHaveCount(0);
  }
  noErrors();
});
