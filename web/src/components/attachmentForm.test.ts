// The browser's hints on a file and its label (roadmap 1.8, A6, D4, D7): what is checked before anything is sent, and
// how the server's errors land on their fields.
import { ApiProblem } from '../api/problems';
import { kindsOfType, pickerTypes } from '../api/attachments';
import {
  checkDetails,
  checkFile,
  emptyDetails,
  formatSize,
  placeServerErrors,
  takenAtIso,
  titleFromFileName,
} from './attachmentForm';
import { progressWords } from './AttachmentUploadDialog';

const file = (name: string, type: string, size: number) => {
  const f = new File(['x'], name, { type });
  Object.defineProperty(f, 'size', { value: size });
  return f;
};
const zone = 'America/Chicago';
const modes = { ambiguousLocalTime: 'Ask', nonexistentLocalTime: 'Reject' } as const;
const rules = { ...modes, timeZoneId: zone, attachmentTypeRequired: false };
const MB = 1024 * 1024;

describe('the file hint', () => {
  it('refuses a file over the agency and host limit, with both sizes in words', () => {
    expect(checkFile(file('a.jpg', 'image/jpeg', 26 * MB), ['Image', 'Pdf'], 25)).toBe(
      'This file is 26 MB. This agency takes files of up to 25 MB.',
    );
    expect(checkFile(file('a.jpg', 'image/jpeg', 25 * MB), ['Image', 'Pdf'], 25)).toBeUndefined();
  });

  it('refuses an empty file, and a type of a kind the agency does not take', () => {
    expect(checkFile(file('a.jpg', 'image/jpeg', 0), ['Image'], 25)).toMatch(/empty/);
    expect(checkFile(file('a.pdf', 'application/pdf', 10), ['Image'], 25)).toBe(
      'This agency takes images as attachments.',
    );
    expect(checkFile(file('a.txt', 'text/plain', 10), ['Image', 'Pdf'], 25)).toBe(
      'This agency takes images and PDFs as attachments.',
    );
  });

  it('leaves a type the browser does not know, and a HEIC photo, to the server', () => {
    expect(checkFile(file('a.heic', '', 10), ['Image'], 25)).toBeUndefined();
    expect(checkFile(file('a.heic', 'image/heic', 10), ['Image'], 25)).toBeUndefined();
    expect(kindsOfType('IMAGE/JPEG')).toEqual(['Image']);
    expect(kindsOfType('video/mp4')).toEqual([]);
  });

  it('takes documents, text and recordings where the agency does, by whatever name the browser gives them', () => {
    const word = 'application/vnd.openxmlformats-officedocument.wordprocessingml.document';
    expect(checkFile(file('a.docx', word, 10), ['OfficeDocument'], 25)).toBeUndefined();
    expect(checkFile(file('a.txt', 'text/plain', 10), ['Text'], 25)).toBeUndefined();
    for (const type of ['audio/mpeg', 'audio/x-wav', 'audio/x-m4a'])
      expect(checkFile(file('a', type, 10), ['Audio'], 25)).toBeUndefined();
    expect(checkFile(file('a.mp4', 'video/mp4', 10), ['Image', 'Pdf', 'OfficeDocument', 'Text', 'Audio'], 25)).toBe(
      'This agency takes images, PDFs, Word and Excel documents, plain text files and sound recordings as attachments.',
    );
    expect(checkFile(file('a.docx', word, 10), ['Image', 'Pdf'], 25)).toBe(
      'This agency takes images and PDFs as attachments.',
    );
  });

  it('sends an older Office file, one with macros and a CSV to the server, which says what to do about each', () => {
    for (const type of ['application/msword', 'application/vnd.ms-excel.sheet.macroEnabled.12'])
      expect(checkFile(file('a', type, 10), ['OfficeDocument'], 25)).toBeUndefined();
    // Windows with Excel on it calls a CSV file a workbook.
    expect(checkFile(file('a.csv', 'application/vnd.ms-excel', 10), ['Text'], 25)).toBeUndefined();
    expect(checkFile(file('a.csv', 'text/csv', 10), ['OfficeDocument'], 25)).toMatch(/takes Word and Excel documents/);
    // A contact card, a calendar entry, a log: text by whatever name.
    for (const type of ['text/csv', 'text/vcard', 'text/calendar', 'text/x-log', 'application/json'])
      expect(checkFile(file('a', type, 10), ['Text'], 25)).toBeUndefined();
  });

  it('offers the enabled kinds in the picker, without HEIC so an iPhone hands over a JPEG (A12)', () => {
    expect(pickerTypes(['Pdf'])).toEqual(['application/pdf']);
    // A file window that greys out what is not offered would hide a list kept as CSV.
    expect(pickerTypes(['Text'])).toEqual(['text/plain', 'text/csv']);
    const images = pickerTypes(['Image']);
    expect(images).toContain('image/jpeg');
    expect(images).not.toContain('image/heic');
    expect(images).not.toContain('image/heif');
    expect(pickerTypes(['Text', 'Audio'])).toEqual(expect.arrayContaining(['text/plain', 'audio/mpeg', 'audio/x-m4a']));
    expect(pickerTypes(['OfficeDocument'])).toHaveLength(2);
  });
});

