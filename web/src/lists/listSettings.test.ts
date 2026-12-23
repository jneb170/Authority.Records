// What a list starts with (roadmap 3.11 PR 9b): the person's filter goes into a bare address, and only there; what was asked for in
// the address or typed stays, and so does a filter they took off.
import { onlineManager, QueryClient } from '@tanstack/react-query';
import { isRedirect } from '@tanstack/react-router';
import { mySettingsQuery } from '../api/mySettings';
import { mySettingsOf, type Said } from '../test/mySettings';
import { hiddenColumns, openList, showsStart, startingFilter } from './listSettings';
import type { RecordListId } from './recordLists';

/** Where opening the list goes instead, or undefined when it opens as it was asked for. */
async function open(id: RecordListId, said: Record<string, Said>, search: object = {}, state: object = {}) {
  const client = new QueryClient();
  client.setQueryData(mySettingsQuery.queryKey, mySettingsOf(said));
  try {
    await openList(client, { pathname: `/${id}`, search, state: state as never }, id);
    return undefined;
  } catch (thrown) {
    if (!isRedirect(thrown)) throw thrown;
    return thrown.options as unknown as { to: string; search: object; state: object; replace: boolean };
  }
}

const open_ = { IncidentListFilter: 'Open' };

describe('opening a list', () => {
  it('goes on to the filter the person starts with, in place of the bare address', async () => {
    const to = await open('incidents', open_, { sort: 'created', page: 3 });
    expect(to).toMatchObject({ to: '/incidents', search: { sort: 'created', status: 'Open' }, replace: true });
    expect((to?.search as { page?: number }).page).toBeUndefined();
  });

  it('opens as it is for somebody who chose none', async () => {
    expect(await open('incidents', {})).toBeUndefined();
    expect(await open('names', {})).toBeUndefined();
  });

  it.each([
    ['a filter in the address', 'incidents', open_, { status: 'Closed' }, {}],
    ['another filter in the address', 'incidents', open_, { from: '2026-12-01' }, {}],
    ['the deleted list', 'incidents', open_, { deleted: true }, {}],
    ['a filter that is false', 'calls', { CallListFilter: 'Mine' }, { hasReport: false }, {}],
    ['a filter taken off', 'incidents', open_, { everything: true }, {}],
    ['something typed', 'arrests', { ArrestListFilter: 'Open' }, {}, { typedSearch: { arrests: { q: 'Garcia' } } }],
    ['a typed description', 'citations', { CitationListFilter: 'Issued' }, {}, { citationDescription: 'speeding' }],
  ] as const)('leaves %s', async (_, id, said, search, state) => {
    expect(await open(id, said, search, state)).toBeUndefined();
  });

  it('does not take what was typed in another list, or nothing typed, for a search', async () => {
    const state = { typedSearch: { names: { q: 'Garcia' }, arrests: { q: undefined } } };
    expect(await open('arrests', { ArrestListFilter: 'Open' }, {}, state)).toMatchObject({
      search: { status: 'Open' },
    });
  });

  it('takes along what another page left for the list, and not the entry it was left in', async () => {
    const deleted = { id: 'c', recordNumber: 12 };
    const to = await open(
      'citations',
      { CitationListFilter: 'Pending' },
      {},
      { citationDeleted: deleted, key: 'a', __TSR_index: 4 },
    );
    expect(to?.state).toEqual({ citationDeleted: deleted });
  });

  it('opens the standard list when the settings cannot be read', async () => {
    const client = new QueryClient();
    vi.spyOn(globalThis, 'fetch').mockRejectedValue(new TypeError('offline'));
    await expect(
      openList(client, { pathname: '/incidents', search: {}, state: {} as never }, 'incidents'),
    ).resolves.toBeUndefined();
    vi.restoreAllMocks();
  });

  it('does not wait for the browser to be online again', async () => {
    const client = new QueryClient();
    vi.spyOn(globalThis, 'fetch').mockRejectedValue(new TypeError('offline'));
    onlineManager.setOnline(false);
    try {
      await expect(
        openList(client, { pathname: '/incidents', search: {}, state: {} as never }, 'incidents'),
      ).resolves.toBeUndefined();
    } finally {
      onlineManager.setOnline(true);
      vi.restoreAllMocks();
    }
  });
});

it('takes only the columns the list lets people leave out', () => {
  const mine = mySettingsOf({ WarrantListColumns: 'received,cautions,gone' });
  expect([...hiddenColumns(mine, 'warrants')]).toEqual(['received']);
  expect(hiddenColumns(mine, 'incidents').size).toBe(0);
  expect(hiddenColumns(undefined, 'warrants').size).toBe(0);
});

it('knows whether the starting filter is on, whatever was added to it', () => {
  const start = startingFilter(mySettingsOf({ CallListFilter: 'ReportNeeded' }), 'calls');
  expect(start?.label).toBe('Needs a report, has none');
  expect(showsStart(start, { need: 'Needed', hasReport: false, from: '2026-12-01' })).toBe(true);
  expect(showsStart(start, { need: 'Needed' })).toBe(false);
  expect(showsStart(undefined, {})).toBe(false);
});
