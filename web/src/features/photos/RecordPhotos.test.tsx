// The photo card: none, one, several; and while the record is edited, adding, making primary and removing (classic
// retirement B8c for a name, B11 for an arrest), each counted as activity on the lock and withdrawn when the lock ends.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { Mugshot, PhotoOwner } from './photosApi';

let photos: Mugshot[] = [];
let reads = 0;
const uploadPhoto = vi.fn();
const makePrimaryPhoto = vi.fn();
const removePhoto = vi.fn();
vi.mock('./photosApi', async (original) => ({
  ...(await original<typeof import('./photosApi')>()),
  uploadPhoto: (...args: unknown[]) => uploadPhoto(...args) as unknown,
  makePrimaryPhoto: (...args: unknown[]) => makePrimaryPhoto(...args) as unknown,
  removePhoto: (...args: unknown[]) => removePhoto(...args) as unknown,
}));
const { RecordPhotos } = await import('./RecordPhotos');
const { checkPhoto, formatPhotoSize } = await import('./photosApi');

const nameOwner: PhotoOwner = { kind: 'name', id: 'n' };
const gallery = (owner: PhotoOwner) => ({
  queryKey: [owner.kind, 'mugshots', owner.id],
  queryFn: () => {
    reads += 1;
    return Promise.resolve(photos);
  },
});

const photo = (n: number, isPrimary: boolean): Mugshot => ({
  id: `id${n}`,
  ownerType: 'Name',
  ownerId: 'n',
  fileName: `front${n}.jpg`,
  contentType: 'image/jpeg',
  fileSizeBytes: 2048,
  publicUrl: `/mugshots/id${n}`,
  capturedAtUtc: '2026-03-12T15:00:00Z',
  linkedAtUtc: '2026-03-12T15:00:00Z',
  isPrimary,
  displayOrder: n,
});

const onActivity = vi.fn();

function show({ canChange = true, editing = false, owner = nameOwner } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = (props: { canChange: boolean; editing: boolean }) => (
    <QueryClientProvider client={client}>
      <RecordPhotos
        owner={owner}
        gallery={gallery(owner)}
        refreshes={[{ queryKey: [owner.kind, 'list'] }]}
        headingId={`${owner.kind}-photos`}
        classes={{ card: undefined, cardTitle: undefined }}
        title="Marcus Carter"
        timeZoneId="America/Chicago"
        onActivity={onActivity}
        {...props}
      />
    </QueryClientProvider>
  );
  const result = render(view({ canChange, editing }));
  return { ...result, rerenderWith: (props: { canChange: boolean; editing: boolean }) => result.rerender(view(props)) };
}

beforeEach(() => {
  reads = 0;
  onActivity.mockClear();
  uploadPhoto.mockReset();
  makePrimaryPhoto.mockReset();
  removePhoto.mockReset();
});

