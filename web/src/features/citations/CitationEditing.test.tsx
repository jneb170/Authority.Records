// The citation record's editing, with the router, the session and the API replaced: Modify on a pending citation;
// "Correct issued citation…", never Modify or its key, on an issued one, and only after the warning, with the reason the
// agency requires; the save body carries the change and sends every other part back as the newest read has it.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { Citation } from './api';

const settings = {
  agencyId: 'a',
  agencyName: 'Demo',
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
  lockTimeoutSeconds: 600,
  narrativeLockTimeoutSeconds: 600,
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
  hasStateCitationForm: true,
  citationMinimumWaivedOnEarlierHearingDemand: false,
  citationCorrectionReasonRequired: true,
};
const id = 'cccc0000-0000-4000-8000-000000000001';
let user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
let record: Citation;
const saved: unknown[] = [];
let saveAnswer: unknown;
let acquired = 0;

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useBlocker: () => ({ status: 'idle' }),
  useNavigate: () => vi.fn(),
  useRouterState: () => undefined,
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings, error: null }) }));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../arrests/api', async (original) => ({
  ...(await original<typeof import('../arrests/api')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(
        type === 'Court'
          ? [
              { id: 'court1', label: 'Municipal Court' },
              { id: 'court2', label: 'Justice Court' },
            ]
          : [],
      ),
  }),
  picklistLabelsQuery: (ids: string[]) => ({ queryKey: ['labels', ids], queryFn: () => Promise.resolve({}) }),
  picklistSettingQuery: (type: string) => ({
    queryKey: ['setting', type],
    queryFn: () => Promise.resolve({ picklistType: type, isRequired: false }),
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  citationQuery: (cid: string) => ({ queryKey: ['citations', 'detail', cid], queryFn: () => Promise.resolve(record) }),
  issueCheckQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'issue-check'],
    queryFn: () => Promise.resolve({ problems: [], warnings: [] }),
  }),
  citationCorrectionsQuery: (cid: string) => ({
    queryKey: ['citations', 'detail', cid, 'corrections'],
    queryFn: () => Promise.resolve([]),
  }),
  displayNamesQuery: () => ({ queryKey: ['users'], queryFn: () => Promise.resolve({}) }),
  picklistLabelsQuery: () => ({ queryKey: ['labels'], queryFn: () => Promise.resolve({ court1: 'Municipal Court' }) }),
  citationLockRoutes: () => ({
    acquire: () => {
      acquired += 1;
      record = { ...record, isLocked: true, lockedByUserId: 'me' };
      return Promise.resolve();
    },
    renew: () => Promise.resolve(),
    release: () => {
      record = { ...record, isLocked: false, lockedByUserId: null };
      return Promise.resolve();
    },
    releaseUrl: '/api/v1/citations/x/lock',
  }),
  saveCitation: async (_id: string, body: unknown) => {
    saved.push(body);
    if (saveAnswer instanceof Error) throw saveAnswer;
    record = { ...record, ...(body as object), version: 'v8' } as Citation;
    return record;
  },
}));

const { CitationScreen } = await import('./CitationScreen');

function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <CitationScreen id={id} />
    </QueryClientProvider>,
  );
}

const base = {
  id,
  recordNumber: 40001,
  jurisdictionId: 'j',
  agencyId: 'a',
  version: 'v7',
  citationNum: 'CT-1',
  description: 'Speeding',
  issueDate: '2026-11-20T14:05:00',
  issuedAtZone: 'CST',
  issuedAtTimeUnknown: false,
  isIssued: false,
  isLocked: false,
  lockedByUserId: null,
  courtId: 'court1',
  locationId: null,
  defendantNameId: null,
  defendantName: '',
  defendantNameRecordNumber: null,
  createdBy: 'me',
  modifiedBy: null,
  createdAtUtc: '2026-11-20T20:05:00',
  updatedAtUtc: '2026-11-20T20:05:00',
  courtAppearanceZone: 'America/Chicago',
  atTimeOfName: null,
  officerProfile: { sourceNameId: null, sourceNameRecordNumber: null, officerName: 'Ofc. Chen' },
  vehicle: { plateNumber: 'ABC1234', isCommercial: false, carriesHazardousMaterial: false },
  offenseDetails: {
    courtAppearanceDateTime: '2026-12-15T09:00:00',
    defendantDemandedEarlierHearing: false,
    affidavitSignedDate: '2026-11-20T00:00:00',
  },
  texasDetails: { docketNumber: 'D-1', pageNumber: null },
  violationFlags: [],
  needsCorrection: false,
} as unknown as Citation;

