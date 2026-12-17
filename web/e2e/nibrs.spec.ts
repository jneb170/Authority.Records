import { expect, test } from './test';
import { signInAsVisitor, watchForErrors } from './helpers';

// The demo's NIBRS report states (Modules.Records.UI/Demo/DemoNibrsReports.cs): two seeded incidents changed since the
// state accepted their reports, and one, reclassified as a Group B offense, whose report needs deleting. Read only, and
// without counting rows, since other tests may change the seeded incidents; the re-check only corrects stored statuses.

test("the NIBRS work queue sorts reports to resubmit from those to delete and opens an incident's at its NIBRS section", async ({
  page,
}) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'NIBRS work queue', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'NIBRS work queue' })).toBeVisible();
  await expect(page.getByRole('tab', { name: 'All', selected: true })).toBeVisible();
  const all = page.getByRole('grid', { name: 'NIBRS work queue: All' });
  await expect(all.getByText('Deletion needed').first()).toBeVisible();
  await expect(all.getByText('Changed since acceptance').first()).toBeVisible();

  // The re-check (roadmap 1.10N): it says what it found and reads the queue again. The counts are not asserted, since
  // other visitors share the demo agency; running it again changes nothing.
  await page.getByRole('button', { name: 'Check accepted reports again' }).click();
  await expect(page.getByText(/^[\d,]+ accepted reports? checked, [\d,]+ changed\./)).toBeVisible();
  await expect(all.getByText('Deletion needed').first()).toBeVisible();

  // Each tab is the server's filter, and lives in the URL.
  await page.getByRole('tab', { name: 'To delete' }).click();
  await expect(page).toHaveURL(/queue=delete/);
  const deletions = page.getByRole('grid', { name: 'NIBRS work queue: To delete' });
  await expect(deletions.getByText('Deletion needed').first()).toBeVisible();
  await expect(deletions.getByText('Changed since acceptance')).toHaveCount(0);

  await page.getByRole('tab', { name: 'To resubmit' }).click();
  await expect(page).toHaveURL(/queue=resubmit/);
  const resubmit = page.getByRole('grid', { name: 'NIBRS work queue: To resubmit' });
  // The tab's own rows first: while they load the grid holds none, and a count of 0 would prove nothing.
  const link = resubmit.getByRole('row', { name: /^Incident #\d+/ }).first();
  await expect(link).not.toContainText('classic view');
  await expect(link).toHaveAttribute('data-href', /^\/app\/incidents\/[0-9a-f-]{36}#sec-nibrs$/);
  await expect(resubmit.getByText('Changed since acceptance').first()).toBeVisible();
  await expect(resubmit.getByText('Deletion needed')).toHaveCount(0);

  // The incident's NIBRS section shows the report's status and records the state's acceptance (classic B4).
  await link.click();
  await expect(page).toHaveURL(/\/app\/incidents\/[0-9a-f-]{36}#sec-nibrs$/);
  const status = page.getByRole('region', { name: 'Report status' });
  await expect(status).toContainText('Changed since acceptance');
  await expect(status.getByRole('button', { name: 'Record acceptance' })).toBeVisible();
  noErrors();
});
