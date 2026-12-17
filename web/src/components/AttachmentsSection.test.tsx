// The attachments section mounted with the API replaced (roadmap 1.8, PR 6): permissions decide the actions, withheld
// and removed files, the browser's hints before anything is sent, the server's problem on its field, and an axe check.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../api/agency';
import type { Attachment, AttachmentList } from '../api/attachments';
import { ApiProblem } from '../api/problems';
import type { CurrentUser } from '../auth/session';

const mock = vi.hoisted(() => ({
  list: vi.fn<(includeRemoved: boolean) => Promise<unknown>>(),
  upload: vi.fn(),
  update: vi.fn(),
  remove: vi.fn(),
  restore: vi.fn(),
  content: vi.fn(),
  download: vi.fn(),
  types: vi.fn(),
}));

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('../api/attachments', async (original) => {
  const real = await original<typeof import('../api/attachments')>();
  return {
    ...real,
    attachmentsQuery: (route: 'incidents', id: string, includeRemoved: boolean) => ({
      queryKey: real.attachmentKeys.list(route, id, includeRemoved),
      queryFn: () => mock.list(includeRemoved),
    }),
    uploadAttachment: mock.upload,
    updateAttachment: mock.update,
    removeAttachment: mock.remove,
    restoreAttachment: mock.restore,
    readAttachmentContent: mock.content,
    downloadAttachment: mock.download,
  };
});
vi.mock('../api/lookups', async (original) => ({
  ...(await original<typeof import('../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => mock.types() }),
}));

const { AttachmentsSection } = await import('./AttachmentsSection');
type AttachmentOwner = import('./AttachmentsSection').AttachmentOwner;

const file = (over: Partial<Attachment> = {}) =>
  ({
    id: 'a1',
    ownerType: 'Incident',
    ownerId: 'i1',
    sequence: 1,
    reference: 'INC-A1',
    typeCode: 'ScenePhotograph',
    title: 'Front door',
    description: 'From the street',
    originalFileName: 'IMG_0001.jpg',
    fileKind: 'Image',
    contentType: 'image/jpeg',
    sizeBytes: 2_400_000,
    sha256: 'ab',
    takenAtUtc: null,
    scanStatus: 'NotScanned',
    addedByUserId: 'u2',
    addedByName: 'Officer Diaz',
    addedAtUtc: '2026-12-10T15:00:00',
    isRemoved: false,
    removedAtUtc: null,
    removedByUserId: null,
    removedByName: null,
    removedReason: null,
    version: 3,
    withheld: false,
    ...over,
  }) as Attachment;

const withheldFile = file({
  id: 'a2',
  sequence: 2,
  reference: 'INC-A2',
  title: null,
  description: null,
  originalFileName: null,
  fileKind: null,
  contentType: null,
  sizeBytes: null,
  sha256: null,
  addedByName: null,
  withheld: true,
});

const userWith = (...permissions: string[]) =>
  ({ userId: 'me', permissions: ['records.read', 'picklist.read', ...permissions] }) as unknown as CurrentUser;
const writer = userWith('records.write', 'records.delete', 'incident.write');

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  attachmentFileKinds: ['Image', 'Pdf'],
  attachmentMaxFileMegabytes: 25,
} as unknown as AgencySettings;

function show(owner: Partial<AttachmentOwner> = {}, user: CurrentUser = writer, over: Partial<AgencySettings> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <h2 id="sec-attachments" tabIndex={-1}>
        Attachments
      </h2>
      <AttachmentsSection
        owner={{
          route: 'incidents',
          id: 'i1',
          noun: 'report',
          mayAdd: true,
          mayRemove: true,
          isEditing: true,
          ...owner,
        }}
        user={user}
        settings={{ ...settings, ...over }}
        headingId="sec-attachments"
      />
    </QueryClientProvider>,
  );
  return { client, ...view };
}

const answer = (items: Attachment[], newFilesWithheld = false): AttachmentList => ({ items, newFilesWithheld });

