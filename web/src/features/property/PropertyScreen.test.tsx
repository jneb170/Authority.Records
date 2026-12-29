// The item page's editor, with the record lock replaced by one the test drives, as in the names editor's tests: while a
// save waits for its re-read no second Save and no Release go out, whatever react-hook-form's isSubmitting says. The
// router, the session and the API are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import type { LockMode } from '../../locks/useRecordLock';
import type { PropertyItem, PropertyReports } from './api';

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
  permissions: ['property.read', 'property.write', 'property.delete', 'records.read', 'picklist.read'],
  switchedOffModules: [] as { key: string; name: string }[],
};

const base = {
  id: '11111111-2222-3333-4444-555555555555',
  recordNumber: 42,
  propertyDescriptionCode: '07',
  propertyDescriptionLabel: 'Computer hardware/software',
  isIdentifiable: true,
  articleTypeCode: null,
  articleTypeLabel: null,
  make: 'Dell',
  model: 'Latitude',
  serialNumberState: 'None',
  serialNumber: null,
  serialNumberNormalized: null,
  ownerAppliedNumber: null,
  color: null,
  size: null,
  description: 'Black laptop',
  gunTypeCode: null,
  gunTypeLabel: null,
  gunMakeCode: null,
  gunMakeLabel: null,
  caliber: null,
  barrelLength: null,
  finish: null,
  importer: null,
  isLocked: false,
  lockedByUserId: null,
  enteredByYourAgency: true,
  createdBy: null,
  createdAtUtc: null,
  reportedStolenBy: [],
  version: 'v1',
} as unknown as PropertyItem;
let record: PropertyItem = base;
const noReports: PropertyReports = { involvements: [], withheldReportTypes: [] };
let reports: PropertyReports = noReports;
/** How many times the item's reports were read. */
let reportReads = 0;

const saveProperty = vi.fn();
const readsOfRecord = vi.fn(() => Promise.resolve(record));
const releases = vi.fn();
const navigate = vi.fn(() => Promise.resolve());

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to?: string; params?: Record<string, string> }) => (
    <a href="/app/property" data-to={to} data-params={params ? JSON.stringify(params) : undefined}>
      {children}
    </a>
  ),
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
          releases();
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
  propertyQuery: (id: string) => ({ queryKey: ['property', 'detail', id], queryFn: () => readsOfRecord() as unknown }),
  crossReferencesQuery: (id: string) => ({
    queryKey: ['property', 'cross-references', id],
    queryFn: () => Promise.resolve([]),
  }),
  propertyReportsQuery: (id: string) => ({
    queryKey: ['property', 'reports', id],
    queryFn: () => {
      reportReads += 1;
      return Promise.resolve(reports);
    },
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklists', type], queryFn: () => Promise.resolve([]) }),
  saveProperty: (...args: unknown[]) => saveProperty(...args) as unknown,
}));

const { PropertyScreen } = await import('./PropertyScreen');

function show() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <PropertyScreen id={base.id} />
    </QueryClientProvider>,
  );
  return client;
}

