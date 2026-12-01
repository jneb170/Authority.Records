import { expect, test } from './test';
import { focusInView, signInAsVisitor, watchForErrors } from './helpers';

// The demo agency's six synthetic orders (Modules.Records.UI/Demo/DemoProtectionOrders.cs), one of each kind a reader
// meets: in effect and served, expiring soon, not served, terminated, past its stated expiry, and no period stated.

test('filter the orders by status, open one, and find it on the restrained person’s profile', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page
    .getByRole('navigation', { name: 'Primary' })
    .getByRole('link', { name: 'Protection orders', exact: true })
    .click();
  await expect(page.getByRole('heading', { level: 1, name: 'Protection orders' })).toBeVisible();
  const rows = page.locator('[role="row"][data-href]');
  await expect(rows.first()).toBeVisible();

  // The status filter is the server's, on the agency's today, and lives in the URL.
  // A React Aria select's button reads its value, then its label ("Any status Status").
  const filters = page.getByRole('search', { name: 'Filter protection orders' });
  await filters.getByRole('button', { name: /Status$/ }).click();
  await page.getByRole('option', { name: 'Terminated', exact: true }).click();
  await filters.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(page).toHaveURL(/status=Terminated/);
  await expect(rows.first()).toContainText('Terminated');

  // The order page puts what the agency's records say first.
  await rows.first().click();
  await expect(page.getByRole('heading', { level: 1, name: /^Protection order #\d+$/ })).toBeVisible();
  await expect(page.getByText(/No longer in effect/)).toBeVisible();
  const parties = page.getByRole('region', { name: 'Parties' });
  await expect(parties).toContainText('Restrained person');

  // The restrained person's name profile lists the order in its section.
  const heading = await page.getByRole('heading', { level: 1 }).textContent();
  const number = /#(\d+)/.exec(heading ?? '')?.[1];
  await parties.getByRole('link').first().click();
  const section = page.getByRole('region', { name: 'Protection orders' });
  await expect(section).toBeVisible();
  await expect(section.getByRole('link', { name: `Order #${number}` })).toBeVisible();

  await page.goBack();
  await expect(page.getByRole('heading', { level: 1, name: `Protection order #${number}` })).toBeVisible();
  noErrors();
});

test('enter an order from the court’s document, then correct it under the lock', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/protection-orders');
  await page.getByRole('link', { name: /New protection order/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New protection order' })).toBeVisible();

  // A React Aria select's button reads its value, then its label.
  await page.getByRole('button', { name: /Type \(required\)$/ }).click();
  await page.getByRole('option').nth(1).click();
  await page.getByRole('textbox', { name: /^Issuing court/ }).fill('County Court at Law No. 2');
  const caseNumber = `E2E-${Date.now()}`;
  await page.getByRole('textbox', { name: 'Court case #' }).fill(caseNumber);
  const today = new Date();
  const iso = (d: Date) => d.toISOString().slice(0, 10);
  await page.getByLabel(/^Issued/).fill(iso(new Date(today.getTime() - 2 * 86_400_000)));
  await page.getByLabel(/^Expires on/).fill(iso(new Date(today.getTime() + 90 * 86_400_000)));

  // The parties are people in the name index.
  // A React Aria combobox opens its list on typing, not on a filled value.
  await focusInView(page.getByRole('combobox', { name: 'Find the restrained person in the name index' }));
  await page.keyboard.type('Doyle');
  await page.getByRole('option', { name: /Doyle/ }).first().click();
  await focusInView(page.getByRole('combobox', { name: 'Add a protected person from the name index' }));
  await page.keyboard.type('Patel');
  await page.getByRole('option', { name: /Patel/ }).first().click();

  // Free text every reader sees says where a protected person's address goes.
  await page.getByRole('button', { name: 'Add a condition' }).click();
  await expect(page.getByText(/Never put a protected person's address/).first()).toBeVisible();
  // The list is long: a click at a person's pace opens it and chooses nothing (it once spilled over the field, and the
  // mouse release chose whatever condition lay under the pointer). Then one is chosen by name.
  const options = (await (await page.request.get('/api/v1/protection-orders/options')).json()) as {
    conditions: { label: string }[];
  };
  const condition = options.conditions[0]?.label;
  if (!condition) throw new Error('The options list no conditions.');
  const trigger = page.getByRole('button', { name: /^Choose a condition Condition$/ });
  await trigger.scrollIntoViewIfNeeded();
  const box = await trigger.boundingBox();
  if (!box) throw new Error('The condition field is not on screen.');
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.waitForTimeout(120);
  await page.mouse.up();
  await expect(page.getByRole('listbox')).toBeVisible();
  await expect(trigger).toBeVisible();
  await page.getByRole('option', { name: new RegExp(`^${escapeRegExp(condition)}`) }).click();
  await expect(
    page.getByRole('button', { name: new RegExp(`^${escapeRegExp(condition)}.* Condition$`) }),
  ).toBeVisible();

  await page.getByRole('button', { name: /Enter the order/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: /^Protection order #\d+$/ })).toBeVisible();
  await expect(page.getByText(caseNumber)).toBeVisible();

  // Correct it under the lock: Modify, change the judge, Save.
  await page.getByRole('button', { name: /^Modify/ }).click();
  await page.getByRole('textbox', { name: 'Judge or magistrate' }).fill('Hon. A. Reyes');
  await page.getByRole('button', { name: /^Save/ }).click();
  await expect(page.getByText('Correction saved.')).toBeVisible();
  await expect(page.getByText('Hon. A. Reyes')).toBeVisible();
  noErrors();
});

function escapeRegExp(text: string) {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

test('record service on an order, then withdraw it as entered in error', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  // An order in effect: one past its expiry cannot be served (the server refuses it).
  await page.goto('/app/protection-orders?status=InEffect');
  await page.locator('[role="row"][data-href]').first().click();
  await expect(page.getByRole('heading', { level: 1, name: /^Protection order #\d+$/ })).toBeVisible();

  const where = `Lobby ${Date.now()}`;
  await page.getByRole('button', { name: 'Record service' }).click();
  const dialog = page.getByRole('dialog', { name: 'Record service' });
  await dialog.getByRole('textbox', { name: 'At (24-hour, HH:MM)' }).fill('09:15');
  await dialog.getByRole('textbox', { name: /^Where/ }).fill(where);
  await dialog.getByRole('button', { name: 'Record service' }).click();
  // Exactly: "No service recorded." contains the words too.
  await expect(page.getByText('Service recorded.', { exact: true })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Service' }).getByText(where)).toBeVisible();

  await page.getByRole('button', { name: 'Withdraw an entry' }).click();
  const withdraw = page.getByRole('dialog', { name: 'Withdraw an entry' });
  await withdraw.getByRole('button', { name: /^Choose the entry/ }).click();
  await page
    .getByRole('option', { name: /^Service, / })
    .last()
    .click();
  await withdraw.getByRole('textbox', { name: /^Why it is withdrawn/ }).fill('Entered on the wrong order');
  await withdraw.getByRole('button', { name: 'Withdraw an entry' }).click();
  await expect(page.getByText('Entry withdrawn.', { exact: true })).toBeVisible();
  await expect(page.getByText(/Withdrawn by .*: Entered on the wrong order/).first()).toBeVisible();
  noErrors();
});
