// A draft's filled-in answers follow what is saved on its screen (roadmap 4.13, entry by type, E13): each part's save starts
// the follow, edits not saved yet go on from the version it moved the report to, and "Save and open" does not open a report
// whose answers are out of step. The screen's own children and the follow itself (useFollowFilledAnswers.test.tsx) are
// stood in for, so the test is about the wiring in IncidentScreen alone.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => vi.fn(),
  useBlocker: () => ({ status: 'idle', proceed: vi.fn(), reset: vi.fn() }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: () => true,
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      lockTimeoutSeconds: 600,
      hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
      ambiguousLocalTime: 'ask',
    },
    error: null,
  }),
}));
const stopEditing = vi.fn(async () => undefined);
vi.mock('../../locks/useRecordLock', () => ({
  isTransient: () => false,
  useRecordLock: () => ({
    mode: 'editing',
    takenOver: false,
    noteActivity: vi.fn(),
    startEditing: vi.fn(),
    stopEditing,
    markReleased: vi.fn(),
  }),
}));
vi.mock('../../locks/LockBanner', () => ({ LockBanner: () => null }));
vi.mock('../../locks/AmendmentReasonDialog', () => ({ AmendmentReasonDialog: () => null }));

const follow = vi.fn<(at: string, placeBefore?: string | null, read?: Promise<unknown>) => Promise<boolean>>();
/** The reads each part's save set going, handed to the follow as they are. */
const reads = { property: Promise.resolve('property'), nibrs: Promise.resolve('nibrs') };
const settled = vi.fn(async () => undefined);
let onMoved: (before: string, now: string) => void;
vi.mock('./useFollowFilledAnswers', () => ({
  useFollowFilledAnswers: (_incident: unknown, _user: unknown, moved: typeof onMoved) => {
    onMoved = moved;
    return { follow, settled, notice: (at: string) => <p>Followed at {at}</p> };
  },
}));

let changeType: {
  settled: unknown;
  onMoved: typeof onMoved;
  canChange: boolean;
  follow: (read: Promise<unknown>) => void;
};
vi.mock('./entry/ChangeTypeDialog', () => ({
  useChangeType: (_incident: unknown, _user: unknown, options: typeof changeType) => {
    changeType = options;
    return { button: <button>Change type</button>, notice: null };
  },
}));

