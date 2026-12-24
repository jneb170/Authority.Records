// Files on an incident (roadmap 1.8, PR 6): uploaded with its label in Modify, previewed, downloaded with the bytes
// that were sent, removed with a reason and restored, on the React incident screen as a demo visitor.
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { expect, test } from './test';
import { signInAsVisitor, watchForErrors, openPart } from './helpers';

// A 1x1 PNG: the server reads the kind from these bytes, never from the name or the declared type.
const png = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
);

test('a file is added, previewed, downloaded whole, removed with a reason and restored', async ({ page }) => {
  const noErrors = watchForErrors(page);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Attachments ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  const section = await openPart(page, 'Attachments');
  await expect(section.getByText('No files attached to this report.')).toBeVisible();

  await section.getByRole('button', { name: 'Add a file' }).click();
  const dialog = page.getByRole('dialog', { name: 'Add a file to this report' });
  await expect(dialog.getByText(/It is not an evidence item/)).toBeVisible();
  const chooser = page.waitForEvent('filechooser');
  await dialog.getByRole('button', { name: /Choose a file/ }).click();
  await (await chooser).setFiles({ name: 'front-door.png', mimeType: 'image/png', buffer: png });
  await expect(dialog.getByText('front-door.png, 70 bytes')).toBeVisible();
  await expect(dialog.getByRole('textbox', { name: /Title/ })).toHaveValue('front-door');
  await dialog.getByRole('textbox', { name: /Title/ }).fill('Front door');
  await dialog.getByRole('button', { name: /Type/ }).click();
  await page.getByRole('option', { name: 'Scene photograph' }).click();
  await dialog.getByRole('button', { name: /Add file/ }).click();
  await expect(dialog).toHaveCount(0);

  await expect(section.getByText(/File INC-A1, “Front door”, added\./)).toBeVisible();
  const entry = section.getByRole('article', { name: /INC-A1 Front door/ });
  await expect(entry).toContainText('Scene photograph');
  await expect(entry).toContainText('PNG image, 70 bytes');
  await expect(entry).toContainText('Not scanned');

  // The preview reads the image through the API and shows it from memory.
  await entry.getByRole('button', { name: /Preview/ }).click();
  const preview = page.getByRole('dialog', { name: /Preview of INC-A1/ });
  const image = preview.getByRole('img', { name: 'Front door' });
  await expect(image).toBeVisible();
  expect(await image.evaluate((img: HTMLImageElement) => img.naturalWidth)).toBe(1);
  await preview.getByRole('button', { name: 'Close' }).click();
  await expect(preview).toHaveCount(0);

  // The download is named by the server from the reference and the record number, and holds the bytes sent.
  const download = page.waitForEvent('download');
  await entry.getByRole('button', { name: /Download/ }).click();
  const saved = await download;
  expect(saved.suggestedFilename()).toMatch(/^INC-A1-\d+\.png$/);
  const bytes = await readFile(await saved.path());
  expect(createHash('sha256').update(bytes).digest('hex')).toBe(createHash('sha256').update(png).digest('hex'));

  // Removed with a reason, then shown again on request and restored.
  await entry.getByRole('button', { name: /Remove/ }).click();
  const remove = page.getByRole('dialog', { name: 'Remove INC-A1?' });
  await remove.getByRole('textbox', { name: /Reason/ }).fill('Attached to the wrong report');
  await remove.getByRole('button', { name: /Remove file/ }).click();
  await expect(section.getByText('File INC-A1 removed.')).toBeVisible();
  await expect(section.getByText('No files attached to this report.')).toBeVisible();

  await section.getByText('Show removed files').click();
  const removed = section.getByRole('article', { name: /INC-A1 Front door/ });
  await expect(removed).toContainText('Attached to the wrong report');
  await removed.getByRole('button', { name: /Restore/ }).click();
  await expect(section.getByText('File INC-A1 restored.')).toBeVisible();
  await section.getByText('Show removed files').click();
  const restored = section.getByRole('article', { name: /INC-A1 Front door/ });
  await expect(restored).toBeVisible();
  await expect(restored).not.toContainText('Removed');

  // Outside Modify the file is listed and can be opened, but not changed.
  await page.getByRole('button', { name: /^Release/ }).click();
  await expect(page.getByText('You are editing')).toHaveCount(0);
  await expect(section.getByRole('button', { name: 'Add a file' })).toHaveCount(0);
  await expect(section.getByRole('button', { name: /Remove/ })).toHaveCount(0);
  await expect(section.getByRole('button', { name: /Download/ })).toBeVisible();
  noErrors();
});

test('a file the agency does not take is refused before it is sent, and one whose bytes lie by the server', async ({
  page,
}) => {
  const noErrors = watchForErrors(page, [415]);
  await signInAsVisitor(page);
  await page.goto('/app/incidents/new');
  await page.getByRole('textbox', { name: 'Description' }).fill(`Attachment refused ${Date.now()}`);
  await page.getByRole('button', { name: /Create report/ }).click();
  await expect(page.getByText('You are editing')).toBeVisible();

  // From the card of what is not on the report, which opens the part at its dialog.
  await page.getByRole('region', { name: 'Not on this report' }).getByRole('button', { name: 'Add a file' }).click();
  const section = page.getByRole('region', { name: 'Attachments' });
  const dialog = page.getByRole('dialog', { name: 'Add a file to this report' });
  const input = dialog.locator('input[type="file"]');

  // The browser's hint: a text file is no kind the agency takes.
  await input.setInputFiles({ name: 'notes.txt', mimeType: 'text/plain', buffer: Buffer.from('hello') });
  await expect(dialog.getByText('This agency takes images and PDFs as attachments.')).toBeVisible();

  // Named and typed as a JPEG, but its bytes are text: the server's refusal lands on the file field.
  await input.setInputFiles({ name: 'photo.jpg', mimeType: 'image/jpeg', buffer: Buffer.from('not really a photo') });
  // The demo agency requires a type (AttachmentTypeRequired, on by default): asked for before anything is sent.
  await dialog.getByRole('button', { name: /Add file/ }).click();
  await expect(dialog.getByText('Choose a type for the attachment.')).toBeVisible();
  await dialog.getByRole('button', { name: /Type/ }).click();
  await page.getByRole('option', { name: 'Signed statement' }).click();
  await dialog.getByRole('button', { name: /Add file/ }).click();
  await expect(dialog.getByRole('alert').filter({ hasText: /./ }).first()).toBeVisible();
  await expect(dialog.getByRole('group', { name: /File/ })).toHaveAttribute('data-invalid', 'true');
  await expect(dialog.getByRole('textbox', { name: /Title/ })).toHaveValue('photo');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(section.getByText('No files attached to this report.')).toBeVisible();
  noErrors();
});
