// The vehicle page, with the record lock replaced by one the test drives (as the property page's tests do), the router,
// the session and the API replaced: a save sends the version its edit began with and the fields the user did not edit
// as the newest read has them; a new VIN with warnings is not sent without a reason; plates and person links are
// offered only under the lock; the people section is withheld without name.read; the reports name what is withheld.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { LockMode } from '../../locks/useRecordLock';
import type { Vehicle } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  agencyState: 'TX',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'Alt+M', save: 'Alt+S', release: 'Alt+R' },
};
const user = {
  userId: 'me',
  permissions: ['vehicle.read', 'vehicle.write', 'vehicle.delete', 'records.read', 'picklist.read', 'name.read'],
  switchedOffModules: [] as { key: string; name: string }[],
};

const base = {
  id: '11111111-2222-3333-4444-555555555555',
  recordNumber: 42,
  vinState: 'Known',
  vin: '1HGCM82633A004352',
  vinWarnings: [],
  isIdentified: true,
  modelYear: 2003,
  makeCode: 'HOND',
  makeLabel: 'Honda',
  modelCode: null,
  model: 'Accord',
  styleCode: null,
  styleLabel: null,
  primaryColorCode: null,
  primaryColorLabel: null,
  secondaryColorCode: null,
  secondaryColorLabel: null,
  vehicleTypeCode: null,
  vehicleTypeLabel: null,
  ownerAppliedNumber: null,
  features: 'Dent in the rear bumper',
  plates: [
    {
      id: 'p1',
      number: 'ABC1234',
      stateCode: 'TX',
      stateLabel: 'Texas',
      expiryYear: 2027,
      isNonExpiring: false,
      plateTypeCode: 'PC',
      plateTypeLabel: 'Passenger',
      fromDate: null,
      toDate: null,
      isCurrent: true,
      isRemoved: false,
      recordedByYourAgency: true,
      recordedByUserId: null,
      recordedAtUtc: null,
      sourceOwnerType: null,
      sourceOwnerId: null,
    },
  ],
  personLinks: [],
  statusNotices: [],
  isLocked: false,
  lockedByUserId: null,
  enteredByYourAgency: true,
  createdBy: null,
  createdAtUtc: null,
  createdFromOwnerType: null,
  createdFromOwnerId: null,
  version: 'v1',
} as unknown as Vehicle;
let record: Vehicle = base;
let reports: unknown = { involvements: [], propertyInvolvements: [], withheldReportTypes: [] };
let statusEntries: unknown[] = [];
let failReads = false;
/** How many times the status history was read, and the reports. */
let statusReads = 0;
let reportReads = 0;

const saveVehicle = vi.fn();
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/vehicles">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => navigate,
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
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
vi.mock('../pins/PinButton', () => ({ PinButton: () => null }));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
}));
vi.mock('../../locks/useRecordLock', async () => {
  const { useState } = await import('react');
  return {
    useRecordLock: () => {
      const [mode, setMode] = useState<LockMode>('view');
      return {
        mode,
        takenOver: undefined,
        takeOver: () => Promise.resolve('acquired'),
        waitForNewestRead: () => Promise.resolve(),
        secondsLeft: 600,
        expiring: false,
        problem: undefined,
        startEditing: () => {
          setMode('editing');
          return Promise.resolve(true);
        },
        stopEditing: () => {
          setMode('view');
          return Promise.resolve();
        },
        noteActivity: () => {},
        keepEditing: () => Promise.resolve(),
        markReleased: () => setMode('view'),
      };
    },
  };
});
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  vehicleQuery: (id: string) => ({
    queryKey: ['vehicles', 'detail', id],
    queryFn: () => (failReads ? Promise.reject(new Error('offline')) : Promise.resolve(record)),
  }),
  crossReferencesQuery: (id: string) => ({
    queryKey: ['vehicles', 'detail', id, 'cross-references'],
    queryFn: () => Promise.resolve([]),
  }),
  vehicleReportsQuery: (id: string) => ({
    queryKey: ['vehicles', 'detail', id, 'reports'],
    queryFn: () => {
      reportReads += 1;
      return Promise.resolve(reports);
    },
  }),
  vehicleStatusQuery: (id: string) => ({
    queryKey: ['vehicles', 'detail', id, 'status'],
    queryFn: () => {
      statusReads += 1;
      return Promise.resolve({
        vehicleId: id,
        recordNumber: 42,
        entries: statusEntries,
        notices: [{ status: 'STOLEN', statusLabel: 'Stolen', agencyName: 'Arlington PD' }],
      });
    },
  }),
  saveVehicle: (...args: unknown[]) => saveVehicle(...args) as unknown,
}));

