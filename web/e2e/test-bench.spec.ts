// The test bench in full (roadmap 1G.0 PR 15b): a changed version of the matches tried on the messages that came, compared with the live
// one and put live, and the first version brought back; an earlier version of a rule brought back into its form; and what the demo's
// jail was sent checked against what is due, by who is told of court orders, and by nobody else. Reading what other systems sent takes an
// administrator's role and a records supervisor's together, so the first and the last have a user of their own who holds both.
// The first two have connections of their own, retired at the end, so a run leaves the seeded ones as they were.
import type { Browser, Page } from '@playwright/test';
import { expect, test } from './test';
import { createUserOnUsersScreen, signInAsAdmin, signInAsVisitor, signInWithPassword, watchForErrors } from './helpers';
import { answer, keepsLayoutRules, matchDispatchFile, retire, setUp, upload } from './interfaceHelpers';

test.use({ hasTouch: true });

/** Signs `page` in as a new user who sets interfaces up, may open what they bring in, and is told of court orders. */
async function signInAsBoth(browser: Browser, page: Page) {
  const admin = await browser.newPage();
  await signInAsAdmin(admin);
  const email = `bench.${Date.now()}@example.test`;
  const temporary = await createUserOnUsersScreen(admin, {
    firstName: 'Rosa',
    lastName: 'Whitfield',
    email,
    role: 'Agency administrator',
    alsoRole: 'Records supervisor',
  });
  await admin.close();
  await signInWithPassword(page, email, temporary, undefined, 'Harbor-Lantern-Quartz-8');
}

test('tries a changed version on the messages that came, puts it live, and brings the first one back', async ({
  page,
  browser,
}) => {
  test.setTimeout(240_000);
  const noErrors = watchForErrors(page);
  await signInAsBoth(browser, page);
  const stamp = String(Date.now()).slice(-8);
  const name = `Versions ${stamp}`;
  await setUp(page, 'Dispatch file import', name);
  await matchDispatchFile(page, name);
  const back = () => page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await back();
  await page.getByRole('button', { name: 'Start testing' }).click();
  await page.getByRole('link', { name: 'Test with a file' }).click();
  await upload(page, 'Test the file', [
    `V${stamp}-1,12/20/2026 08:05,THEFT,2,101 Main St,Plano,RPT`,
    `V${stamp}-2,12/20/2026 09:10,THEFT,3,202 Oak Dr,Plano,NR`,
  ]);
  await back();

  // A draft that no longer reads the city: what differs from the live version is said on its page.
  await page.getByRole('link', { name: 'Match fields' }).click();
  await page.getByRole('button', { name: 'Change the matches' }).click();
  await expect(page.getByText('Version 2 is a draft copied from version 1', { exact: false })).toBeVisible();
  await expect(page.getByText('Nothing: every field is matched as in version 1.')).toBeVisible();
  await page.getByRole('textbox', { name: /Their field for “City”/ }).fill('');
  await page.keyboard.press('Tab');
  const differs = page.getByRole('region', { name: 'What differs from version 1, live now' });
  await expect(differs.getByRole('row').filter({ hasText: 'City' })).toContainText('Not matched');
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await expect(page.getByText('Version 2 is saved as a draft.')).toBeVisible();
  await keepsLayoutRules(page, 'a draft and what differs');

  // On both messages that came, and by how it differs.
  await page.getByRole('link', { name: 'Try it on recent messages' }).first().click();
  await expect(page.getByRole('heading', { level: 1, name: 'Try it on recent messages' })).toBeVisible();
  await expect(page.getByText('2 of 2 recent messages come out another way than with version 1')).toBeVisible();
  await expect(page.getByText('Fields that come out another way: City (2).')).toBeVisible();
  await expect(page.getByRole('row', { name: 'City Plano Empty' }).first()).toBeVisible();
  await keepsLayoutRules(page, 'a version on recent messages');
  await answer(page, 'Put version 2 live', 'Put version 2 live?', 'Put it live');
  await expect(page.getByText('Version 2 is live.', { exact: false })).toBeVisible();

  // The first version again: what is not as it is now, then a draft that copies it, which goes live as any does.
  await page.getByRole('link', { name: 'Back to the fields' }).click();
  await page.getByRole('row', { name: /^Version 1\b/ }).click();
  await expect(page.getByRole('region', { name: 'What differs from version 2, live now' })).toContainText('City');
  await keepsLayoutRules(page, 'an earlier version');
  await page.getByRole('button', { name: 'Bring back version 1' }).click();
  await expect(page.getByText('Version 3 is a draft copied from version 1', { exact: false })).toBeVisible();
  await answer(page, 'Put version 3 live', 'Put version 3 live?', 'Put it live');
  await expect(page.getByText('Version 3 is live.', { exact: false })).toBeVisible();
  await expect(page.getByRole('textbox', { name: /Their field for “City”/ })).toHaveCount(0);

  await back();
  await retire(page, name);
  noErrors();
});

test('brings an earlier version of a rule back into its form, and it is live again once it is put live', async ({
  page,
}) => {
  test.setTimeout(120_000);
  const noErrors = watchForErrors(page);
  await signInAsAdmin(page);
  const name = `Rule versions ${Date.now()}`;
  await setUp(page, 'County Jail (simulated)', name);
  await page.getByRole('region', { name: 'Set-up' }).getByRole('link', { name: 'Choose what is sent' }).click();
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await answer(page, 'Put version 1 live', 'Put version 1 live?', 'Put it live');
  await expect(page.getByText('Version 1 is live.', { exact: false })).toBeVisible();

  await page.getByRole('button', { name: 'Change the rule' }).click();
  await page.getByText('The report of such an arrest is approved', { exact: true }).click();
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await answer(page, 'Put version 2 live', 'Put version 2 live?', 'Put it live');
  await expect(page.getByText('Version 2 is live.', { exact: false })).toBeVisible();

  const versions = page.getByRole('grid', { name: /Versions of the rule/ });
  await keepsLayoutRules(page, 'the versions of a rule');
  await versions.getByRole('button', { name: 'Bring back version 1' }).click();
  await expect(page.getByText('This is what version 1 said.', { exact: false })).toBeVisible();
  await page.getByRole('button', { name: 'Save the draft' }).click();
  await answer(page, 'Put version 3 live', 'Put version 3 live?', 'Put it live');
  await expect(page.getByText('Version 3 is live.', { exact: false })).toBeVisible();

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name }).click();
  await retire(page, name);
  noErrors();
});

test('checks what the jail was sent against what is due, and offers it to nobody who is not told of court orders', async ({
  page,
  browser,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsBoth(browser, page);

  await page.goto('/app/admin/interfaces/messages');
  await page
    .getByRole('link', { name: /Check what was sent/ })
    .first()
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'Check what was sent' })).toBeVisible();
  // Of the demo's arrests one is there as it would go now, and one is held back for want of a date of birth.
  await expect(page.getByText('Compared with version 1 of the rule', { exact: false })).toBeVisible();
  await expect(page.getByText('held back, and not there', { exact: false })).toBeVisible();
  await keepsLayoutRules(page, 'what was sent against what is due');
  noErrors();

  const visitor = await browser.newPage();
  await signInAsVisitor(visitor);
  await visitor.goto('/app/admin/interfaces/messages?view=All');
  await expect(visitor.getByRole('heading', { level: 1, name: 'Messages' })).toBeVisible();
  await expect(visitor.getByText('is neither listed nor counted here', { exact: false })).toBeVisible();
  await expect(visitor.getByRole('link', { name: /Check what was sent/ })).toHaveCount(0);
  await visitor.close();
});
