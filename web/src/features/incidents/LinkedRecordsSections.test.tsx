// The report's arrests and citations: the rows the server lists, each opening its record; "Add" offered only where
// the server would take the link; lock holders named only with records.read. The API reads are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import type { CurrentUser } from '../../auth/session';
import type { Incident, LinkedArrest, LinkedCitation } from './api';
import { IncidentArrestsSection, IncidentCitationsSection, linkRefusal } from './LinkedRecordsSections';

let arrests: LinkedArrest[] = [];
let citations: LinkedCitation[] = [];
const namesAsked = vi.fn();
const arrestsAsked = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, search }: { children: ReactNode; to: string; search?: { incident?: string } }) => (
    <a href={`/app${to}${search?.incident ? `?incident=${search.incident}` : ''}`}>{children}</a>
  ),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentArrestsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'arrests'],
    queryFn: () => {
      arrestsAsked(id);
      return Promise.resolve(arrests);
    },
  }),
  incidentCitationsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'citations'],
    queryFn: () => Promise.resolve(citations),
  }),
}));
vi.mock('../../api/users', () => ({
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => {
      namesAsked(ids);
      return Promise.resolve({ u2: 'D. Reyes' });
    },
    enabled: ids.length > 0,
  }),
}));

const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const incident = (over: Partial<Incident> = {}) =>
  ({
    id: 'inc-1',
    recordNumber: 10007,
    status: 'Open',
    isDeleted: false,
    isVoided: false,
    reviewStatus: 'NotSubmitted',
    ...over,
  }) as Incident;
const arrest = (over: Partial<LinkedArrest> = {}) =>
  ({
    id: 'arr-1',
    arrestNum: 'A-26-0001',
    suspectName: 'Jason Kim',
    arrestedAt: '2026-11-26T19:40:00',
    arrestedAtZone: 'CST',
    arrestedAtTimeUnknown: false,
    status: 'Open',
    isLocked: false,
    lockedByUserId: null,
    ...over,
  }) as LinkedArrest;
const citation = (over: Partial<LinkedCitation> = {}) =>
  ({
    id: 'cit-1',
    citationNum: 'C-26-0009',
    defendantName: 'Ann Lee',
    issueDate: '2026-11-26T20:10:00',
    issuedAtZone: 'CST',
    issuedAtTimeUnknown: false,
    isIssued: true,
    isLocked: false,
    lockedByUserId: null,
    ...over,
  }) as LinkedCitation;

function show(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>);
}

beforeEach(() => {
  arrests = [];
  citations = [];
  namesAsked.mockReset();
  arrestsAsked.mockReset();
});

describe('the arrests on the report', () => {
  it('lists each linked arrest with its suspect, time, status and lock, opening the arrest', async () => {
    arrests = [arrest(), arrest({ id: 'arr-2', arrestNum: 'A-26-0002', isLocked: true, lockedByUserId: 'u2' })];
    show(
      <IncidentArrestsSection
        incident={incident()}
        user={user('arrest.read', 'records.read')}
        settings={settings}
        headingId="sec-arrests"
      />,
    );
    const table = await screen.findByRole('grid', { name: 'Arrests' });
    const first = within(table).getByRole('row', { name: /A-26-0001/ });
    expect(first).toHaveTextContent('Jason Kim');
    expect(first).toHaveTextContent('Nov 26, 2026, 19:40 CST');
    expect(first).toHaveTextContent('Not locked');
    expect(await within(table).findByText('Locked · D. Reyes')).toBeInTheDocument();
    // The row opens the arrest in this app (React Aria renders a row link as data-href).
    expect(first).toHaveAttribute('data-href', '/app/arrests/arr-1');
  });

  it('says when none is linked', async () => {
    show(<IncidentArrestsSection incident={incident()} user={user('arrest.read')} settings={settings} headingId="h" />);
    expect(await screen.findByText('No arrests are linked to this report.')).toBeInTheDocument();
  });

  it('offers Add arrest with arrest.write, starting the arrest from this report', async () => {
    show(
      <IncidentArrestsSection
        incident={incident()}
        user={user('arrest.read', 'arrest.write')}
        settings={settings}
        headingId="h"
      />,
    );
    expect(await screen.findByRole('link', { name: 'Add arrest' })).toHaveAttribute(
      'href',
      '/app/arrests/new?incident=inc-1',
    );
    expect(screen.getByText(/add or change linked records/i)).toBeInTheDocument();
  });

  it('offers no Add arrest without arrest.write', async () => {
    show(<IncidentArrestsSection incident={incident()} user={user('arrest.read')} settings={settings} headingId="h" />);
    await screen.findByText('No arrests are linked to this report.');
    expect(screen.queryByRole('link', { name: 'Add arrest' })).not.toBeInTheDocument();
    expect(screen.queryByText(/add or change linked records/i)).not.toBeInTheDocument();
  });

  it('says why no arrest can be added where the server would refuse the link', async () => {
    show(
      <IncidentArrestsSection
        incident={incident({ isVoided: true })}
        user={user('arrest.read', 'arrest.write')}
        settings={settings}
        headingId="h"
      />,
    );
    expect(await screen.findByText('A voided report takes no new arrests.')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Add arrest' })).not.toBeInTheDocument();
  });

  it('names no lock holder without records.read, and does not ask', async () => {
    arrests = [arrest({ isLocked: true, lockedByUserId: 'u2' })];
    show(<IncidentArrestsSection incident={incident()} user={user('arrest.read')} settings={settings} headingId="h" />);
    const table = await screen.findByRole('grid', { name: 'Arrests' });
    expect(within(table).getByText('Locked')).toBeInTheDocument();
    expect(namesAsked).not.toHaveBeenCalled();
  });

  it('offers Add arrest to a role that may add but not read, with no list and no "none linked"', async () => {
    arrests = [arrest()];
    show(
      <IncidentArrestsSection incident={incident()} user={user('arrest.write')} settings={settings} headingId="h" />,
    );
    expect(screen.getByRole('link', { name: 'Add arrest' })).toBeInTheDocument();
    await new Promise((r) => setTimeout(r, 20));
    expect(arrestsAsked).not.toHaveBeenCalled();
    expect(screen.queryByRole('grid')).not.toBeInTheDocument();
    expect(screen.queryByText(/No arrests/)).not.toBeInTheDocument();
  });

  it('does not read the arrests of a report the cache already knows is deleted', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    client.setQueryData(['incidents', 'detail', 'inc-1'], incident({ isDeleted: true }));
    render(
      <QueryClientProvider client={client}>
        <IncidentArrestsSection incident={incident()} user={user('arrest.read')} settings={settings} headingId="h" />
      </QueryClientProvider>,
    );
    await new Promise((r) => setTimeout(r, 20));
    expect(arrestsAsked).not.toHaveBeenCalled();
  });
});

