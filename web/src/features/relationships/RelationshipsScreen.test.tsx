// The Relationships screen (classic retirement B3): the source record and its groups as the server sends them, each
// related record a link to its type's by-number route; the empty state told apart for a user who cannot read every
// record type, as the classic panel did; and a record not there (or not theirs to see) as a not-found message. The
// router, the session and the request are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { RecordRelationships } from './api';

const everyType = ['incident.read', 'arrest.read', 'citation.read', 'name.read', 'location.read', 'records.read'];
let user = { userId: 'me', permissions: everyType, switchedOffModules: [] as unknown[] };
let answer: RecordRelationships | ApiProblem;
const asked: unknown[] = [];

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: { recordNumber?: string } }) => (
    <a href={`/app${to.replace('$recordNumber', params?.recordNumber ?? '')}`}>{children}</a>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
  sessionQuery: { queryKey: ['session'], queryFn: () => user },
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  relationshipsQuery: (area: string, recordNumber: number) => ({
    queryKey: ['relationships', area, recordNumber],
    queryFn: () => {
      asked.push([area, recordNumber]);
      if (answer instanceof ApiProblem) throw answer;
      return answer;
    },
    retry: false,
  }),
}));

const { RelationshipsScreen } = await import('./RelationshipsScreen');

const source = {
  recordType: 'Incident',
  recordNumber: 10005,
  title: '2026-000123',
  subtitle: 'Burglary of a habitation',
  navigationUrl: '/app/incidents/by-number/10005',
};

function renderScreen(area: 'incidents' | 'arrests' | 'citations' | 'names' | 'locations', recordNumber: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RelationshipsScreen area={area} recordNumber={recordNumber} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  user = { userId: 'me', permissions: everyType, switchedOffModules: [] };
  asked.length = 0;
});

describe('the Relationships screen', () => {
  it('shows the record and each group, every related record a link to its by-number route', async () => {
    answer = {
      source,
      groups: [
        {
          title: 'Linked Arrests',
          items: [
            {
              recordType: 'Arrest',
              recordNumber: 2001,
              title: 'Arrest #2001',
              subtitle: 'DOE, JOHN',
              navigationUrl: '/app/arrests/by-number/2001',
              relationshipLabel: 'Linked arrest',
            },
          ],
        },
        {
          title: 'Location',
          items: [
            {
              recordType: 'Location',
              recordNumber: 6001,
              title: '100 MAIN ST',
              subtitle: null,
              navigationUrl: '/app/locations/by-number/6001',
              relationshipLabel: null,
            },
            {
              recordType: 'Name',
              recordNumber: 3001,
              title: 'ROE, JANE',
              subtitle: 'Person',
              navigationUrl: '/app/names/by-number/3001',
              relationshipLabel: null,
            },
          ],
        },
      ],
    };
    renderScreen('incidents', '10005');

    expect(
      await screen.findByRole('heading', { level: 1, name: 'Records related to 2026-000123' }),
    ).toBeInTheDocument();
    expect(asked).toEqual([['incidents', 10005]]);
    expect(screen.getByText('Burglary of a habitation')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Back to the incident/ })).toHaveAttribute(
      'href',
      '/app/incidents/by-number/10005',
    );
    const arrests = screen.getByRole('region', { name: /Linked Arrests \(1 record\)/ });
    expect(within(arrests).getByRole('link', { name: 'Arrest #2001' })).toHaveAttribute(
      'href',
      '/app/arrests/by-number/2001',
    );
    expect(within(arrests).getByText('Arrest #2001 · Linked arrest · DOE, JOHN')).toBeInTheDocument();
    const location = screen.getByRole('region', { name: /Location \(2 records\)/ });
    expect(within(location).getByRole('link', { name: '100 MAIN ST' })).toHaveAttribute(
      'href',
      '/app/locations/by-number/6001',
    );
    expect(within(location).getByRole('link', { name: 'ROE, JANE' })).toHaveAttribute(
      'href',
      '/app/names/by-number/3001',
    );
    expect(document.title).toBe('Records related to 2026-000123 — Authority Records');
  });

  it('shows a record type it has no screen for as text, never a link', async () => {
    answer = {
      source,
      groups: [
        {
          title: 'Other',
          items: [
            {
              recordType: 'Warrant',
              recordNumber: 7,
              title: 'W-7',
              subtitle: null,
              navigationUrl: '/x',
              relationshipLabel: null,
            },
          ],
        },
      ],
    };
    renderScreen('incidents', '10005');

    expect(await screen.findByText('W-7')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'W-7' })).toBeNull();
  });

  it('says there are none to a user who reads every record type', async () => {
    answer = { source, groups: [] };
    renderScreen('incidents', '10005');

    expect(await screen.findByRole('heading', { name: 'No direct relationships found' })).toBeInTheDocument();
  });

  it('says only that none can be opened to a user who cannot read every record type', async () => {
    user = { ...user, permissions: everyType.filter((p) => p !== 'arrest.read') };
    answer = { source, groups: [] };
    renderScreen('incidents', '10005');

    expect(await screen.findByRole('heading', { name: 'No linked records you can open' })).toBeInTheDocument();
    expect(screen.queryByText('No direct relationships found')).toBeNull();
  });

  it('answers a record not there, or not the user’s to see, with a not-found message', async () => {
    answer = new ApiProblem(404, { status: 404, title: 'Not found', code: 'not-found', detail: 'No such citation.' });
    renderScreen('citations', '4001');

    expect(await screen.findByText('No such citation.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { level: 1, name: /Records related to/ })).toBeNull();
  });

  it.each(['abc', '0x10', '1234567890123456', '-5'])('does not ask for a number that is not one (%s)', async (n) => {
    answer = { source, groups: [] };
    renderScreen('names', n);

    expect(await screen.findByRole('heading', { level: 1, name: 'Page not found' })).toBeInTheDocument();
    expect(asked).toEqual([]);
  });
});
