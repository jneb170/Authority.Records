// The NIBRS section: what the server's view holds, drawn over its code lists; the segments changed only while the
// report is edited, each change sent as the API takes it; the findings with their source; the clearance for holders of
// incident.clear where the view allows it. The API calls, the name search and the router link are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';
import type { ReportPersons } from '../people';
import { goToSection } from '../../../layout/screenSections';
import type { IncidentNibrs, NibrsFinding, NibrsOffense, NibrsReportStatus } from './api';
import { nibrsHeadingIds } from './NibrsPart';
import { NibrsSection } from './NibrsSection';
import { emptyNibrs, lists, noDrugPriority, texasAgencyLists } from './testLists';

type LastSubmission = NonNullable<NibrsReportStatus['lastSubmission']>;

let view: IncidentNibrs = emptyNibrs();
let codeLists = lists;
/** The report's people (GET /incidents/{id}/persons), and each read of them. */
let persons: ReportPersons | Error = { people: [], arrestees: [] };
const personsRead = vi.fn();
const calls = {
  addOffense: vi.fn(),
  updateOffense: vi.fn(),
  removeOffense: vi.fn(),
  addOffensesFromCharges: vi.fn(),
  addVictim: vi.fn(),
  updateVictim: vi.fn(),
  addOffender: vi.fn(),
  updateOffender: vi.fn(),
  addUnknownOffender: vi.fn(),
  setCargoTheft: vi.fn(),
  setClearance: vi.fn(),
  removeClearance: vi.fn(),
  setPropertyLoss: vi.fn(),
  setDrugPriority: vi.fn(),
};

// The tests of what the open part holds start with it open; those of the line, and of what opens it, as it is (closed).
const partStart = vi.hoisted(() => ({ open: false }));
vi.mock('./NibrsPart', async (original) => {
  const { useState } = await import('react');
  const part = await original<typeof import('./NibrsPart')>();
  return {
    ...part,
    usePartOpening: (args: Parameters<typeof part.usePartOpening>[0]) => {
      const opening = part.usePartOpening(args);
      const [first, setFirst] = useState(partStart.open);
      return {
        ...opening,
        shown: first || opening.shown,
        setOpened: (open: boolean) => {
          setFirst(false);
          opening.setOpened(open);
        },
      };
    },
  };
});

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params ?? {}).reduce((p, [k, v]) => p.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentNibrsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'nibrs'],
    queryFn: () => Promise.resolve(view),
  }),
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => Promise.resolve(codeLists) }),
  addOffense: (...a: unknown[]) => calls.addOffense(...a),
  updateOffense: (...a: unknown[]) => calls.updateOffense(...a),
  removeOffense: (...a: unknown[]) => calls.removeOffense(...a),
  addOffensesFromCharges: (...a: unknown[]) => calls.addOffensesFromCharges(...a),
  addVictim: (...a: unknown[]) => calls.addVictim(...a),
  updateVictim: (...a: unknown[]) => calls.updateVictim(...a),
  addOffender: (...a: unknown[]) => calls.addOffender(...a),
  updateOffender: (...a: unknown[]) => calls.updateOffender(...a),
  addUnknownOffender: (...a: unknown[]) => calls.addUnknownOffender(...a),
  setCargoTheft: (...a: unknown[]) => calls.setCargoTheft(...a),
  setClearance: (...a: unknown[]) => calls.setClearance(...a),
  removeClearance: (...a: unknown[]) => calls.removeClearance(...a),
  setPropertyLoss: (...a: unknown[]) => calls.setPropertyLoss(...a),
  setDrugPriority: (...a: unknown[]) => calls.setDrugPriority(...a),
}));
vi.mock('../people', async (original) => ({
  ...(await original<typeof import('../people')>()),
  incidentPersonsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'persons'],
    queryFn: () => {
      personsRead(id);
      return persons instanceof Error ? Promise.reject(persons) : Promise.resolve(persons);
    },
  }),
}));
// The name index search is the Arrests track's (tested there): here a choice is one button.
vi.mock('../../arrests/ArresteePicker', () => ({
  NameSearch: ({ id, label, onChoose }: { id: string; label: string; onChoose: (n: unknown) => void }) => (
    <button id={id} type="button" onClick={() => onChoose({ id: 'name-9', label: 'Doe, John' })}>
      {label}
    </button>
  ),
}));

// The organization search is the names profile's (tested there): here a choice is one button, a school (no suggested type).
vi.mock('../../names/profile/BusinessPicker', () => ({
  BusinessPicker: ({ id, label, onChoose }: { id: string; label: string; onChoose: (o: unknown) => void }) => (
    <button
      id={id}
      type="button"
      onClick={() => onChoose({ id: 'org-9', name: 'Plano ISD', recordNumber: 9, organizationType: 'School' })}
    >
      {label}
    </button>
  ),
}));

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const incident = { id: 'inc-1', recordNumber: 10005, status: 'Open', isDeleted: false, isVoided: false } as Incident;
const writer = ['incident.read', 'incident.write', 'name.read'];

const assault = (over: Partial<NibrsOffense['details']> = {}): NibrsOffense => ({
  id: 'off-1',
  offenseCode: '13A',
  offenseName: 'Aggravated Assault',
  crimeAgainst: 'Person',
  details: {
    attemptedCompleted: 'C',
    offenderSuspectedOfUsing: ['N'],
    biasMotivations: ['88'],
    locationType: '20',
    weapons: [{ code: '12', automatic: false }],
    criminalActivities: [],
    ...over,
  },
});

function show({
  editing = false,
  permissions = writer,
  report = incident,
}: { editing?: boolean; permissions?: string[]; report?: Incident } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onActivity = vi.fn();
  const onDraft = vi.fn();
  partStart.open = editing;
  const ui = (editingNow: boolean) => (
    <QueryClientProvider client={client}>
      <section aria-labelledby="sec-nibrs">
        <NibrsSection
          incident={report}
          user={user(...permissions)}
          settings={settings}
          editing={editingNow}
          canChange
          headingId="sec-nibrs"
          onActivity={onActivity}
          onDraft={onDraft}
        />
      </section>
    </QueryClientProvider>
  );
  const result = render(ui(editing));
  /** The lock lapses or is taken again: the same section, editing or not. */
  const setEditing = (editingNow: boolean) => result.rerender(ui(editingNow));
  /** Someone else changes the report: the view is read again. */
  const reread = () => client.invalidateQueries();
  return { ...result, client, onActivity, onDraft, setEditing, reread };
}

/** Opens the section of a report that is being read, where it is one line (roadmap 4.13, D5). */
const openNibrs = async () => userEvent.click(await screen.findByRole('button', { name: 'Open NIBRS' }));

const lockLapsed = () =>
  new ApiProblem(409, { title: 'Not locked', status: 409, code: 'record.lock.notHeld', detail: 'Lock lapsed.' });
const forbidden = () =>
  new ApiProblem(403, { title: 'Forbidden', status: 403, detail: 'You may not change this report.' });

/** An attempted burglary: it uses property, and its DE 7 allows None and Unknown. */
const burglary = (over: Partial<NibrsOffense> = {}): NibrsOffense => ({
  id: 'off-2',
  offenseCode: '220',
  offenseName: 'Burglary/Breaking & Entering',
  crimeAgainst: 'Property',
  details: {
    attemptedCompleted: 'A',
    offenderSuspectedOfUsing: ['N'],
    biasMotivations: ['88'],
    locationType: '20',
    methodOfEntry: 'F',
    criminalActivities: [],
  },
  propertyLoss: null,
  propertyLossDerived: null,
  drugTypesNotSeized: [],
  ...over,
});

/**
 * Waits for a save to be over. Its view shows before the section is free again, with the controls still disabled; the
 * message comes as they are freed and takes the focus a frame later, and a list opened before that closes as it moves.
 */
async function saveSaid(message: string) {
  const said = await screen.findByText(message);
  await waitFor(() => expect(said.closest('[tabindex="-1"]')).toHaveFocus());
}

/** Opens the editor of the assault and types a location the save will send. */
async function editAssault() {
  await userEvent.click(await screen.findByRole('button', { name: /Edit 13A Aggravated Assault/ }));
  const editor = screen.getByRole('region', { name: /13A Aggravated Assault/ });
  // The editor takes the focus a frame after it opens; a list opened before that would close as it moves.
  await waitFor(() => expect(editor).toContainElement(document.activeElement as HTMLElement));
  await userEvent.click(within(editor).getByRole('button', { name: /Location type/ }));
  await userEvent.click(await screen.findByRole('option', { name: 'Hotel/Motel/Etc.' }));
  return editor;
}

beforeEach(() => {
  view = emptyNibrs();
  codeLists = lists;
  persons = { people: [], arrestees: [] };
  personsRead.mockReset();
  for (const fn of Object.values(calls)) fn.mockReset().mockResolvedValue(undefined);
});