const { VehicleScreen } = await import('./VehicleScreen');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <QueryClientProvider client={client}>
      <VehicleScreen id={base.id} />
    </QueryClientProvider>,
  );
  return { client, container: view.container };
}

describe('VehicleScreen', () => {
  beforeEach(() => {
    record = base;
    reports = { involvements: [], propertyInvolvements: [], withheldReportTypes: [] };
    statusEntries = [];
    failReads = false;
    statusReads = 0;
    reportReads = 0;
    user.permissions = [
      'vehicle.read',
      'vehicle.write',
      'vehicle.delete',
      'records.read',
      'picklist.read',
      'name.read',
    ];
    saveVehicle.mockReset();
  });

  it('shows the vehicle, its plate, and another agency’s status notice, and passes axe', async () => {
    const { container } = show();
    expect(await screen.findByRole('heading', { level: 1, name: /2003 Honda Accord$/ })).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 3, name: 'ABC1234 (Texas)' })).toBeInTheDocument();
    expect(await screen.findByText(/Stolen, Arlington PD/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says who, what and when in its header, asking for the status and the reports once, with a stolen notice above it (roadmap 4.13)', async () => {
    record = { ...base, statusNotices: [{ status: 'STOLEN', statusLabel: 'Stolen', agencyName: 'Plano PD' }] };
    statusEntries = [
      {
        id: 's',
        statusId: 't',
        statusLabel: 'Impounded',
        effectiveDate: '2026-11-20T00:00:00',
        recordedAtUtc: '2026-11-20T12:00:00',
        isRemoved: false,
      },
    ];
    reports = {
      involvements: [],
      propertyInvolvements: [],
      withheldReportTypes: [],
      lastReport: {
        reportType: 'Arrest',
        reportId: 'o',
        recordNumber: 200,
        reportNumber: 'AR-200',
        date: '2026-12-02',
        isVoided: false,
      },
    };
    const { container } = show();
    expect(
      await screen.findByRole('heading', { level: 1, name: 'Vehicle No. 42 2003 Honda Accord' }),
    ).toBeInTheDocument();
    const cells = container.querySelector('[data-record-summary]') as HTMLElement;
    expect(await within(cells).findByText('Impounded, Nov 20, 2026')).toBeInTheDocument();
    expect(within(cells).getByText('Last on a report you can open: Arrest AR-200, Dec 2, 2026')).toBeInTheDocument();
    expect(within(cells).getByText('ABC1234 (Texas)')).toBeInTheDocument();
    expect(within(cells).getByText('No owner listed')).toBeInTheDocument();
    expect(cells).not.toHaveTextContent(/stolen/i);
    const notice = screen.getByText(/^Stolen, Plano PD\. Contact that agency before you act on it/);
    expect(notice.compareDocumentPosition(cells) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(statusReads).toBe(1);
    expect(reportReads).toBe(1);
  });

  it('says in its header that a role cannot read names, not that there is no owner', async () => {
    record = { ...base, personLinks: null } as Vehicle;
    const { container } = show();
    await screen.findByRole('heading', { level: 1 });
    expect(container.querySelector('[data-record-summary]')).toHaveTextContent('Your role cannot read names');
  });

  it('shows the files outside Modify too, unchangeable while another user holds the lock, and not without records.read (1.8 PR 6b)', async () => {
    record = base;
    show();
    const files = await screen.findByRole('region', { name: 'Attachments' });
    expect(files).toHaveTextContent(`Files of vehicles ${base.id}, changeable`);
    cleanup();
    record = { ...base, isLocked: true, lockedByUserId: 'someone-else' } as Vehicle;
    show();
    expect(await screen.findByText(/^Files of vehicles .*, read only$/)).toBeInTheDocument();
    cleanup();
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      record = base;
      show();
      await screen.findByRole('heading', { level: 1 });
      expect(screen.queryByRole('region', { name: 'Attachments' })).toBeNull();
    } finally {
      user.permissions = saved;
    }
  });

  it('offers plates and person links only under the lock', async () => {
    const u = userEvent.setup();
    show();
    await screen.findByRole('heading', { level: 1 });
    expect(screen.queryByRole('button', { name: 'Record a plate' })).not.toBeInTheDocument();
    expect(screen.getByText('Press Modify to record, end or remove a plate.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /^Modify/ }));
    expect(await screen.findByRole('button', { name: 'Record a plate' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'End plate ABC1234' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Link a person' })).toBeInTheDocument();
  });

  it('sends the version the edit began with, and the untouched fields as the newest read has them', async () => {
    const u = userEvent.setup();
    const { client } = show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    const model = await screen.findByRole('textbox', { name: /^Model$/ });
    await u.clear(model);
    await u.type(model, 'Accord EX');
    // Someone else's save lands while this user edits: its features are kept, its version is not taken.
    client.setQueryData(['vehicles', 'detail', base.id], { ...base, features: 'Dent repaired', version: 'v2' });
    saveVehicle.mockResolvedValue({ changedFields: ['Model'], crossReferences: [] });
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Features/ })).toHaveValue('Dent repaired'));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveVehicle).toHaveBeenCalledTimes(1));
    const [, body] = saveVehicle.mock.calls[0] as [
      string,
      { details: Record<string, unknown>; expectedVersion: string },
    ];
    expect(body.expectedVersion).toBe('v1');
    expect(body.details).toMatchObject({ model: 'Accord EX', features: 'Dent repaired', vin: '1HGCM82633A004352' });
  });

  it('asks why a new VIN with warnings is right before it sends the save', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    const vin = await screen.findByRole('textbox', { name: /^VIN as read/ });
    await u.clear(vin);
    await u.type(vin, '1HGCM82623A004352');
    expect(await screen.findByText(/is not the check digit/)).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findAllByText('Say why the VIN is right, or correct it.')).not.toHaveLength(0);
    expect(saveVehicle).not.toHaveBeenCalled();
    await u.type(screen.getByRole('textbox', { name: /^Why the VIN is right/ }), 'Read twice off the dash');
    saveVehicle.mockResolvedValue({ changedFields: ['Vin'], crossReferences: [] });
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveVehicle).toHaveBeenCalledTimes(1));
    const [, body] = saveVehicle.mock.calls[0] as [string, { vinOverrideReason: string }];
    expect(body.vinOverrideReason).toBe('Read twice off the dash');
  });

  it('does not send the form on the Enter a VIN scanner types at the end', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    const vin = await screen.findByRole('textbox', { name: /^VIN as read/ });
    await u.clear(vin);
    await u.type(vin, '1HGCM82633A004352{Enter}');
    expect(saveVehicle).not.toHaveBeenCalled();
  });

  it('withholds the people linked to the vehicle without name.read, rather than show none', async () => {
    record = { ...base, personLinks: null } as unknown as Vehicle;
    user.permissions = user.permissions.filter((p) => p !== 'name.read');
    show();
    await screen.findByRole('heading', { level: 1 });
    expect(screen.queryByRole('region', { name: 'Owners and people' })).not.toBeInTheDocument();
  });

  it('names the report types withheld, and the property entries withheld without property.read', async () => {
    reports = { involvements: [], propertyInvolvements: null, withheldReportTypes: ['Arrest'] };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(await within(card).findByText('Not on any report you can open.')).toBeInTheDocument();
    expect(within(card).getByText('Arrests are withheld: your roles cannot read them.')).toBeInTheDocument();
    expect(within(card).getByText(/Property entries naming this vehicle are withheld/)).toBeInTheDocument();
  });

  it('lists the citations linked to the vehicle, and does not call it on no report', async () => {
    reports = {
      involvements: [],
      propertyInvolvements: [],
      withheldReportTypes: [],
      citationLinks: [
        {
          citationId: '6f1c2d3e-0000-4000-8000-000000000001',
          citationNumber: 'C-2026-00017',
          issuedAtUtc: '2026-10-14T14:30:00Z',
          linkedBy: 'Indexer',
          linkedAtUtc: '2026-10-14T15:00:00Z',
        },
      ],
    };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    const list = await within(card).findByRole('list', { name: 'Citations the vehicle is linked to' });
    expect(within(list).getByRole('link', { name: 'Citation C-2026-00017' })).toBeInTheDocument();
    expect(within(list).getByText('Linked from the citation')).toBeInTheDocument();
    expect(within(card).queryByText('Not on any report you can open.')).not.toBeInTheDocument();
  });

  it('shows the reports to a role with vehicle.read but not records.read: the server withholds by type itself', async () => {
    user.permissions = user.permissions.filter((p) => p !== 'records.read');
    reports = {
      involvements: null,
      propertyInvolvements: null,
      withheldReportTypes: ['Incident', 'Arrest', 'Citation'],
    };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(
      await within(card).findByText('Incidents, arrests and citations are withheld: your roles cannot read them.'),
    ).toBeInTheDocument();
  });

  it('ends the edit when someone saved meanwhile, keeps the changes to copy, and offers no Modify until the newest is shown', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    const model = await screen.findByRole('textbox', { name: /^Model$/ });
    await u.clear(model);
    await u.type(model, 'Accord EX');
    saveVehicle.mockImplementation(() =>
      Promise.reject(
        new ApiProblem(409, { type: 'about:blank', title: 'Changed', status: 409, code: 'concurrency' } as never),
      ),
    );
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    expect(await screen.findByText('Someone saved this vehicle meanwhile')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Model$/ })).toHaveValue('Accord EX');
    expect(screen.queryByRole('button', { name: /^Modify/ })).not.toBeInTheDocument();
    // Showing the newest version discards the changes: it asks first, and Cancel keeps them.
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(screen.getByRole('textbox', { name: /^Model$/ })).toHaveValue('Accord EX');
    // A read that fails keeps the changes and says so.
    failReads = true;
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(await screen.findByRole('button', { name: 'Discard and show the newest version' }));
    expect(await screen.findByText(/Could not read the newest version/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Model$/ })).toHaveValue('Accord EX');
    // Read again (not from the cache), the newest version replaces them, and its notice takes the focus.
    failReads = false;
    record = { ...base, model: 'Accord LX', version: 'v3' } as Vehicle;
    await u.click(screen.getByRole('button', { name: 'Show the newest version' }));
    await u.click(await screen.findByRole('button', { name: 'Discard and show the newest version' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: /^Model$/ })).toHaveValue('Accord LX'));
    expect(screen.getByText('The newest version of this vehicle is shown.').closest('[tabindex="-1"]')).toHaveFocus();
    expect(screen.getByRole('button', { name: /^Modify/ })).toBeInTheDocument();
  });

  it.each([
    [false, []],
    [true, ['vehicle.supervise']],
  ])('offers to remove a status entered in error only to a supervisor (supervise: %s)', async (offered, extra) => {
    user.permissions = [...user.permissions, ...extra];
    statusEntries = [
      {
        id: 's1',
        statusId: 'st',
        status: 'TOWED',
        statusLabel: 'Towed',
        effectiveDate: '2026-11-20T00:00:00',
        sourceOwnerType: null,
        sourceOwnerId: null,
        remarks: null,
        recordedByUserId: 'me',
        recordedAtUtc: '2026-11-20T15:00:00',
        isRemoved: false,
        removedByUserId: null,
        removedAtUtc: null,
        removedReason: null,
      },
    ];
    show();
    const card = await screen.findByRole('region', { name: 'Status' });
    expect(await within(card).findByRole('heading', { name: 'Towed' })).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /^Remove Towed/ }) !== null).toBe(offered);
  });
});