describe('RecordPhotos', () => {
  it('says so when there are none', async () => {
    photos = [];
    show();
    expect(await screen.findByText('No photos on this record.')).toBeInTheDocument();
    expect(screen.queryAllByRole('img')).toHaveLength(0);
  });

  it('shows one photo large with alt text from the record', async () => {
    photos = [photo(1, true)];
    show();
    const img = await screen.findByRole('img', {
      name: /Mugshot of Marcus Carter, taken Mar 12, 2026 \(front1\.jpg\)/,
    });
    expect(img).toHaveAttribute('src', '/mugshots/id1');
    expect(screen.queryByRole('list', { name: 'Other photos' })).toBeNull();
  });

  it('shows the primary large and the others as thumbnails, and tells a writer to press Modify', async () => {
    photos = [photo(2, false), photo(1, true), photo(3, false)];
    const { container } = show();
    await screen.findAllByRole('img');
    expect(screen.getAllByRole('img')).toHaveLength(3);
    expect(
      screen.getByRole('img', { name: 'Mugshot of Marcus Carter, taken Mar 12, 2026 (front2.jpg)' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/^Primary/)).toHaveTextContent('front1.jpg');
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    expect(screen.getByText('Press Modify to add, change or remove photos.')).toBeInTheDocument();
    // Nothing is offered outside the edit, and nothing links the classic view any more.
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByRole('link')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers nothing to a user who cannot change photos, even while editing, and no Primary label without one', async () => {
    photos = [photo(2, false)];
    show({ canChange: false, editing: true });
    await screen.findByRole('img');
    expect(screen.queryByText(/Press Modify/)).toBeNull();
    expect(screen.queryByRole('button')).toBeNull();
    expect(screen.queryByText(/Primary/)).toBeNull();
  });

  it('while editing, lists each photo with its buttons, named for the photo', async () => {
    photos = [photo(2, false), photo(1, true)];
    const { container } = show({ editing: true });
    const list = await screen.findByRole('list', { name: 'Photos of this name' });
    const items = within(list).getAllByRole('listitem') as [HTMLElement, HTMLElement];
    // The primary photo first, with no Make primary of its own.
    expect(items[0]).toHaveTextContent('Primary');
    expect(within(items[0]).queryByRole('button', { name: /Make primary/ })).toBeNull();
    expect(within(items[0]).getByRole('button', { name: 'Remove the photo taken Mar 12, 2026 (front1.jpg)' }));
    expect(
      within(items[1]).getByRole('button', { name: 'Make primary: the photo taken Mar 12, 2026 (front2.jpg)' }),
    ).toBeInTheDocument();
    expect(items[1]).toHaveTextContent(`front2.jpg · ${formatPhotoSize(2048)}`);
    expect(screen.getByText('Changes to the photos are saved as you make them.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a photo' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('makes a photo primary, reads the photos again, says so and puts the focus on the heading', async () => {
    photos = [photo(1, true), photo(2, false)];
    makePrimaryPhoto.mockResolvedValue(undefined);
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Make primary/ }));
    expect(makePrimaryPhoto).toHaveBeenCalledWith(nameOwner, 'id2');
    expect(onActivity).toHaveBeenCalled();
    expect(await screen.findByText('The photo taken Mar 12, 2026 is now the primary photo.')).toBeInTheDocument();
    expect(reads).toBe(2);
    expect(screen.getByRole('heading', { name: 'Photos' })).toHaveFocus();
  });

  it('shows a refusal and reads the photos again', async () => {
    photos = [photo(1, true), photo(2, false)];
    makePrimaryPhoto.mockRejectedValue(
      new ApiProblem(409, { status: 409, code: 'lock-conflict', detail: 'Someone else is editing this name.' }),
    );
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Make primary/ }));
    expect(await screen.findByText('Someone else is editing this name.')).toBeInTheDocument();
    await waitFor(() => expect(reads).toBe(2));
  });

  it('asks before removing a photo, says another became primary, and keeps it on Cancel', async () => {
    photos = [photo(1, true), photo(2, false)];
    removePhoto.mockResolvedValue(undefined);
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Remove the photo taken .*front1\.jpg/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Remove this photo?' });
    expect(dialog).toHaveTextContent('Another photo becomes the primary one.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(removePhoto).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: /Remove the photo taken .*front1\.jpg/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove the photo' }),
    );
    expect(removePhoto).toHaveBeenCalledWith(nameOwner, 'id1');
    expect(await screen.findByText('Photo removed. Another photo is now the primary one.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Photos' })).toHaveFocus();
  });

  it('adds a photo: checks the file first, sends it with the primary choice and shows the gallery it answers', async () => {
    photos = [photo(1, true)];
    const added = photo(2, true);
    uploadPhoto.mockResolvedValue({ mugshotId: 'id2', mugshots: [added, { ...photo(1, false) }] });
    const { container } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    // Nothing chosen: the form says so on the file's button.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(within(dialog).getByText('Choose a photo to add.')).toBeInTheDocument();
    expect(uploadPhoto).not.toHaveBeenCalled();
    // A file of another kind is refused before sending.
    const input = dialog.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, { target: { files: [new File(['x'], 'notes.pdf', { type: 'application/pdf' })] } });
    expect(await within(dialog).findByText('Choose a JPEG, PNG or WebP photo.')).toBeInTheDocument();
    fireEvent.change(input, { target: { files: [new File(['x'], 'side.png', { type: 'image/png' })] } });
    await waitFor(() => expect(within(dialog).queryByText('Choose a JPEG, PNG or WebP photo.')).toBeNull());
    await userEvent.click(within(dialog).getByRole('checkbox', { name: /Make it the primary photo/ }));
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(uploadPhoto).toHaveBeenCalledWith(nameOwner, expect.any(File), true, expect.anything());
    expect((uploadPhoto.mock.calls[0]?.[1] as File).name).toBe('side.png');
    expect(await screen.findByText('Photo added as the primary photo.')).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    // The gallery answered is shown without another read.
    expect(screen.getByRole('img', { name: /front2\.jpg/ })).toBeInTheDocument();
    expect(reads).toBe(1);
  });

  it('makes the first photo the primary one without asking', async () => {
    photos = [];
    uploadPhoto.mockResolvedValue({ mugshotId: 'id1', mugshots: [photo(1, true)] });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    expect(within(dialog).queryByRole('checkbox')).toBeNull();
    expect(dialog).toHaveTextContent('The first photo on a name is its primary photo.');
    const input = dialog.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, { target: { files: [new File(['x'], 'front.jpg', { type: 'image/jpeg' })] } });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(uploadPhoto).toHaveBeenCalledWith(nameOwner, expect.any(File), true, expect.anything());
    expect(await screen.findByText('Photo added as the primary photo.')).toBeInTheDocument();
  });

  it('keeps the file and shows the refusal when the server refuses it', async () => {
    photos = [photo(1, true)];
    uploadPhoto.mockRejectedValue(
      new ApiProblem(400, { status: 400, title: 'Not an image', detail: 'The file is not a JPEG, PNG or WebP image.' }),
    );
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    const input = dialog.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, { target: { files: [new File(['x'], 'fake.jpg', { type: 'image/jpeg' })] } });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(await within(dialog).findByText('The file is not a JPEG, PNG or WebP image.')).toBeInTheDocument();
    expect(within(dialog).getByText(/fake\.jpg/)).toBeInTheDocument();
    expect(uploadPhoto).toHaveBeenCalledWith(nameOwner, expect.any(File), false, expect.anything());
  });

  it('stops a sending on request, keeps the dialog open and reads the photos again, as the server may have kept it', async () => {
    photos = [photo(1, true)];
    uploadPhoto.mockImplementation(
      (_id: string, _file: File, _primary: boolean, { signal }: { signal: AbortSignal }) =>
        new Promise((_resolve, reject) =>
          signal.addEventListener('abort', () => reject(new DOMException('Stopped', 'AbortError'))),
        ),
    );
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    const input = dialog.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, { target: { files: [new File(['x'], 'front.jpg', { type: 'image/jpeg' })] } });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(await within(dialog).findByText(/Sending the photo/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Stop sending' }));
    await waitFor(() => expect(reads).toBe(2));
    expect(within(dialog).getByRole('button', { name: 'Cancel' })).toBeInTheDocument();
    expect(within(dialog).queryByRole('alert')).toBeNull();
  });

  it('stops a sending under way once the lock ends, and reads the photos again', async () => {
    photos = [photo(1, true)];
    let sent: AbortSignal | undefined;
    uploadPhoto.mockImplementation(
      (_id: string, _file: File, _primary: boolean, { signal }: { signal: AbortSignal }) => {
        sent = signal;
        return new Promise((_resolve, reject) =>
          signal.addEventListener('abort', () => reject(new DOMException('Stopped', 'AbortError'))),
        );
      },
    );
    const { rerenderWith } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    const input = dialog.querySelector('input[type="file"]') as HTMLInputElement;
    fireEvent.change(input, { target: { files: [new File(['x'], 'front.jpg', { type: 'image/jpeg' })] } });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Add the photo' }));
    expect(await within(dialog).findByText(/Sending the photo/)).toBeInTheDocument();
    act(() => rerenderWith({ canChange: true, editing: false }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(sent?.aborted).toBe(true);
    await waitFor(() => expect(reads).toBe(2));
  });

  it("drops a change's notice once the edit ends, and keeps a refusal", async () => {
    photos = [photo(1, true), photo(2, false)];
    makePrimaryPhoto.mockResolvedValueOnce(undefined);
    makePrimaryPhoto.mockRejectedValueOnce(
      new ApiProblem(409, { status: 409, code: 'lock-conflict', detail: 'Someone else is editing this name.' }),
    );
    const { rerenderWith } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Make primary/ }));
    expect(await screen.findByText(/is now the primary photo\./)).toBeInTheDocument();
    act(() => rerenderWith({ canChange: true, editing: false }));
    expect(screen.queryByText(/is now the primary photo\./)).toBeNull();
    act(() => rerenderWith({ canChange: true, editing: true }));
    await userEvent.click(await screen.findByRole('button', { name: /Make primary/ }));
    expect(await screen.findByText('Someone else is editing this name.')).toBeInTheDocument();
    act(() => rerenderWith({ canChange: true, editing: false }));
    expect(screen.getByText('Someone else is editing this name.')).toBeInTheDocument();
  });

  it('withdraws the open dialog and question once the lock ends', async () => {
    photos = [photo(1, true)];
    const { rerenderWith } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    expect(await screen.findByRole('dialog', { name: 'Add a photo' })).toBeInTheDocument();
    act(() => rerenderWith({ canChange: true, editing: false }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(screen.queryByRole('button', { name: 'Add a photo' })).toBeNull();
    act(() => rerenderWith({ canChange: true, editing: true }));
    await userEvent.click(await screen.findByRole('button', { name: /Remove the photo/ }));
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument();
    act(() => rerenderWith({ canChange: true, editing: false }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).toBeNull());
    expect(removePhoto).not.toHaveBeenCalled();
  });
  it("changes an arrest's photos through the arrest's routes, and names the arrest (classic retirement B11)", async () => {
    const arrestOwner: PhotoOwner = { kind: 'arrest', id: 'a' };
    photos = [photo(1, true), photo(2, false)];
    makePrimaryPhoto.mockResolvedValue(undefined);
    removePhoto.mockResolvedValue(undefined);
    show({ editing: true, owner: arrestOwner });
    expect(await screen.findByRole('list', { name: 'Photos of this arrest' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Make primary/ }));
    expect(makePrimaryPhoto).toHaveBeenCalledWith(arrestOwner, 'id2');
    await userEvent.click(await screen.findByRole('button', { name: /Remove the photo taken .*front1\.jpg/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Remove this photo?' });
    expect(dialog).toHaveTextContent('is taken off this arrest.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Remove the photo' }));
    expect(removePhoto).toHaveBeenCalledWith(arrestOwner, 'id1');
    expect(screen.getByRole('heading', { name: 'Photos' })).toHaveFocus();
  });

  it('reads again only what it is told shows the photo, with its exactness', async () => {
    const invalidate = vi.spyOn(QueryClient.prototype, 'invalidateQueries');
    photos = [photo(1, true), photo(2, false)];
    makePrimaryPhoto.mockResolvedValue(undefined);
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Make primary/ }));
    await waitFor(() => expect(invalidate).toHaveBeenCalledWith({ queryKey: ['name', 'list'] }));
    // The gallery itself, and nothing else.
    expect(invalidate.mock.calls.map((c) => c[0])).toEqual([
      { queryKey: ['name', 'mugshots', 'n'] },
      { queryKey: ['name', 'list'] },
    ]);
    invalidate.mockRestore();
  });

  it("says an arrest's first photo is its primary one", async () => {
    photos = [];
    show({ editing: true, owner: { kind: 'arrest', id: 'a' } });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a photo' }));
    const dialog = await screen.findByRole('dialog', { name: 'Add a photo' });
    expect(within(dialog).getByText('The first photo on an arrest is its primary photo.')).toBeInTheDocument();
  });
});