const saveIncident = vi.fn();
const report = {
  id: '11111111-1111-4111-8111-111111111111',
  recordNumber: 41,
  status: 'Draft',
  reviewStatus: 'None',
  isDeleted: false,
  isVoided: false,
  isLocked: false,
  locationId: 'loc-elm',
  version: 'v1',
  createdAtUtc: '2026-12-01T10:00:00Z',
  updatedAtUtc: '2026-12-01T10:00:00Z',
  details: { incidentNum: '26-004101', description: '', cfsNum: '', localNum: '' },
};
vi.mock('./api', async (original) => {
  const actual = await original<typeof import('./api')>();
  return {
    ...actual,
    incidentQuery: (id: string) => ({ queryKey: actual.incidentKeys.detail(id), queryFn: () => report }),
    saveIncident: (...args: unknown[]) => saveIncident(...args),
    incidentReviewQuery: () => ({ queryKey: ['review'], queryFn: () => null, enabled: false }),
    incidentReadinessQuery: () => ({ queryKey: ['readiness'], queryFn: () => null, enabled: false }),
    incidentChargesQuery: () => ({ queryKey: ['charges'], queryFn: () => [], enabled: false }),
  };
});
type Told = (read: Promise<unknown>) => Promise<unknown>;
vi.mock('./nibrs/NibrsSection', () => ({
  NibrsSection: ({ onChanged, followNotice }: { onChanged: Told; followNotice: ReactNode }) => (
    <div data-testid="nibrs">
      <button onClick={() => void onChanged(reads.nibrs)}>Change the NIBRS part</button>
      {followNotice}
    </div>
  ),
}));
vi.mock('../property/IncidentPropertySection', () => ({
  IncidentPropertySection: ({ onChanged }: { onChanged: Told }) => (
    <button onClick={() => void onChanged(reads.property)}>Add an item</button>
  ),
}));
let saveAndOpen: () => Promise<boolean>;
let settledForOpen: unknown;
vi.mock('./LifecycleBar', () => ({
  LifecycleBar: (props: { save: () => Promise<boolean>; settled: unknown }) => {
    saveAndOpen = props.save;
    settledForOpen = props.settled;
    return null;
  },
}));
let settledForSubmit: unknown;
vi.mock('./review/ReviewSlot', () => ({
  ReviewSlot: (props: { settled: unknown }) => {
    settledForSubmit = props.settled;
    return null;
  },
}));
for (const [path, name] of [
  ['./review/ReopenRequestSlot', 'ReopenRequestSlot'],
  ['./StateBanners', 'StateBanners'],
  ['./ReadinessPanel', 'ReadinessPanel'],
  ['./DuplicateWarning', 'DuplicateWarning'],
  ['./PeopleSection', 'PeopleSection'],
  ['./FamilyViolenceSection', 'FamilyViolenceSection'],
  ['./OffensesSection', 'OffensesSection'],
  ['./LinkedRecordsSections', 'IncidentArrestsSection'],
  ['../evidence/DigitalEvidenceCard', 'DigitalEvidenceCard'],
  ['../evidence/HoldsPanel', 'ReportHolds'],
  ['../cases/IncidentCaseCard', 'IncidentCaseCard'],
  ['../../components/NarrativesSection', 'NarrativesSection'],
  ['../../components/LocationPicker', 'LocationPicker'],
] as const) {
  vi.doMock(path, async (original) => ({ ...(await original<object>()), [name]: () => null }));
}

const { IncidentScreen } = await import('./IncidentScreen');

async function mount() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentScreen id={report.id} />
    </QueryClientProvider>,
  );
  await screen.findByTestId('nibrs');
  return client;
}
const typeCallNumber = (value: string) =>
  fireEvent.change(screen.getByRole('textbox', { name: /CFS number/ }), { target: { value } });
const save = () => act(async () => (document.getElementById('incident') as HTMLFormElement).requestSubmit());
const sentVersion = () => (saveIncident.mock.calls[0]?.[1] as { expectedVersion: unknown }).expectedVersion;

beforeEach(() => {
  for (const fn of [follow, settled, saveIncident, stopEditing]) fn.mockReset();
  follow.mockResolvedValue(true);
  saveIncident.mockImplementation(async (_id: string, body: { cfsNum?: string | null }) => ({
    ...report,
    version: 'v2',
    details: { ...report.details, cfsNum: body.cfsNum ?? '' },
  }));
});

it('follows a change of the property and of the NIBRS part, and says at each what followed it', async () => {
  await mount();
  await userEvent.click(screen.getByRole('button', { name: 'Add an item' }));
  await userEvent.click(screen.getByRole('button', { name: 'Change the NIBRS part' }));
  expect(follow.mock.calls.map(([at, placeBefore]) => [at, placeBefore])).toEqual([
    ['property', undefined],
    ['nibrs', undefined],
  ]);
  expect(follow.mock.calls[0]?.[2]).toBe(reads.property);
  expect(follow.mock.calls[1]?.[2]).toBe(reads.nibrs);
  expect(screen.getByRole('button', { name: 'Add an item' }).closest('section')).toHaveTextContent(
    'Followed at property',
  );
  expect(screen.getByTestId('nibrs')).toHaveTextContent('Followed at nibrs');
  expect(screen.getByText('Followed at report')).toBeInTheDocument();
});

it('saves what was typed before a follow moved the report, with the version it moved to', async () => {
  await mount();
  typeCallNumber('26-1');
  act(() => onMoved('v1', 'v1-followed'));
  await save();
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  expect(sentVersion()).toBe('v1-followed');
});