describe('reading', () => {
  it('tells a user who may change it to press Modify, and says nothing of it while editing', async () => {
    view = emptyNibrs();
    const { unmount } = show();
    await openNibrs();
    expect(await screen.findByText(/Press Modify to add or change them/)).toBeInTheDocument();
    unmount();
    show({ editing: true });
    await screen.findByText(/What the FBI receives/);
    expect(screen.queryByText(/Press Modify to add or change them/)).toBeNull();
  });

  it('shows the segments over the lists, the findings with their source, and offers no change', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      victims: [
        {
          id: 'v-1',
          sequenceNumber: 1,
          sequenceLabel: '001',
          nameDisplay: 'Lee, Ann',
          nameRecordNumber: 7,
          details: { victimType: 'I', nameId: 'name-7', offenseCodes: ['13A'], age: '34', sex: 'F', injuries: ['M'] },
        },
      ],
      offenders: [
        {
          id: 'o-1',
          sequenceNumber: 1,
          sequenceLabel: '01',
          isUnknown: false,
          nameDisplay: null,
          nameRecordNumber: null,
          details: { age: '2530', sex: 'M' },
        },
      ],
      findings: [
        {
          errorNumber: '401',
          severity: 'Error',
          segment: 'Victim',
          itemId: 'v-1',
          itemLabel: 'Victim 001',
          message: 'Enter the relationship.',
          sourceLabel: 'FBI error 401',
        },
        {
          errorNumber: 'T-221',
          severity: 'Warning',
          segment: 'Offense',
          itemId: 'off-1',
          itemLabel: '13A',
          message: 'A Texas rule.',
          sourceLabel: 'DPS warning T-221',
        },
      ],
      errorCount: 1,
      warningCount: 1,
    });
    const { container } = show();
    await openNibrs();

    expect(await screen.findByRole('heading', { name: '13A Aggravated Assault' })).toBeInTheDocument();
    expect(screen.getByText('1 to fix')).toBeInTheDocument();
    expect(screen.getByText('Residence/Home')).toBeInTheDocument();
    expect(screen.getByText('Handgun')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Victim 001' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Lee, Ann' })).toHaveAttribute('href', '/app/names/name-7');
    expect(screen.getByText('age 34 · female')).toBeInTheDocument();
    expect(screen.getByText('Apparent Minor Injury')).toBeInTheDocument();
    expect(screen.getByText('age 25–30 · male')).toBeInTheDocument();

    const findings = within(screen.getByRole('region', { name: 'NIBRS check' }));
    expect(findings.getByText('FBI error 401')).toBeInTheDocument();
    expect(findings.getByText('DPS warning T-221')).toBeInTheDocument();
    expect(findings.getByText('Error')).toBeInTheDocument();
    expect(findings.getByText('Warning')).toBeInTheDocument();

    expect(screen.queryByRole('button', { name: /Add offense|Edit|Remove|Add from charges/ })).not.toBeInTheDocument();
    expect(screen.getByText('TX1234500')).toBeInTheDocument();
    // Classic B4: nothing of the section is left to the classic page.
    expect(screen.queryByRole('link', { name: /classic view/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  const reportStatus = (lastSubmission: NonNullable<IncidentNibrs['reportStatus']>['lastSubmission']) =>
    ({
      sourceKind: 'Incident',
      sourceId: 'i-1',
      reportType: 'GroupAIncident',
      isReported: true,
      status: 'ChangedSinceAcceptance',
      lastSubmission,
    }) as IncidentNibrs['reportStatus'];

  it("shows the last submission that carried the report with the state's numbers and a link to it", async () => {
    view = emptyNibrs({
      reportStatus: reportStatus({
        submissionId: 'sub-7',
        itemId: 'item-1',
        reportingYear: 2026,
        reportingMonth: 10,
        sequence: 2,
        sentOn: '2026-11-03',
        action: 'Replace',
        outcome: 'Rejected',
        outcomeAtUtc: '2026-11-05T15:00:00',
        outcomeSource: 'Response',
        rejectedAfterAcceptance: true,
        results: [
          {
            kind: 'Error',
            number: '404',
            segmentLevel: '4',
            dataElement: '13',
            message: 'the value is not valid',
            valueInError: 'XX',
            recordedByHand: false,
            responseLine: 3,
            submissionRecordNumber: null,
          },
        ],
        resultsWithheld: ['Results about property are withheld from you.'],
      }),
    });
    const { container } = show();
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Last submission' });
    expect(within(block).getByText('October 2026')).toBeInTheDocument();
    expect(within(block).getByText(/Replacement/)).toBeInTheDocument();
    expect(within(block).getByText('Rejected')).toBeInTheDocument();
    expect(within(block).getByText('Rejected after acceptance')).toBeInTheDocument();
    expect(within(block).getByText('Error 404, Level 4, DE 13')).toBeInTheDocument();
    expect(within(block).getByText(/the value is not valid/)).toBeInTheDocument();
    expect(within(block).getByText('Results about property are withheld from you.')).toBeInTheDocument();
    expect(within(block).getByRole('link', { name: 'Open the October 2026 submission' })).toHaveAttribute(
      'href',
      '/app/nibrs/submissions/sub-7',
    );
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows no last submission when the server gives none', async () => {
    view = emptyNibrs({ reportStatus: reportStatus(null) });
    show();
    await openNibrs();
    await screen.findByRole('region', { name: 'NIBRS check' });
    expect(screen.queryByRole('region', { name: 'Last submission' })).not.toBeInTheDocument();
  });
});

/** The state's answer to the last submission that carried the report. */
const submission = (over: Partial<LastSubmission> = {}): LastSubmission => ({
  submissionId: 'sub-7',
  itemId: 'item-1',
  reportingYear: 2026,
  reportingMonth: 10,
  sequence: 2,
  sentOn: '2026-11-03',
  action: 'Report',
  outcome: 'Accepted',
  outcomeAtUtc: '2026-11-05T15:00:00',
  outcomeSource: 'Response',
  rejectedAfterAcceptance: false,
  results: [],
  resultsWithheld: [],
  ...over,
});
const status = (over: Partial<NibrsReportStatus> = {}) =>
  ({
    sourceKind: 'Incident',
    sourceId: 'inc-1',
    reportType: 'GroupAIncident',
    isReported: true,
    status: 'NotAccepted',
    ...over,
  }) as NibrsReportStatus;
const finding = (over: Partial<NibrsFinding> = {}): NibrsFinding => ({
  errorNumber: '401',
  severity: 'Error',
  segment: 'Victim',
  itemId: 'v-1',
  itemLabel: 'Victim 001',
  message: 'Enter the relationship.',
  sourceLabel: 'FBI error 401',
  ...over,
});
/** A Texas report with every block the section has. */
const everyBlock = () =>
  emptyNibrs({
    offenses: [assault(), burglary()],
    arrestees: [{ sequenceNumber: 1, sequenceLabel: '01', canOpen: false } as IncidentNibrs['arrestees'][number]],
    texas: {
      familyViolence: {
        applies: true,
        derived: true,
        override: null,
        effective: true,
        reason: 'Victim 001 was the offender’s spouse.',
        needsChoice: false,
      },
      sexualAssault: [],
      offersSexualAssault: true,
      drugSeizure: {
        marijuanaFieldType: 3,
        marijuanaFieldCount: 2,
        methamphetamineLabs: 1,
        precursors: [{ quantity: 1200, measurement: 'GM' }],
      },
    },
    reportStatus: status({ lastSubmission: submission() }),
  });
/** The section's card: what the line says, open or closed. */
const card = () => screen.getByRole('region', { name: 'NIBRS' });
const closedLine = () => screen.findByRole('button', { name: 'Open NIBRS' });

describe('one line, read or edited (roadmap 4.13, D5)', () => {
  it('says that the report passes and where it stands with the state, and opens to the rest', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      reportStatus: status({ status: 'Accepted', acceptedOn: '2026-11-05', lastSubmission: submission() }),
    });
    const { container } = show();
    const button = await closedLine();
    expect(button).toHaveAttribute('aria-expanded', 'false');
    expect(card()).toHaveTextContent(/^NIBRSPasses the NIBRS checkReport status:AcceptedOpen$/);
    // Nothing else of the part is drawn, and the heading is the card's name.
    expect(within(card()).getAllByRole('heading')).toHaveLength(1);
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(button);
    const close = screen.getByRole('button', { name: 'Close NIBRS' });
    expect(close).toHaveAttribute('aria-expanded', 'true');
    expect(close).toHaveFocus();
    expect(screen.getByRole('heading', { name: '13A Aggravated Assault' })).toBeInTheDocument();
    for (const name of ['Report status', 'Last submission', 'NIBRS check'])
      expect(screen.getByRole('region', { name })).toBeInTheDocument();
    // Opened, the status is said once, in its panel.
    expect(screen.queryByText('Report status:')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(close);
    expect(screen.queryByRole('heading', { name: '13A Aggravated Assault' })).not.toBeInTheDocument();
    expect(await closedLine()).toHaveFocus();
  });

  it('counts what the check found and shows every finding without being opened', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      findings: [
        finding(),
        finding({ errorNumber: 'T-1920', severity: 'Warning', segment: 'Offense', itemId: 'off-1', itemLabel: '13A' }),
      ],
      errorCount: 1,
      warningCount: 1,
    });
    const { container } = show();
    await closedLine();
    expect(within(card()).getByText('1 to fix')).toBeInTheDocument();
    expect(screen.queryByText('Passes the NIBRS check')).not.toBeInTheDocument();
    const check = screen.getByRole('region', { name: 'NIBRS check' });
    expect(within(check).getAllByRole('listitem')).toHaveLength(2);
    expect(within(check).getByText('Victim 001')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    // Drawn once: opened, the same list stands under the segments.
    await openNibrs();
    expect(screen.getAllByRole('region', { name: 'NIBRS check' })).toEqual([check]);
    expect(
      screen.getByRole('region', { name: 'NIBRS victims' }).compareDocumentPosition(check) &
        Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
  });

  it("shows an arrestee's findings too, which stand in the arrestee's row once it is open, with the link to fix them", async () => {
    view = emptyNibrs({
      offenses: [assault()],
      arrestees: [
        {
          sequenceNumber: 1,
          sequenceLabel: '01',
          canOpen: true,
          recordId: 'ar-1',
          records: [{ kind: 'Arrest', id: 'ar-1', number: 'AR-2026-000002' }],
        } as IncidentNibrs['arrestees'][number],
      ],
      findings: [
        finding({
          segment: 'Arrestee',
          itemId: 'ar-1',
          itemLabel: 'Arrestee 01: Arrest AR-2026-000002',
          message: 'Enter the arrest offense (DE 45) on Arrest AR-2026-000002.',
        }),
      ],
      errorCount: 1,
    });
    show();
    await closedLine();
    const check = within(screen.getByRole('region', { name: 'NIBRS check' }));
    expect(check.getAllByRole('listitem')).toHaveLength(1);
    expect(check.getByText(/Enter the arrest offense \(DE 45\) on/)).toBeInTheDocument();
    for (const link of check.getAllByRole('link', { name: 'Arrest AR-2026-000002' }))
      expect(link).toHaveAttribute('href', '/app/arrests/ar-1#sec-nibrs');

    await openNibrs();
    expect(screen.getAllByText(/Enter the arrest offense \(DE 45\) on/)).toHaveLength(1);
    expect(
      within(screen.getByRole('region', { name: 'Arrestees' })).getByText(/Enter the arrest offense/),
    ).toBeInTheDocument();
  });

  it('says how much is to fix where there is no Group A offense, as on a standalone Texas line', async () => {
    view = emptyNibrs({
      findings: [finding({ segment: 'Sexual assault', itemLabel: 'Line 1' })],
      errorCount: 1,
      chargesSuggestGroupA: true,
    });
    show();
    await closedLine();
    expect(within(card()).getByText('No Group A offense')).toBeInTheDocument();
    expect(within(card()).getByText('1 to fix')).toBeInTheDocument();
    expect(screen.getByText('Line 1')).toBeInTheDocument();
    // A charge that should be reported is not behind the line either.
    expect(screen.getByText(/A linked charge can be reported as a Group A offense/)).toBeInTheDocument();
  });

  it('shows what the state sent back, and nothing of a submission it only took', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      reportStatus: status({
        lastSubmission: submission({
          outcome: 'Rejected',
          results: [
            {
              kind: 'Error',
              number: '404',
              segmentLevel: '4',
              dataElement: '13',
              message: 'the value is not valid',
              valueInError: null,
              recordedByHand: false,
              responseLine: 3,
              submissionRecordNumber: null,
            },
          ],
        }),
      }),
    });
    const { reread } = show();
    await closedLine();
    const block = within(screen.getByRole('region', { name: 'Last submission' }));
    expect(block.getByText('Rejected')).toBeInTheDocument();
    expect(block.getByText(/the value is not valid/)).toBeInTheDocument();

    for (const answer of [
      { outcome: 'Accepted', rejectedAfterAcceptance: true },
      { outcome: 'AcceptedWithWarnings' },
      { resultsWithheld: ['Results about property are withheld from you.'] },
    ] satisfies Partial<LastSubmission>[]) {
      view = emptyNibrs({ offenses: [assault()], reportStatus: status({ lastSubmission: submission(answer) }) });
      await reread();
      expect(await screen.findByRole('region', { name: 'Last submission' })).toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Open NIBRS' })).toBeInTheDocument();
    }
    for (const outcome of ['Accepted', 'None'] as const) {
      view = emptyNibrs({ offenses: [assault()], reportStatus: status({ lastSubmission: submission({ outcome }) }) });
      await reread();
      await waitFor(() => expect(screen.queryByRole('region', { name: 'Last submission' })).not.toBeInTheDocument());
    }
  });

  it.each([
    ['a report changed since it was accepted', { status: 'ChangedSinceAcceptance' }, /Resubmit it/],
    ['a deletion asked for', { status: 'DeletionNeeded', isReported: false }, /Ask the state to delete it/],
    ['a report made again after its deletion', { status: 'Deleted' }, /submit it, then record/],
    ['a first report', {}, /Not recorded as accepted by the state yet/],
  ] satisfies [string, Partial<NibrsReportStatus>, RegExp][])(
    'says that %s already waits at the state, which refuses another answer until then',
    async (_, over, asks) => {
      view = emptyNibrs({
        offenses: [assault()],
        reportStatus: status({ ...over, lastSubmission: submission({ outcome: 'Pending' }) }),
      });
      show();
      await closedLine();
      expect(within(card()).getByText(asks)).toBeInTheDocument();
      expect(
        within(screen.getByRole('region', { name: 'Last submission' })).getByText('Awaiting the state'),
      ).toBeInTheDocument();
    },
  );

  it('says what the status asks for, beside its badge', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      reportStatus: status({
        status: 'ChangedSinceAcceptance',
        acceptedOn: '2026-11-05',
        changeSummary: 'Changed since the state accepted it: Victim.',
      }),
    });
    const { reread } = show();
    await closedLine();
    expect(within(card()).getByText('Changed since acceptance')).toBeInTheDocument();
    expect(within(card()).getByText(/^The state accepted it on .*: Victim\. Resubmit it/)).toBeInTheDocument();

    view = emptyNibrs({ reportStatus: status({ status: 'DeletionNeeded', isReported: false }) });
    await reread();
    expect(await within(card()).findByText('Deletion needed')).toBeInTheDocument();
    expect(within(card()).getByText(/Ask the state to delete it/)).toBeInTheDocument();

    // Deleted at the state, and reported again since: it has to go out again.
    view = emptyNibrs({
      offenses: [assault()],
      reportStatus: status({ status: 'Deleted', deletedOn: '2026-11-20' }),
    });
    await reread();
    expect(await within(card()).findByText('Deleted')).toBeInTheDocument();
    expect(within(card()).getByText(/It is reported again now: submit it/)).toBeInTheDocument();

    // Not to be read as the incident's own deletion.
    view = emptyNibrs({ reportStatus: status({ status: 'Deleted', isReported: false, deletedOn: '2026-11-21' }) });
    await reread();
    expect(
      await within(card()).findByText('The state deleted its report of this incident on Nov 21, 2026.'),
    ).toBeInTheDocument();

    view = emptyNibrs({ offenses: [assault()], reportStatus: status() });
    await reread();
    expect(await within(card()).findByText('Not recorded as accepted by the state yet.')).toBeInTheDocument();

    // Not reported: why is for the open section, since it asks for nothing.
    const why = 'The incident reports no Group A offense.';
    view = emptyNibrs({ reportStatus: status({ isReported: false, notReportedReason: why }) });
    await reread();
    expect(await within(card()).findByText('Not reported to NIBRS now.')).toBeInTheDocument();
    await openNibrs();
    expect(screen.getByText(`Not reported to NIBRS now: ${why}`)).toBeInTheDocument();
  });

  it('shows why the case sets the clearance to who may clear, and to nobody else', async () => {
    const why = 'The case is still open, so its exceptional clearance is set by closing the case.';
    view = emptyNibrs({
      offenses: [assault()],
      administrative: { ...emptyNibrs().administrative, clearanceSetRefusal: why },
    });
    const { unmount } = show({ permissions: ['incident.read', 'incident.clear'] });
    await closedLine();
    expect(screen.getByText(why)).toBeInTheDocument();
    await openNibrs();
    expect(screen.getAllByText(why)).toHaveLength(1);
    unmount();
    show();
    await closedLine();
    expect(screen.queryByText(why)).not.toBeInTheDocument();
  });

  it('names nobody on the line: a victim by a pseudonym, one by name and an offender stay inside', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      victims: [
        {
          id: 'v-1',
          sequenceNumber: 1,
          sequenceLabel: '001',
          nameDisplay: 'Pseudonym Blue',
          nameRecordNumber: null,
          pseudonym: 'Pseudonym Blue',
          details: { victimType: 'I', offenseCodes: ['13A'] },
        },
      ],
      offenders: [
        {
          id: 'o-1',
          sequenceNumber: 1,
          sequenceLabel: '01',
          isUnknown: false,
          nameDisplay: 'Lee, Ann',
          nameRecordNumber: 7,
          details: { nameId: 'name-7' },
        },
      ],
    });
    show();
    await closedLine();
    expect(card()).not.toHaveTextContent(/Pseudonym|Lee/);
    expect(within(card()).queryByRole('link')).not.toBeInTheDocument();
    await openNibrs();
    expect(card()).toHaveTextContent('Pseudonym Blue');
    expect(card()).toHaveTextContent('Lee, Ann');
  });

  it('says that it is loading or could not be read, never that the report passes, and offers nothing to open', async () => {
    let answer: (v: IncidentNibrs) => void = () => undefined;
    view = new Promise<IncidentNibrs>((resolve) => (answer = resolve)) as unknown as IncidentNibrs;
    const { unmount } = show();
    expect(card()).toHaveTextContent(/^NIBRSLoading the NIBRS report…$/);
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
    const heading = screen.getByRole('heading', { name: 'NIBRS' });
    answer(emptyNibrs({ offenses: [assault()] }));
    expect(await screen.findByText('Passes the NIBRS check')).toBeInTheDocument();
    // The heading is one element throughout: the focus a link gave it is kept.
    expect(screen.getByRole('heading', { name: 'NIBRS' })).toBe(heading);
    unmount();

    view = Promise.reject(new Error('offline')) as unknown as IncidentNibrs;
    show();
    expect(await screen.findByText(/Could not load the NIBRS report/)).toBeInTheDocument();
    expect(card()).not.toHaveTextContent(/Passes|No Group A/);
    expect(screen.queryByRole('button', { name: 'Open NIBRS' })).not.toBeInTheDocument();
  });

  it('stays one line while the report is edited, and stays as it was opened through Modify and Save', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { setEditing } = show();
    await closedLine();
    setEditing(true);
    await closedLine();
    expect(screen.queryByRole('button', { name: /Add offense/ })).not.toBeInTheDocument();
    await openNibrs();
    expect(screen.getByRole('button', { name: /Add offense/ })).toBeInTheDocument();
    setEditing(false);
    expect(screen.getByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Close NIBRS' }));
    setEditing(true);
    await closedLine();
  });

  it('stays open with no button to close it while an entry is half written, and keeps it through the change of layout', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { setEditing, onDraft } = show();
    await closedLine();
    setEditing(true);
    await openNibrs();
    await editAssault();
    act(() => (document.activeElement as HTMLElement).blur());
    setEditing(false);
    const editor = screen.getByRole('region', { name: /13A Aggravated Assault/ });
    expect(within(editor).getByRole('button', { name: /Location type/ })).toHaveTextContent('Hotel/Motel/Etc.');
    expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/ })).not.toBeInTheDocument();
    expect(onDraft).toHaveBeenLastCalledWith(true);
    // Given up, the section stays open for the visit and can be closed again.
    await userEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
    expect(onDraft).toHaveBeenLastCalledWith(false);
  });

  it('cannot be closed over the clearance form, though nothing is typed in it yet', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    await userEvent.click(screen.getByRole('button', { name: 'Clear exceptionally' }));
    expect(screen.queryByRole('button', { name: 'Close NIBRS' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  it('keeps a refused answer in view when editing ends before the refusal comes', async () => {
    let refuse: (e: unknown) => void = () => undefined;
    calls.setCargoTheft.mockReturnValue(new Promise((_, reject) => (refuse = reject)));
    view = emptyNibrs({
      offenses: [assault()],
      administrative: { ...emptyNibrs().administrative, usesCargoTheft: true },
    });
    const { setEditing } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Cargo theft/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Yes' }));
    act(() => (document.activeElement as HTMLElement).blur());
    setEditing(false);
    refuse(forbidden());
    expect(await screen.findByText(/You may not change this report/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Close NIBRS' })).not.toBeInTheDocument();
  });

  it('keeps the second of two answers in view when it is refused after the first was saved and editing ended', async () => {
    let save: () => void = () => undefined;
    let refuse: (e: unknown) => void = () => undefined;
    calls.setCargoTheft
      .mockReturnValueOnce(new Promise<void>((resolve) => (save = resolve)))
      .mockReturnValueOnce(new Promise((_, reject) => (refuse = reject)));
    const administrative = { ...emptyNibrs().administrative, usesCargoTheft: true };
    view = emptyNibrs({ offenses: [assault()], administrative });
    const { setEditing } = show({ editing: true });
    for (const answer of ['Yes', 'No']) {
      await userEvent.click(await screen.findByRole('button', { name: /Cargo theft/ }));
      await userEvent.click(await screen.findByRole('option', { name: answer }));
    }
    act(() => (document.activeElement as HTMLElement).blur());
    view = emptyNibrs({ offenses: [assault()], administrative: { ...administrative, cargoTheft: true } });
    save();
    expect(await screen.findByRole('button', { name: /Yes.*Cargo theft/ })).toBeInTheDocument();
    await act(async () => Promise.resolve());
    setEditing(false);
    refuse(forbidden());
    expect(await screen.findByText(/You may not change this report/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Close NIBRS' })).not.toBeInTheDocument();
  });

  it('stays open over a question that waits for its answer when editing ends', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { setEditing } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Remove 13A Aggravated Assault/ }));
    const question = await screen.findByRole('alertdialog', { name: /Remove 13A Aggravated Assault/ });
    setEditing(false);
    // The offense asked about is still drawn behind the question, with no button there to close the section.
    expect(question).toBeInTheDocument();
    expect(document.getElementById('nibrs-offenses')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/, hidden: true })).not.toBeInTheDocument();
    await userEvent.click(within(question).getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  it('stays open, with nothing to close it, while a change is being sent when editing ends', async () => {
    let finish: () => void = () => undefined;
    calls.addUnknownOffender.mockReturnValue(new Promise<void>((resolve) => (finish = resolve)));
    view = emptyNibrs({ offenses: [assault()] });
    const { setEditing } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Nothing known/ }));
    act(() => (document.activeElement as HTMLElement).blur());
    setEditing(false);
    expect(screen.getByRole('heading', { name: 'Offenders' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/ })).not.toBeInTheDocument();
    finish();
    await saveSaid('Recorded that nothing is known about the offenders (00).');
    expect(screen.getByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  it('stays open when editing ends over drug types picked and not saved, though the picks go with editing', async () => {
    view = emptyNibrs({
      offenses: [
        {
          ...burglary({ id: 'off-4', offenseCode: '35A', offenseName: 'Drug/Narcotic Violations', propertyLoss: '1' }),
          crimeAgainst: 'Society',
          details: { ...burglary().details, attemptedCompleted: 'C', methodOfEntry: null, criminalActivities: ['P'] },
        },
      ],
    });
    const { setEditing, onDraft } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Drug type not seized 1/ }));
    await userEvent.click(screen.getByRole('option', { name: 'E = Marijuana' }));
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(true));
    act(() => (document.activeElement as HTMLElement).blur());
    setEditing(false);
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  it('keeps what a change said in view when the section is closed over it', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    await userEvent.click(screen.getByRole('button', { name: 'Clear exceptionally' }));
    await userEvent.type(screen.getByRole('textbox', { name: /What the conditions rest on/ }), 'The offender died.');
    await userEvent.click(screen.getByRole('button', { name: 'Save the clearance' }));
    await saveSaid('Exceptional clearance saved.');
    await userEvent.click(screen.getByRole('button', { name: 'Close NIBRS' }));
    expect(screen.getByText('Exceptional clearance saved.')).toBeInTheDocument();
  });

  it('keeps a refusal in view when the section is closed over it', async () => {
    calls.removeOffense.mockRejectedValue(forbidden());
    view = emptyNibrs({ offenses: [assault()] });
    const { setEditing } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Remove 13A Aggravated Assault/ }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove' }));
    await saveSaid('You may not change this report.');
    setEditing(false);
    await userEvent.click(await screen.findByRole('button', { name: 'Close NIBRS' }));
    expect(await closedLine()).toBeInTheDocument();
    expect(screen.getByText('You may not change this report.')).toBeInTheDocument();
  });

  it('names what its button opens, open or closed', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show();
    const body = (await closedLine()).getAttribute('aria-controls') ?? '';
    expect(document.getElementById(body)).toBeInTheDocument();
    await openNibrs();
    expect(screen.getByRole('button', { name: 'Close NIBRS' })).toHaveAttribute('aria-controls', body);
    expect(document.getElementById(body)).toContainElement(screen.getByRole('heading', { name: 'Administrative' }));
  });

  describe('a link to it', () => {
    const scrolled = vi.fn();
    beforeEach(() => {
      scrolled.mockReset();
      Element.prototype.scrollIntoView = scrolled;
    });
    afterEach(() => {
      window.history.replaceState(null, '', window.location.pathname);
      Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
    });
    const follow = (hash: string) =>
      act(() => {
        window.history.replaceState(null, '', hash);
        window.dispatchEvent(new HashChangeEvent('hashchange'));
      });

    it('opens it on arrival, and goes to its heading once it is read', async () => {
      window.history.replaceState(null, '', '#sec-nibrs');
      view = emptyNibrs({ offenses: [assault()] });
      show();
      expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
      await waitFor(() => expect(screen.getByRole('heading', { name: 'NIBRS' })).toHaveFocus());
      expect(scrolled).toHaveBeenCalled();
    });

    it('opens it at a heading inside it, or at its own where the report has no such block', async () => {
      window.history.replaceState(null, '', '#nibrs-victims');
      view = emptyNibrs({ offenses: [assault()] });
      const { unmount } = show();
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Victims' })).toHaveFocus());
      unmount();
      window.history.replaceState(null, '', '#nibrs-arrestees');
      show();
      await waitFor(() => expect(screen.getByRole('heading', { name: 'NIBRS' })).toHaveFocus());
    });

    it('opens it when it is followed later, and leaves it closed for a link to another part', async () => {
      view = emptyNibrs({ offenses: [assault()] });
      show();
      await closedLine();
      follow('#sec-people');
      expect(await closedLine()).toBeInTheDocument();
      follow('#nibrs-administrative');
      await waitFor(() => expect(screen.getByRole('heading', { name: 'Administrative' })).toHaveFocus());
    });

    it('does not take the focus from who is typing when the section is read', async () => {
      window.history.replaceState(null, '', '#sec-nibrs');
      let answer: (v: IncidentNibrs) => void = () => undefined;
      view = new Promise<IncidentNibrs>((resolve) => (answer = resolve)) as unknown as IncidentNibrs;
      show();
      const field = document.body.appendChild(document.createElement('input'));
      field.focus();
      answer(emptyNibrs({ offenses: [assault()] }));
      await screen.findByRole('button', { name: 'Close NIBRS' });
      for (let frame = 0; frame < 4; frame += 1) await new Promise(requestAnimationFrame);
      expect(field).toHaveFocus();
      field.remove();
    });

    it('does not take the focus from who has gone on to another button, but goes there from the link itself', async () => {
      window.history.replaceState(null, '', '#sec-nibrs');
      let answer: (v: IncidentNibrs) => void = () => undefined;
      view = new Promise<IncidentNibrs>((resolve) => (answer = resolve)) as unknown as IncidentNibrs;
      const { unmount } = show();
      const other = document.body.appendChild(document.createElement('button'));
      other.focus();
      answer(emptyNibrs({ offenses: [assault()] }));
      await screen.findByRole('button', { name: 'Close NIBRS' });
      for (let frame = 0; frame < 4; frame += 1) await new Promise(requestAnimationFrame);
      expect(other).toHaveFocus();
      unmount();

      // The control that had the focus when the link was followed is what brought them here.
      view = new Promise<IncidentNibrs>((resolve) => (answer = resolve)) as unknown as IncidentNibrs;
      show();
      answer(emptyNibrs({ offenses: [assault()] }));
      await waitFor(() => expect(screen.getByRole('heading', { name: 'NIBRS' })).toHaveFocus());
      other.remove();
    });

    it.each(['sec-nibrs', ...nibrsHeadingIds])(
      'from the menu, the palette or a check (%s) opens it first',
      async (id) => {
        view = everyBlock();
        codeLists = texasAgencyLists;
        show();
        await closedLine();
        act(() => goToSection(id));
        await waitFor(() => expect(document.getElementById(id)).toHaveFocus());
        expect(screen.getByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
      },
    );

    it('goes to the findings where they stand under the closed line, without opening it', async () => {
      view = emptyNibrs({ offenses: [assault()], findings: [finding()], errorCount: 1 });
      show();
      await closedLine();
      act(() => goToSection('nibrs-findings'));
      await waitFor(() => expect(screen.getByRole('heading', { name: 'NIBRS check' })).toHaveFocus());
      expect(screen.getByRole('button', { name: 'Open NIBRS' })).toBeInTheDocument();
    });

    it('knows every heading of the open section', async () => {
      view = everyBlock();
      codeLists = texasAgencyLists;
      show();
      await openNibrs();
      const ids = within(card())
        .getAllByRole('heading', { level: 3 })
        .map((h) => h.id);
      expect(ids.sort()).toEqual([...nibrsHeadingIds].sort());
    });
  });
});

