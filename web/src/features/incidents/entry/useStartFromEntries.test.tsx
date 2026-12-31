// When a draft's first narrative may start from its entries (roadmap 4.13, entry by type, E18, rule 7). The sentences
// themselves are savedEntries.test.ts's.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { beforeEach, expect, it, vi } from 'vitest';
import type { AgencySettings } from '../../../api/agency';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';
import { emptyNibrs } from '../nibrs/testLists';
import { useStartFromEntries } from './useStartFromEntries';

const reads = vi.fn();
let types: { id: string; sentencesStartNarrative: boolean }[];
const read = (name: string, answer: () => unknown) => ({
  queryKey: [name],
  queryFn: () => {
    reads(name);
    return answer();
  },
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  get entryChoicesQuery() {
    return read('types', () => ({ types }));
  },
}));
vi.mock('../people', async (original) => ({
  ...(await original<typeof import('../people')>()),
  incidentPersonsQuery: () =>
    read('people', () => ({
      people: [
        {
          roleValue: 'ReportingParty',
          nameId: 'n1',
          snapshot: { displayName: 'Rivera, Ana', firstName: 'Ana', middleName: null, lastOrBusinessName: 'Rivera' },
        },
      ],
      arrestees: [],
    })),
}));
vi.mock('../../property/api', async (original) => ({
  ...(await original<typeof import('../../property/api')>()),
  incidentPropertyQuery: () =>
    read('property', () => [
      { roleValue: '7', propertyDescriptionCode: '07', propertyDescriptionLabel: 'Computer', make: 'Dell', value: 900 },
    ]),
}));
vi.mock('../nibrs/api', async (original) => ({
  ...(await original<typeof import('../nibrs/api')>()),
  incidentNibrsQuery: () => read('nibrs', () => emptyNibrs()),
}));
vi.mock('../../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../../api/lookups')>()),
  locationQuery: () => read('place', () => ({ kind: 'Address', streetLine: '100 Main St', streets: '100 Main St' })),
}));

const draft = {
  id: 'inc-1',
  status: 'Draft',
  isDeleted: false,
  locationId: 'loc-1',
  occurredOn: '2026-12-24T02:00:00Z',
  occurredTo: '2026-12-24T13:30:00Z',
  entryType: { id: 'type-1', name: 'Vehicle burglary', pattern: 'VehicleBurglary' },
} as unknown as Incident;
const mayRead = ['records.read', 'property.read', 'location.read'];
const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;

interface Asked {
  incident?: Incident;
  permissions?: string[];
  editing?: boolean;
}
let client: QueryClient;
function offered({ incident = draft, permissions = mayRead, editing = true }: Asked = {}) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const user = { userId: 'me', permissions, roles: [] } as unknown as CurrentUser;
  return renderHook(() => useStartFromEntries(incident, user, settings, editing), {
    wrapper: ({ children }: { children: ReactNode }) => (
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    ),
  }).result;
}

beforeEach(() => {
  reads.mockReset();
  types = [{ id: 'type-1', sentencesStartNarrative: true }];
});

it('makes the sentences from the report once everything they rest on was read', async () => {
  const start = offered();
  expect(start.current).toBeUndefined();
  await waitFor(() => expect(start.current).toBeDefined());
  expect(start.current).toMatchObject({ label: 'Start from the entries', alone: 'Add what you saw and did.' });
  expect(start.current?.text).toMatch(
    /^Ana Rivera reported that a Dell \(computer\) was taken from a vehicle parked at 100 Main St/,
  );
  expect(reads.mock.calls.flat().sort()).toEqual(['nibrs', 'people', 'place', 'property', 'types']);
});

it.each<[string, Asked]>([
  ['the report is only read', { editing: false }],
  ['the report is past Draft', { incident: { ...draft, status: 'Open' } as Incident }],
  ['it has no type', { incident: { ...draft, entryType: null } as Incident }],
  [
    'its type is of another kind',
    { incident: { ...draft, entryType: { ...draft.entryType, pattern: 'FoundProperty' } } as Incident },
  ],
  ...mayRead.map(
    (missing) =>
      [`the user lacks ${missing}`, { permissions: mayRead.filter((p) => p !== missing) }] satisfies [string, Asked],
  ),
])('is not offered, and reads nothing for it, where %s', async (_, options) => {
  const start = offered(options);
  await Promise.resolve();
  expect(start.current).toBeUndefined();
  expect(reads).not.toHaveBeenCalled();
});

it.each<[string, typeof types]>([
  ['its type starts no narrative', [{ id: 'type-1', sentencesStartNarrative: false }]],
  ['its type was switched off since', []],
])('is not offered where %s', async (_, now) => {
  types = now;
  const start = offered();
  // Until the types are read and drawn nothing is offered, whatever they say; after that the other reads would go at once.
  await waitFor(() => expect(client.getQueryData(['types'])).toBeDefined());
  await act(() => new Promise((drawn) => setTimeout(drawn)));
  expect(start.current).toBeUndefined();
  expect(reads.mock.calls.flat()).toEqual(['types']);
});
