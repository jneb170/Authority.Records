// A place from the Recent panel in the location picker (roadmap 5.1): what the picker does with one, and who may give it one.
import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { RecentRecord } from '../features/recent/api';
import { recentForm, recentRecord } from '../test/recentFields';

const noted = vi.fn();
vi.mock('../features/recent/api', async (original) => ({
  ...(await original<typeof import('../features/recent/api')>()),
  noteRecent: (_: unknown, ...what: unknown[]) => Promise.resolve(noted(...what)),
}));
vi.mock('../api/lookups', async (original) => ({
  ...(await original<typeof import('../api/lookups')>()),
  locationQuery: (id: string) => ({
    queryKey: ['locations', id],
    queryFn: () => Promise.resolve({ id, streetLine: id === 'home' ? '12 Elm St' : '100 Main St' }),
  }),
  locationSearchQuery: (term: string) => ({
    queryKey: ['locations', 'search', term],
    queryFn: () => Promise.resolve({ items: [{ id: 'found', recordNumber: 7, streetLine: '100 Main St' }] }),
    enabled: term.length > 1,
  }),
}));

const { LocationPicker } = await import('./LocationPicker');

const values: (string | null)[] = [];
function show({
  start = null,
  takesRecent = true,
  canRead = true,
  startWith,
  onTyping,
}: {
  start?: string | null;
  takesRecent?: boolean;
  canRead?: boolean;
  startWith?: RecentRecord;
  onTyping?: (typing: boolean) => void;
} = {}) {
  const recent = recentForm();
  function Form() {
    const [value, setValue] = useState(start);
    return (
      <LocationPicker
        id="where"
        value={value}
        onChange={(next) => {
          values.push(next);
          setValue(next);
        }}
        canRead={canRead}
        canCreate={false}
        canReadPicklists
        agencyState="TX"
        takesRecent={takesRecent}
        startWith={startWith}
        onTyping={onTyping}
      />
    );
  }
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { container } = render(<QueryClientProvider client={client}>{recent.around(<Form />)}</QueryClientProvider>);
  return { recent, container };
}

beforeEach(() => {
  values.length = 0;
  noted.mockReset();
});

it('tells the form it stands in while its box holds text nothing was chosen from, and not once something was', async () => {
  const onTyping = vi.fn();
  show({ onTyping });
  await userEvent.type(screen.getByRole('combobox', { name: 'Location' }), '100 M');
  expect(onTyping.mock.calls).toEqual([[true]]);
  await userEvent.click(await screen.findByRole('option', { name: /100 Main St/ }));
  expect(values).toEqual(['found']);
  expect(onTyping.mock.calls).toEqual([[true], [false]]);
});

it('asks the on-screen keyboard for a capital on each word of a place', () => {
  show();
  expect(screen.getByRole('combobox', { name: 'Location' })).toHaveAttribute('autocapitalize', 'words');
});

describe('a place from the Recent panel', () => {
  const main = recentRecord('Location', 'main', '100 Main St');

  it('is the location, noted as used, and Undo brings back the one before it', async () => {
    const { recent, container } = show({ start: 'home' });
    expect(await screen.findByText('12 Elm St')).toBeInTheDocument();
    recent.use(main, 'Location');
    expect(await screen.findByText('100 Main St')).toBeInTheDocument();
    expect(noted).toHaveBeenCalledExactlyOnceWith('Location', 'main', 'Used');
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(await screen.findByText('12 Elm St')).toBeInTheDocument();
    expect(values).toEqual(['main', 'home']);
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
  });

  it('given to the closed part the field stands in, is put as the field opens, with its Undo', async () => {
    show({ start: 'home', startWith: main });
    expect(await screen.findByText('100 Main St')).toBeInTheDocument();
    expect(noted).toHaveBeenCalledExactlyOnceWith('Location', 'main', 'Used');
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(await screen.findByText('12 Elm St')).toBeInTheDocument();
    expect(values).toEqual(['main', 'home']);
  });

  it('is offered no Undo once another was chosen, which is noted too', async () => {
    const { recent } = show();
    recent.use(main, 'Location');
    await waitFor(() => expect(screen.getByRole('group', { name: 'Location' })).toHaveFocus());
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    await userEvent.type(screen.getByRole('combobox'), 'Main');
    await userEvent.click(await screen.findByRole('option', { name: /100 Main St/ }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull());
    expect(values).toEqual(['main', 'found']);
    expect(noted.mock.calls).toEqual([
      ['Location', 'main', 'Used'],
      ['Location', 'found', 'Used'],
    ]);
  });

  it('changes nothing where it is the location already, and says so until the next key', async () => {
    const { recent } = show({ start: 'main' });
    recent.use(main, 'Location');
    await waitFor(() => expect(screen.getAllByText('Location is already 100 Main St.')).toHaveLength(2));
    expect(values).toEqual([]);
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    await userEvent.keyboard('{Tab}');
    expect(screen.getAllByText('Location is already 100 Main St.')).toHaveLength(1);
  });

  it('is not taken in a dialog, or by a role that cannot read locations', () => {
    expect(show({ takesRecent: false }).recent.offers('place')).toEqual([]);
    expect(show({ canRead: false }).recent.offers('place')).toEqual([]);
  });
});