describe('editing', () => {
  it('adds the offenses the linked charges name, and says which', async () => {
    view = emptyNibrs({ unreportedChargeCodes: ['13A', '120'] });
    calls.addOffensesFromCharges.mockResolvedValue({ added: ['13A', '120'] });
    show({ editing: true });

    expect(await screen.findByText(/reported as 13A Aggravated Assault, 120 Robbery/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Add from charges/ }));
    expect(calls.addOffensesFromCharges).toHaveBeenCalledWith('inc-1');
    expect(await screen.findByText('Added 13A Aggravated Assault, 120 Robbery.')).toBeInTheDocument();
  });

  it('offers only the fields the chosen offense uses, and sends them', async () => {
    view = emptyNibrs();
    const { onActivity, onDraft } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Add offense/ }));

    // No offense chosen: nothing to save yet, and no conditional field. DE 7 starts as Completed (the server's default).
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Attempted or completed \(DE 7\)/ })).toHaveTextContent(/Completed/);
    expect(screen.queryByRole('button', { name: /Method of entry/ })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Offense \(DE 6\)/ }));
    await userEvent.click(await screen.findByRole('option', { name: /220 Burglary/ }));
    expect(onActivity).toHaveBeenCalled();
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(true));
    expect(screen.getByRole('button', { name: /Method of entry \(DE 11\)/ })).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: /Weapon or force/ })).not.toBeInTheDocument();
    // Cyberspace is not a burglary's location (the offense's allowsCyberspace).
    await userEvent.click(screen.getByRole('button', { name: /Location type/ }));
    expect(screen.queryByRole('option', { name: 'Cyberspace' })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole('option', { name: 'Hotel/Motel/Etc.' }));
    // At a hotel a burglary counts the rooms entered (DE 10).
    expect(screen.getByRole('textbox', { name: /Rooms or units entered/ })).toBeInTheDocument();
    await userEvent.type(screen.getByRole('textbox', { name: /Rooms or units entered/ }), 'x');
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await userEvent.clear(screen.getByRole('textbox', { name: /Rooms or units entered/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Rooms or units entered/ }), '4');

    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addOffense).toHaveBeenCalled());
    const [incidentId, code, details] = calls.addOffense.mock.calls[0] ?? [];
    expect([incidentId, code]).toEqual(['inc-1', '220']);
    expect(details).toMatchObject({ attemptedCompleted: 'C', locationType: '14', premisesEntered: 4, weapons: [] });
    expect(await screen.findByText('Offense 220 Burglary/Breaking & Entering saved.')).toBeInTheDocument();
  });

  it('asks before removing an offense, then sends it', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Remove 13A Aggravated Assault/ }));
    const dialog = await screen.findByRole('alertdialog');
    expect(within(dialog).getByText(/Its victims are disconnected from it/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(calls.removeOffense).toHaveBeenCalledWith('inc-1', 'off-1'));
    const said = await screen.findByText('Removed 13A Aggravated Assault.');
    // Seen through to the focus move after the dialog (focusAfterDialog, three frames from the save). Left pending, it
    // ran in a later test, found the Offenses heading of that test's page and closed the list just opened there.
    for (let frame = 0; frame < 3; frame += 1) await new Promise(requestAnimationFrame);
    expect(said.closest('[tabindex="-1"]')).toHaveFocus();
  });

  it('records "nothing known" only while there is no offender, and adds no numbered one beside it', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Nothing known (00)' }));
    expect(calls.addUnknownOffender).toHaveBeenCalledWith('inc-1');
  });

  it('keeps an unknown offender from being added beside 00', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      offenders: [
        {
          id: 'o-0',
          sequenceNumber: 0,
          sequenceLabel: '00',
          isUnknown: true,
          nameDisplay: null,
          nameRecordNumber: null,
          details: {},
        },
      ],
    });
    show({ editing: true });
    expect(await screen.findByText('Nothing is known about the offenders.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add offender/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Nothing known (00)' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Edit offender 00/ })).not.toBeInTheDocument();
  });

  it('answers cargo theft only where the agency reports it and an offense uses it', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      administrative: { ...emptyNibrs().administrative, usesCargoTheft: true },
    });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Cargo theft/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Yes' }));
    expect(calls.setCargoTheft).toHaveBeenCalledWith('inc-1', true);
  });

  it('answers property involved only where the offense takes an answer, each by its own request', async () => {
    const robbery: NibrsOffense = {
      ...burglary({ id: 'off-3', offenseCode: '120', offenseName: 'Robbery' }),
      details: { ...burglary().details, attemptedCompleted: 'C' },
    };
    view = emptyNibrs({ offenses: [assault(), burglary(), robbery] });
    show({ editing: true });
    const entry = (name: string) => screen.getByRole('heading', { name }).closest('li') as HTMLElement;
    await screen.findByRole('heading', { name: '220 Burglary/Breaking & Entering' });
    // An assault uses no property; a completed robbery's DE 7 allows no answer (its property is the report's items).
    expect(within(entry('13A Aggravated Assault')).queryByText('Property involved')).not.toBeInTheDocument();
    expect(within(entry('120 Robbery')).getByText('Not answered')).toBeInTheDocument();
    expect(within(entry('120 Robbery')).queryByRole('button', { name: /Property involved/ })).not.toBeInTheDocument();

    await userEvent.click(
      within(entry('220 Burglary/Breaking & Entering')).getByRole('button', { name: /Property involved/ }),
    );
    expect(screen.getAllByRole('option').map((o) => o.textContent)).toEqual(['Not answered', 'None', 'Unknown']);
    await userEvent.click(screen.getByRole('option', { name: 'None' }));
    expect(calls.setPropertyLoss).toHaveBeenCalledWith('inc-1', 'off-2', '1', null, null);
    await saveSaid('Property involved in 220 Burglary/Breaking & Entering: None.');

    // The offense's own save never sends the answer (D16).
    await userEvent.click(screen.getByRole('button', { name: /Edit 220 Burglary/ }));
    const editor = screen.getByRole('region', { name: /220 Burglary/ });
    await waitFor(() => expect(editor).toContainElement(document.activeElement as HTMLElement));
    await userEvent.click(within(editor).getByRole('button', { name: /Location type/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Hotel/Motel/Etc.' }));
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.updateOffense).toHaveBeenCalled());
    expect(JSON.stringify(calls.updateOffense.mock.calls[0])).not.toMatch(/propertyLoss/);
    expect(calls.setPropertyLoss).toHaveBeenCalledTimes(1);
  });

  it('shows a refused answer with the focus on it, and the stored answer again', async () => {
    view = emptyNibrs({ offenses: [burglary({ propertyLoss: '8' })] });
    calls.setPropertyLoss.mockRejectedValue(forbidden());
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Property involved/ }));
    await userEvent.click(screen.getByRole('option', { name: 'None' }));
    const refusal = await screen.findByText('You may not change this report.', { exact: false });
    await waitFor(() => expect(refusal.closest('[tabindex="-1"]')).toHaveFocus());
    expect(screen.getByRole('button', { name: /Property involved/ })).toHaveTextContent('Unknown');
  });

  it('offers no answer while not editing, and shows the derived None as derived', async () => {
    view = emptyNibrs({
      offenses: [burglary({ propertyLossDerived: '1' })],
      property: {
        withheld: false,
        segments: [
          {
            lossType: '1',
            lossTypeLabel: '1 = None',
            descriptions: [],
            stolenVehicles: null,
            recoveredVehicles: null,
            drugs: [],
            derived: true,
          },
        ],
        drugPriority: noDrugPriority,
      },
    });
    show();
    await openNibrs();
    expect(
      await screen.findByText('None (derived: every offense that uses property was attempted)'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Property involved/ })).not.toBeInTheDocument();
    const panel = screen.getByRole('region', { name: 'Property (Segment 3)' });
    expect(within(panel).getByRole('heading', { name: '1 = None' })).toBeInTheDocument();
  });

  it('says the property is withheld, on the offense and in the panel, without property.read', async () => {
    view = emptyNibrs({
      offenses: [burglary()],
      property: { withheld: true, segments: null, drugPriority: null },
    });
    show();
    await openNibrs();
    await screen.findByRole('heading', { name: '220 Burglary/Breaking & Entering' });
    const entry = screen
      .getByRole('heading', { name: '220 Burglary/Breaking & Entering' })
      .closest('li') as HTMLElement;
    expect(within(entry).getByText('Withheld')).toBeInTheDocument();
    expect(screen.getByText(/Withheld: you do not have permission to see the incident's property/)).toBeInTheDocument();
  });

  it("names the report's items on an offense whose property is on the report", async () => {
    view = emptyNibrs({
      offenses: [burglary({ details: { ...burglary().details, attemptedCompleted: 'C' } })],
      property: {
        withheld: false,
        segments: [
          {
            lossType: '7',
            lossTypeLabel: '7 = Stolen/Etc.',
            descriptions: [
              {
                code: '07',
                label: '07 = Computer Hardware/Software',
                value: 900,
                dateRecovered: null,
                itemNumbers: [2, 1],
                valueFixed: false,
              },
            ],
            stolenVehicles: null,
            recoveredVehicles: null,
            drugs: [],
            derived: false,
          },
        ],
        drugPriority: noDrugPriority,
      },
    });
    show();
    await openNibrs();
    expect(await screen.findByText('The property on the report: items 1 and 2 (see Property)')).toBeInTheDocument();
  });

  it('takes the drug types not seized on a drug offense answered None', async () => {
    view = emptyNibrs({
      offenses: [
        {
          ...burglary({ id: 'off-4', offenseCode: '35A', offenseName: 'Drug/Narcotic Violations', propertyLoss: '1' }),
          crimeAgainst: 'Society',
          details: { ...burglary().details, attemptedCompleted: 'C', methodOfEntry: null, criminalActivities: ['P'] },
        },
      ],
    });
    const { setEditing, onDraft } = show();
    await openNibrs();
    expect(await screen.findByText('None given')).toBeInTheDocument();
    setEditing(true);
    expect(onDraft).toHaveBeenLastCalledWith(false);
    await userEvent.click(screen.getByRole('button', { name: /Drug type not seized 1/ }));
    await userEvent.click(screen.getByRole('option', { name: 'E = Marijuana' }));
    // Picked and not saved: leaving the report asks first.
    expect(onDraft).toHaveBeenLastCalledWith(true);
    await userEvent.click(screen.getByRole('button', { name: /Drug type not seized 2/ }));
    await userEvent.click(screen.getByRole('option', { name: 'A = Crack Cocaine' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save the drug types' }));
    expect(calls.setPropertyLoss).toHaveBeenCalledWith('inc-1', 'off-4', '1', ['E', 'A'], null);
    expect(
      await screen.findByText('Drug types not seized saved for 35A Drug/Narcotic Violations.'),
    ).toBeInTheDocument();
  });

  it('clears the drug types not seized with any other answer, keeps them with None, and shows them again after a refusal', async () => {
    const drugCase = {
      ...burglary({
        id: 'off-4',
        offenseCode: '35A',
        offenseName: 'Drug/Narcotic Violations',
        propertyLoss: '1',
        drugTypesNotSeized: ['E'],
      }),
      crimeAgainst: 'Society',
      details: { ...burglary().details, attemptedCompleted: 'A', methodOfEntry: null, criminalActivities: ['P'] },
    };
    view = emptyNibrs({ offenses: [drugCase] });
    show({ editing: true });
    // The view the section reads after each save: what the server then holds.
    view = emptyNibrs({ offenses: [{ ...drugCase, propertyLoss: '8' }] });
    await userEvent.click(await screen.findByRole('button', { name: /Property involved/ }));
    await userEvent.click(screen.getByRole('option', { name: 'Unknown' }));
    expect(calls.setPropertyLoss).toHaveBeenLastCalledWith('inc-1', 'off-4', '8', null, null);
    await saveSaid('Property involved in 35A Drug/Narcotic Violations: Unknown.');
    await waitFor(() => expect(screen.getByRole('button', { name: /Property involved/ })).toHaveTextContent('Unknown'));

    // Unknown cleared them on the server; a drug type stored meanwhile is kept by None.
    view = emptyNibrs({ offenses: [drugCase] });
    await userEvent.click(screen.getByRole('button', { name: /Property involved/ }));
    await userEvent.click(screen.getByRole('option', { name: 'None' }));
    expect(calls.setPropertyLoss).toHaveBeenLastCalledWith('inc-1', 'off-4', '1', ['E'], null);
    await saveSaid('Property involved in 35A Drug/Narcotic Violations: None.');

    // A refused save of the drug types shows the stored ones again, not the pick.
    calls.setPropertyLoss.mockRejectedValue(forbidden());
    await userEvent.click(await screen.findByRole('button', { name: /Drug type not seized 1/ }));
    await userEvent.click(screen.getByRole('option', { name: 'A = Crack Cocaine' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save the drug types' }));
    expect(calls.setPropertyLoss).toHaveBeenLastCalledWith('inc-1', 'off-4', '1', ['A'], null);
    expect(await screen.findByText('You may not change this report.', { exact: false })).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByRole('button', { name: /Drug type not seized 1/ })).toHaveTextContent('E = Marijuana'),
    );
  });

  it('sends the drug types reported first through the section, and offers no choice while an editor is open', async () => {
    const entry = (drugType: string, label: string) => ({
      drugType,
      drugTypeLabel: `${drugType} = ${label}`,
      quantity: 1,
      measurement: 'KG',
      measurementLabel: 'KG = Kilogram',
    });
    view = emptyNibrs({
      offenses: [burglary()],
      property: {
        withheld: false,
        segments: [],
        drugPriority: {
          ...noDrugPriority,
          seizedEntries: [
            entry('A', 'Crack Cocaine'),
            entry('E', 'Marijuana'),
            entry('F', 'Morphine'),
            entry('P', 'Other Depressants'),
          ],
          reportedFirst: [entry('A', 'Crack Cocaine'), entry('E', 'Marijuana')],
        },
      },
    });
    show({ editing: true });
    const panel = await screen.findByRole('region', { name: 'Property (Segment 3)' });
    await userEvent.click(within(panel).getByRole('button', { name: /Report first/ }));
    await userEvent.click(screen.getByRole('option', { name: 'F = Morphine' }));
    await userEvent.click(within(panel).getByRole('button', { name: 'Save the choice' }));
    expect(calls.setDrugPriority).toHaveBeenCalledWith('inc-1', ['F']);
    expect(await screen.findByText('Reported first: F = Morphine.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: /Edit 220 Burglary/ }));
    expect(within(panel).queryByRole('button', { name: 'Save the choice' })).not.toBeInTheDocument();
  });

  it('does not ask about cargo theft where no offense uses it, or where the agency does not report it', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { unmount } = show({ editing: true });
    await screen.findByRole('heading', { name: '13A Aggravated Assault' });
    expect(screen.queryByRole('button', { name: /Cargo theft/ })).not.toBeInTheDocument();
    unmount();

    view = emptyNibrs({
      offenses: [assault()],
      administrative: { ...emptyNibrs().administrative, usesCargoTheft: true, reportsCargoTheft: false },
    });
    show({ editing: true });
    await screen.findByRole('heading', { name: '13A Aggravated Assault' });
    expect(screen.queryByRole('button', { name: /Cargo theft/ })).not.toBeInTheDocument();
    expect(screen.queryByText(/Cargo theft/)).not.toBeInTheDocument();
  });

  it("names its blocks apart from the report's own Offenses card", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show();
    await openNibrs();
    for (const name of ['NIBRS offenses', 'NIBRS victims', 'NIBRS offenders', 'NIBRS administrative segment'])
      expect(await screen.findByRole('region', { name })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Offenses' })).not.toBeInTheDocument();
  });
});

describe('the exceptional clearance', () => {
  it('is offered to a holder of incident.clear, with the four conditions, and sent with the reason', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    await userEvent.click(await screen.findByRole('button', { name: 'Clear exceptionally' }));
    for (const condition of lists.rules.exceptionalClearanceConditions)
      expect(screen.getByText(condition)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Reason \(DE 4\)/ }));
    await userEvent.click(await screen.findByRole('option', { name: /Victim Refused/ }));
    await userEvent.click(screen.getByText('All four conditions are met'));
    await userEvent.type(screen.getByRole('textbox', { name: /What the conditions rest on/ }), 'The victim declined.');
    await userEvent.click(screen.getByRole('button', { name: 'Save the clearance' }));
    await waitFor(() => expect(calls.setClearance).toHaveBeenCalled());
    expect(calls.setClearance.mock.calls[0]?.[1]).toMatchObject({
      code: 'D',
      conditionsConfirmed: true,
      reason: 'The victim declined.',
    });
    expect(await screen.findByText('Exceptional clearance saved.')).toBeInTheDocument();
  });

  it("is not offered where the incident's case refuses it, and says why", async () => {
    view = emptyNibrs({
      administrative: {
        ...emptyNibrs().administrative,
        clearanceSetRefusal: 'The case is still open: close it to clear the incident.',
      },
    });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    expect(await screen.findByText('The case is still open: close it to clear the incident.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Clear exceptionally' })).not.toBeInTheDocument();
  });

  it('takes the focus to say it is saved each time, the same words or not', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    for (let i = 0; i < 2; i++) {
      await userEvent.click(await screen.findByRole('button', { name: /Clear exceptionally/ }));
      const reason = screen.getByRole('button', { name: /Reason \(DE 4\)/ });
      // The form takes the focus a frame after it opens, which would close a list opened before then.
      await waitFor(() => expect(reason).toHaveFocus());
      await userEvent.click(reason);
      await userEvent.click(await screen.findByRole('option', { name: /Victim Refused/ }));
      await userEvent.click(screen.getByText('All four conditions are met'));
      await userEvent.type(screen.getByRole('textbox', { name: /What the conditions rest on/ }), 'Declined.');
      await userEvent.click(screen.getByRole('button', { name: 'Save the clearance' }));
      const message = await screen.findByText('Exceptional clearance saved.');
      await waitFor(() => expect(document.activeElement?.contains(message)).toBe(true));
      // Away from the message, so the next save has to bring the focus back.
      screen.getByRole('heading', { name: 'NIBRS' }).focus();
    }
    expect(calls.setClearance).toHaveBeenCalledTimes(2);
  });

  it('is removed with the reason, after a question of its own', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      administrative: {
        ...emptyNibrs().administrative,
        exceptionalClearance: 'D',
        exceptionalClearanceDate: '2026-11-30',
        exceptionalClearanceLabel: 'Victim Refused to Cooperate',
      },
    });
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    expect(await screen.findByText(/Exceptionally \(DE 4\): Victim Refused to Cooperate/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Remove the exceptional clearance' }));
    const form = screen.getByRole('region', { name: 'Remove the exceptional clearance' });
    expect(within(form).queryByText('All four conditions are met')).not.toBeInTheDocument();
    await userEvent.type(within(form).getByRole('textbox', { name: /Why the clearance is removed/ }), 'Arrested.');
    await userEvent.click(within(form).getByRole('button', { name: 'Remove the clearance' }));
    await waitFor(() => expect(calls.removeClearance).toHaveBeenCalledWith('inc-1', 'Arrested.'));
    expect(await screen.findByText('Exceptional clearance removed.')).toBeInTheDocument();
  });

  it('keeps a refusal beside the form, with the focus on it', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    calls.setClearance.mockRejectedValue(forbidden());
    show({ permissions: ['incident.read', 'incident.clear'] });
    await openNibrs();
    await userEvent.click(await screen.findByRole('button', { name: 'Clear exceptionally' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save the clearance' }));
    const message = await screen.findByText(/You may not change this report/);
    await waitFor(() => expect(document.activeElement?.contains(message)).toBe(true));
    expect(screen.getByRole('region', { name: 'Clear the incident by exceptional means' })).toContainElement(message);
  });

  it('is not offered without incident.clear', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    await screen.findByRole('heading', { name: '13A Aggravated Assault' });
    expect(screen.queryByRole('button', { name: /exceptional|Clear exceptionally/ })).not.toBeInTheDocument();
  });
});

