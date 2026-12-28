// Files on an incident (roadmap 1.8, PR 6): uploaded with its label in Modify, previewed, downloaded with the bytes
// that were sent, removed with a reason and restored, on the React incident screen as a demo visitor.
import { createHash } from 'node:crypto';
import { readFile } from 'node:fs/promises';
import { crc32 } from 'node:zlib';
import type { Page } from '@playwright/test';
import { expect, test } from './test';
import {
  agencySetting,
  openPart,
  restoreAgencySetting,
  setAgencySetting,
  signInAsAdmin,
  signInAsVisitor,
  watchForErrors,
  type AgencySetting,
} from './helpers';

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

/** A ZIP file of text files, stored without compression. */
function zip(files: Record<string, string>): Buffer {
  const local: Buffer[] = [];
  const central: Buffer[] = [];
  let offset = 0;
  for (const [name, text] of Object.entries(files)) {
    const nameBytes = Buffer.from(name);
    const data = Buffer.from(text);
    // From the version needed to the length of the extra field, which both of an entry's headers hold.
    const shared = Buffer.alloc(26);
    shared.writeUInt16LE(20, 0);
    shared.writeUInt16LE(0x21, 8);
    shared.writeUInt32LE(crc32(data), 10);
    shared.writeUInt32LE(data.length, 14);
    shared.writeUInt32LE(data.length, 18);
    shared.writeUInt16LE(nameBytes.length, 22);
    const end = Buffer.alloc(14);
    end.writeUInt32LE(offset, 10);
    local.push(Buffer.from('PK\x03\x04', 'latin1'), shared, nameBytes, data);
    central.push(Buffer.from('PK\x01\x02\x14\x00', 'latin1'), shared, end, nameBytes);
    offset += 30 + nameBytes.length + data.length;
  }
  const directory = Buffer.concat(central);
  const last = Buffer.alloc(22);
  last.write('PK\x05\x06', 'latin1');
  last.writeUInt16LE(Object.keys(files).length, 8);
  last.writeUInt16LE(Object.keys(files).length, 10);
  last.writeUInt32LE(directory.length, 12);
  last.writeUInt32LE(offset, 16);
  return Buffer.concat([...local, directory, last]);
}

const wordType = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';

/** The smallest Word document, with one field in it. */
const word = (field: string) =>
  zip({
    '[Content_Types].xml':
      '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">' +
      '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>' +
      `<Override PartName="/word/document.xml" ContentType="${wordType}.main+xml"/></Types>`,
    '_rels/.rels':
      '<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" ' +
      'Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>',
    'word/document.xml':
      '<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p>' +
      `<w:fldSimple w:instr="${field}"><w:r><w:t>1</w:t></w:r></w:fldSimple></w:p></w:body></w:document>`,
  });

test.describe('where the agency takes documents, text and recordings', () => {
  let admin: Page;
  let before: AgencySetting | undefined;

  test.beforeAll(async ({ browser }) => {
    admin = await (await browser.newContext()).newPage();
    await signInAsAdmin(admin);
    before = await agencySetting(admin, 'AttachmentFileKinds');
    await setAgencySetting(admin, 'AttachmentFileKinds', 'Image,Pdf,OfficeDocument,Text,Audio');
  });

  test.afterAll(async () => {
    if (before !== undefined) await restoreAgencySetting(admin, before);
    await admin.context().close();
  });

  test('a Word document is added and downloaded but never previewed, and one that would run something is refused', async ({
    page,
  }) => {
    const noErrors = watchForErrors(page, [400]);
    await signInAsVisitor(page);
    await page.goto('/app/incidents/new');
    await page.getByRole('textbox', { name: 'Description' }).fill(`Documents ${Date.now()}`);
    await page.getByRole('button', { name: /Create report/ }).click();
    await expect(page.getByText('You are editing')).toBeVisible();
    const section = await openPart(page, 'Attachments');

    const document = word('PAGE');
    const files = [
      { name: 'Statement.docx', mimeType: wordType, buffer: document, kind: 'Word document', extension: 'docx' },
      {
        name: 'Call list.csv',
        mimeType: 'text/csv',
        buffer: Buffer.from('Plate,Seen\nABC123,Tuesday\n'),
        kind: 'Text file',
        extension: 'txt',
      },
    ];
    for (const [index, { kind, extension, ...file }] of files.entries()) {
      await section.getByRole('button', { name: 'Add a file' }).click();
      const dialog = page.getByRole('dialog', { name: 'Add a file to this report' });
      await dialog.locator('input[type="file"]').setInputFiles(file);
      await dialog.getByRole('button', { name: /Type/ }).click();
      await page.getByRole('option', { name: 'Signed statement' }).click();
      await dialog.getByRole('button', { name: /Add file/ }).click();
      await expect(dialog).toHaveCount(0);

      const entry = section.getByRole('article', { name: new RegExp(`INC-A${index + 1} `) });
      await expect(entry).toContainText(kind);
      await expect(entry.getByRole('button', { name: /Preview/ })).toHaveCount(0);
      const download = page.waitForEvent('download');
      await entry.getByRole('button', { name: /Download/ }).click();
      const saved = await download;
      expect(saved.suggestedFilename()).toMatch(new RegExp(`^INC-A${index + 1}-\\d+\\.${extension}$`));
      expect((await readFile(await saved.path())).equals(file.buffer)).toBe(true);
    }

    // A field that runs a command when the document is opened.
    await section.getByRole('button', { name: 'Add a file' }).click();
    const dialog = page.getByRole('dialog', { name: 'Add a file to this report' });
    await dialog
      .locator('input[type="file"]')
      .setInputFiles({ name: 'Invoice.docx', mimeType: wordType, buffer: word('DDEAUTO cmd &quot;/c calc&quot;') });
    await dialog.getByRole('button', { name: /Type/ }).click();
    await page.getByRole('option', { name: 'Signed statement' }).click();
    await dialog.getByRole('button', { name: /Add file/ }).click();
    await expect(
      dialog.getByText(/holds macros, embedded files .* Save it as a PDF and upload that\./).first(),
    ).toBeVisible();
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    await expect(section.getByRole('article')).toHaveCount(files.length);

    await page.getByRole('button', { name: /^Release/ }).click();
    await expect(page.getByText('You are editing')).toHaveCount(0);
    noErrors();
  });
});
