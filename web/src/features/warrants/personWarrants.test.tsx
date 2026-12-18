// Where an officer meets the person (Documents/specs/1.16-warrants.md, D29, PR 6): the name profile's section, the name
// list's marker and the arrest form's warning, with the session and the HTTP client replaced. Each shows only to a reader
// of warrants and names and asks nothing otherwise; the cautions come first; a restricted notice is its sentence alone,
// with no link and no action; and only a finalized arrest of the person offers to serve a warrant (the server decides).
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { WarrantOnName } from './api';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
}));
const user = { userId: 'me', permissions: [] as string[] };
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      ambiguousLocalTime: 'AssumeDaylight',
      nonexistentLocalTime: 'ShiftForward',
    },
    error: null,
  }),
}));

/** What the API answers, by path; every call is kept, so a test can say nothing was asked. */
const answers = new Map<string, unknown>();
const sent: { method: string; path: string; init: unknown }[] = [];
const reply = (method: string) => (path: string, init: unknown) => {
  sent.push({ method, path, init });
  const answer = answers.get(`${method} ${path}`);
  if (answer instanceof Error) return Promise.reject(answer);
  const data = typeof answer === 'function' ? (answer as (i: unknown) => unknown)(init) : answer;
  return Promise.resolve({ data, response: new Response(null, { status: method === 'POST' ? 201 : 200 }) });
};
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  api: { GET: reply('GET'), POST: reply('POST'), PUT: reply('PUT'), DELETE: reply('DELETE') },
}));

const { WarrantsOnName, checkFailed, noWarrantShown } = await import('./WarrantsOnName');
const { WarrantMarker, useWarrantMarkers } = await import('./WarrantMarker');
const { ArrestWarrants, servicePreset } = await import('./ArrestWarrants');
const { warrantMarkersQuery } = await import('./api');
const { aWarrant, options } = await import('./testWarrant');
const { ApiProblem } = await import('../../api/problems');
/** A server error: ProblemMessage titles it in its own words, so what a warrant check must say is said beside it. */
const serverError = () =>
  new ApiProblem(500, { status: 500, code: 'server-error', title: 'Server error', traceId: '00-trace' });

const reader = ['warrant.read', 'name.read'];
const officer = [...reader, 'warrant.serve', 'arrest.read'];