describe('editing a citation', () => {
  beforeEach(() => {
    user = { userId: 'me', permissions: ['citation.read', 'citation.write', 'picklist.read'] };
    record = base;
    saved.length = 0;
    saveAnswer = undefined;
    acquired = 0;
    settings.citationCorrectionReasonRequired = true;
  });

  /** Opens the correction of an issued citation, past the warning. */
  async function startCorrection() {
    await userEvent.click(await screen.findByRole('button', { name: /Correct issued citation…/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
  }

  it('modifies a pending citation at once and saves the change with every other part as read', async () => {
    const { container } = mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
    const description = screen.getByRole('textbox', { name: 'Description' });
    await userEvent.clear(description);
    await userEvent.type(description, 'Speeding in a school zone');
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({
      description: 'Speeding in a school zone',
      citationNum: 'CT-1',
      courtId: 'court1',
      issueDate: '2026-11-20T14:05:00',
      issueTimeUnknown: null,
      expectedVersion: 'v7',
      atTimeOfName: null,
      violationFlags: null,
      officerProfile: { officerName: 'Ofc. Chen' },
      vehicle: { plateNumber: 'ABC1234' },
      offenseDetails: { courtAppearanceDateTime: '2026-12-15T09:00:00', affidavitSignedDate: '2026-11-20' },
      texasDetails: { docketNumber: 'D-1', pageNumber: null },
    });
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    // Save ends the edit and releases the lock, as on the incident: Modify is offered again, not "Resume editing".
    expect(await screen.findByRole('button', { name: /^Modify/ })).toBeInTheDocument();
    expect(record.isLocked).toBe(false);
    expect(screen.queryByText(/You are editing/)).not.toBeInTheDocument();
  });

  it('offers "Correct issued citation…" on an issued one, never Modify, and takes the lock only after the warning', async () => {
    record = { ...base, isIssued: true };
    mount();
    const correct = await screen.findByRole('button', { name: /Correct issued citation…/ });
    expect(screen.queryByRole('button', { name: /^Modify/ })).not.toBeInTheDocument();
    // The Modify key does nothing on an issued citation.
    fireEvent.keyDown(document.body, { key: 'F2' });
    expect(acquired).toBe(0);

    await userEvent.click(correct);
    const dialog = await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' });
    expect(within(dialog).getByText(/a change here does not change it/)).toBeInTheDocument();
    expect((await axe(dialog)).violations).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(acquired).toBe(0);

    await userEvent.click(screen.getByRole('button', { name: /Correct issued citation…/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
    expect(screen.getByText('Correcting an issued citation')).toBeInTheDocument();
  });

  it('releases the lock when a correction of an issued citation is saved, offering the correction again', async () => {
    record = { ...base, isIssued: true };
    mount();
    await startCorrection();
    const description = screen.getByRole('textbox', { name: 'Description' });
    await userEvent.clear(description);
    await userEvent.type(description, 'Corrected');
    await userEvent.type(screen.getByRole('textbox', { name: /Reason for the correction/ }), 'Typo on the copy');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: /Correct issued citation…/ })).toBeInTheDocument();
    expect(record.isLocked).toBe(false);
  });

  it('asks why on a correction where the agency requires it, refuses none before sending, and sends the reason', async () => {
    record = { ...base, isIssued: true };
    const { container } = mount();
    await startCorrection();
    const reason = screen.getByRole('textbox', { name: /Reason for the correction/ });
    expect(reason).toBeRequired();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' 45 in a 30');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() =>
      expect(reason).toHaveAccessibleDescription(/Say why you are correcting this issued citation\./),
    );
    expect(saved).toHaveLength(0);
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.type(reason, '  Speed was misread  ');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ description: 'Speeding 45 in a 30', correctionReason: 'Speed was misread' });

    // The next correction gives its own reason: the field starts empty again.
    await screen.findByText('Saved.');
    await startCorrection();
    expect(screen.getByRole('textbox', { name: /Reason for the correction/ })).toHaveValue('');
  });

  it("puts the server's refusal of the reason on its field and keeps the edit", async () => {
    record = { ...base, isIssued: true };
    // The screen read the agency as not requiring one; the server, which decides, does.
    settings.citationCorrectionReasonRequired = false;
    mount();
    await startCorrection();
    const reason = screen.getByRole('textbox', { name: /Reason for the correction/ });
    expect(reason).not.toBeRequired();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Validation failed',
      errors: { CorrectionReason: ['Say why you are correcting this issued citation.'] },
    });
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() =>
      expect(reason).toHaveAccessibleDescription(/Say why you are correcting this issued citation\./),
    );
    expect(saved[0]).toMatchObject({ correctionReason: null });
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding again');
  });

  it('saves a correction without a reason where the agency lets it', async () => {
    record = { ...base, isIssued: true };
    settings.citationCorrectionReasonRequired = false;
    mount();
    await startCorrection();
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ description: 'Speeding again', correctionReason: null });
  });

  it('asks no reason when a pending citation is modified', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    expect(screen.queryByRole('textbox', { name: /Reason for the correction/ })).not.toBeInTheDocument();
  });

  it('refuses to clear an issued citation’s number before sending anything', async () => {
    record = { ...base, isIssued: true, isLocked: true, lockedByUserId: 'me' };
    settings.citationCorrectionReasonRequired = false;
    mount();
    // Held by this user already (another tab): resuming an issued citation's edit asks first too.
    await userEvent.click(await screen.findByRole('button', { name: /Resume editing/ }));
    await userEvent.click(
      within(await screen.findByRole('alertdialog', { name: 'Correct this issued citation?' })).getByRole('button', {
        name: 'Continue',
      }),
    );
    await screen.findByText(/You are editing/);
    await userEvent.clear(screen.getByRole('textbox', { name: 'Citation number' }));
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    expect((await screen.findAllByText('An issued citation keeps its citation number.')).length).toBeGreaterThan(0);
    expect(saved).toHaveLength(0);
  });

  it('asks before clearing a pending citation’s saved number, which is not assigned again', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.clear(screen.getByRole('textbox', { name: 'Citation number' }));
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    const dialog = await screen.findByRole('alertdialog', { name: 'Clear the citation number?' });
    expect(saved).toHaveLength(0);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Clear it and save' }));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]).toMatchObject({ citationNum: null });
  });

  it('ends the edit on a version conflict and keeps the values read only', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    saveAnswer = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' });
    await userEvent.click(screen.getAllByRole('button', { name: /^Save/ })[0] as HTMLElement);
    expect(await screen.findByText('This citation changed since you began editing')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Show the newest version' })).toBeInTheDocument();
  });

  it('takes the lock with the Modify key on a pending citation (the control for the issued case)', async () => {
    mount();
    await screen.findByRole('button', { name: /^Modify/ });
    fireEvent.keyDown(document.body, { key: 'F2' });
    await screen.findByText(/You are editing/);
    expect(acquired).toBe(1);
  });

  it('asks before releasing with unsaved changes, and keeps editing on Cancel', async () => {
    mount();
    await userEvent.click(await screen.findByRole('button', { name: /^Modify/ }));
    await screen.findByText(/You are editing/);
    await userEvent.type(screen.getByRole('textbox', { name: 'Description' }), ' again');
    await userEvent.click(screen.getByRole('button', { name: /^Release/ }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Release without saving?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.getByText(/You are editing/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Description' })).toHaveValue('Speeding again');
    expect(saved).toHaveLength(0);
  });

  it('offers no Modify or correction without citation.write', async () => {
    user = { userId: 'me', permissions: ['citation.read', 'picklist.read'] };
    mount();
    expect(await screen.findByText('You can read this citation but not edit it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modify|Correct issued/ })).not.toBeInTheDocument();
  });
});