describe('an open editor', () => {
  it('keeps the report-wide keys inside: Save saves the entry, Escape and Modify release nothing', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const reachedScreen = vi.fn();
    document.addEventListener('keydown', reachedScreen);
    try {
      show({ editing: true });
      const editor = await editAssault();
      const field = within(editor).getAllByRole('checkbox')[0] as HTMLElement;
      fireEvent.keyDown(field, { key: 'Escape' });
      fireEvent.keyDown(field, { key: 'F2' });
      expect(reachedScreen).not.toHaveBeenCalled();
      fireEvent.keyDown(field, { key: 's', ctrlKey: true });
      await waitFor(() => expect(calls.updateOffense).toHaveBeenCalled());
      expect(reachedScreen).not.toHaveBeenCalled();
    } finally {
      document.removeEventListener('keydown', reachedScreen);
    }
  });

  it('stays with what was typed when the lock lapses, cannot save, and lets Modify through', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const reachedScreen = vi.fn();
    document.addEventListener('keydown', reachedScreen);
    try {
      const { setEditing } = show({ editing: true });
      const editor = await editAssault();
      setEditing(false);
      expect(within(editor).getByRole('button', { name: /Location type/ })).toHaveTextContent('Hotel/Motel/Etc.');
      expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
      expect(within(editor).getByText(/where Modify is offered, press it to save this/)).toBeInTheDocument();
      const field = within(editor).getAllByRole('checkbox')[0] as HTMLElement;
      fireEvent.keyDown(field, { key: 's', ctrlKey: true });
      fireEvent.keyDown(field, { key: 'Escape' });
      expect(reachedScreen).not.toHaveBeenCalled();
      fireEvent.keyDown(field, { key: 'F2' });
      expect(reachedScreen).toHaveBeenCalledTimes(1);
      expect(calls.updateOffense).not.toHaveBeenCalled();

      // Modify again: the same editor saves what was typed.
      setEditing(true);
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.updateOffense).toHaveBeenCalled());
      expect(calls.updateOffense.mock.calls[0]?.[3]).toMatchObject({ locationType: '14' });
    } finally {
      document.removeEventListener('keydown', reachedScreen);
    }
  });

  it('does not save over a change someone made meanwhile', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    const editor = await editAssault();
    view = emptyNibrs({ offenses: [assault({ attemptedCompleted: 'A' })] });
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    expect(await within(editor).findByText(/Someone changed this offense since you opened it/)).toBeInTheDocument();
    expect(calls.updateOffense).not.toHaveBeenCalled();
    // The refusal takes the focus.
    await waitFor(() => expect(editor.contains(document.activeElement)).toBe(true));
    expect(document.activeElement).toHaveTextContent(/Someone changed this offense/);
  });

  it('stays, with a warning, when its entry is removed meanwhile', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { reread } = show({ editing: true });
    await editAssault();
    view = emptyNibrs();
    await reread();
    const warning = await screen.findByText(/This offense was removed meanwhile/);
    // The field being typed in went with the entry: the warning takes the focus, not the editor's first control.
    await waitFor(() => expect(document.activeElement?.contains(warning)).toBe(true));
    const editor = screen.getByRole('region', { name: /13A Aggravated Assault/ });
    expect(within(editor).getByRole('button', { name: /Location type/ })).toHaveTextContent('Hotel/Motel/Etc.');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    expect(await within(editor).findByText(/was removed meanwhile, so it cannot be saved/)).toBeInTheDocument();
    expect(calls.updateOffense).not.toHaveBeenCalled();
  });

  it('of a victim stays too, when the victim is removed meanwhile', async () => {
    const victim = {
      id: 'v-1',
      sequenceNumber: 1,
      sequenceLabel: '001',
      nameDisplay: null,
      nameRecordNumber: null,
      details: { victimType: 'I', offenseCodes: ['13A'], age: '34' },
    };
    view = emptyNibrs({ offenses: [assault()], victims: [victim] });
    const { reread } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Edit victim 001/ }));
    const editor = screen.getByRole('region', { name: 'Edit victim' });
    await userEvent.clear(within(editor).getByRole('textbox', { name: /Age \(DE 26\)/ }));
    await userEvent.type(within(editor).getByRole('textbox', { name: /Age \(DE 26\)/ }), '35');
    view = emptyNibrs({ offenses: [assault()] });
    await reread();
    expect(await screen.findByText(/This victim was removed meanwhile/)).toBeInTheDocument();
    const moved = screen.getByRole('region', { name: 'Edit victim' });
    expect(within(moved).getByRole('textbox', { name: /Age \(DE 26\)/ })).toHaveValue('35');
    await userEvent.click(within(moved).getByRole('button', { name: 'Save' }));
    expect(await within(moved).findByText(/was removed meanwhile, so it cannot be saved/)).toBeInTheDocument();
    expect(calls.updateVictim).not.toHaveBeenCalled();
  });

  it('sends, with an offense too, the incident version of the read it checked the entry against', async () => {
    // A filled-in answer that follows between that read and the save (4.13, entry by type, E13) moves the version, so the
    // server refuses the save rather than take the old answer back as the officer's own.
    view = emptyNibrs({ offenses: [{ ...assault(), incidentVersion: 'ver-1' }] });
    const { reread } = show({ editing: true });
    const editor = await editAssault();
    view = emptyNibrs({ offenses: [{ ...assault(), incidentVersion: 'ver-2' }] });
    await reread();
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.updateOffense).toHaveBeenCalled());
    expect(calls.updateOffense.mock.calls[0]?.[1]).toBe(assault().id);
    expect(calls.updateOffense.mock.calls[0]?.[4]).toBe('ver-2');
  });

  it('sends the incident version of a read whose victim or offender is the one the editor opened on', async () => {
    // Roadmap 1.27 follow-up: an editor opened while a victim's pseudonym was in force shows the entry screened (no name
    // id). The save sends the incident's version from the read it checks the entry against: the report's own save
    // meanwhile leaves the entry as it was, so the newer version is sent; a withdrawal shows the person's name id, so
    // the editor is refused before anything is sent, and the server refuses a save the withdrawal overtakes.
    const victim = {
      id: 'v-1',
      sequenceNumber: 1,
      sequenceLabel: '001',
      nameDisplay: 'A.B.',
      nameRecordNumber: null,
      pseudonym: 'A.B.',
      incidentVersion: 'ver-1',
      details: { victimType: 'I', offenseCodes: ['13A'], age: '34' },
    };
    const offender = {
      id: 'o-1',
      sequenceNumber: 1,
      sequenceLabel: '01',
      isUnknown: false,
      nameDisplay: null,
      nameRecordNumber: null,
      incidentVersion: 'ver-1',
      details: { age: '25', sex: 'M' },
    };
    view = emptyNibrs({ offenses: [assault()], victims: [victim], offenders: [offender] });
    const { reread } = show({ editing: true });
    const typeAge = async (age: string) => {
      const editor = screen.getByRole('region', { name: 'Edit victim' });
      await userEvent.clear(within(editor).getByRole('textbox', { name: /Age \(DE 26\)/ }));
      await userEvent.type(within(editor).getByRole('textbox', { name: /Age \(DE 26\)/ }), age);
      return editor;
    };

    // The report saved meanwhile: the entries are as they were, with the incident's newer version.
    await userEvent.click(await screen.findByRole('button', { name: /Edit victim 001/ }));
    await typeAge('35');
    view = emptyNibrs({
      offenses: [assault()],
      victims: [{ ...victim, incidentVersion: 'ver-2' }],
      offenders: [{ ...offender, incidentVersion: 'ver-2' }],
    });
    await reread();
    await userEvent.click(
      within(screen.getByRole('region', { name: 'Edit victim' })).getByRole('button', { name: 'Save' }),
    );
    await waitFor(() => expect(calls.updateVictim).toHaveBeenCalled());
    expect(calls.updateVictim.mock.calls[0]?.[1]).toBe('v-1');
    expect(calls.updateVictim.mock.calls[0]?.[4]).toBe('ver-2');

    await userEvent.click(await screen.findByRole('button', { name: /Edit offender 01/ }));
    await userEvent.click(
      within(screen.getByRole('region', { name: 'Edit offender' })).getByRole('button', { name: 'Save' }),
    );
    await waitFor(() => expect(calls.updateOffender).toHaveBeenCalled());
    expect(calls.updateOffender.mock.calls[0]?.[1]).toBe('o-1');
    expect(calls.updateOffender.mock.calls[0]?.[4]).toBe('ver-2');

    // The pseudonym withdrawn meanwhile: the victim now shows her name id, so the editor opened on the screened one
    // is not saved.
    view = emptyNibrs({
      offenses: [assault()],
      victims: [{ ...victim, incidentVersion: 'ver-2', details: { ...victim.details, age: '35' } }],
      offenders: [{ ...offender, incidentVersion: 'ver-2' }],
    });
    await reread();
    await userEvent.click(await screen.findByRole('button', { name: /Edit victim 001/ }));
    const editor = await typeAge('36');
    view = emptyNibrs({
      offenses: [assault()],
      victims: [
        {
          ...victim,
          nameDisplay: 'Pseudovictim, Alma',
          nameRecordNumber: 7,
          pseudonym: null,
          incidentVersion: 'ver-3',
          details: { ...victim.details, age: '35', nameId: 'name-7' },
        },
      ],
      offenders: [{ ...offender, incidentVersion: 'ver-3' }],
    });
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    expect(await screen.findByText(/Someone changed this victim since you opened it/)).toBeInTheDocument();
    expect(calls.updateVictim).toHaveBeenCalledTimes(1);
  });

  it('offers the officer victim type once an offense that allows it is ticked, and says so', async () => {
    const burglary: NibrsOffense = {
      id: 'off-2',
      offenseCode: '220',
      offenseName: 'Burglary/Breaking & Entering',
      crimeAgainst: 'Property',
      details: {},
    };
    view = emptyNibrs({ offenses: [assault(), burglary] });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    expect(within(editor).getByText(/Law Enforcement Officer is offered once an offense/)).toBeInTheDocument();
    await userEvent.click(within(editor).getByRole('button', { name: /Type of victim/ }));
    expect(screen.queryByRole('option', { name: 'Law Enforcement Officer' })).not.toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    await userEvent.click(within(editor).getByRole('checkbox', { name: '13A Aggravated Assault' }));
    expect(within(editor).queryByText(/Law Enforcement Officer is offered once/)).not.toBeInTheDocument();
    await userEvent.click(within(editor).getByRole('button', { name: /Type of victim/ }));
    expect(await screen.findByRole('option', { name: 'Law Enforcement Officer' })).toBeInTheDocument();
  });

  it('names a linked person without linking to the record where the role cannot read names', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      victims: [
        {
          id: 'v-1',
          sequenceNumber: 1,
          sequenceLabel: '001',
          nameDisplay: 'Lee, Ann',
          nameRecordNumber: 7,
          details: { victimType: 'I', nameId: 'name-7', offenseCodes: ['13A'] },
        },
      ],
    });
    show({ editing: true, permissions: ['incident.read', 'incident.write'] });
    await userEvent.click(await screen.findByRole('button', { name: /Edit victim 001/ }));
    const editor = screen.getByRole('region', { name: 'Edit victim' });
    expect(within(editor).getByText('Lee, Ann')).toBeInTheDocument();
    expect(within(editor).queryByRole('link', { name: 'Lee, Ann' })).not.toBeInTheDocument();
    expect(within(editor).getByText(/cannot read the name index/)).toBeInTheDocument();
  });

  it("links a victim to a person in the name index, and sends the person with the victim's answers", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    await userEvent.click(within(editor).getByRole('button', { name: 'Link a person' }));
    expect(within(editor).getByRole('link', { name: 'Doe, John' })).toHaveAttribute('href', '/app/names/name-9');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addVictim).toHaveBeenCalled());
    expect(calls.addVictim.mock.calls[0]?.[1]).toMatchObject({
      victimType: 'I',
      nameId: 'name-9',
      offenseCodes: ['13A'],
    });
  });
});