function mount(children: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

const active = (overrides: Partial<WarrantOnName> = {}): WarrantOnName => ({
  id: 'w1',
  recordNumber: 60012,
  restricted: false,
  isSealed: false,
  status: 'Active',
  isActive: true,
  statusSentence:
    "Active warrant. Entry not yet checked against the warrant. Per this agency's records: confirm before acting.",
  typeLabel: 'Capias pro fine',
  warrantNumber: 'CPF-2026-0042',
  issuingCourtName: 'Municipal Court',
  issuedOn: '2026-11-02',
  cautions: [{ cautionId: 'k1', value: '00', label: 'Armed and dangerous', isNcicCode: true }],
  offenses: ['Failure to appear'],
  bond: { kind: 'Amount', amount: 1500, bondTypeId: 'b1', bondTypeLabel: 'Cash or surety', note: null },
  extraditionDescription: 'No extradition: in-state pickup only',
  level: 'Misdemeanor',
  ...overrides,
});
const restricted: WarrantOnName = {
  id: null,
  recordNumber: null,
  restricted: true,
  isSealed: false,
  status: 'Active',
  isActive: true,
  statusSentence:
    "Restricted warrant on file: do not release; contact the warrants unit. Per this agency's records: confirm before acting.",
  typeLabel: null,
  warrantNumber: null,
  issuingCourtName: null,
  issuedOn: null,
  cautions: [],
  offenses: [],
  bond: null,
  extraditionDescription: null,
  level: null,
};
const served = active({
  id: 'w0',
  recordNumber: 60009,
  status: 'Served',
  isActive: false,
  statusSentence: "Served: no longer active. Per this agency's records: confirm before acting.",
  cautions: [],
});

beforeEach(() => {
  answers.clear();
  sent.length = 0;
  user.permissions = [];
});

describe('the name profile section', () => {
  it('is not there, and asks nothing, without warrant.read or without name.read', async () => {
    answers.set('GET /api/v1/names/{id}/warrants', [active()]);
    for (const permissions of [['name.read'], ['warrant.read']]) {
      user.permissions = permissions;
      const { container, unmount } = mount(<WarrantsOnName nameId="n1" />);
      expect(container).toBeEmptyDOMElement();
      unmount();
    }
    await new Promise((r) => setTimeout(r, 0));
    expect(sent).toEqual([]);
  });

  it('shows each active warrant with its cautions before its sentence, a restricted notice alone, and folds the closed', async () => {
    user.permissions = reader;
    answers.set('GET /api/v1/names/{id}/warrants', [restricted, active(), served]);
    const { container } = mount(<WarrantsOnName nameId="n1" />);

    const section = await screen.findByRole('region', { name: 'Warrants' });
    const headings = (await within(section).findAllByRole('heading', { level: 3 })).map((h) => h.textContent);
    expect(headings).toEqual(['Restricted warrant on file', 'Active warrant']);
    const [notice, warrant] = within(section).getAllByRole('listitem').slice(0, 2) as [HTMLElement, HTMLElement];
    // The restricted notice: its sentence, and nothing that names or links the warrant (D21).
    expect(notice).toHaveTextContent(restricted.statusSentence);
    expect(within(notice).queryByRole('link')).toBeNull();
    expect(notice.textContent).not.toMatch(/#|Bond|Offense/);
    // The active one: the cautions first, then the sentence, then the facts.
    const text = warrant.textContent ?? '';
    expect(text.indexOf('Armed and dangerous (CMC 00)')).toBeLessThan(text.indexOf('Entry not yet checked'));
    expect(text.indexOf('Entry not yet checked')).toBeLessThan(text.indexOf('Warrant #60012'));
    expect(within(warrant).getByRole('link', { name: 'Warrant #60012' })).toBeInTheDocument();
    expect(warrant).toHaveTextContent('$1,500.00 cash or surety');
    expect(warrant).toHaveTextContent('No extradition: in-state pickup only');
    // The closed one, folded.
    expect(within(section).getByText('1 closed warrant').closest('details')).not.toHaveAttribute('open');
    expect(sent).toEqual([expect.objectContaining({ method: 'GET', path: '/api/v1/names/{id}/warrants' })]);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('tells a reader of sealed warrants which of them is sealed', async () => {
    user.permissions = [...reader, 'warrant.confidential'];
    answers.set('GET /api/v1/names/{id}/warrants', [
      active({ isSealed: true }),
      active({ id: 'w2', recordNumber: 60013 }),
    ]);
    mount(<WarrantsOnName nameId="n1" />);
    const section = await screen.findByRole('region', { name: 'Warrants' });
    const headings = (await within(section).findAllByRole('heading', { level: 3 })).map((h) => h.textContent);
    expect(headings).toEqual(['Active warrant (sealed)', 'Active warrant']);
  });

  it('marks a closed sealed warrant as sealed in the fold', async () => {
    user.permissions = [...reader, 'warrant.confidential'];
    answers.set('GET /api/v1/names/{id}/warrants', [{ ...served, isSealed: true }]);
    mount(<WarrantsOnName nameId="n1" />);
    const fold = (await screen.findByText('1 closed warrant')).closest('details') as HTMLElement;
    expect(within(fold).getByText('Sealed')).toBeInTheDocument();
  });

  // The server sends one restricted item at most; the screen would still show one were there more.
  it('shows one restricted notice however many sealed warrants stand behind it, and no count of them', async () => {
    user.permissions = reader;
    answers.set('GET /api/v1/names/{id}/warrants', [restricted, restricted, active()]);
    mount(<WarrantsOnName nameId="n1" />);
    const section = await screen.findByRole('region', { name: 'Warrants' });
    const headings = (await within(section).findAllByRole('heading', { level: 3 })).map((h) => h.textContent);
    expect(headings).toEqual(['Restricted warrant on file', 'Active warrant']);
  });

  it('says the same sentence whatever is hidden when no active warrant is shown', async () => {
    user.permissions = reader;
    answers.set('GET /api/v1/names/{id}/warrants', [served]);
    mount(<WarrantsOnName nameId="n1" />);
    expect(await screen.findByText(noWarrantShown)).toBeInTheDocument();
    expect(screen.getByText('1 closed warrant')).toBeInTheDocument();
  });

  it('on a record merged away, asks nothing and sends the reader to the name it was merged into', async () => {
    user.permissions = reader;
    answers.set('GET /api/v1/names/{id}/warrants', []);
    mount(<WarrantsOnName nameId="n1" merged mergedIntoNameId="n9" />);
    expect(await screen.findByText(/This record was merged away/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open the name it was merged into to see them.' })).toBeInTheDocument();
    expect(screen.queryByText(noWarrantShown)).toBeNull();
    await new Promise((r) => setTimeout(r, 0));
    expect(sent).toEqual([]);
  });

  it('never takes a failed read for none, and says to confirm whatever the error', async () => {
    user.permissions = reader;
    answers.set('GET /api/v1/names/{id}/warrants', new Error('offline'));
    const offline = mount(<WarrantsOnName nameId="n1" />);
    expect(await screen.findByText(/Could not load the warrants on this person/)).toBeInTheDocument();
    expect(screen.getByText(checkFailed)).toBeInTheDocument();
    expect(screen.queryByText(noWarrantShown)).toBeNull();
    offline.unmount();

    answers.set('GET /api/v1/names/{id}/warrants', serverError());
    mount(<WarrantsOnName nameId="n1" />);
    expect(await screen.findByRole('alert')).toHaveTextContent(checkFailed);
    expect(screen.queryByText(noWarrantShown)).toBeNull();
  });
});

describe('the name list marker', () => {
  function Markers({ ids }: { ids: string[] }) {
    const { markers } = useWarrantMarkers(ids);
    return (
      <ul>
        {ids.map((id) => (
          <li key={id}>
            {id}
            <WarrantMarker marker={markers.get(id)} />
          </li>
        ))}
      </ul>
    );
  }

  it('marks each name with its active or restricted warrants, in words', async () => {
    user.permissions = reader;
    answers.set('POST /api/v1/warrants/active-for-names', [
      { nameId: 'n1', activeCount: 1, restricted: false },
      { nameId: 'n2', activeCount: 2, restricted: true },
      { nameId: 'n3', activeCount: 0, restricted: true },
    ]);
    mount(<Markers ids={['n1', 'n2', 'n3', 'n4']} />);
    const rows = await screen.findAllByRole('listitem');
    await waitFor(() => expect(rows[0]).toHaveTextContent('n1Active warrant'));
    expect(rows[1]).toHaveTextContent('n22 active warrants Restricted warrant on file');
    expect(rows[2]).toHaveTextContent('n3Restricted warrant on file');
    expect(rows[3]).toHaveTextContent(/^n4$/);
  });

  it('says the names are being checked until the markers arrive, so a row without one is not taken for none', async () => {
    user.permissions = reader;
    let answer: (v: unknown) => void = () => undefined;
    answers.set('POST /api/v1/warrants/active-for-names', () => new Promise((r) => (answer = r)));
    function Checking() {
      const { checking } = useWarrantMarkers(['n1']);
      return <p>{checking ? 'checking' : 'checked'}</p>;
    }
    mount(<Checking />);
    expect(await screen.findByText('checking')).toBeInTheDocument();
    answer([]);
    expect(await screen.findByText('checked')).toBeInTheDocument();
  });

  it('asks once for the same names in another order', async () => {
    user.permissions = reader;
    answers.set('POST /api/v1/warrants/active-for-names', []);
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = render(
      <QueryClientProvider client={client}>
        <Markers ids={['n2', 'n1']} />
      </QueryClientProvider>,
    );
    await waitFor(() => expect(sent).toHaveLength(1));
    view.rerender(
      <QueryClientProvider client={client}>
        <Markers ids={['n1', 'n2']} />
      </QueryClientProvider>,
    );
    await new Promise((r) => setTimeout(r, 0));
    expect(sent).toHaveLength(1);
    expect((sent[0]?.init as { body: { nameIds: string[] } }).body.nameIds).toEqual(['n1', 'n2']);
  });

  it('asks nothing of a user who may not read warrants', async () => {
    user.permissions = ['name.read'];
    mount(<Markers ids={['n1']} />);
    await new Promise((r) => setTimeout(r, 0));
    expect(sent).toEqual([]);
  });

  it('asks in batches of a hundred names, in the body, never the URL', async () => {
    answers.set('POST /api/v1/warrants/active-for-names', (init: { body: { nameIds: string[] } }) =>
      init.body.nameIds.includes('id-150') ? [{ nameId: 'id-150', activeCount: 1, restricted: false }] : [],
    );
    const ids = Array.from({ length: 200 }, (_, i) => `id-${i}`);
    const query = warrantMarkersQuery(ids);
    const markers = await (query.queryFn as (c: { signal: AbortSignal }) => Promise<unknown>)({
      signal: new AbortController().signal,
    });
    expect(markers).toEqual([{ nameId: 'id-150', activeCount: 1, restricted: false }]);
    expect(sent.map((s) => (s.init as { body: { nameIds: string[] } }).body.nameIds.length)).toEqual([100, 100]);
  });
});

describe('the arrest form warning', () => {
  const arrest = {
    id: 'a1',
    recordNumber: 30009,
    isFinalized: true,
    nameId: 'n1',
    arrestedAtUtc: '2026-11-20T20:30:00',
    arrestedAtTimeUnknown: false,
  };

  it('shows nothing before an arrestee is chosen, and asks nothing without warrant.read', async () => {
    user.permissions = officer;
    const { container, unmount } = mount(<ArrestWarrants nameId={undefined} />);
    expect(container).toBeEmptyDOMElement();
    unmount();
    user.permissions = ['name.read', 'arrest.read'];
    const second = mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    expect(second.container).toBeEmptyDOMElement();
    await new Promise((r) => setTimeout(r, 0));
    expect(sent).toEqual([]);
  });

  it('warns on the new arrest, cautions first, and says the warrant is served from the finalized arrest', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [active()]);
    mount(<ArrestWarrants nameId="n1" />);
    expect(await screen.findByRole('heading', { name: 'Active warrant' })).toBeInTheDocument();
    expect(screen.getByText(/Armed and dangerous \(CMC 00\)/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Serve warrant/ })).toBeNull();
    expect(screen.getByText(/Once the arrest is created and finalized/)).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('An active warrant on file for the arrestee.');
  });

  it("warns on a citation's defendant in the defendant's words, and never speaks of serving with an arrest", async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [active()]);
    mount(<ArrestWarrants nameId="n1" subject="defendant" />);
    expect(await screen.findByRole('heading', { name: 'Active warrant' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Warrants on the defendant' })).toBeInTheDocument();
    expect(screen.queryByText(/Once the arrest is created and finalized/)).toBeNull();
    expect(screen.queryByRole('button', { name: /^Serve warrant/ })).toBeNull();
    expect(screen.getByRole('status')).toHaveTextContent('An active warrant on file for the defendant.');
  });

  it('offers to serve only from a finalized arrest of the person, to a holder of warrant.serve, never for a restricted notice', async () => {
    answers.set('GET /api/v1/names/{id}/warrants', [restricted, active()]);
    answers.set('GET /api/v1/arrests/{id}/warrants', []);
    const serve = () => screen.queryAllByRole('button', { name: /^Serve warrant #\d+ with this arrest$/ });

    user.permissions = officer;
    const finalized = mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    await screen.findByRole('heading', { name: 'Active warrant' });
    expect(serve()).toHaveLength(1);
    expect((await axe(finalized.container)).violations).toEqual([]);
    finalized.unmount();

    sent.length = 0;
    const draft = mount(<ArrestWarrants nameId="n1" arrest={{ ...arrest, isFinalized: false }} />);
    await screen.findByRole('heading', { name: 'Active warrant' });
    expect(serve()).toHaveLength(0);
    // A draft or open arrest cannot have served a warrant: the list of what it served is not asked for.
    expect(sent.map((s) => s.path)).toEqual(['/api/v1/names/{id}/warrants']);
    expect(
      screen.getByText('Once this arrest is finalized, each warrant can be served with it here.'),
    ).toBeInTheDocument();
    draft.unmount();

    // Another arrestee staged in Modify: their warrants are shown, but this arrest is not of them.
    const staged = mount(<ArrestWarrants nameId="n2" arrest={arrest} />);
    await screen.findByRole('heading', { name: 'Active warrant' });
    expect(serve()).toHaveLength(0);
    staged.unmount();

    user.permissions = [...reader, 'arrest.read'];
    const noServe = mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    await screen.findByRole('heading', { name: 'Active warrant' });
    expect(serve()).toHaveLength(0);
    noServe.unmount();

    // warrant.serve without arrest.read: the server would not find the arrest (D15).
    user.permissions = [...reader, 'warrant.serve'];
    mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    await screen.findByRole('heading', { name: 'Active warrant' });
    expect(serve()).toHaveLength(0);
  });

  it('tells a screen reader a restricted warrant is on file without counting sealed warrants', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [restricted, restricted]);
    mount(<ArrestWarrants nameId="n1" />);
    await screen.findByRole('heading', { name: 'Restricted warrant on file' });
    expect(screen.getAllByRole('heading', { name: 'Restricted warrant on file' })).toHaveLength(1);
    expect(screen.getByRole('status')).toHaveTextContent(
      /^A restricted warrant is on file: contact the warrants unit\.$/,
    );
  });

  it('serves the warrant with this arrest, at the arrest time, and lists what the arrest served', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [active()]);
    answers.set('GET /api/v1/arrests/{id}/warrants', []);
    answers.set('GET /api/v1/warrants/{id}', aWarrant());
    answers.set('GET /api/v1/warrants/options', options);
    answers.set('POST /api/v1/warrants/{id}/service', { id: 'entry-1' });
    mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    const u = userEvent.setup();

    await u.click(await screen.findByRole('button', { name: 'Serve warrant #60012 with this arrest' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record service' });
    // 20:30 UTC is 14:30 in Chicago on 20 November.
    expect(within(dialog).getByLabelText('Served at, date')).toHaveValue('2026-11-20');
    expect(within(dialog).getByRole('textbox', { name: 'Served at, time' })).toHaveValue('14:30');
    expect(within(dialog).getByLabelText(/Arrest #/)).toHaveValue('30009');

    // What the arrest served is read again with the rest once the service is recorded.
    answers.set('GET /api/v1/names/{id}/warrants', [{ ...active(), status: 'Served', isActive: false }]);
    answers.set('GET /api/v1/arrests/{id}/warrants', [
      { ...aWarrant(), id: 'w1', recordNumber: 60012, status: 'Served', typeLabel: 'Capias pro fine' },
    ]);
    await u.click(within(dialog).getByRole('button', { name: 'Record service' }));

    await waitFor(() =>
      expect(sent).toContainEqual(expect.objectContaining({ method: 'POST', path: '/api/v1/warrants/{id}/service' })),
    );
    const service = sent.find((s) => s.path === '/api/v1/warrants/{id}/service')?.init as {
      params: { path: { id: string } };
      body: Record<string, unknown>;
    };
    expect(service.params.path.id).toBe('w1');
    // The arrest on screen is not read again by its number to find its id.
    expect(sent.some((s) => s.path === '/api/v1/arrests/by-number/{recordNumber}')).toBe(false);
    expect(service.body).toMatchObject({
      method: 'Arrested',
      arrestId: 'a1',
      servedAt: '2026-11-20T14:30:00-06:00',
      byUserId: 'me',
    });
    expect(await screen.findByText('Warrant #60012 is recorded as served by this arrest.')).toBeInTheDocument();
    // The button that opened the dialog is gone: the card's heading has the focus, not the page.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Warrants on the arrestee' })).toHaveFocus());
    expect(await screen.findByRole('heading', { name: 'Served by this arrest' })).toBeInTheDocument();
    // On screen, and said to a screen reader once the check is read again.
    expect(screen.getAllByText(noWarrantShown)).toHaveLength(2);
  });

  it('says a served warrant still in the state file must be cleared there, and never takes a failed read for none', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', []);
    answers.set('GET /api/v1/arrests/{id}/warrants', [
      { ...aWarrant(), id: 'w1', recordNumber: 60012, status: 'Served', attention: ['state-clear-pending'] },
    ]);
    const first = mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    expect(await screen.findByText('State file clear pending')).toBeInTheDocument();
    expect(screen.getByText(/clear it there now, and record the clear on the warrant/)).toBeInTheDocument();
    first.unmount();

    answers.set('GET /api/v1/arrests/{id}/warrants', new Error('offline'));
    mount(<ArrestWarrants nameId={undefined} arrest={arrest} />);
    expect(await screen.findByText(/Could not load the warrants this arrest served/)).toBeInTheDocument();
  });

  it('offers no service from an arrest made before the warrant was issued, and says why', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [active({ issuedOn: '2026-11-25' })]);
    answers.set('GET /api/v1/arrests/{id}/warrants', []);
    // 20 November: more than a day before the warrant was issued (the server refuses it, D15).
    mount(<ArrestWarrants nameId="n1" arrest={arrest} />);
    expect(await screen.findByText(/This arrest was made before warrant #60012 was issued/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Serve warrant/ })).toBeNull();
  });

  it('says to confirm when the arrestee’s warrants cannot be read, whatever the error', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', serverError());
    mount(<ArrestWarrants nameId="n1" />);
    expect(await screen.findByRole('alert')).toHaveTextContent(checkFailed);
    expect(screen.queryByText(noWarrantShown)).toBeNull();
  });

  it('serves at the arrest’s own one of a repeated hour, whatever the agency assumes for a typed time', async () => {
    user.permissions = officer;
    answers.set('GET /api/v1/names/{id}/warrants', [active({ issuedOn: '2026-10-30' })]);
    answers.set('GET /api/v1/arrests/{id}/warrants', []);
    answers.set('GET /api/v1/warrants/{id}', aWarrant());
    answers.set('GET /api/v1/warrants/options', options);
    answers.set('POST /api/v1/warrants/{id}/service', { id: 'entry-1' });
    // The second 01:30 of 1 November 2026 in Chicago (07:30 UTC); the agency assumes daylight time (the first).
    mount(<ArrestWarrants nameId="n1" arrest={{ ...arrest, arrestedAtUtc: '2026-11-01T07:30:00' }} />);
    const u = userEvent.setup();
    await u.click(await screen.findByRole('button', { name: 'Serve warrant #60012 with this arrest' }));
    const dialog = await screen.findByRole('dialog', { name: 'Record service' });
    expect(within(dialog).getByRole('button', { name: /The second/ })).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Record service' }));
    await waitFor(() =>
      expect(sent).toContainEqual(expect.objectContaining({ method: 'POST', path: '/api/v1/warrants/{id}/service' })),
    );
    const service = sent.find((s) => s.path === '/api/v1/warrants/{id}/service')?.init as {
      body: Record<string, unknown>;
    };
    expect(service.body.servedAt).toBe('2026-11-01T01:30:00-06:00');
  });

  it('opens the service on the one of a repeated hour the arrest was made in', () => {
    // 1 November 2026, 01:30 in Chicago happens twice: 06:30 UTC (daylight time), then 07:30 UTC (standard time).
    const at = (utc: string) => servicePreset({ ...arrest, arrestedAtUtc: utc }, 'America/Chicago');
    expect(at('2026-11-01T06:30:00')).toMatchObject({ servedAt: '2026-11-01T01:30', servedAtChoice: 'earlier' });
    expect(at('2026-11-01T07:30:00')).toMatchObject({ servedAt: '2026-11-01T01:30', servedAtChoice: 'later' });
    expect(at('2026-11-20T20:30:00')).not.toHaveProperty('servedAtChoice');
  });

  it('opens the service at the time it is opened when the arrest time is not known', () => {
    expect(servicePreset({ ...arrest, arrestedAtTimeUnknown: true }, 'America/Chicago')).toEqual({
      method: 'Arrested',
      arrest: '30009',
    });
  });
});
