// The name profile mounted with its record and the agency settings as fixtures: the router, the session and the API
// are replaced, so this checks what the screen shows from what the API returns.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Name } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: {},
};
const user = { userId: 'me', permissions: ['name.read', 'name.write', 'name.merge', 'records.read'] };
let record: Name;
let historyState: Record<string, unknown> = {};
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({
    children,
    to,
    params,
    search,
  }: {
    children: ReactNode;
    to?: string;
    params?: { nameId?: string; locationId?: string };
    search?: { first?: number };
  }) => (
    <a
      href={
        params?.nameId
          ? `/app/names/${params.nameId}`
          : params?.locationId
            ? `/app/locations/${params.locationId}`
            : to === '/names/merge'
              ? `/app/names/merge?first=${search?.first}`
              : '/app/names'
      }
    >
      {children}
    </a>
  ),
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => navigate,
  useRouterState: ({ select }: { select: (s: { location: { state: Record<string, unknown> } }) => unknown }) =>
    select({ location: { state: historyState } }),
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
// The pin (features/pins, tested there) shows as a marker: which records the screen offers it on.
vi.mock('../pins/PinButton', () => ({
  PinButton: ({ recordId }: { recordId: string }) => <button type="button">Pin {recordId}</button>,
}));
// The files card is the shared section's, tested on its own (components/AttachmentsSection.test.tsx).
vi.mock('../../components/AttachmentsSection', () => ({
  AttachmentsSection: ({ owner }: { owner: { route: string; id: string; isEditing: boolean } }) => (
    <p>
      Files of {owner.route} {owner.id}, {owner.isEditing ? 'changeable' : 'read only'}
    </p>
  ),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
// The name index detail (profile/NameIndexDetail.tsx) has its own tests: here it reads an empty profile.
vi.mock('./profile/profileApi', async (original) => ({
  ...(await original<typeof import('./profile/profileApi')>()),
  nameProfileQuery: (id: string) => ({
    queryKey: ['names', 'profile', id],
    queryFn: () =>
      Promise.resolve({
        nameId: id,
        aliases: [],
        additionalDatesOfBirth: [],
        identifiers: [],
        scarsMarksTattoos: [],
        addresses: [],
        emails: [],
        employers: [],
        descriptorHistory: [],
        organizations: [],
      }),
  }),
}));
// An organization's people (organizations/OrganizationPeople.tsx) have their own tests: here none are recorded.
vi.mock('./organizations/peopleApi', async (original) => ({
  ...(await original<typeof import('./organizations/peopleApi')>()),
  organizationPeopleQuery: (id: string, page: number, pageSize: number) => ({
    queryKey: ['names', 'people', id, page, pageSize],
    queryFn: () => Promise.resolve({ items: [], totalCount: 0, pageNumber: 1, pageSize, totalPages: 0 }),
  }),
}));
// The proposed updates (proposals/ProposedUpdates.tsx): none waiting unless a test sets some.
let proposals: unknown[] = [];
/** How many times the proposals were read. */
let proposalReads = 0;
const resolveProposal = vi.fn<(...args: unknown[]) => Promise<void>>(() => Promise.resolve());
vi.mock('./proposals/proposalsApi', async (original) => ({
  ...(await original<typeof import('./proposals/proposalsApi')>()),
  nameProposalsQuery: (id: string) => ({
    queryKey: ['names', 'proposed-updates', id],
    queryFn: () => {
      proposalReads += 1;
      return Promise.resolve(proposals);
    },
  }),
  resolveProposal: (...args: unknown[]) => resolveProposal(...args),
}));
// The merge history and the linked records (merges/, tested there): none unless a test sets some.
let merges: unknown[] = [];
let linkReads = 0;
vi.mock('./merges/mergesApi', async (original) => ({
  ...(await original<typeof import('./merges/mergesApi')>()),
  nameMergesQuery: (id: string) => ({ queryKey: ['names', 'merges', id], queryFn: () => Promise.resolve(merges) }),
  nameLinksQuery: (id: string) => ({
    queryKey: ['names', 'links', id],
    queryFn: () => {
      linkReads += 1;
      return Promise.resolve([]);
    },
  }),
}));
// The photos and what was read, for the header (roadmap 4.13): each is asked for once, whoever shows it.
let photos: unknown[] = [];
let reads: string[] = [];
/** The newest report that names them (GET /names/{id}/last-report). */
let lastReport: unknown = null;
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  nameQuery: (id: string) => ({ queryKey: ['names', 'detail', id], queryFn: () => Promise.resolve(record) }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  displayNamesQuery: (ids: string[]) => ({
    queryKey: ['users', 'display-names', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, 'D. Reyes']))),
    enabled: ids.length > 0,
  }),
  nameMugshotsQuery: (id: string) => ({
    queryKey: ['names', 'mugshots', id],
    queryFn: () => {
      reads.push('photos');
      return Promise.resolve(photos);
    },
  }),
  nameLastReportQuery: (id: string) => ({
    queryKey: ['names', 'last-report', id],
    queryFn: () => {
      reads.push('last report');
      return Promise.resolve({ lastReport, withheldReportTypes: [] });
    },
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  locationQuery: (id: string) => ({
    queryKey: ['locations', 'detail', id],
    queryFn: () => {
      reads.push('address');
      return Promise.resolve({ id, recordNumber: 20000, streetAddress: 'Main', city: 'Plano', zip: '75074' });
    },
  }),
}));