const imageFile = (name = 'door.jpg', type = 'image/jpeg', size = 1000) => {
  const f = new File(['x'], name, { type });
  Object.defineProperty(f, 'size', { value: size });
  return f;
};

/** Opens the upload dialog and chooses a file through the picker's input. */
async function openUpload(chosen: File, { applyAccept = true } = {}) {
  await userEvent.click(await screen.findByRole('button', { name: 'Add a file' }));
  const dialog = await screen.findByRole('dialog', { name: 'Add a file to this report' });
  // React Aria's FileTrigger: the hidden input the button opens.
  const input = dialog.querySelector<HTMLInputElement>('input[type="file"]');
  if (!input) throw new Error('no file input');
  // A file of a type the picker does not offer can still be dropped, or chosen as "All files".
  await userEvent.setup({ applyAccept }).upload(input, chosen);
  return dialog;
}

beforeEach(() => {
  for (const fn of Object.values(mock)) fn.mockReset();
  mock.list.mockResolvedValue(answer([file(), withheldFile]));
  mock.types.mockResolvedValue([
    { id: 't1', value: 'ScenePhotograph', label: 'Scene photograph' },
    { id: 't2', value: 'SignedStatement', label: 'Signed statement' },
  ]);
});
afterEach(cleanup);

describe('the list', () => {
  it('shows each file with its facts, labelled by the picklist, and "Not scanned"', async () => {
    show();
    const entry = (await screen.findByRole('heading', { name: /INC-A1 Front door/ })).closest('li') as HTMLElement;
    expect(within(entry).getByText('Scene photograph')).toBeInTheDocument();
    expect(within(entry).getByText('JPEG image, 2.3 MB')).toBeInTheDocument();
    expect(within(entry).getByText('Not scanned')).toBeInTheDocument();
    expect(within(entry).getByText(/by Officer Diaz/)).toBeInTheDocument();
    expect(within(entry).getByText('From the street')).toBeInTheDocument();
  });

  it('lists a withheld file as withheld, with its type and date only and nothing to open', async () => {
    show();
    const entry = (await screen.findByRole('heading', { name: /INC-A2 Withheld/ })).closest('li') as HTMLElement;
    expect(within(entry).getByText(/Withheld: this file may name or show a protected victim/)).toBeInTheDocument();
    expect(within(entry).getByText('Scene photograph')).toBeInTheDocument();
    expect(within(entry).queryByText(/JPEG/)).not.toBeInTheDocument();
    expect(within(entry).queryByRole('button')).not.toBeInTheDocument();
  });

  it('offers no change outside Modify, and says to press Modify on an empty list', async () => {
    mock.list.mockResolvedValue(answer([file()]));
    show({ isEditing: false, offersModify: true });
    await screen.findByRole('heading', { name: /INC-A1/ });
    expect(screen.getByRole('button', { name: /Preview INC-A1/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Download INC-A1/ })).toBeInTheDocument();
    for (const name of ['Add a file', /Edit details/, /Remove/])
      expect(screen.queryByRole('button', { name })).toBeNull();
    cleanup();
    mock.list.mockResolvedValue(answer([]));
    show({ isEditing: false, offersModify: true });
    expect(await screen.findByText(/No files attached to this report\. Press Modify to add one\./)).toBeInTheDocument();
  });

  it('lets the owner and the session decide each change', async () => {
    mock.list.mockResolvedValue(answer([file()]));
    show({ mayRemove: false }, userWith('records.write', 'incident.write'));
    await screen.findByRole('heading', { name: /INC-A1/ });
    expect(screen.getByRole('button', { name: 'Add a file' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Edit details of INC-A1/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove/ })).toBeNull();
    // Without records.delete there is no "Show removed".
    expect(screen.queryByRole('checkbox', { name: 'Show removed files' })).toBeNull();
  });

  it('offers a preview for an image served inline, and only a download for a PDF', async () => {
    mock.list.mockResolvedValue(
      answer([
        file({ id: 'p', reference: 'INC-A3', title: 'Statement', contentType: 'application/pdf', fileKind: 'Pdf' }),
      ]),
    );
    show();
    await screen.findByRole('heading', { name: /INC-A3/ });
    expect(screen.queryByRole('button', { name: /Preview/ })).toBeNull();
    expect(screen.getByRole('button', { name: /Download INC-A3/ })).toBeInTheDocument();
  });

  it('shows removed files on request to a holder of records.delete, with Restore', async () => {
    mock.list.mockImplementation(async (includeRemoved) =>
      answer(
        includeRemoved
          ? [
              file(),
              file({
                id: 'r',
                reference: 'INC-A4',
                title: 'Wrong one',
                isRemoved: true,
                removedReason: 'Wrong report',
                removedByName: 'Sgt Kim',
                removedAtUtc: '2026-12-10T16:00:00',
              }),
            ]
          : [file()],
      ),
    );
    mock.restore.mockResolvedValue(undefined);
    show();
    await screen.findByRole('heading', { name: /INC-A1/ });
    expect(screen.queryByRole('heading', { name: /INC-A4/ })).toBeNull();
    const box = screen.getByRole('checkbox', { name: 'Show removed files' });
    await userEvent.click(box);
    const entry = (await screen.findByRole('heading', { name: /INC-A4 Wrong one/ })).closest('li') as HTMLElement;
    // The last list stays while the new one is read, so the box keeps the focus.
    expect(screen.getByRole('checkbox', { name: 'Show removed files' })).toHaveFocus();
    expect(within(entry).getByText('Removed', { selector: 'span' })).toBeInTheDocument();
    expect(within(entry).getByText(/by Sgt Kim: Wrong report/)).toBeInTheDocument();
    expect(within(entry).queryByRole('button', { name: /Edit details/ })).toBeNull();
    await userEvent.click(within(entry).getByRole('button', { name: /Restore INC-A4/ }));
    expect(mock.restore).toHaveBeenCalledWith('r');
    expect(await screen.findByText('File INC-A4 restored.')).toBeInTheDocument();
    // The pressed button is gone: the file's heading takes the focus.
    await waitFor(() => expect(screen.getByRole('heading', { name: /INC-A4 Wrong one/ })).toHaveFocus());
  });

  it('removes a file only with a reason', async () => {
    mock.list.mockResolvedValue(answer([file()]));
    mock.remove.mockResolvedValue(undefined);
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Remove INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove INC-A1?' });
    await userEvent.click(within(dialog).getByRole('button', { name: /Remove file/ }));
    expect(within(dialog).getByText(/at least 5 characters/)).toBeInTheDocument();
    expect(mock.remove).not.toHaveBeenCalled();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Wrong report');
    await userEvent.click(within(dialog).getByRole('button', { name: /Remove file/ }));
    await waitFor(() => expect(mock.remove).toHaveBeenCalledWith('a1', 'Wrong report'));
    expect(await screen.findByText('File INC-A1 removed.')).toBeInTheDocument();
    // The file leaves the list: the section's heading takes the focus.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Attachments' })).toHaveFocus());
  });

  it("keeps the focus on a removed file's heading while removed files are shown", async () => {
    mock.list.mockResolvedValue(answer([file()]));
    mock.remove.mockResolvedValue(undefined);
    show();
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Show removed files' }));
    await waitFor(() => expect(mock.list).toHaveBeenCalledWith(true));
    await userEvent.click(await screen.findByRole('button', { name: /Remove INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove INC-A1?' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Wrong report');
    await userEvent.click(within(dialog).getByRole('button', { name: /Remove file/ }));
    expect(await screen.findByText('File INC-A1 removed.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: /INC-A1/ })).toHaveFocus());
  });

  it('keeps "Show removed files" to untick when the removed files cannot be read', async () => {
    mock.list.mockImplementation(async (includeRemoved) => {
      if (includeRemoved) throw new ApiProblem(500, { status: 500, title: 'Server error' });
      return answer([file()]);
    });
    show();
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Show removed files' }));
    expect(await screen.findByText(/Could not load the attachments/)).toBeInTheDocument();
    const box = screen.getByRole('checkbox', { name: 'Show removed files' });
    expect(box).toBeChecked();
    // Nothing is offered to add while no list says whether a new file would be withheld.
    expect(screen.queryByRole('button', { name: 'Add a file' })).toBeNull();
    await userEvent.click(box);
    expect(await screen.findByRole('heading', { name: /INC-A1/ })).toBeInTheDocument();
    expect(screen.queryByText(/Could not load the attachments/)).toBeNull();
  });

  it('says so, without a list, to a role that cannot read records', () => {
    show({}, { userId: 'me', permissions: ['incident.write'] } as unknown as CurrentUser);
    expect(screen.getByText('Your role cannot read attachments.')).toBeInTheDocument();
    expect(mock.list).not.toHaveBeenCalled();
  });

  it('passes axe', async () => {
    const { container } = show();
    await screen.findByRole('heading', { name: /INC-A1/ });
    expect((await axe(container)).violations).toEqual([]);
  });
});

describe('the upload dialog', () => {
  it('refuses an oversized file before sending, on its field', async () => {
    show();
    const dialog = await openUpload(imageFile('big.jpg', 'image/jpeg', 30 * 1024 * 1024));
    expect(within(dialog).getByText('This file is 30 MB. This agency takes files of up to 25 MB.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(mock.upload).not.toHaveBeenCalled();
  });

  it('refuses a kind the agency does not take before sending', async () => {
    show();
    const dialog = await openUpload(imageFile('notes.txt', 'text/plain'), { applyAccept: false });
    expect(within(dialog).getByText('This agency takes images and PDFs as attachments.')).toBeInTheDocument();
  });

  it('sends the file with its label, the title from its name, and says it was added', async () => {
    mock.upload.mockResolvedValue(file({ id: 'n', reference: 'INC-A5', title: 'door' }));
    show();
    const dialog = await openUpload(imageFile());
    expect(within(dialog).getByText('door.jpg, 1000 bytes')).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /Title/ })).toHaveValue('door');
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Description/ }), 'Side view');
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    await waitFor(() => expect(mock.upload).toHaveBeenCalled());
    const [route, id, fields] = mock.upload.mock.calls[0] as [string, string, Record<string, unknown>];
    expect([route, id]).toEqual(['incidents', 'i1']);
    expect(fields).toMatchObject({ title: 'door', description: 'Side view', typeCode: '', takenAt: '' });
    expect(await screen.findByText('File INC-A5, “door”, added.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('asks for a type before sending where the agency requires one', async () => {
    show({}, writer, { attachmentTypeRequired: true });
    const dialog = await openUpload(imageFile());
    expect(within(dialog).getByRole('button', { name: /Type.*\(required\)/ })).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(await within(dialog).findByText('Choose a type for the attachment.')).toBeInTheDocument();
    expect(mock.upload).not.toHaveBeenCalled();
    // The first field in error takes the focus: the select's button, which React Aria marks on its wrapper.
    await waitFor(() => expect(within(dialog).getByRole('button', { name: /Type/ })).toHaveFocus());
  });

  it('puts the focus on "Choose a file" when no file was chosen', async () => {
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Add a file' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a file to this report' });
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(mock.upload).not.toHaveBeenCalled();
    // Not the drop zone's visually hidden button, which comes first in the field.
    await waitFor(() => expect(within(dialog).getByRole('button', { name: /Choose a file/ })).toHaveFocus());
  });

  it("takes a new file's name as the title until one is typed", async () => {
    show();
    const dialog = await openUpload(imageFile('first.jpg'));
    const input = dialog.querySelector<HTMLInputElement>('input[type="file"]') as HTMLInputElement;
    const title = within(dialog).getByRole('textbox', { name: /Title/ });
    await userEvent.upload(input, imageFile('second.jpg'));
    expect(title).toHaveValue('second');
    await userEvent.clear(title);
    await userEvent.type(title, 'Typed');
    await userEvent.upload(input, imageFile('third.jpg'));
    expect(title).toHaveValue('Typed');
  });

  it("puts the server's refusal on the field it is about, and keeps what was typed", async () => {
    mock.upload.mockRejectedValue(
      new ApiProblem(415, {
        status: 415,
        code: 'attachment-kind-not-allowed',
        errors: { Upload: ['These bytes are not an image or a PDF.'] },
      }),
    );
    show();
    const dialog = await openUpload(imageFile());
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(await within(dialog).findByText('These bytes are not an image or a PDF.')).toBeInTheDocument();
    await waitFor(() => expect(within(dialog).getByRole('button', { name: /Choose another file/ })).toHaveFocus());
    expect(within(dialog).getByRole('textbox', { name: /Title/ })).toHaveValue('door');
    expect(within(dialog).queryByRole('alert', { name: /Could not add/ })).toBeNull();
  });

  it('shows a refusal about no field in its own words', async () => {
    mock.upload.mockRejectedValue(
      new ApiProblem(422, {
        status: 422,
        code: 'incident.review.pending',
        detail: 'This report is waiting for review.',
      }),
    );
    show();
    const dialog = await openUpload(imageFile());
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(await within(dialog).findByText('This report is waiting for review.')).toBeInTheDocument();
  });

  it('warns before sending when the file would be withheld from the uploader (D12)', async () => {
    mock.list.mockResolvedValue(answer([], true));
    show();
    const dialog = await openUpload(imageFile());
    expect(within(dialog).getByText('You will not be able to open this file')).toBeInTheDocument();
  });

  it('says what an attachment is not, and that the file is kept as it is (D2, Risks)', async () => {
    show();
    const dialog = await openUpload(imageFile());
    expect(within(dialog).getByText(/It is not an evidence item/)).toBeInTheDocument();
    expect(within(dialog).getByText(/kept exactly as it is/)).toBeInTheDocument();
  });

  it('announces the progress, ignores Escape while sending, and cancels on its own button', async () => {
    mock.upload.mockImplementation(
      (
        _r: string,
        _i: string,
        _f: unknown,
        { onProgress, signal }: { onProgress: (s: number, t: number) => void; signal: AbortSignal },
      ) =>
        new Promise((_resolve, reject) => {
          onProgress(60, 100);
          signal.addEventListener('abort', () => reject(new DOMException('Cancelled', 'AbortError')));
        }),
    );
    show();
    const dialog = await openUpload(imageFile());
    await userEvent.click(within(dialog).getByRole('button', { name: /Add file/ }));
    expect(await within(dialog).findByRole('status')).toHaveTextContent('Uploading… 50% sent.');
    expect(within(dialog).getByRole('progressbar', { name: 'Upload progress' })).toHaveAttribute('value', '60');
    await userEvent.keyboard('{Escape}');
    expect(screen.getByRole('dialog', { name: 'Add a file to this report' })).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: /Cancel upload/ }));
    expect(await within(dialog).findByRole('button', { name: /Add file/ })).toBeEnabled();
    expect(within(dialog).queryByRole('alert')).toBeNull();
  });

  it('passes axe', async () => {
    show();
    const dialog = await openUpload(imageFile());
    expect((await axe(dialog)).violations).toEqual([]);
  });
});