describe('after a change', () => {
  it("reads an approved report again, since an amendment's first change moves it", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const approved = { ...incident, reviewStatus: 'Approved' } as Incident;
    const { client } = show({ editing: true, report: approved });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    await userEvent.click(await screen.findByRole('button', { name: 'Nothing known (00)' }));
    await waitFor(() =>
      expect(invalidate).toHaveBeenCalledWith({ queryKey: ['incidents', 'detail', 'inc-1'], exact: true }),
    );
  });

  it('leaves the report itself alone otherwise', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    const { client } = show({ editing: true });
    const invalidate = vi.spyOn(client, 'invalidateQueries');
    await userEvent.click(await screen.findByRole('button', { name: 'Nothing known (00)' }));
    expect(await screen.findByText(/Recorded that nothing is known/)).toBeInTheDocument();
    expect(invalidate).not.toHaveBeenCalledWith({ queryKey: ['incidents', 'detail', 'inc-1'], exact: true });
    // An offender's age may have marked it Juvenile, which the line at its top says.
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['restrictions', 'incidents', 'inc-1', 'marks'] });
  });
});

describe('a refusal', () => {
  it('of a removal takes the focus from the closed dialog', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    calls.removeOffense.mockRejectedValue(forbidden());
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Remove 13A Aggravated Assault/ }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove' }));
    const message = await screen.findByText(/You may not change this report/);
    await waitFor(() => expect(document.activeElement?.contains(message)).toBe(true));
    // Two frames later the dialog's focus return has run; the refusal keeps the focus.
    await new Promise((r) => setTimeout(r, 100));
    expect(document.activeElement?.contains(message)).toBe(true);
  });

  it('is shown, and takes the focus', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    calls.addUnknownOffender.mockRejectedValue(forbidden());
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Nothing known (00)' }));
    const message = await screen.findByText(/You may not change this report/);
    await waitFor(() => expect(document.activeElement?.contains(message)).toBe(true));
  });

  it('about the lock is left to the lock banner while editing, in the section and in an editor', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    calls.addUnknownOffender.mockRejectedValue(lockLapsed());
    calls.updateOffense.mockRejectedValue(lockLapsed());
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Nothing known (00)' }));
    await waitFor(() => expect(calls.addUnknownOffender).toHaveBeenCalled());
    // The refused send is over once the section is free again; a press on a disabled button does nothing.
    await waitFor(() => expect(screen.getByRole('button', { name: 'Nothing known (00)' })).toBeEnabled());
    const editor = await editAssault();
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.updateOffense).toHaveBeenCalled());
    await waitFor(() => expect(within(editor).getByRole('button', { name: 'Save' })).toBeEnabled());
    expect(screen.queryByText(/Lock lapsed/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Could not/)).not.toBeInTheDocument();
  });
});