describe('PropertyScreen', () => {
  beforeEach(() => {
    record = base;
    reports = noReports;
    reportReads = 0;
    user.switchedOffModules = [];
    saveProperty.mockReset();
    releases.mockReset();
    readsOfRecord.mockImplementation(() => Promise.resolve(record));
  });

  it('says what and when in its header, asking for the reports once, with the stolen notice above it (roadmap 4.13)', async () => {
    record = { ...base, reportedStolenBy: ['Arlington PD'] };
    reports = {
      involvements: [
        {
          id: 'i',
          ownerType: 'Incident',
          ownerId: 'o',
          ownerNumber: '26-004583',
          roleLabel: 'Stolen',
          involvedOn: '2026-11-20T00:00:00',
        } as never,
      ],
      withheldReportTypes: ['Arrest'],
      lastReport: {
        reportType: 'Incident',
        reportId: 'o',
        recordNumber: 100,
        reportNumber: '26-004583',
        date: '2026-11-19',
        isVoided: false,
      },
    };
    show();
    expect(
      await screen.findByRole('heading', {
        level: 1,
        name: 'Property item No. 42 Dell Latitude (Computer hardware/software)',
      }),
    ).toBeInTheDocument();
    const cells = document.querySelector('[data-record-summary]') as HTMLElement;
    expect(await within(cells).findByText('Stolen, Nov 20, 2026')).toBeInTheDocument();
    expect(
      within(cells).getByText('Last on a report you can open: Incident 26-004583, Nov 19, 2026'),
    ).toBeInTheDocument();
    expect(within(cells).getByText('Arlington PD')).toBeInTheDocument();
    const notice = screen.getByText(/^Arlington PD reports this item stolen/);
    expect(notice.compareDocumentPosition(cells) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(reportReads).toBe(1);
    expect((await axe(document.body.firstElementChild as Element)).violations).toEqual([]);
  });

  it('does not ask for the reports without records.read', async () => {
    const saved = user.permissions;
    user.permissions = saved.filter((p) => p !== 'records.read');
    try {
      show();
      await screen.findByRole('heading', { level: 1 });
      expect(document.querySelector('[data-record-summary]')).toHaveTextContent('Entered by your agency');
      expect(reportReads).toBe(0);
    } finally {
      user.permissions = saved;
    }
  });

  it('shows the files outside Modify too, unchangeable while another user holds the lock, and not without records.read (1.8 PR 6b)', async () => {
    record = base;
    show();
    const files = await screen.findByRole('region', { name: 'Attachments' });
    expect(files).toHaveTextContent(`Files of property ${base.id}, changeable`);
    cleanup();
    record = { ...base, isLocked: true, lockedByUserId: 'someone-else' } as PropertyItem;
    show();
    expect(await screen.findByText(/^Files of property .*, read only$/)).toBeInTheDocument();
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

  it('asks the on-screen keyboard for a capital on each word of the make, and capitals on the owner-applied number', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    expect(await screen.findByRole('textbox', { name: /^Make or brand/ })).toHaveAttribute('autocapitalize', 'words');
    const number = screen.getByRole('textbox', { name: /^Owner-applied number/ });
    expect(number).toHaveAttribute('autocapitalize', 'characters');
    expect(number).toHaveAttribute('autocorrect', 'off');
  });

  it('offers no second Save, and no Release, while the save is under way, even when a newer read lands', async () => {
    const u = userEvent.setup();
    const client = show();
    await u.click(await screen.findByRole('button', { name: /^Modify/ }));
    const description = await screen.findByRole('textbox', { name: /^Description/ });
    await u.clear(description);
    await u.type(description, 'Black laptop, scratched lid');

    // The save gets no answer yet; meanwhile a newer read of the item lands (a refetch on focus, say), which
    // refreshes the form and with it react-hook-form's isSubmitting.
    saveProperty.mockImplementation(() => new Promise(() => {}));
    await u.click(screen.getByRole('button', { name: /^Save/ }));
    await waitFor(() => expect(saveProperty).toHaveBeenCalledTimes(1));
    act(() => client.setQueryData(['property', 'detail', base.id], { ...base, color: 'BLK', version: 'v2' }));

    await waitFor(() => expect(screen.getByRole('button', { name: /Saving/ })).toBeDisabled());
    expect(screen.getByRole('button', { name: /^Release/ })).toBeDisabled();
    await u.keyboard('{Alt>}s{/Alt}');
    await u.type(description, '{Enter}');
    await u.keyboard('{Alt>}r{/Alt}');
    expect(saveProperty).toHaveBeenCalledTimes(1);
    expect(releases).not.toHaveBeenCalled();
  });
  it('names the report types withheld from the user under the reports they can open, never letting the list pass for all', async () => {
    reports = { involvements: [], withheldReportTypes: ['Arrest', 'Citation'] };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(await within(card).findByText('Not on any report you can open.')).toBeInTheDocument();
    expect(
      within(card).getByText('Arrests and citations are withheld: your roles cannot read them.'),
    ).toBeInTheDocument();
  });

  it('lists the reports the user can open with the withheld types named under them', async () => {
    reports = {
      involvements: [
        {
          id: 'inv-1',
          indexType: 'Property',
          indexEntryId: base.id,
          ownerType: 'Incident',
          ownerId: 'inc-1',
          ownerRecordNumber: 7,
          ownerNumber: '26-000007',
          roleId: 'role-1',
          roleValue: 'EVIDENCE',
          roleLabel: 'Evidence',
          sequenceNumber: 1,
          involvedOn: null,
          linkedAtUtc: '2026-11-20T15:00:00Z',
        },
      ],
      withheldReportTypes: ['Arrest'],
    };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(await within(card).findByText('Incident 26-000007')).toBeInTheDocument();
    expect(within(card).getByText('Evidence')).toBeInTheDocument();
    expect(within(card).getByText('Arrests are withheld: your roles cannot read them.')).toBeInTheDocument();
    expect(within(card).queryByText('Not on any report you can open.')).not.toBeInTheDocument();
  });

  it('opens a citation report in the app by its id, as the other report types (the classic page went in B6b)', async () => {
    reports = {
      involvements: [
        {
          id: 'inv-2',
          indexType: 'Property',
          indexEntryId: base.id,
          ownerType: 'Citation',
          ownerId: 'cit-1',
          ownerRecordNumber: 10009,
          ownerNumber: 'CT-26-0009',
          roleId: 'role-1',
          roleValue: 'EVIDENCE',
          roleLabel: 'Evidence',
          sequenceNumber: 1,
          involvedOn: null,
          linkedAtUtc: '2026-11-20T15:00:00Z',
        },
      ],
      withheldReportTypes: [],
    };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    const link = (await within(card).findByText('Citation CT-26-0009')).closest('a');
    expect(link).toHaveAttribute('data-to', '/citations/$citationId');
    expect(link).toHaveAttribute('data-params', JSON.stringify({ citationId: 'cit-1' }));
  });

  it('says every report type is withheld, and lists nothing, when the user can read none', async () => {
    reports = { involvements: null, withheldReportTypes: ['Incident', 'Arrest', 'Citation'] };
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(
      await within(card).findByText('Incidents, arrests and citations are withheld: your roles cannot read them.'),
    ).toBeInTheDocument();
    expect(within(card).queryByText('Not on any report you can open.')).not.toBeInTheDocument();
    expect(within(card).queryByRole('list')).not.toBeInTheDocument();
  });
  it('says a report type the agency switched off is switched off, not a matter of the user’s roles', async () => {
    reports = { involvements: [], withheldReportTypes: ['Arrest', 'Citation'] };
    user.switchedOffModules = [{ key: 'citations', name: 'Citations' }];
    show();
    const card = await screen.findByRole('region', { name: 'Your agency’s reports' });
    expect(
      await within(card).findByText(
        'Arrests are withheld: your roles cannot read them. Citations are switched off for this agency.',
      ),
    ).toBeInTheDocument();
  });
});