describe('the citations on the report', () => {
  it('lists each linked citation with its defendant, date and whether it was issued', async () => {
    citations = [citation(), citation({ id: 'cit-2', citationNum: 'C-26-0010', isIssued: false })];
    show(
      <IncidentCitationsSection incident={incident()} user={user('citation.read')} settings={settings} headingId="h" />,
    );
    const table = await screen.findByRole('grid', { name: 'Citations' });
    const first = within(table).getByRole('row', { name: /C-26-0009/ });
    expect(first).toHaveTextContent('Ann Lee');
    expect(first).toHaveTextContent('Nov 26, 2026, 20:10 CST');
    expect(first).toHaveTextContent('Issued');
    expect(within(table).getByRole('row', { name: /C-26-0010/ })).toHaveTextContent('Not yet issued');
  });

  it('offers Add citation with citation.write, starting the citation from this report', async () => {
    show(
      <IncidentCitationsSection
        incident={incident()}
        user={user('citation.read', 'citation.write')}
        settings={settings}
        headingId="h"
      />,
    );
    expect(await screen.findByRole('link', { name: 'Add citation' })).toHaveAttribute(
      'href',
      '/app/citations/new?incident=inc-1',
    );
    expect(screen.getByText(/add or change linked records/i)).toBeInTheDocument();
  });

  it('says a citation waits for the review to be decided', async () => {
    show(
      <IncidentCitationsSection
        incident={incident({ reviewStatus: 'Pending' })}
        user={user('citation.read', 'citation.write')}
        settings={settings}
        headingId="h"
      />,
    );
    expect(
      await screen.findByText('A citation can be added to this report once its review is decided.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /Add citation/ })).not.toBeInTheDocument();
  });
});

describe('the citations on the report, refused or withheld', () => {
  it('offers no Add citation without citation.write', async () => {
    show(
      <IncidentCitationsSection incident={incident()} user={user('citation.read')} settings={settings} headingId="h" />,
    );
    await screen.findByText('No citations are linked to this report.');
    expect(screen.queryByRole('link', { name: /Add citation/ })).not.toBeInTheDocument();
  });

  it('says a voided report takes no new citations', async () => {
    show(
      <IncidentCitationsSection
        incident={incident({ isVoided: true })}
        user={user('citation.read', 'citation.write')}
        settings={settings}
        headingId="h"
      />,
    );
    expect(await screen.findByText('A voided report takes no new citations.')).toBeInTheDocument();
  });
});

describe('linkRefusal', () => {
  it('follows the server: voided and archived take no link, a pending review takes none until decided', () => {
    expect(linkRefusal(incident({ status: 'Archived' }), 'citation')).toBe(
      'An archived report takes no new citations.',
    );
    expect(linkRefusal(incident({ status: 'Closed' }), 'arrest')).toBeUndefined();
    expect(linkRefusal(incident({ reviewStatus: 'Approved' }), 'arrest')).toBeUndefined();
  });
});
