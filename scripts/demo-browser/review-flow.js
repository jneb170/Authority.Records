// Drives supervisor review of incident reports (roadmap 1.1) through the Blazor pages of a fresh local demo, as a
// demo visitor (a Supervisor in an agency that allows self-approval). Exits 1 on the first step that doesn't do what
// it should, or on any page error. It changes the demo data, so run it on a fresh instance, before the React e2e
// (web/e2e/incident-review.spec.ts leaves #10007 Returned, and this script expects it Not submitted after withdrawing):
//
//   scripts/run-local-demo.sh --fresh
//   node scripts/demo-browser/review-flow.js
//
// Steps: the dashboard lists the two seeded submissions under "Awaiting my review"; the first is returned with
// comments, which its page then shows; the second is approved, which opens it; draft #10007 is changed and saved,
// the action bar offers "Submit for review" instead of Open, the submission freezes it, and withdrawing it brings
// back "Approve my report" and "Submit for review". Screenshots go to $DEMO_WORK_DIR/shots.
const { start } = require('./lib');

const text = async (locator) => (await locator.innerText().catch(() => '')).replace(/\s+/g, ' ').trim();

function expect(condition, message) {
  if (!condition) throw new Error(message);
  console.log(`ok  ${message}`);
}

(async () => {
  const t = await start();
  const panel = t.page.locator('.incident-review');
  try {
    await t.go('/');
    await t.page.waitForSelector('.review-queues', { timeout: 15000 });
    const awaiting = await t.page.locator('.review-queues table').first().locator('tbody a')
      .evaluateAll((links) => links.map((a) => a.getAttribute('href')));
    expect(awaiting.length >= 2, `the dashboard lists the seeded submissions awaiting review (${awaiting.length})`);
    await t.shot('review-dashboard');

    await t.go('/' + awaiting[0]);
    await panel.waitFor();
    expect((await text(panel)).includes('Waiting for review'), 'a submitted report shows as waiting for review');
    await t.page.click('.incident-review button:has-text("Return to author")');
    await t.page.fill('#void-reason', 'Add where the damage was reported from.');
    await t.page.locator('.modal button:has-text("Return")').last().click();
    await t.page.locator('.incident-review-returned').waitFor();
    expect((await text(panel)).includes('Add where the damage was reported from.'), 'a returned report shows the comments to fix');
    await t.shot('review-returned');

    await t.go('/' + awaiting[1]);
    await panel.waitFor();
    await t.page.click('.incident-review button:has-text("Approve")');
    await t.page.locator('.modal button').filter({ hasNotText: /cancel/i }).last().click();
    await t.page.locator('.incident-review-status:has-text("Approved")').waitFor();
    expect(true, 'approving a submitted draft opens it and shows it approved');

    await t.go('/incidents/10007');
    await t.page.click('button:has-text("Modify")');
    await t.page.getByLabel(/description/i).first().fill('Motor vehicle theft at Public Storage, 2200 K Ave: checked by the review flow.');
    await t.page.locator('button:has-text("Save")').first().click();
    await t.page.waitForTimeout(2000);
    const bar = await text(t.page.locator('text=REPORT STATUS').locator('..'));
    expect(bar.includes('Submit for review') && !bar.includes('Open report'), 'a draft that needs approval offers Submit, not Open');
    await t.page.click('button:has-text("Submit for review")');
    await t.page.locator('.incident-review-pending').waitFor();
    expect(await t.page.locator('button:has-text("Modify")').count() === 0, 'a submitted report can no longer be modified');
    await t.shot('review-submitted');
    await t.page.click('button:has-text("Withdraw submission")');
    await t.page.locator('.incident-review-status:has-text("Not submitted")').waitFor();
    const after = await text(panel);
    expect(after.includes('Approve my report') && after.includes('Submit for review'), 'withdrawing brings back Submit');

    expect(t.events.length === 0, `no page errors (${JSON.stringify(t.events)})`);
    console.log('Review flow passed.');
  } catch (e) {
    console.error(`FAIL ${e.message.split('\n')[0]}`);
    await t.shot('review-failure').catch(() => {});
    process.exitCode = 1;
  } finally {
    await t.browser.close();
  }
})();
