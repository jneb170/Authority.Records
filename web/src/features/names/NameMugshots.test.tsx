// The photo card: none, one, several, and (checked by the caller) no permission.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Mugshot } from './api';

let photos: Mugshot[] = [];
let canChange = true;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nameMugshotsQuery: (id: string) => ({ queryKey: ['names', 'mugshots', id], queryFn: () => Promise.resolve(photos) }),
}));
const { NameMugshots } = await import('./NameMugshots');

const photo = (n: number, isPrimary: boolean): Mugshot => ({
  id: `id${n}`,
  ownerType: 'Name',
  ownerId: 'n',
  fileName: `front${n}.jpg`,
  contentType: 'image/jpeg',
  fileSizeBytes: 10,
  publicUrl: `/mugshots/id${n}`,
  capturedAtUtc: '2026-03-12T15:00:00Z',
  linkedAtUtc: '2026-03-12T15:00:00Z',
  isPrimary,
  displayOrder: n,
});

function show() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <NameMugshots
        nameId="n"
        title="Marcus Carter"
        classic="/names/10000"
        timeZoneId="America/Chicago"
        canChange={canChange}
      />
    </QueryClientProvider>,
  );
}

describe('NameMugshots', () => {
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

  it('shows the primary large and the others as thumbnails, and links the classic view', async () => {
    photos = [photo(2, false), photo(1, true), photo(3, false)];
    const { container } = show();
    await screen.findAllByRole('img');
    expect(screen.getAllByRole('img')).toHaveLength(3);
    expect(
      screen.getByRole('img', { name: 'Mugshot of Marcus Carter, taken Mar 12, 2026 (front2.jpg)' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Add or change photos/ })).toBeInTheDocument();
    expect(screen.getByText(/^Primary/)).toHaveTextContent('front1.jpg');
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    expect(screen.getByRole('link', { name: /classic view/ })).toHaveAttribute('href', '/names/10000');
    expect((await axe(container)).violations).toEqual([]);
  });

  it('offers no change wording to a user who cannot change photos, and no Primary label without a primary', async () => {
    canChange = false;
    photos = [photo(2, false)];
    show();
    expect(await screen.findByRole('link', { name: /Open in the classic view/ })).toBeInTheDocument();
    expect(screen.queryByText(/Primary/)).toBeNull();
    canChange = true;
  });
});
