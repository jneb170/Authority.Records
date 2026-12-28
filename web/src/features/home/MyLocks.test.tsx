// Release on the home page's open locks: it sends the record's own release route for the record's type, takes the lock
// off the list once the server agrees, and shows the server's refusal when it does not.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';

const delete_ = vi.fn();
let locks: unknown[] = [];

vi.mock('../../api/client', async (original) => {
  const actual = await original<typeof import('../../api/client')>();
  return {
    ...actual,
    api: { ...actual.api, DELETE: (...args: unknown[]) => delete_(...args) },
    unwrap: async (call: () => Promise<{ data?: unknown; error?: unknown }>) => {
      const r = await call();
      if (r.error) throw r.error;
      return r.data;
    },
  };
});
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    myLocksQuery: { ...actual.myLocksQuery, queryFn: () => Promise.resolve({ locks }) },
  };
});

import { MyLocks } from './MyLocks';

const arrest = {
  recordType: 'Arrest',
  recordId: 'a1',
  recordNumber: 5,
  identifier: '26-A-5',
  description: null,
  status: 'Draft',
  lockedAtUtc: '2026-11-27T15:00:00',
  expiresAtUtc: '2026-11-27T15:30:00',
};

let client: QueryClient;
function mount() {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <MyLocks timeZone="America/Chicago" clock="24h" />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  delete_.mockReset();
  locks = [arrest];
});

describe('releasing an open lock', () => {
  it("sends the record type's own release route and lists the lock no more once it is gone", async () => {
    delete_.mockImplementation(() => {
      locks = [];
      return Promise.resolve({ data: undefined });
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Release lock on Arrest 26-A-5' }));
    expect(delete_).toHaveBeenCalledWith('/api/v1/arrests/{id}/lock', { params: { path: { id: 'a1' } } });
    // The pressed button went with its row: the section says what is left, and holds the focus.
    expect(await screen.findByText('No open locks.')).toHaveFocus();
    expect(screen.queryByRole('list', { name: 'My open locks' })).toBeNull();
  });

  it('leaves the focus alone when a lock kept after a release lapses later', async () => {
    const other = { ...arrest, recordId: 'a2', identifier: '26-A-6' };
    locks = [arrest, other];
    delete_.mockImplementation(() => {
      locks = [other];
      return Promise.resolve({ data: undefined });
    });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Release lock on Arrest 26-A-5' }));
    await waitFor(() => expect(screen.queryByRole('link', { name: '26-A-5' })).toBeNull());
    locks = [];
    await act(() => client.invalidateQueries());
    await waitFor(() => expect(screen.queryByRole('heading', { name: 'My open locks' })).toBeNull());
  });

  it("shows the server's refusal and keeps the lock listed", async () => {
    delete_.mockResolvedValue({ error: new Error('refused') });
    mount();
    await userEvent.click(await screen.findByRole('button', { name: 'Release lock on Arrest 26-A-5' }));
    await waitFor(() => expect(screen.getByRole('alert')).toBeInTheDocument());
    expect(screen.getByRole('link', { name: '26-A-5' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Release lock on Arrest 26-A-5' })).toBeEnabled();
  });

  it.each([
    ['Location', 'locations', true],
    ['Narrative', 'narratives', false],
    ['PropertyItem', 'property', true],
    ['Vehicle', 'vehicles', true],
    ['ProtectionOrder', 'protection-orders', true],
    ['Warrant', 'warrants', true],
    ['FieldContact', 'field-contacts', true],
  ])(
    'releases a %s lock through its own route and links only where the record has a screen',
    async (recordType, area, linked) => {
      locks = [{ ...arrest, recordType, recordId: 'r1', identifier: 'ID-1' }];
      delete_.mockResolvedValue({ data: undefined });
      mount();
      expect(await screen.findByText('ID-1')).toBeInTheDocument();
      expect(screen.queryByRole('link', { name: 'ID-1' }) !== null).toBe(linked);
      await userEvent.click(screen.getByRole('button', { name: /^Release lock on/ }));
      expect(delete_).toHaveBeenCalledWith(`/api/v1/${area}/{id}/lock`, { params: { path: { id: 'r1' } } });
    },
  );
});