it('keeps the version the edits began from where somebody else’s change came between', async () => {
  await mount();
  typeCallNumber('26-1');
  act(() => onMoved('v-theirs', 'v-followed'));
  await save();
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  // The server refuses it: the edits were made over a report nobody here has seen.
  expect(sentVersion()).toBe('v1');
});

it('waits for a follow being sent before it saves, then follows its own save with the place the report had', async () => {
  let answered: () => void = () => undefined;
  settled.mockImplementationOnce(() => new Promise<undefined>((resolve) => (answered = () => resolve(undefined))));
  await mount();
  typeCallNumber('26-1');
  await save();
  expect(settled).toHaveBeenCalledTimes(1);
  expect(saveIncident).not.toHaveBeenCalled();
  // It moved the report meanwhile: the save goes on from there.
  await act(async () => {
    onMoved('v1', 'v1-followed');
    answered();
  });
  await waitFor(() => expect(follow).toHaveBeenCalledWith('report', 'loc-elm'));
  expect(sentVersion()).toBe('v1-followed');
  await waitFor(() => expect(stopEditing).toHaveBeenCalledTimes(1));
});

it('follows no save that was refused', async () => {
  saveIncident.mockRejectedValue(new Error('down'));
  await mount();
  typeCallNumber('26-1');
  await save();
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  await act(async () => undefined);
  expect(follow).not.toHaveBeenCalled();
});

it('does not open a report saved with answers out of step, and lets a plain save go', async () => {
  follow.mockResolvedValue(false);
  await mount();
  typeCallNumber('26-1');
  let opens: boolean | undefined;
  await act(async () => {
    opens = await saveAndOpen();
  });
  expect(saveIncident).toHaveBeenCalledTimes(1);
  expect(opens).toBe(false);
  expect(stopEditing).not.toHaveBeenCalled();

  typeCallNumber('26-2');
  await save();
  // The save itself stands: editing ends as after any save.
  await waitFor(() => expect(stopEditing).toHaveBeenCalledTimes(1));
});

it('goes on from a change of the draft’s type with what was typed, as after a follow', async () => {
  await mount();
  expect(changeType).toMatchObject({ settled, canChange: true });
  typeCallNumber('26-1');
  act(() => changeType.onMoved('v1', 'v1-changed'));
  await save();
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  expect(sentVersion()).toBe('v1-changed');
});

it('has the filled-in answers follow a change of the draft’s type, and says at the top what followed', async () => {
  await mount();
  const read = Promise.resolve('report');
  act(() => changeType.follow(read));
  expect(follow).toHaveBeenCalledWith('report', undefined, read);
});

it('has a submit and an open wait for a follow being sent', async () => {
  await mount();
  expect(settledForSubmit).toBe(settled);
  expect(settledForOpen).toBe(settled);
});

it('asks before a save that would leave out text typed in the charge box', async () => {
  await mount();
  // The offenses are stood in for here: a box with the id of theirs holds what was typed.
  const box = Object.assign(document.createElement('input'), { id: 'incident-charge', value: 'x' });
  document.body.append(box);
  await save();
  const asked = await screen.findByRole('alertdialog', { name: 'Leave out what you typed?' });
  expect(asked).toHaveTextContent('“Add an offense”');
  expect(saveIncident).not.toHaveBeenCalled();
  await userEvent.click(screen.getByRole('button', { name: 'Save without it' }));
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  box.remove();
});

it('holds the save before a transition the same way, and saves once told to leave it out', async () => {
  await mount();
  const box = Object.assign(document.createElement('input'), { id: 'incident-charge', value: 'x' });
  document.body.append(box);
  let saved: boolean | undefined;
  await act(async () => {
    saved = await saveAndOpen();
  });
  expect(saved).toBe(false);
  expect(saveIncident).not.toHaveBeenCalled();
  await userEvent.click(await screen.findByRole('button', { name: 'Save without it' }));
  await waitFor(() => expect(saveIncident).toHaveBeenCalledTimes(1));
  expect(stopEditing).not.toHaveBeenCalled();
  box.remove();
});