describe('add from people (usability item 6)', () => {
  const reader = [...writer, 'records.read'];
  const onReport = (nameId: string, name: string, role: string, sequenceNumber: number) =>
    ({
      involvementId: `inv-${nameId}-${role}`,
      nameId,
      nameRecordNumber: 7,
      nameRecordDeleted: false,
      roleId: `role-${role}`,
      roleValue: role,
      roleLabel: role,
      sequenceNumber,
      snapshot: { nameType: 'Person', displayName: name },
      nameWithheld: false,
    }) as ReportPersons['people'][number];

  it("offers the report's people first in a new victim, links the one pressed, and sends them", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    persons = {
      people: [onReport('name-8', 'ROE, Bob', 'Witness', 1), onReport('name-7', 'LEE, Ann', 'Victim', 1)],
      arrestees: [],
    };
    const { container } = show({ editing: true, permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    const group = await within(editor).findByRole('group', { name: 'Add from people on this report' });
    const choices = within(group).getAllByRole('button');
    // The victim first, the witness after: both are offered.
    expect(choices.map((b) => b.textContent)).toEqual(['Link LEE, Ann (Victim 1)', 'Link ROE, Bob (Witness 1)']);
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(within(group).getByRole('button', { name: 'Link LEE, Ann (Victim 1)' }));
    expect(within(editor).getByRole('link', { name: 'LEE, Ann' })).toHaveAttribute('href', '/app/names/name-7');
    // The one linked leaves the list; the focus goes on to the name search.
    const rest = within(editor).getByRole('group', { name: 'Or link someone else on this report' });
    expect(
      within(rest)
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['Link ROE, Bob (Witness 1)']);
    await waitFor(() => expect(document.activeElement).toBe(within(editor).getByRole('button', { name: /person$/ })));

    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addVictim).toHaveBeenCalled());
    expect(calls.addVictim.mock.calls[0]?.[1]).toMatchObject({
      victimType: 'I',
      nameId: 'name-7',
      offenseCodes: ['13A'],
    });
  });

  it("offers a new offender the suspects and the linked arrests' people first, the first of them focused", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    persons = {
      people: [onReport('name-7', 'LEE, Ann', 'Victim', 1), onReport('name-5', 'KYLE, Sam', 'Suspect', 1)],
      arrestees: [
        {
          recordType: 'Arrest',
          recordId: 'arr-1',
          recordNumber: 41,
          recordNum: '2026-000041',
          date: '2026-12-01T00:00:00Z',
          nameId: 'name-6',
          nameRecordNumber: 6,
          displayName: 'MOSS, Tim',
          nameType: 'Person',
          nameWithheld: false,
        } as ReportPersons['arrestees'][number],
      ],
    };
    show({ editing: true, permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: /Add offender/ }));
    const editor = screen.getByRole('region', { name: 'Add an offender' });
    const group = await within(editor).findByRole('group', { name: 'Add from people on this report' });
    expect(
      within(group)
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['Link KYLE, Sam (Suspect 1)', 'Link MOSS, Tim (Arrest 2026-000041)', 'Link LEE, Ann (Victim 1)']);
    await waitFor(() =>
      expect(document.activeElement).toBe(within(group).getByRole('button', { name: 'Link KYLE, Sam (Suspect 1)' })),
    );
    await userEvent.keyboard('{Enter}');
    expect(within(editor).getByRole('link', { name: 'KYLE, Sam' })).toBeInTheDocument();
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addOffender).toHaveBeenCalled());
    expect(calls.addOffender.mock.calls[0]?.[1]).toMatchObject({ nameId: 'name-5' });
  });

  it('leaves out a person already linked to another victim, and offers nothing once everyone is', async () => {
    view = emptyNibrs({
      offenses: [assault()],
      victims: [
        {
          id: 'v-1',
          sequenceNumber: 1,
          sequenceLabel: '001',
          nameDisplay: 'LEE, Ann',
          nameRecordNumber: 7,
          details: { victimType: 'I', nameId: 'name-7', offenseCodes: ['13A'] },
        },
      ],
    });
    persons = { people: [onReport('name-7', 'LEE, Ann', 'Victim', 1)], arrestees: [] };
    show({ editing: true, permissions: reader });
    await waitFor(() => expect(personsRead).toHaveBeenCalled());
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    expect(within(editor).getByRole('button', { name: 'Link a person' })).toBeInTheDocument();
    expect(within(editor).queryByRole('group', { name: /on this report/ })).not.toBeInTheDocument();
  });

  it('offers no one when the people cannot be read, and the name search still links', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    persons = forbidden();
    show({ editing: true, permissions: reader });
    await waitFor(() => expect(personsRead).toHaveBeenCalled());
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    expect(within(editor).queryByRole('group', { name: /on this report/ })).not.toBeInTheDocument();
    await userEvent.click(within(editor).getByRole('button', { name: 'Link a person' }));
    expect(within(editor).getByRole('link', { name: 'Doe, John' })).toBeInTheDocument();
  });

  it("reads the report's people only while editing, for a user who may read them and link a name", async () => {
    view = emptyNibrs({ offenses: [assault()] });
    persons = { people: [onReport('name-7', 'LEE, Ann', 'Victim', 1)], arrestees: [] };
    const first = show({ permissions: reader });
    await openNibrs();
    expect(await screen.findByRole('heading', { name: '13A Aggravated Assault' })).toBeInTheDocument();
    first.unmount();
    // Without records.read the People section is not theirs to read; without name.read no name can be linked.
    for (const permissions of [writer, ['incident.read', 'incident.write', 'records.read']]) {
      const shown = show({ editing: true, permissions });
      await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
      const editor = screen.getByRole('region', { name: 'Add a victim' });
      expect(within(editor).queryByRole('group', { name: /on this report/ })).not.toBeInTheDocument();
      shown.unmount();
    }
    expect(personsRead).not.toHaveBeenCalled();
  });
});