describe('preview and download', () => {
  // jsdom has no object URLs: a subclass carries them, and unstubAllGlobals puts the real URL back.
  beforeEach(() => {
    class BlobUrl extends URL {
      static override createObjectURL = vi.fn(() => 'blob:preview-1');
      static override revokeObjectURL = vi.fn();
    }
    vi.stubGlobal('URL', BlobUrl);
  });
  afterEach(() => vi.unstubAllGlobals());

  it('shows an image from memory and lets go of it when closed', async () => {
    mock.content.mockResolvedValue(new Blob(['x'], { type: 'image/jpeg' }));
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Preview INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: /Preview of INC-A1 Front door/ });
    expect(await within(dialog).findByRole('img', { name: 'From the street' })).toHaveAttribute(
      'src',
      'blob:preview-1',
    );
    expect(mock.content).toHaveBeenCalledWith('a1', expect.anything());
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:preview-1'));
  });

  it("says why a preview could not be shown, in the server's words", async () => {
    mock.content.mockRejectedValue(
      new ApiProblem(404, { status: 404, code: 'not-found', detail: 'No attachment with that id.' }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Preview INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: /Preview of INC-A1/ });
    expect(await within(dialog).findByText('No attachment with that id.')).toBeInTheDocument();
  });

  it('downloads the file under the name the server gives it', async () => {
    mock.download.mockResolvedValue({ blob: new Blob(['x']), fileName: 'INC-A1-26-000123.jpg' });
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Download INC-A1/ }));
    await waitFor(() => expect(mock.download).toHaveBeenCalledWith('a1', 'INC-A1'));
    expect(URL.createObjectURL).toHaveBeenCalled();
  });
});