const { NameScreen } = await import('./NameScreen');

const base = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 10000,
  jurisdictionId: 'j',
  agencyId: 'a',
  nameType: 'Person',
  lastOrBusinessName: 'Carter',
  firstName: 'Marcus',
  dateOfBirth: '1994-03-12T00:00:00',
  socialSecurityNumber: '***-**-6789',
  isLocked: false,
  lockedByUserId: null,
  isRetired: false,
  createdBy: 'u',
  modifiedBy: null,
  createdAtUtc: '2026-01-01T12:00:00',
  updatedAtUtc: '2026-01-02T12:00:00',
} as unknown as Name;

function show(name: Name) {
  record = name;
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <NameScreen id={name.id} />
    </QueryClientProvider>,
  );
}

describe('the header (roadmap 4.13)', () => {
  const home = '22222222-2222-4222-8222-222222222222';
  const allPermissions = user.permissions;
  beforeEach(() => {
    reads = [];
    photos = [];
  });
  afterEach(() => {
    user.permissions = allPermissions;
    photos = [];
    lastReport = null;
  });
  const cells = (container: HTMLElement) => container.querySelector('[data-record-summary]') as HTMLElement;

  it('says who, what, when and where, from the reads of the cards below, and passes axe', async () => {
    user.permissions = [...allPermissions, 'location.read'];
    photos = [{ id: 'p', isPrimary: true, publicUrl: '/mugshots/p', capturedAtUtc: '2026-01-01T12:00:00' }];
    lastReport = {
      reportType: 'Incident',
      reportId: 'i',
      recordNumber: 100,
      reportNumber: '26-004583',
      date: '2026-11-20',
      isVoided: false,
    };
    const { container } = show({ ...base, primaryLocationId: home, heightInches: 71 } as Name);
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Person No. 10000 Carter, Marcus' }),
    ).toBeInTheDocument();
    await waitFor(() => expect(within(cells(container)).getByText('Main')).toBeInTheDocument());
    expect(
      within(cells(container))
        .getAllByRole('term')
        .map((t) => t.textContent),
    ).toEqual(['Who', 'What', 'When', 'Where']);
    expect(cells(container)).toHaveTextContent(/Born 03\/12\/1994\s*Age \d+/);
    expect(cells(container)).toHaveTextContent('5′ 11″');
    expect(cells(container)).not.toHaveTextContent('6789');
    expect(
      await within(cells(container)).findByRole('img', { name: 'Primary photo of Carter, Marcus' }),
    ).toHaveAttribute('src', '/mugshots/p');
    expect(await within(cells(container)).findByText('Nov 20, 2026')).toBeInTheDocument();
    expect(cells(container)).toHaveTextContent('Last on a report you can open: Incident 26-004583');
    expect([...reads].sort()).toEqual(['address', 'last report', 'photos']);
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says that a role cannot read locations or reports, and shows no photo the Photos card withholds', async () => {
    user.permissions = allPermissions.filter((p) => p !== 'records.read');
    photos = [{ id: 'p', isPrimary: true, publicUrl: '/mugshots/p', capturedAtUtc: '2026-01-01T12:00:00' }];
    const { container } = show({ ...base, primaryLocationId: home, primaryMugshotUrl: '/mugshots/p' } as Name);
    await screen.findByRole('heading', { level: 1 });
    expect(cells(container)).toHaveTextContent('Your role cannot read locations');
    expect(within(cells(container)).queryByRole('img')).toBeNull();
    expect(cells(container)).toHaveTextContent('Your role cannot read reports');
    expect(screen.getAllByText('Your role cannot read locations')).toHaveLength(2);
    expect(reads).toEqual([]);
  });

  it('keeps that a name was merged away above the cells, and says nothing of warrants or protection orders', async () => {
    const { container } = show({
      ...base,
      isRetired: true,
      isUnidentified: true,
      mergedIntoNameId: '33333333-3333-4333-8333-333333333333',
      mergedIntoRecordNumber: 10007,
    } as Name);
    const merged = await screen.findByText('This record was merged away');
    expect(merged.compareDocumentPosition(cells(container)) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getByText('Unidentified person')).toBeInTheDocument();
    expect(cells(container)).not.toHaveTextContent(/warrant|protection/i);
  });
});