describe('checkPhoto', () => {
  it('takes JPEG, PNG and WebP up to 5 MB, and a file whose type the browser cannot tell', () => {
    expect(checkPhoto(new File(['x'], 'a.jpg', { type: 'image/jpeg' }))).toBeUndefined();
    expect(checkPhoto(new File(['x'], 'a.webp', { type: 'image/webp' }))).toBeUndefined();
    expect(checkPhoto(new File(['x'], 'a.bin'))).toBeUndefined();
    expect(checkPhoto(new File([], 'a.jpg', { type: 'image/jpeg' }))).toMatch(/empty/);
    expect(checkPhoto(new File(['x'], 'a.gif', { type: 'image/gif' }))).toMatch(/JPEG, PNG or WebP/);
    const big = new File(['x'], 'big.jpg', { type: 'image/jpeg' });
    Object.defineProperty(big, 'size', { value: 5 * 1024 * 1024 + 1 });
    expect(checkPhoto(big)).toMatch(/larger than 5 MB/);
  });

  it('says a size as the Blazor gallery did', () => {
    expect(formatPhotoSize(900)).toBe('900 B');
    expect(formatPhotoSize(1536)).toBe('1.5 KB');
    expect(formatPhotoSize(2 * 1024 * 1024)).toBe('2 MB');
  });
});
