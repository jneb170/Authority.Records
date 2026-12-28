// The message monitor (roadmap 1G.0 PR 9), as the agency's administrator, over a dispatch file connection of the test's own:
// two calls held by a code nobody has matched, found by their cause, opened, and processed again once the code is answered,
// and the day's counts. The connection is retired at the end, so a run leaves nothing on.
//
// The crawl (scripts/demo-browser/a11y.js) checks these screens over the calls the demo is seeded with (PR 10); the states only
// this test reaches are checked against the layout rules here, on a touch screen of each size.
import { expect, test } from './test';
import { signInAsAdmin, watchForErrors } from './helpers';
import { answer, keepsLayoutRules, matchDispatchFile, retire, setUp, upload } from './interfaceHelpers';

test.use({ hasTouch: true });

test('finds held calls by their cause, matches the code and processes them again', async ({ page }) => {
  test.setTimeout(240_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const stamp = String(Date.now()).slice(-8);
  const name = `Held file ${stamp}`;
  await setUp(page, 'Dispatch file import', name);
  await matchDispatchFile(page, name);
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await answer(page, 'Turn on', `Turn on ${name}?`);
  await expect(page.getByText(`${name} is on.`)).toBeVisible();

  await page.getByRole('link', { name: 'Import a file' }).click();
  await expect(page.getByRole('button', { name: 'Import the file' })).toBeVisible();
  const choice = page.getByRole('button', { name: /^Choose which system it is from|Connection/ });
  if (await choice.isVisible()) {
    await choice.click();
    await page.getByRole('option', { name }).click();
  }
  await upload(page, 'Import the file', [
    `H${stamp}-1,12/20/2026 08:05,LOUD MUSIC,4,101 Main St,Plano,NR`,
    `H${stamp}-2,12/20/2026 09:10,LOUD MUSIC,4,202 Oak Dr,Plano,NR`,
    `H${stamp}-3,12/20/2026 10:15,THEFT,3,303 Elm St,Plano,NR`,
  ]);

  // One card for the one cause, not one per call.
  await page.getByRole('link', { name: 'See what needs attention' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Messages' })).toBeVisible();
  const cause = page.getByRole('heading', { level: 3, name: '2 messages held: a code nobody has matched' });
  await expect(cause).toBeVisible();
  await keepsLayoutRules(page, 'a cause and its messages');

  // The message in full. This administrator may not see what it carried, and is told why.
  const row = page.getByRole('link', { name: /no\. 1$/ });
  await row.click();
  const drawer = page.getByRole('dialog', { name: 'Call for service message' });
  await expect(drawer.getByRole('heading', { name: 'What happened' })).toBeVisible();
  await expect(drawer.getByRole('button', { name: 'Show what it carried' })).toHaveCount(0);
  await keepsLayoutRules(page, 'a message');
  await page.keyboard.press('Escape');
  await expect(drawer).toHaveCount(0);
  await expect(row).toBeFocused();

  // The code is answered, and both go through.
  await page.getByRole('link', { name: 'Match codes' }).click();
  await page.getByRole('button', { name: /Answer for “LOUD MUSIC”/ }).click();
  await page.getByRole('option', { name: 'Everyone who reads calls' }).click();
  await page.getByRole('button', { name: 'Save answers' }).click();
  await expect(page.getByText('1 answer is saved.')).toBeVisible();
  await page.goBack();
  await page.getByRole('button', { name: 'Process 2 again' }).click();
  await page
    .getByRole('alertdialog', { name: 'Process 2 messages again?' })
    .getByRole('button', { name: 'Process again' })
    .click();
  await expect(page.getByText('2 messages are being processed again.')).toBeVisible();
  await expect(page.getByText('They have been worked through.')).toBeVisible({ timeout: 40_000 });
  await expect(cause).toHaveCount(0);

  // The day they came: three calls used, none held. The gaps in their numbers are looked for only when asked.
  await page.goto('/app/admin/interfaces');
  await page.getByRole('row').filter({ hasText: name }).click();
  await page.getByRole('link', { name: 'Messages by day' }).click();
  await expect(page.getByText('3 messages received')).toBeVisible();
  await keepsLayoutRules(page, 'messages by day');
  await page.getByRole('button', { name: 'Check the call numbers' }).click();
  await expect(page.getByText('No number is missing', { exact: false })).toBeVisible();

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await retire(page, name);
  noErrors();
});