describe('the label', () => {
  const now = Date.UTC(2026, 11, 10, 18, 0);
  it('needs a title of one line within its length', () => {
    expect(checkDetails(emptyDetails, rules, now).title).toBe('Give the attachment a title.');
    expect(checkDetails({ ...emptyDetails, title: 'a'.repeat(121) }, rules, now).title).toMatch(/120/);
    expect(checkDetails({ ...emptyDetails, title: 'a\tb' }, rules, now).title).toMatch(/tabs/);
    expect(checkDetails({ ...emptyDetails, title: 'Scene' }, rules, now)).toEqual({});
  });

  it("needs a type only where the agency requires one", () => {
    const titled = { ...emptyDetails, title: 'Scene' };
    expect(checkDetails(titled, { ...rules, attachmentTypeRequired: true }, now).typeCode).toBe(
      'Choose a type for the attachment.',
    );
    expect(checkDetails({ ...titled, typeCode: 'Receipt' }, { ...rules, attachmentTypeRequired: true }, now)).toEqual({});
    expect(checkDetails(titled, rules, now)).toEqual({});
  });

  it('keeps line breaks in a description but not text-direction marks', () => {
    const base = { ...emptyDetails, title: 'Scene' };
    expect(checkDetails({ ...base, description: 'one\ntwo' }, rules, now)).toEqual({});
    expect(checkDetails({ ...base, description: 'a\u202eb' }, rules, now).description).toMatch(/text-direction/);
  });

  it('refuses a time in the future or one the clocks skip, and asks which of a repeated hour', () => {
    const base = { ...emptyDetails, title: 'Scene' };
    expect(checkDetails({ ...base, takenAt: '2026-12-11T09:00' }, rules, now).takenAt).toMatch(/future/);
    expect(checkDetails({ ...base, takenAt: '2026-03-08T02:30' }, rules, now).takenAt).toMatch(/does not exist/);
    expect(checkDetails({ ...base, takenAt: '2026-11-01T01:30' }, rules, now).occurrence).toMatch(/two times/);
    expect(
      checkDetails({ ...base, takenAt: '2026-11-01T01:30', occurrence: 'later' }, rules, now),
    ).toEqual({});
    expect(checkDetails({ ...base, takenAt: '1899-12-31T12:00' }, rules, now).takenAt).toMatch(/Check/);
  });

  it('sends the time with its offset, the occurrence chosen in a repeated hour, and nothing when empty', () => {
    expect(takenAtIso({ ...emptyDetails, takenAt: '2026-12-10T09:15' }, zone, modes)).toBe('2026-12-10T09:15:00-06:00');
    expect(takenAtIso({ ...emptyDetails, takenAt: '2026-11-01T01:30', occurrence: 'later' }, zone, modes)).toBe(
      '2026-11-01T01:30:00-06:00',
    );
    expect(takenAtIso({ ...emptyDetails, takenAt: '2026-11-01T01:30', occurrence: 'earlier' }, zone, modes)).toBe(
      '2026-11-01T01:30:00-05:00',
    );
    expect(takenAtIso(emptyDetails, zone, modes)).toBe('');
  });

  it('starts a title from the file name without its folders or extension', () => {
    expect(titleFromFileName('C:\\photos\\Front door.JPG')).toBe('Front door');
    expect(titleFromFileName('scan.tar.pdf')).toBe('scan.tar');
  });
});

describe('the server errors', () => {
  it('lands each on its field, and says when some are about nothing on the form', () => {
    const problem = new ApiProblem(415, {
      code: 'attachment-kind-not-allowed',
      errors: { Upload: ['This agency does not take PDFs as attachments.'], TakenAtUtc: ['Not in the future.'] },
    });
    expect(placeServerErrors(problem)).toEqual({
      placed: { file: 'This agency does not take PDFs as attachments.', takenAt: 'Not in the future.' },
      rest: false,
    });
    const mixed = new ApiProblem(400, { code: 'validation', errors: { Title: ['Give a title.'], OwnerId: ['x'] } });
    expect(placeServerErrors(mixed)).toEqual({ placed: { title: 'Give a title.' }, rest: true });
    expect(placeServerErrors(new ApiProblem(429, { code: 'upload-busy' }))).toBeUndefined();
  });
});

describe('sizes and progress in words', () => {
  it('reads as people read sizes', () => {
    expect(formatSize(840)).toBe('840 bytes');
    expect(formatSize(12.5 * 1024)).toBe('12.5 KB');
    expect(formatSize(3 * MB)).toBe('3 MB');
  });

  it('announces the upload by quarters, then the server check', () => {
    expect(progressWords(0, 0)).toBe('Uploading…');
    expect(progressWords(10, 100)).toBe('Uploading… 0% sent.');
    expect(progressWords(60, 100)).toBe('Uploading… 50% sent.');
    expect(progressWords(100, 100)).toBe('Uploaded. Checking the file…');
  });
});
