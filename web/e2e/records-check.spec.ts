// Records' check after a supervisor's approval (Documents/specs/records-review.md), from end to end: a clerk finds the
// approved report, sends it back with what to correct, its officer finds that on Home and answers, and the clerk checks
// it. The demo agency has the check off, so the test switches it on as the administrator and puts it back.
import { expect, test } from './test';
import {
  agencySetting,
  antiforgery,
  createReadyDraft,
  restoreAgencySetting,
  reviewStep,
  setAgencySetting,
  signInAsAdmin,
  signInAsVisitor,
  watchForErrors,
} from './helpers';

const setting = 'RecordsReviewFrom';

test('Records sends an approved report back, its officer answers, and Records checks it', async ({ page, browser }) => {
  test.setTimeout(120_000);
  const asSomebodyElse = async () => (await browser.newContext()).newPage();
  const [officer, supervisor, clerk] = await Promise.all([asSomebodyElse(), asSomebodyElse(), asSomebodyElse()]);
  await signInAsAdmin(page);
  const before = await agencySetting(page, setting);
  let id: string | undefined;
  try {
    await setAgencySetting(page, setting, 'On');

    // Through the API: an officer writes and submits the report, and their supervisor approves it.
    await signInAsVisitor(officer, 'Patrol officer');
    id = await createReadyDraft(officer);
    const submitted = await reviewStep(officer, id, 'submit', { approveNow: false });
    expect(submitted.status(), await submitted.text()).toBe(200);
    const { pendingReviewId } = (await submitted.json()) as { pendingReviewId: string };
    await signInAsVisitor(supervisor);
    const approved = await reviewStep(supervisor, id, 'approve', { reviewId: pendingReviewId, note: null });
    expect(approved.status(), await approved.text()).toBe(200);
    const incident = (await (await officer.request.get(`/api/v1/incidents/${id}`)).json()) as {
      details: { incidentNum: string };
    };
    const number = incident.details.incidentNum;

    // The clerk finds it from the menu, and sends it back with what to correct.
    const clerkErrors = watchForErrors(clerk);
    await signInAsVisitor(clerk, 'Records clerk');
    await clerk.getByRole('navigation', { name: 'Primary' }).getByRole('link', { name: 'Reports to check' }).click();
    await expect(clerk.getByRole('heading', { level: 1, name: 'Reports for Records to check' })).toBeVisible();
    const row = clerk.getByRole('row').filter({ hasText: number });
    await expect(row).toContainText('New');
    await row.click();
    const box = clerk.getByRole('region', { name: /^Records check/ });
    await expect(box.getByRole('heading').first()).toContainText('Not yet checked by Records');
    await box.getByRole('button', { name: 'Send back for a correction…' }).click();
    const sendBack = clerk.getByRole('alertdialog');
    const what = sendBack.getByRole('textbox', { name: /What to correct/ });
    await expect(what).toBeFocused();
    await sendBack.getByRole('button', { name: 'Send back' }).click();
    await expect(sendBack.getByText('Say what the officer should correct.')).toBeVisible();
    const note = `Say which side of the car was damaged (${Date.now()}).`;
    await what.fill(note);
    await sendBack.getByRole('button', { name: 'Send back' }).click();
    // The outcome takes the focus, and the report stays approved.
    await expect(clerk.locator(':focus')).toContainText('Sent back. The report stays approved');
    await expect(box.getByRole('heading').first()).toContainText('with the officer');
    await expect(
      clerk
        .getByRole('region', { name: /Supervisor review/ })
        .getByRole('heading')
        .first(),
    ).toContainText('Approved');
    await clerk.goto('/app/incidents/records-check?list=with-officer');
    await expect(clerk.getByRole('row').filter({ hasText: number })).toContainText(note);

    // Its officer finds the note on Home, opens the report from there and answers.
    const officerErrors = watchForErrors(officer);
    await officer.goto('/app/');
    // On the card of what came back to them: one alone is named on the card with the note, more open their list.
    const waiting = officer.getByRole('region', { name: 'Waiting for you' });
    const named = waiting.getByRole('link', { name: new RegExp(`^${number}: Say which side`) });
    const sentBack = officer
      .getByRole('grid', { name: 'Reports sent back by Records' })
      .getByRole('row')
      .filter({ hasText: number });
    await expect(async () => {
      const showAll = waiting.getByRole('button', { name: /^Show all \d+ ?: (Sent back by Records|Returned to you)/ });
      if ((await showAll.count()) > 0) await showAll.click({ timeout: 2000 });
      await expect(named.or(sentBack).first()).toBeVisible({ timeout: 2000 });
    }).toPass({ timeout: 20_000 });
    if ((await sentBack.count()) > 0) {
      await expect(sentBack).toContainText(note);
      await sentBack.click();
    } else await named.click();
    const officerBox = officer.getByRole('region', { name: /^Records check/ });
    await expect(officerBox.getByText(note).first()).toBeVisible();
    await expect(officerBox.getByRole('button', { name: 'Records checked' })).toHaveCount(0);
    await officerBox.getByRole('button', { name: 'Fixed…' }).click();
    await officer
      .getByRole('alertdialog')
      .getByRole('textbox', { name: /A few words for Records/ })
      .fill('The left side; the narrative says so now.');
    await officer.getByRole('alertdialog').getByRole('button', { name: 'Send answer' }).click();
    await expect(officerBox.getByRole('heading').first()).toContainText('Not yet checked by Records');
    officerErrors();

    // It is back on the clerk's list with the answer; checked, it leaves the list.
    await clerk.goto('/app/incidents/records-check');
    const again = clerk.getByRole('row').filter({ hasText: number });
    await expect(again).toContainText('Officer answered: Fixed');
    await again.click();
    await expect(box.getByText('The left side; the narrative says so now.').first()).toBeVisible();
    await box.getByRole('button', { name: 'Records checked' }).click();
    await expect(box.getByRole('heading').first()).toContainText(/Checked .+ by /);
    await clerk.goto('/app/incidents/records-check');
    await expect(clerk.getByRole('heading', { level: 1, name: 'Reports for Records to check' })).toBeVisible();
    await expect(clerk.getByRole('grid', { name: /Reports for Records to check/ })).toBeVisible();
    await expect(clerk.getByRole('row').filter({ hasText: number })).toHaveCount(0);
    clerkErrors();
  } finally {
    await restoreAgencySetting(page, before);
    // No approved report is left at the top of the list, where later specs look for one to change (incident-review.spec.ts).
    if (id) {
      const voided = await supervisor.request.post(`/api/v1/incidents/${id}/void`, {
        headers: await antiforgery(supervisor),
        data: { reason: 'Written by the Records check e2e; voided so later specs do not open it.' },
      });
      expect.soft(voided.ok(), `void: ${voided.status()} ${await voided.text()}`).toBe(true);
    }
    await Promise.all([officer, supervisor, clerk].map((p) => p.context().close()));
  }

  // Off means off: with the setting put back, a clerk's menu has no such entry.
  if (before.effectiveValue === 'Off') {
    const later = await asSomebodyElse();
    await signInAsVisitor(later, 'Records clerk');
    const menu = later.getByRole('navigation', { name: 'Primary' });
    await expect(menu.getByRole('link', { name: 'Incidents', exact: true })).toBeVisible();
    await expect(menu.getByRole('link', { name: 'Reports to check' })).toHaveCount(0);
    await later.context().close();
  }
});