describe('NameScreen', () => {
  it('shows the photo card to a reader and not to a user without records.read', async () => {
    const { unmount } = show(base);
    expect(await screen.findByRole('heading', { level: 2, name: 'Photos' })).toBeInTheDocument();
    unmount();
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      show(base);
      await screen.findByRole('heading', { level: 1, name: /Carter, Marcus$/ });
      expect(screen.queryByRole('heading', { name: 'Photos' })).toBeNull();
    } finally {
      user.permissions = saved;
    }
  });

  it("opens a name's address in the React location screen, not the classic page (classic retirement A4)", async () => {
    const saved = user.permissions;
    user.permissions = [...saved, 'location.read'];
    try {
      const home = '22222222-2222-4222-8222-222222222222';
      show({ ...base, primaryLocationId: home } as Name);
      const open = await screen.findByRole('link', { name: 'Open the location' });
      expect(open).toHaveAttribute('href', `/app/locations/${home}`);
    } finally {
      user.permissions = saved;
    }
  });

  it('shows the SSN exactly as the API returns it', async () => {
    const { container } = show(base);
    expect(await screen.findByRole('heading', { level: 1, name: /Carter, Marcus$/ })).toBeInTheDocument();
    expect(screen.getByText('***-**-6789')).toBeInTheDocument();
    expect(screen.queryByText(/6789/, { selector: ':not(dd)' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says a merged-away record was merged, links to the survivor, and offers no change', async () => {
    show({
      ...base,
      isRetired: true,
      mergedIntoNameId: '22222222-2222-4222-8222-222222222222',
      mergedIntoRecordNumber: 10007,
      mergedAtUtc: '2026-02-01T12:00:00',
    } as Name);
    expect(await screen.findByText('This record was merged away')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'name No. 10007' })).toHaveAttribute(
      'href',
      '/app/names/22222222-2222-4222-8222-222222222222',
    );
    expect(screen.queryByRole('link', { name: /Merge with another name/ })).toBeNull();
  });

  it('shows the files outside Modify too, unchangeable while another user holds the lock, and not without records.read (1.8 PR 6b)', async () => {
    show(base);
    const files = await screen.findByRole('region', { name: 'Attachments' });
    expect(files).toHaveTextContent(`Files of names ${base.id}, changeable`);
    cleanup();
    show({ ...base, isLocked: true, lockedByUserId: 'someone-else' } as Name);
    expect(await screen.findByText(/^Files of names .*, read only$/)).toBeInTheDocument();
    cleanup();
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      show(base);
      await screen.findByRole('heading', { level: 1 });
      expect(screen.queryByRole('region', { name: 'Attachments' })).toBeNull();
    } finally {
      user.permissions = saved;
    }
  });

  it('shows no files card on a name merged away: its files moved to the survivor (1.8 PR 6b)', async () => {
    show({ ...base, mergedIntoNameId: '99999999-9999-4999-8999-999999999999', mergedIntoRecordNumber: 10009 } as Name);
    await screen.findByText('This record was merged away');
    expect(screen.queryByRole('region', { name: 'Attachments' })).toBeNull();
  });

  it('offers Merge, but not while another user holds the lock', async () => {
    const { unmount } = show(base);
    // The React merge screen, this name first (classic retirement B9).
    expect(await screen.findByRole('link', { name: /Merge with another name/ })).toHaveAttribute(
      'href',
      '/app/names/merge?first=10000',
    );
    unmount();
    show({ ...base, isLocked: true, lockedByUserId: 'someone-else' } as Name);
    await screen.findByRole('heading', { level: 1, name: /Carter, Marcus$/ });
    expect(screen.queryByRole('link', { name: /Merge with another name/ })).toBeNull();
    // The holder is named, where the user may read display names.
    expect(await screen.findByText(/Read only while D\. Reyes edits it/)).toBeInTheDocument();
  });

  it('offers Print report only with records.print, and no classic print link', async () => {
    // The classic print page went in classic retirement B10: the name record prints as a PDF here.
    const { unmount } = show(base);
    await screen.findByRole('heading', { level: 1, name: /Carter, Marcus$/ });
    expect(screen.queryByRole('button', { name: 'Print report' })).toBeNull();
    expect(screen.queryByRole('link', { name: /Print/ })).toBeNull();
    unmount();
    user.permissions.push('records.print');
    try {
      show(base);
      expect(await screen.findByRole('button', { name: 'Print report' })).toBeInTheDocument();
      expect(screen.queryByText(/classic view/)).toBeNull();
    } finally {
      user.permissions.pop();
    }
  });

  it('shows a business without the person-only cards', async () => {
    show({ ...base, nameType: 'Business', lastOrBusinessName: 'Quick Stop, LLC', firstName: null } as Name);
    expect(await screen.findByRole('heading', { level: 1, name: /Quick Stop, LLC$/ })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Physical description' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Identification' })).toBeNull();
    expect(screen.getByText('Secondary')).toBeInTheDocument();
  });

  it('says so when the address holds no name id', () => {
    render(
      <QueryClientProvider client={new QueryClient()}>
        <NameScreen id="not-an-id" />
      </QueryClientProvider>,
    );
    expect(screen.getByRole('heading', { level: 1, name: 'Name not found' })).toBeInTheDocument();
  });

  it('says a new name was created once: the history state is cleared, and the notice takes focus', async () => {
    historyState = { nameNotice: { kind: 'created' } };
    navigate.mockClear();
    show(base);
    const notice = await screen.findByText('Created.');
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({
        to: '/names/$nameId',
        params: { nameId: base.id },
        state: {},
        replace: true,
      }),
    );
    await waitFor(() => expect(notice.closest('[tabindex="-1"]')).toHaveFocus());
    historyState = {};
  });

  it('says an existing record was used, with the details proposed, and shows them on this screen', async () => {
    historyState = { nameNotice: { kind: 'linked', detailsProposed: ['Primary phone'] } };
    proposals = [
      {
        id: 'p1',
        source: 'AutoLink',
        proposedAtUtc: '2026-12-01T18:00:00Z',
        proposedByUserId: 'u9',
        proposedByAgencyId: 'a',
        fields: ['Primary phone'],
        values: { primaryPhone: '214-555-0199' },
      },
    ];
    const { container } = show(base);
    expect(await screen.findByText('This one was already in the index')).toBeInTheDocument();
    expect(
      screen.getByText(/proposed as updates to it: Primary phone\. Review them under Proposed updates\./),
    ).toBeInTheDocument();
    const card = await screen.findByRole('region', { name: 'Proposed updates' });
    // When, in the agency's zone and clock, and by whom for a reader of display names.
    expect(
      await within(card).findByRole('heading', { name: 'Entered Dec 1, 2026, 12:00 CST by D. Reyes' }),
    ).toBeInTheDocument();
    expect(within(card).getByRole('row', { name: /Primary phone/ })).toHaveTextContent('214-555-0199');
    expect(within(card).getByRole('button', { name: 'Copy into the record' })).toBeInTheDocument();
    // No classic view is left to list them (classic retirement B10 removed its last link).
    expect(screen.queryByText(/Not in the new interface yet/)).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
    historyState = {};
    proposals = [];
  });

  it('shows no proposed updates on a merged-away record', async () => {
    proposals = [
      { id: 'p1', source: 'AutoLink', proposedAtUtc: '2026-12-01T18:00:00Z', fields: [], values: { firstName: 'X' } },
    ];
    proposalReads = 0;
    show({ ...base, mergedIntoNameId: '99999999-9999-4999-8999-999999999999', mergedIntoRecordNumber: 10009 } as Name);
    expect(await screen.findByText('This record was merged away')).toBeInTheDocument();
    // Never even asked for: the server would answer none, and the card is not shown.
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Photos' })).toBeInTheDocument());
    expect(proposalReads).toBe(0);
    expect(screen.queryByRole('region', { name: 'Proposed updates' })).toBeNull();
    proposals = [];
  });

  it('tells the sections a record was merged away, and the name kept', async () => {
    const { nameProfileSections } = await import('./profileSections');
    nameProfileSections.push(({ merged, mergedIntoNameId }) => (
      <section aria-label="Warrants">{merged ? `Merged into ${mergedIntoNameId}` : 'Not merged'}</section>
    ));
    try {
      show({ ...base, mergedIntoNameId: '99999999-9999-4999-8999-999999999999', mergedIntoRecordNumber: 10009 });
      expect(await screen.findByRole('region', { name: 'Warrants' })).toHaveTextContent(
        'Merged into 99999999-9999-4999-8999-999999999999',
      );
    } finally {
      nameProfileSections.length = 0;
    }
  });

  it('lists the linked records to a reviewer, never on a name merged away, nor without name.merge', async () => {
    linkReads = 0;
    const { unmount } = show(base);
    expect(await screen.findByRole('region', { name: 'Linked records' })).toBeInTheDocument();
    await waitFor(() => expect(linkReads).toBe(1));
    expect(screen.queryByText(/Not in the new interface yet/)).toBeNull();
    unmount();
    show({ ...base, mergedIntoNameId: '99999999-9999-4999-8999-999999999999', mergedIntoRecordNumber: 10009 } as Name);
    expect(await screen.findByText('This record was merged away')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Linked records' })).toBeNull();
    expect(linkReads).toBe(1);
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'name.merge');
    try {
      show(base);
      await screen.findByRole('heading', { level: 1, name: /Carter, Marcus$/ });
      expect(screen.queryByRole('region', { name: 'Linked records' })).toBeNull();
      expect(linkReads).toBe(1);
    } finally {
      user.permissions = saved;
    }
  });

  it('offers the pin on a name in the index, never on a name merged away (the server keeps no pin for it)', async () => {
    const { unmount } = show(base);
    expect(await screen.findByRole('button', { name: `Pin ${base.id}` })).toBeInTheDocument();
    unmount();
    show({ ...base, mergedIntoNameId: '99999999-9999-4999-8999-999999999999', mergedIntoRecordNumber: 10009 } as Name);
    expect(await screen.findByText('This record was merged away')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Pin / })).toBeNull();
  });

  it('shows the merge history on a name merged away too', async () => {
    merges = [
      {
        mergeId: 'm1',
        survivorNameId: '99999999-9999-4999-8999-999999999999',
        survivorRecordNumber: 10009,
        retiredNameId: base.id,
        retiredRecordNumber: 10000,
        mergedAtUtc: '2026-12-01T18:00:00',
        mergedByUserId: 'u',
        reason: 'Same person.',
        evidence: [],
        unmergedAtUtc: null,
        unmergedByUserId: null,
        unmergeReason: null,
        canUndo: true,
        isUndone: false,
      },
    ];
    try {
      show({
        ...base,
        mergedIntoNameId: '99999999-9999-4999-8999-999999999999',
        mergedIntoRecordNumber: 10009,
      } as Name);
      const card = await screen.findByRole('region', { name: 'Merge history' });
      expect(card).toHaveTextContent('No. 10000 merged into No. 10009');
      expect(
        within(card).getByRole('button', { name: /Undo merge of No\. 10000 into No\. 10009/ }),
      ).toBeInTheDocument();
    } finally {
      merges = [];
    }
  });

  it("renders other areas' sections with the name's id, and nothing for one that shows nothing", async () => {
    const { nameProfileSections } = await import('./profileSections');
    nameProfileSections.push(
      ({ nameId }) => <section aria-label="Protection orders">Orders for {nameId}</section>,
      () => null,
    );
    try {
      show(base);
      expect(await screen.findByRole('region', { name: 'Protection orders' })).toHaveTextContent(
        `Orders for ${base.id}`,
      );
    } finally {
      nameProfileSections.length = 0;
    }
  });
});