describe('editing the details', () => {
  it('saves an unchanged time in a repeated hour without asking which', async () => {
    // 06:30 UTC on 1 November 2026 is 01:30 CDT, the first of the two 01:30s in Chicago.
    mock.list.mockResolvedValue(answer([file({ takenAtUtc: '2026-11-01T06:30:00' })]));
    mock.update.mockResolvedValue(file());
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit details of INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit the details of INC-A1' });
    expect(within(dialog).getByRole('textbox', { name: /Title/ })).toHaveFocus();
    expect(within(dialog).queryByText('Which of the two times?')).toBeNull();
    await userEvent.click(within(dialog).getByRole('button', { name: /Save details/ }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('a1', expect.objectContaining({ takenAt: '2026-11-01T06:30:00Z' })),
    );
  });

  it('keeps what was typed when someone saved the details meanwhile', async () => {
    mock.list.mockResolvedValue(answer([file()]));
    mock.update.mockRejectedValue(
      new ApiProblem(409, { status: 409, code: 'concurrency', detail: 'Changed meanwhile.' }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit details of INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit the details of INC-A1' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /Title/ }), ' (wide)');
    await userEvent.click(within(dialog).getByRole('button', { name: /Save details/ }));
    expect(await within(dialog).findByText(/Close this dialog to see the newest details/)).toBeInTheDocument();
    expect(within(dialog).getByRole('textbox', { name: /Title/ })).toHaveValue('Front door (wide)');
  });

  it('sends every detail with the version it was opened at', async () => {
    mock.list.mockResolvedValue(answer([file({ takenAtUtc: '2026-12-09T14:30:15' })]));
    mock.update.mockResolvedValue(file({ title: 'Front door, wide' }));
    show();
    await userEvent.click(await screen.findByRole('button', { name: /Edit details of INC-A1/ }));
    const dialog = await screen.findByRole('dialog', { name: 'Edit the details of INC-A1' });
    const title = within(dialog).getByRole('textbox', { name: /Title/ });
    await userEvent.clear(title);
    await userEvent.type(title, 'Front door, wide');
    await userEvent.click(within(dialog).getByRole('button', { name: /Save details/ }));
    await waitFor(() =>
      expect(mock.update).toHaveBeenCalledWith('a1', {
        typeCode: 'ScenePhotograph',
        title: 'Front door, wide',
        description: 'From the street',
        // Unchanged, so sent back as stored, to the second.
        takenAt: '2026-12-09T14:30:15Z',
        expectedVersion: 3,
      }),
    );
    expect(await screen.findByText('The details of INC-A1 were saved.')).toBeInTheDocument();
  });
});