describe('an organization victim (roadmap 1.13, D17)', () => {
  const reader = [...writer, 'records.read'];
  const onReport = (nameId: string, name: string, nameType: string, organizationType: string | null) =>
    ({
      involvementId: `inv-${nameId}`,
      nameId,
      nameRecordNumber: 7,
      nameRecordDeleted: false,
      roleId: 'role-Victim',
      roleValue: 'Victim',
      roleLabel: 'Victim',
      sequenceNumber: 1,
      snapshot: { nameType, displayName: name },
      nameWithheld: false,
      organizationType,
    }) as ReportPersons['people'][number];

  it("offers the report's organizations under the type, links one with the type it suggests, and sends it", async () => {
    view = emptyNibrs({ offenses: [burglary()] });
    persons = { people: [onReport('org-1', 'Walgreens', 'Business', 'Business')], arrestees: [] };
    const { container } = show({ editing: true, permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    const first = await within(editor).findByRole('group', { name: 'Or the victim is an organization on this report' });
    expect((await axe(container)).violations).toEqual([]);
    expect(within(editor).getByRole('textbox', { name: /Age/ })).toBeInTheDocument();

    await userEvent.click(within(first).getByRole('button', { name: 'Link Walgreens (Victim 1)' }));
    // The type is now Business, the person's fields are gone and nothing about the organization is asked.
    expect(within(editor).queryByRole('group', { name: 'Or the victim is an organization on this report' })).toBeNull();
    expect(within(editor).getByRole('link', { name: 'Walgreens' })).toHaveAttribute('href', '/app/names/org-1');
    expect(within(editor).queryByRole('textbox', { name: /Age/ })).toBeNull();
    await waitFor(() =>
      expect(document.activeElement).toBe(within(editor).getByRole('button', { name: /Type of victim/ })),
    );
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addVictim).toHaveBeenCalled());
    expect(calls.addVictim.mock.calls[0]?.[1]).toMatchObject({ victimType: 'B', nameId: 'org-1', age: null });
  });

  it('leaves the type to choose when the organization suggests none, and never changes a type the officer chose', async () => {
    view = emptyNibrs({ offenses: [burglary()] });
    persons = { people: [onReport('org-3', 'Plano ISD', 'Business', 'School')], arrestees: [] };
    show({ editing: true, permissions: reader });
    await userEvent.click(await screen.findByRole('button', { name: /Add victim/ }));
    const editor = screen.getByRole('region', { name: 'Add a victim' });
    // A school suggests no type: it is left "Not set", and the victim cannot be saved until one is chosen.
    const first = await within(editor).findByRole('group', { name: 'Or the victim is an organization on this report' });
    await userEvent.click(within(first).getByRole('button', { name: 'Link Plano ISD (Victim 1)' }));
    expect(within(editor).getByRole('button', { name: /Type of victim/ })).toHaveTextContent('Not set');
    expect(within(editor).getByText('Choose the type of victim to save it.')).toBeInTheDocument();
    expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
    expect(within(editor).getByRole('link', { name: 'Plano ISD' })).toHaveAttribute('href', '/app/names/org-3');
    await userEvent.click(within(editor).getByRole('button', { name: 'Unlink Plano ISD' }));

    // Government, chosen by the officer: the school linked keeps it.
    await userEvent.click(within(editor).getByRole('button', { name: /Type of victim/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Government' }));
    await userEvent.click(within(editor).getByRole('button', { name: 'Link an organization' }));
    expect(within(editor).getByRole('link', { name: 'Plano ISD' })).toHaveAttribute('href', '/app/names/org-9');
    await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(calls.addVictim).toHaveBeenCalled());
    expect(calls.addVictim.mock.calls[0]?.[1]).toMatchObject({ victimType: 'G', nameId: 'org-9' });
  });

  it('is shown by the name its link holds, and an individual is offered no organization picker', async () => {
    view = emptyNibrs({
      offenses: [burglary()],
      victims: [
        {
          id: 'v-1',
          sequenceNumber: 1,
          sequenceLabel: '001',
          nameDisplay: 'Walgreens',
          nameRecordNumber: 7,
          details: { victimType: 'B', nameId: 'org-1', offenseCodes: ['220'] },
        } as IncidentNibrs['victims'][number],
      ],
    });
    show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: /Edit victim 001/ }));
    const editor = screen.getByRole('region', { name: 'Edit victim' });
    expect(within(editor).getByRole('link', { name: 'Walgreens' })).toHaveAttribute('href', '/app/names/org-1');
    expect(within(editor).getByRole('button', { name: 'Link another organization' })).toBeInTheDocument();
    expect(within(editor).queryByRole('button', { name: /person$/ })).toBeNull();

    await userEvent.click(within(editor).getByRole('button', { name: /Type of victim/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Individual' }));
    expect(within(editor).queryByRole('button', { name: /organization$/ })).toBeNull();
    expect(within(editor).getByRole('button', { name: 'Link a person' })).toBeInTheDocument();
  });
});
