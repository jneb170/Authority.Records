// What classic retirement B4 brought over from the classic incident page's NIBRS section: the arrestees (read-only, each
// row linked to its records and listing its own findings), the Texas DPS addendum (the family violence indicator, the
// Segment 9 lines and the Segment 8 drug seizure, changed only while the report is edited) and the report's status with
// the state, whose answers a holder of nibrs.report records. The API calls and the router link are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../../api/agency';
import { ApiProblem } from '../../../api/problems';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';
import type { IncidentNibrs, NibrsArrestee, NibrsOffense, NibrsReportStatus, NibrsTexas } from './api';
import { NibrsSection } from './NibrsSection';
import { emptyNibrs, lists, texasAgencyLists } from './testLists';

let view: IncidentNibrs = emptyNibrs();
let codeLists = texasAgencyLists;
const calls = {
  addOffense: vi.fn(),
  setTexasFamilyViolence: vi.fn(),
  setTexasDrugSeizure: vi.fn(),
  addTexasSexOffense: vi.fn(),
  updateTexasSexOffense: vi.fn(),
  removeTexasSexOffense: vi.fn(),
  recordNibrsAcceptance: vi.fn(),
  recordNibrsDeletion: vi.fn(),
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
  setTexasFamilyViolence: (...a: unknown[]) => calls.setTexasFamilyViolence(...a),
  setTexasDrugSeizure: (...a: unknown[]) => calls.setTexasDrugSeizure(...a),
  addTexasSexOffense: (...a: unknown[]) => calls.addTexasSexOffense(...a),
  updateTexasSexOffense: (...a: unknown[]) => calls.updateTexasSexOffense(...a),
  removeTexasSexOffense: (...a: unknown[]) => calls.removeTexasSexOffense(...a),
  recordNibrsAcceptance: (...a: unknown[]) => calls.recordNibrsAcceptance(...a),
  recordNibrsDeletion: (...a: unknown[]) => calls.recordNibrsDeletion(...a),
}));
vi.mock('../../arrests/ArresteePicker', () => ({ NameSearch: () => null }));

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const incident = { id: 'inc-1', recordNumber: 10005, status: 'Open', isDeleted: false, isVoided: false } as Incident;
const writer = ['incident.read', 'incident.write', 'name.read'];

function show({ editing = false, permissions = writer }: { editing?: boolean; permissions?: string[] } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onDraft = vi.fn();
  partStart.open = editing;
  const ui = (editingNow: boolean) => (
    <QueryClientProvider client={client}>
      <section aria-labelledby="sec-nibrs">
        <NibrsSection
          incident={incident}
          user={user(...permissions)}
          settings={settings}
          editing={editingNow}
          canChange
          headingId="sec-nibrs"
          onActivity={vi.fn()}
          onDraft={onDraft}
        />
      </section>
    </QueryClientProvider>
  );
  const result = render(ui(editing));
  const setEditing = (editingNow: boolean) => result.rerender(ui(editingNow));
  return { ...result, client, onDraft, setEditing };
}

/** Opens the section of a report that is being read, where it is one line (roadmap 4.13, D5). */
const openNibrs = async () => userEvent.click(await screen.findByRole('button', { name: 'Open NIBRS' }));

const forbidden = () =>
  new ApiProblem(403, { title: 'Forbidden', status: 403, detail: 'You may not change this report.' });
const invalid = (message: string) =>
  new ApiProblem(400, {
    title: 'Invalid',
    status: 400,
    code: 'validation',
    errors: { line: [message] },
  });

const sexualAssault = (): NibrsOffense => ({
  id: 'off-1',
  offenseCode: '11A',
  offenseName: 'Rape',
  crimeAgainst: 'Person',
  details: {
    attemptedCompleted: 'C',
    offenderSuspectedOfUsing: ['N'],
    biasMotivations: ['88'],
    locationType: '20',
    weapons: [],
    criminalActivities: [],
  },
});

const texas = (over: Partial<NibrsTexas> = {}): NibrsTexas => ({
  familyViolence: { applies: false, derived: null, override: null, reason: '', needsChoice: false },
  sexualAssault: [],
  offersSexualAssault: false,
  drugSeizure: null,
  ...over,
});

const victimAndOffender = {
  victims: [
    {
      id: 'v1',
      sequenceNumber: 1,
      sequenceLabel: '001',
      nameDisplay: null,
      nameRecordNumber: null,
      details: { victimType: 'I', offenseCodes: ['11A'], age: '34', sex: 'F' },
    },
  ],
  offenders: [
    {
      id: 'o1',
      sequenceNumber: 1,
      sequenceLabel: '01',
      isUnknown: false,
      nameDisplay: null,
      nameRecordNumber: null,
      details: { age: '25', sex: 'M' },
    },
  ],
} as unknown as Partial<IncidentNibrs>;

beforeEach(() => {
  view = emptyNibrs();
  codeLists = texasAgencyLists;
  for (const fn of Object.values(calls)) fn.mockReset().mockResolvedValue(undefined);
});

describe('arrestees', () => {
  const record = {
    kind: 'Arrest' as const,
    id: 'ar-1',
    number: 'AR-2026-000002',
    isReportable: true,
    isPrimary: true,
    recordNumber: 20003,
  };
  const openable: NibrsArrestee = {
    sequenceNumber: 1,
    sequenceLabel: '01',
    multipleArresteeIndicator: 'N',
    canOpen: true,
    kind: 'Arrest',
    recordId: 'ar-1',
    transactionNumber: 'AR-2026-000002',
    arrestDate: '2026-06-16',
    typeOfArrest: 'O',
    details: null,
    records: [record],
    multipleArresteeMeaning: 'Not Applicable',
    typeOfArrestMeaning: 'On-View Arrest (without a warrant or previous incident report)',
    arrestOffenseLabel: '120 Robbery',
  };

  it('links each row to its records’ NIBRS sections and lists its own findings there, not under the check', async () => {
    view = emptyNibrs({
      arrestees: [openable],
      findings: [
        {
          errorNumber: '601',
          severity: 'Error',
          segment: 'Arrestee',
          itemId: 'ar-1',
          itemLabel: 'Arrestee 01: Arrest AR-2026-000002',
          message: 'Enter the arrest offense (DE 45) on Arrest AR-2026-000002.',
          sourceLabel: 'FBI error 601',
        },
      ],
    });
    const { container } = show();
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Arrestees' });
    const links = within(block).getAllByRole('link', { name: /Arrest AR-2026-000002/ });
    // The record itself, then its name in the finding: both open the record's NIBRS section.
    expect(links).toHaveLength(2);
    for (const link of links) expect(link).toHaveAttribute('href', '/app/arrests/ar-1#sec-nibrs');
    expect(within(block).getByText(/arrested Jun 16, 2026 · on-view arrest/)).toBeInTheDocument();
    expect(within(block).getByText('Arrest offense (DE 45): 120 Robbery')).toBeInTheDocument();
    expect(within(block).getByText('FBI error 601')).toBeInTheDocument();
    expect(within(block).getByText(/corrected in each record's NIBRS reporting section/)).toBeInTheDocument();
    const check = screen.getByRole('region', { name: 'NIBRS check' });
    expect(within(check).queryByText(/Enter the arrest offense/)).not.toBeInTheDocument();
    // Not "nothing to fix" over an arrestee's error.
    expect(
      within(check).getByText(
        'The NIBRS check finds nothing else to fix: what it finds about the arrestees is listed under Arrestees.',
      ),
    ).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows a row the reader may not open by its number and DE 44 only, with no link and no finding', async () => {
    view = emptyNibrs({
      arrestees: [
        {
          ...openable,
          canOpen: false,
          kind: null,
          recordId: null,
          transactionNumber: null,
          arrestDate: null,
          typeOfArrest: null,
          records: null,
          typeOfArrestMeaning: null,
          arrestOffenseLabel: null,
          multipleArresteeMeaning: 'Multiple',
        },
      ],
    });
    show();
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Arrestees' });
    expect(within(block).getByText('Arrestee 01')).toBeInTheDocument();
    expect(within(block).getByText(/Reported from a record you cannot open\. DE 44: Multiple\./)).toBeInTheDocument();
    expect(within(block).queryByRole('link')).not.toBeInTheDocument();
    expect(within(block).getByText(/and are corrected on those records\./)).toBeInTheDocument();
  });

  it('shows nothing with no arrestee', async () => {
    show();
    await openNibrs();
    await screen.findByRole('region', { name: 'NIBRS check' });
    expect(screen.queryByRole('region', { name: 'Arrestees' })).not.toBeInTheDocument();
  });
});

describe('the Texas segments', () => {
  it('are not shown to an agency outside Texas', async () => {
    codeLists = lists;
    view = emptyNibrs({ texas: null });
    show({ editing: true });
    await screen.findByRole('region', { name: 'NIBRS check' });
    expect(screen.queryByRole('region', { name: /Texas/ })).not.toBeInTheDocument();
  });

  describe('family violence', () => {
    it('says what is reported and why, and offers no choice while not editing', async () => {
      view = emptyNibrs({
        texas: texas({
          familyViolence: {
            applies: true,
            derived: true,
            override: null,
            effective: true,
            reason: 'Victim 001 was the offender’s spouse.',
            needsChoice: false,
          },
        }),
      });
      show();
      await openNibrs();
      const block = await screen.findByRole('region', { name: 'Family violence (Texas)' });
      expect(within(block).getByText('Y = Yes')).toBeInTheDocument();
      expect(within(block).getByText('(as the relationships say)')).toBeInTheDocument();
      expect(within(block).getByText('Victim 001 was the offender’s spouse.')).toBeInTheDocument();
      expect(within(block).queryByRole('button')).not.toBeInTheDocument();
    });

    it('is not shown when the incident reports no Segment 8', async () => {
      view = emptyNibrs({ texas: texas() });
      show({ editing: true });
      await screen.findByRole('region', { name: 'NIBRS check' });
      expect(screen.queryByRole('region', { name: 'Family violence (Texas)' })).not.toBeInTheDocument();
    });

    it('is set or cleared by an editor, and a refusal is said with the stored choice shown again', async () => {
      view = emptyNibrs({
        texas: texas({
          familyViolence: {
            applies: true,
            derived: false,
            override: null,
            effective: false,
            reason: 'No relationship says so.',
            needsChoice: false,
          },
        }),
      });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: /Family violence/ }));
      // The read after the save finds the choice stored.
      view = emptyNibrs({
        texas: texas({
          familyViolence: {
            applies: true,
            derived: false,
            override: true,
            effective: true,
            reason: 'Set by hand.',
            needsChoice: false,
          },
        }),
      });
      await userEvent.click(await screen.findByRole('option', { name: 'Y = Yes, family violence' }));
      expect(calls.setTexasFamilyViolence).toHaveBeenCalledWith('inc-1', true);
      expect(await screen.findByText('(set by hand)')).toBeInTheDocument();
      // The message takes the focus a frame later; a list opened before that would close as it moves.
      const saved = await screen.findByText('Family violence set by hand: Y = Yes.');
      await waitFor(() => expect(saved.closest('[tabindex="-1"]')).toHaveFocus());

      calls.setTexasFamilyViolence.mockRejectedValueOnce(forbidden());
      await userEvent.click(screen.getByRole('button', { name: /Family violence/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'As the relationships say (N)' }));
      expect(calls.setTexasFamilyViolence).toHaveBeenLastCalledWith('inc-1', null);
      expect(await screen.findByText('You may not change this report.')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Family violence/ })).toHaveTextContent('Y = Yes, family violence');
    });

    it('keeps a refused choice in view when editing ends', async () => {
      view = emptyNibrs({
        texas: texas({
          familyViolence: {
            applies: true,
            derived: false,
            override: null,
            effective: false,
            reason: 'No relationship says so.',
            needsChoice: false,
          },
        }),
      });
      const { setEditing } = show({ editing: true });
      calls.setTexasFamilyViolence.mockRejectedValueOnce(forbidden());
      await userEvent.click(await screen.findByRole('button', { name: /Family violence/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'Y = Yes, family violence' }));
      const refusal = await screen.findByText('You may not change this report.');
      act(() => (document.activeElement as HTMLElement).blur());
      setEditing(false);
      expect(refusal).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/ })).not.toBeInTheDocument();
      await userEvent.click(screen.getByRole('button', { name: /Dismiss/ }));
      expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
    });

    it('holds nothing with a refusal that went when the indicator stopped applying', async () => {
      const indicator = {
        applies: true,
        derived: false,
        override: null,
        effective: false,
        reason: 'No relationship says so.',
        needsChoice: false,
      };
      view = emptyNibrs({ texas: texas({ familyViolence: indicator }) });
      const { client, setEditing } = show({ editing: true });
      calls.setTexasFamilyViolence.mockRejectedValueOnce(forbidden());
      await userEvent.click(await screen.findByRole('button', { name: /Family violence/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'Y = Yes, family violence' }));
      const refusal = await screen.findByText('You may not change this report.');
      view = emptyNibrs({ texas: texas({ familyViolence: { ...indicator, applies: false } }) });
      await client.invalidateQueries();
      await waitFor(() => expect(refusal).not.toBeInTheDocument());
      setEditing(false);
      expect(await screen.findByRole('button', { name: /(Open|Close) NIBRS/ })).toBeInTheDocument();
    });

    it('sends one choice at a time, with the section waiting, and says what was saved', async () => {
      view = emptyNibrs({
        offenses: [sexualAssault()],
        texas: texas({
          familyViolence: {
            applies: true,
            derived: false,
            override: null,
            effective: false,
            reason: 'No relationship says so.',
            needsChoice: false,
          },
        }),
      });
      let finish: () => void = () => undefined;
      calls.setTexasFamilyViolence.mockImplementationOnce(
        () =>
          new Promise<void>((resolve) => {
            finish = resolve;
          }),
      );
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: /Family violence/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'N = No, not family violence' }));
      await waitFor(() => expect(screen.getByRole('button', { name: /Family violence/ })).toBeDisabled());
      expect(screen.getByRole('button', { name: /Add victim/ })).toBeDisabled();
      finish();
      expect(await screen.findByText('Family violence set by hand: N = No.')).toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Family violence/ })).toBeEnabled();
      expect(calls.setTexasFamilyViolence).toHaveBeenCalledTimes(1);
    });

    it('offers to clear the override where only the override keeps Segment 8', async () => {
      view = emptyNibrs({
        texas: texas({
          familyViolence: {
            applies: true,
            derived: null,
            override: true,
            effective: true,
            reason: 'Set by hand.',
            needsChoice: false,
          },
        }),
      });
      show({ editing: true });
      await screen.findByText('(set by hand)');
      await userEvent.click(screen.getByRole('button', { name: /Family violence/ }));
      expect(await screen.findByRole('option', { name: 'Clear the override' })).toBeInTheDocument();
    });
  });

  describe('sexual assault (Segment 9)', () => {
    const extendedLine = {
      id: 'line-1',
      label: 'Victim 001 and offender 01',
      line: {
        victimSequenceNumber: 1,
        offenderSequenceNumber: 1,
        codes: ['03'],
        extended: {
          victimAge: '12',
          victimSex: 'F',
          weapons: [],
          injuries: [],
          offenderSuspectedOfUsing: [],
          biasMotivations: [],
        },
      },
    };

    it('shows the lines in full to a reader, with nothing to change', async () => {
      view = emptyNibrs({ texas: texas({ sexualAssault: [extendedLine], offersSexualAssault: true }) });
      show();
      await openNibrs();
      const block = await screen.findByRole('region', { name: 'Sexual assault (Texas Segment 9)' });
      expect(within(block).getByText('03 = Indecency with a Child by Exposure')).toBeInTheDocument();
      expect(within(block).getByText(/Victim: age 12 · female; Offender: not described/)).toBeInTheDocument();
      expect(within(block).queryByRole('button')).not.toBeInTheDocument();
    });

    it('says on the closed line that a line with no Group A offense passes the check, as it is reported', async () => {
      view = emptyNibrs({ texas: texas({ sexualAssault: [extendedLine], offersSexualAssault: true }) });
      show();
      await screen.findByRole('button', { name: 'Open NIBRS' });
      expect(screen.getByText('No Group A offense')).toBeInTheDocument();
      expect(screen.getByText('Passes the NIBRS check')).toBeInTheDocument();
      await openNibrs();
      expect(screen.getByText('The NIBRS check finds nothing to fix.')).toBeInTheDocument();
    });

    it('is not shown to a reader where no line is expected or entered', async () => {
      view = emptyNibrs({ texas: texas() });
      show();
      await openNibrs();
      await screen.findByRole('region', { name: 'NIBRS check' });
      expect(screen.queryByRole('region', { name: 'Sexual assault (Texas Segment 9)' })).not.toBeInTheDocument();
    });

    it('adds a standalone line, asking for its own data with 03, and sends it as the command takes it', async () => {
      view = emptyNibrs({ texas: texas() });
      const { container } = show({ editing: true });
      const block = await screen.findByRole('region', { name: 'Sexual assault (Texas Segment 9)' });
      expect(within(block).getByText(/For an indecency by exposure \(03\)/)).toBeInTheDocument();
      await userEvent.click(within(block).getByRole('button', { name: 'Add a Texas sexual assault report' }));
      const editor = screen.getByRole('region', { name: 'Add a sexual assault line' });
      expect(within(editor).queryByRole('group', { name: 'Victim' })).not.toBeInTheDocument();
      await userEvent.click(within(editor).getByRole('checkbox', { name: 'Indecency with a Child by Exposure' }));
      const person = within(editor).getByRole('group', { name: 'Victim' });
      await userEvent.type(within(person).getByRole('textbox', { name: 'Victim age' }), '12');
      expect((await axe(container)).violations).toEqual([]);
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.addTexasSexOffense).toHaveBeenCalled());
      expect(calls.addTexasSexOffense.mock.calls[0]?.[1]).toMatchObject({
        victimSequenceNumber: 1,
        offenderSequenceNumber: 1,
        codes: ['03'],
        extended: { victimAge: '12', victimSex: null, offenderAge: null },
      });
      expect(await screen.findByText('Sexual assault line saved.')).toBeInTheDocument();
      expect(screen.queryByRole('region', { name: 'Add a sexual assault line' })).not.toBeInTheDocument();
    });

    it('starts a new line from the first victim and offender without one, and edits a line from what it holds', async () => {
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({
          offersSexualAssault: true,
          sexualAssault: [
            {
              id: 'line-2',
              label: 'Victim 001 and offender 01',
              line: { victimSequenceNumber: 1, offenderSequenceNumber: 1, codes: ['01'], extended: null },
            },
          ],
        }),
      });
      show({ editing: true });
      const block = await screen.findByRole('region', { name: 'Sexual assault (Texas Segment 9)' });
      await userEvent.click(within(block).getByRole('button', { name: /Edit Victim 001 and offender 01/ }));
      const editor = screen.getByRole('region', { name: 'Edit the sexual assault line' });
      expect(within(editor).getByRole('textbox', { name: /Victim number/ })).toHaveValue('1');
      expect(within(editor).getByRole('checkbox', { name: 'Sexual Assault of an Adult' })).toBeChecked();
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.updateTexasSexOffense).toHaveBeenCalled());
      // Without 03, 06 or 08 no extended block is sent.
      expect(calls.updateTexasSexOffense.mock.calls[0]?.slice(1)).toEqual([
        'line-2',
        { victimSequenceNumber: 1, offenderSequenceNumber: 1, codes: ['01'], extended: null },
      ]);
    });

    it('keeps a refused line open with what was typed, and asks for a number left blank rather than sending 0', async () => {
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({ offersSexualAssault: true }),
      });
      show({ editing: true });
      const block = await screen.findByRole('region', { name: 'Sexual assault (Texas Segment 9)' });
      expect(within(block).getByText(/No line yet/)).toBeInTheDocument();
      await userEvent.click(within(block).getByRole('button', { name: 'Add a line' }));
      const editor = screen.getByRole('region', { name: 'Add a sexual assault line' });
      await userEvent.click(within(editor).getByRole('checkbox', { name: 'Sexual Assault of an Adult' }));
      await userEvent.clear(within(editor).getByRole('textbox', { name: /Offender number/ }));
      expect(
        within(editor).getByText("Enter the victim's and the offender's numbers (0 for an unknown offender)."),
      ).toBeInTheDocument();
      expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
      await userEvent.type(within(editor).getByRole('textbox', { name: /Offender number/ }), '7');

      calls.addTexasSexOffense.mockRejectedValueOnce(invalid('There is no offender 07 on the incident.'));
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      expect(await within(editor).findByText('There is no offender 07 on the incident.')).toBeInTheDocument();
      expect(within(editor).getByRole('textbox', { name: /Offender number/ })).toHaveValue('7');
    });

    it('keeps the editor of a line removed meanwhile at the top, says so, and takes the focus the field lost', async () => {
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({ sexualAssault: [extendedLine], offersSexualAssault: true }),
      });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: /Edit Victim 001 and offender 01/ }));
      const editor = screen.getByRole('region', { name: 'Edit the sexual assault line' });
      await userEvent.click(within(editor).getByRole('checkbox', { name: 'Sexual Assault of an Adult' }));
      // Save finds the line gone: the read that says so moves the editor, which keeps what was typed.
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({ offersSexualAssault: true }),
      });
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      const warning = await screen.findByText(/This line was removed meanwhile/);
      await waitFor(() => expect(warning.closest('[tabindex="-1"]')).toHaveFocus());
      const moved = screen.getByRole('region', { name: 'Edit the sexual assault line' });
      expect(within(moved).getByRole('checkbox', { name: 'Sexual Assault of an Adult' })).toBeChecked();
      expect(calls.updateTexasSexOffense).not.toHaveBeenCalled();
    });

    it('asks before removing a line, then sends it', async () => {
      view = emptyNibrs({ texas: texas({ sexualAssault: [extendedLine], offersSexualAssault: true }) });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: /Remove Victim 001 and offender 01/ }));
      const dialog = screen.getByRole('alertdialog', { name: 'Remove Victim 001 and offender 01?' });
      await userEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
      await waitFor(() => expect(calls.removeTexasSexOffense).toHaveBeenCalledWith('inc-1', 'line-1'));
      expect(await screen.findByText('Removed Victim 001 and offender 01.')).toBeInTheDocument();
      // The focus move after the dialog (focusAfterDialog, three frames) is seen through, so it cannot run in a later test.
      await act(() => frames(3));
    });

    it('does not save over a line someone changed meanwhile, and keeps one editor of the section at a time', async () => {
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({ sexualAssault: [extendedLine], offersSexualAssault: true }),
      });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: /Edit Victim 001 and offender 01/ }));
      const editor = screen.getByRole('region', { name: 'Edit the sexual assault line' });
      // While it is open, nothing else of the section opens.
      expect(screen.queryByRole('button', { name: /Add victim/ })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /Enter a drug seizure/ })).toBeDisabled();
      view = emptyNibrs({
        ...victimAndOffender,
        offenses: [sexualAssault()],
        texas: texas({
          sexualAssault: [{ ...extendedLine, line: { ...extendedLine.line, codes: ['08'] } }],
          offersSexualAssault: true,
        }),
      });
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      expect(await within(editor).findByText(/Someone changed this line since you opened it/)).toBeInTheDocument();
      expect(calls.updateTexasSexOffense).not.toHaveBeenCalled();
    });

    it('stays with what was typed when the lock lapses, and cannot save until Modify again', async () => {
      view = emptyNibrs({ texas: texas({ offersSexualAssault: true }) });
      const { setEditing, onDraft } = show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: 'Add a line' }));
      const editor = screen.getByRole('region', { name: 'Add a sexual assault line' });
      await userEvent.click(within(editor).getByRole('checkbox', { name: 'Sexual Assault of an Adult' }));
      await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(true));
      setEditing(false);
      expect(within(editor).getByRole('checkbox', { name: 'Sexual Assault of an Adult' })).toBeChecked();
      expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
      setEditing(true);
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.addTexasSexOffense).toHaveBeenCalled());
    });
  });

  it('keep the section open over an editor with nothing typed in it when editing ends', async () => {
    view = emptyNibrs({ texas: texas({ offersSexualAssault: true }) });
    const { setEditing, onDraft } = show({ editing: true });
    await userEvent.click(await screen.findByRole('button', { name: 'Add a line' }));
    act(() => (document.activeElement as HTMLElement).blur());
    setEditing(false);
    expect(onDraft).not.toHaveBeenCalledWith(true);
    const editor = screen.getByRole('region', { name: 'Add a sexual assault line' });
    expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/ })).not.toBeInTheDocument();
    await userEvent.click(within(editor).getByRole('button', { name: 'Cancel' }));
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  describe('drug seizure (Segment 8)', () => {
    const seizure = {
      marijuanaFieldType: 3,
      marijuanaFieldCount: 2,
      methamphetamineLabs: 1,
      precursors: [{ quantity: 1200, measurement: 'GM' }],
    };

    it('lists the stored seizure and the drug entries past the two reported first', async () => {
      view = emptyNibrs({
        texas: texas({ drugSeizure: seizure }),
        property: {
          withheld: false,
          segments: [],
          drugPriority: {
            incidentChoice: [],
            agencyOrder: [],
            agencyOrderIsStateDefault: true,
            seizedEntries: [],
            reportedFirst: [],
            texasOverflow: [
              {
                drugType: 'F',
                drugTypeLabel: 'F = Morphine',
                quantity: 2,
                measurement: 'KG',
                measurementLabel: 'KG = Kilogram',
              },
            ],
          },
        },
      });
      show();
      await openNibrs();
      const block = await screen.findByRole('region', { name: 'Drug seizure (Texas Segment 8)' });
      expect(within(block).getByText('Marijuana fields and gardens: 2 Cultivated Fields')).toBeInTheDocument();
      expect(within(block).getByText('Clandestine labs: Methamphetamine 1')).toBeInTheDocument();
      expect(within(block).getByText('Precursor chemicals: 1,200 Gram')).toBeInTheDocument();
      expect(
        within(block).getByText('Drug entries past the two reported first: F = Morphine, 2 Kilogram'),
      ).toBeInTheDocument();
      expect(within(block).queryByRole('button')).not.toBeInTheDocument();
    });

    it('is entered while editing and sent as the command takes it', async () => {
      view = emptyNibrs({ texas: texas() });
      const { container } = show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: 'Enter a drug seizure' }));
      const editor = screen.getByRole('region', { name: 'Enter a drug seizure' });
      // Nothing stored and nothing entered: nothing to save.
      expect(within(editor).getByText('Enter what was seized to save, or cancel.')).toBeInTheDocument();
      expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
      await userEvent.type(within(editor).getByRole('textbox', { name: 'Amphetamines' }), '2');
      await userEvent.click(within(editor).getByRole('button', { name: 'Add a precursor chemical' }));
      await userEvent.type(within(editor).getByRole('textbox', { name: /Precursor 1 quantity/ }), '40');
      await userEvent.click(within(editor).getByRole('button', { name: /Precursor 1 measurement/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'Liter' }));
      expect((await axe(container)).violations).toEqual([]);
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.setTexasDrugSeizure).toHaveBeenCalled());
      expect(calls.setTexasDrugSeizure.mock.calls[0]?.[1]).toEqual({
        marijuanaFieldType: null,
        marijuanaFieldCount: null,
        methamphetamineLabs: null,
        amphetamineLabs: 2,
        p2pLabs: null,
        pcpLabs: null,
        crackCocaineLabs: null,
        otherLabs: null,
        precursors: [{ quantity: 40, measurement: 'LT' }],
      });
      expect(await screen.findByText('Drug seizure saved.')).toBeInTheDocument();
    });

    it('asks for whole numbers before sending, and keeps a refused seizure open with the reason', async () => {
      view = emptyNibrs({ texas: texas() });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: 'Enter a drug seizure' }));
      const editor = screen.getByRole('region', { name: 'Enter a drug seizure' });
      await userEvent.type(within(editor).getByRole('textbox', { name: 'How many seized (T5)' }), 'x');
      expect(within(editor).getByText('Enter a whole number.')).toBeInTheDocument();
      expect(within(editor).getByRole('button', { name: 'Save' })).toBeDisabled();
      await userEvent.clear(within(editor).getByRole('textbox', { name: 'How many seized (T5)' }));
      await userEvent.type(within(editor).getByRole('textbox', { name: 'How many seized (T5)' }), '3');
      calls.setTexasDrugSeizure.mockRejectedValueOnce(invalid('Give the type of the fields and gardens seized.'));
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      expect(await within(editor).findByText('Give the type of the fields and gardens seized.')).toBeInTheDocument();
      expect(within(editor).getByRole('textbox', { name: 'How many seized (T5)' })).toHaveValue('3');
    });

    it('is cleared after a question, or by emptying every field', async () => {
      view = emptyNibrs({ texas: texas({ drugSeizure: seizure }) });
      show({ editing: true });
      await userEvent.click(await screen.findByRole('button', { name: 'Clear the drug seizure' }));
      await userEvent.click(
        within(screen.getByRole('alertdialog', { name: 'Clear the drug seizure?' })).getByRole('button', {
          name: 'Clear',
        }),
      );
      await waitFor(() => expect(calls.setTexasDrugSeizure).toHaveBeenCalledWith('inc-1', { precursors: [] }));
      const cleared = await screen.findByText('Drug seizure cleared.');
      // The message takes the focus once the question has closed: first as it is shown, and again from the question's
      // own move (focusAfterDialog, up to three frames later). Let that second move land before anything opens a list,
      // or it closes the list on a slow runner.
      await waitFor(() => expect(cleared.closest('[tabindex="-1"]')).toHaveFocus());
      await act(() => frames(4));
      expect(cleared.closest('[tabindex="-1"]')).toHaveFocus();

      await userEvent.click(screen.getByRole('button', { name: 'Edit the drug seizure' }));
      const editor = screen.getByRole('region', { name: 'Edit the drug seizure' });
      // The editor takes the focus once it is drawn; a list opened before that would close as it moves.
      await waitFor(() => expect(editor).toContainElement(document.activeElement as HTMLElement));
      await userEvent.click(within(editor).getByRole('button', { name: /Type \(T4\)/ }));
      await userEvent.click(await screen.findByRole('option', { name: 'Not set' }));
      await userEvent.clear(within(editor).getByRole('textbox', { name: 'How many seized (T5)' }));
      await userEvent.clear(within(editor).getByRole('textbox', { name: 'Methamphetamine' }));
      await userEvent.click(within(editor).getByRole('button', { name: 'Remove precursor 1' }));
      await userEvent.click(within(editor).getByRole('button', { name: 'Save' }));
      await waitFor(() => expect(calls.setTexasDrugSeizure).toHaveBeenCalledTimes(2));
      expect(await screen.findByText('Drug seizure cleared.')).toBeInTheDocument();
    });
  });
});

/** Resolves after `n` animation frames: long enough for a focus move a component queued for a few frames to land. */
function frames(n: number) {
  return new Promise<void>((resolve) => {
    const step = (left: number) => (left > 0 ? requestAnimationFrame(() => step(left - 1)) : resolve());
    step(n);
  });
}

describe('the report status', () => {
  const status = (over: Partial<NibrsReportStatus> = {}): NibrsReportStatus => ({
    sourceKind: 'Incident',
    sourceId: 'inc-1',
    reportType: 'GroupAIncident',
    isReported: true,
    notReportedReason: null,
    currentFingerprint: 'fp-1',
    status: null,
    changeSummary: null,
    acceptedOn: null,
    acceptedAtUtc: null,
    acceptedReference: null,
    acceptedKeys: null,
    deletedOn: null,
    ...over,
  });
  const reporter = [...writer, 'nibrs.report'];
  /**
   * Opens the answer's form and waits for its date field to take the focus, which it does a frame later: typing before
   * that would land in whichever field had the focus when it moved.
   */
  const openAnswer = async (block: HTMLElement, name: RegExp) => {
    await userEvent.click(within(block).getByRole('button', { name }));
    await waitFor(() => expect(document.querySelector('#nibrs-report-status-form input')).toHaveFocus());
  };

  it('says what each status means and what to do', async () => {
    view = emptyNibrs({
      reportStatus: status({
        status: 'ChangedSinceAcceptance',
        acceptedOn: '2026-11-20',
        acceptedReference: 'DPS-77',
        changeSummary: 'Changed since the state accepted it: Offense.',
      }),
    });
    const { container } = show();
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    expect(within(block).getByText('Changed since acceptance')).toBeInTheDocument();
    expect(
      within(block).getByText(
        'The state accepted it on Nov 20, 2026 (confirmation DPS-77). Changed since the state accepted it: Offense. Resubmit it, then record the new acceptance.',
      ),
    ).toBeInTheDocument();
    // Only a holder of nibrs.report records the state's answers.
    expect(within(block).queryByRole('button')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('records the acceptance against the report shown, without the lock, and reads the report again', async () => {
    view = emptyNibrs({ reportStatus: status() });
    const { client } = show({ permissions: reporter });
    await openNibrs();
    // The work queue that sent the clerk here, cached: going back must not show the report as still to resubmit.
    const queue = ['nibrs', 'queue', { page: 1 }];
    client.setQueryData(queue, { items: [] });
    const block = await screen.findByRole('region', { name: 'Report status' });
    expect(within(block).getByText('Not recorded as accepted by the state yet.')).toBeInTheDocument();
    expect(within(block).queryByRole('button', { name: /Record deletion/ })).not.toBeInTheDocument();
    await openAnswer(block, /Record acceptance/);
    const form = screen.getByRole('region', { name: "Record the state's acceptance" });
    await userEvent.clear(within(form).getByLabelText(/Accepted on/));
    await userEvent.type(within(form).getByLabelText(/Accepted on/), '2026-12-01');
    await userEvent.type(within(form).getByRole('textbox', { name: /confirmation number/ }), ' DPS-9 ');
    view = emptyNibrs({
      reportStatus: status({ status: 'Accepted', acceptedOn: '2026-12-01', acceptedReference: 'DPS-9' }),
    });
    await userEvent.click(within(form).getByRole('button', { name: 'Record acceptance' }));
    await waitFor(() =>
      expect(calls.recordNibrsAcceptance).toHaveBeenCalledWith('inc-1', {
        expectedFingerprint: 'fp-1',
        acceptedOn: '2026-12-01',
        reference: 'DPS-9',
      }),
    );
    expect(await screen.findByText("The state's acceptance is recorded.")).toBeInTheDocument();
    expect(
      await within(block).findByText('The state accepted this report on Dec 1, 2026 (confirmation DPS-9).'),
    ).toBeInTheDocument();
    expect(client.getQueryState(queue)?.isInvalidated).toBe(true);
  });

  it('does not offer the acceptance without the report’s fingerprint, and says why', async () => {
    view = emptyNibrs({ reportStatus: status({ currentFingerprint: null }) });
    show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    expect(within(block).queryByRole('button', { name: /Record acceptance/ })).not.toBeInTheDocument();
    expect(
      within(block).getByText(/reach this incident, and you to be able to open every arrest and citation/),
    ).toBeInTheDocument();
  });

  it('reads a report changed since again and says so; a refused deletion stays with its reason', async () => {
    view = emptyNibrs({ reportStatus: status({ status: 'Accepted', acceptedOn: '2026-11-20' }) });
    show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    await openAnswer(block, /Record deletion/);
    calls.recordNibrsDeletion.mockRejectedValueOnce(forbidden());
    await userEvent.click(
      within(screen.getByRole('region', { name: "Record the state's deletion" })).getByRole('button', {
        name: 'Record deletion',
      }),
    );
    expect(await within(block).findByText('You may not change this report.')).toBeInTheDocument();
    expect(screen.getByRole('region', { name: "Record the state's deletion" })).toBeInTheDocument();
    await userEvent.click(within(block).getByRole('button', { name: 'Cancel' }));

    view = emptyNibrs({
      reportStatus: status({ status: 'ChangedSinceAcceptance', acceptedOn: '2026-11-20', currentFingerprint: 'fp-2' }),
    });
    calls.recordNibrsDeletion.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Changed', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    await openAnswer(block, /Record deletion/);
    await userEvent.click(
      within(screen.getByRole('region', { name: "Record the state's deletion" })).getByRole('button', {
        name: 'Record deletion',
      }),
    );
    expect(
      await within(block).findByText(/The report changed since you opened it, so it has been read again/),
    ).toBeInTheDocument();
    expect(await within(block).findByText('Changed since acceptance')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: "Record the state's deletion" })).not.toBeInTheDocument();
  });

  it('cannot be closed over the form for the state’s answer, a refusal, or what it says of a report changed since', async () => {
    const noClose = () => expect(screen.queryByRole('button', { name: 'Close NIBRS' })).not.toBeInTheDocument();
    view = emptyNibrs({ reportStatus: status({ status: 'Accepted', acceptedOn: '2026-11-20' }) });
    show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    const send = async () => {
      const form = screen.getByRole('region', { name: "Record the state's deletion" });
      await userEvent.click(within(form).getByRole('button', { name: 'Record deletion' }));
    };
    // Nothing is typed: the form's date is today's.
    await openAnswer(block, /Record deletion/);
    noClose();
    calls.recordNibrsDeletion.mockRejectedValueOnce(forbidden());
    await send();
    expect(await within(block).findByText('You may not change this report.')).toBeInTheDocument();
    noClose();
    // The report changed since: the form goes, and what is said of it stays until it is dismissed.
    calls.recordNibrsDeletion.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Changed', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    await send();
    expect(await within(block).findByText(/The report changed since you opened it/)).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: "Record the state's deletion" })).not.toBeInTheDocument();
    noClose();
    await userEvent.click(within(block).getByRole('button', { name: /Dismiss/ }));
    expect(await screen.findByRole('button', { name: 'Close NIBRS' })).toBeInTheDocument();
  });

  it('records an acceptance refused as stale again against the report as it is now', async () => {
    view = emptyNibrs({ reportStatus: status() });
    show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    await openAnswer(block, /Record acceptance/);
    // The report as the refused send reads it again. Its status differs too, so the test can see that read arrive.
    view = emptyNibrs({
      reportStatus: status({ status: 'ChangedSinceAcceptance', acceptedOn: '2026-11-20', currentFingerprint: 'fp-2' }),
    });
    calls.recordNibrsAcceptance.mockRejectedValueOnce(
      new ApiProblem(409, { title: 'Changed', status: 409, code: 'concurrency', detail: 'Changed.' }),
    );
    // A form opened before the refused send is over says Saving… and sends nothing.
    const record = async () =>
      userEvent.click(
        await within(screen.getByRole('region', { name: "Record the state's acceptance" })).findByRole('button', {
          name: 'Record acceptance',
        }),
      );
    await record();
    expect(
      await within(block).findByText(/The report changed since you opened it, so it has been read again/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: "Record the state's acceptance" })).not.toBeInTheDocument();
    // The refusal shows before the report has been read again, and a form keeps the report it opened on.
    expect(await within(block).findByText('Changed since acceptance')).toBeInTheDocument();
    await openAnswer(block, /Record acceptance/);
    await record();
    await waitFor(() =>
      expect(calls.recordNibrsAcceptance).toHaveBeenLastCalledWith(
        'inc-1',
        expect.objectContaining({ expectedFingerprint: 'fp-2' }),
      ),
    );
    expect(calls.recordNibrsAcceptance.mock.calls[0]?.[1]).toEqual(
      expect.objectContaining({ expectedFingerprint: 'fp-1' }),
    );
  });

  it('records the report shown when the form opened: a newer one read meanwhile closes the form', async () => {
    // Roadmap 1.2: an acceptance says the state holds the report as shown. A read while the clerk copies the state's
    // number (the window's focus, a segment saved meanwhile) must not move it to a report the clerk never saw.
    view = emptyNibrs({ reportStatus: status() });
    const { client } = show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    await openAnswer(block, /Record acceptance/);
    await userEvent.type(
      within(screen.getByRole('region', { name: "Record the state's acceptance" })).getByRole('textbox', {
        name: /confirmation number/,
      }),
      'DPS-9',
    );
    view = emptyNibrs({ reportStatus: status({ currentFingerprint: 'fp-2' }) });
    await client.invalidateQueries();
    expect(
      await within(block).findByText(/The report changed since you opened it, so it has been read again/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: "Record the state's acceptance" })).not.toBeInTheDocument();
    expect(calls.recordNibrsAcceptance).not.toHaveBeenCalled();

    // A read that leaves the report as it was keeps the form and what was typed.
    await openAnswer(block, /Record acceptance/);
    await userEvent.type(
      within(screen.getByRole('region', { name: "Record the state's acceptance" })).getByRole('textbox', {
        name: /confirmation number/,
      }),
      'DPS-10',
    );
    await client.invalidateQueries();
    const form = screen.getByRole('region', { name: "Record the state's acceptance" });
    expect(within(form).getByRole('textbox', { name: /confirmation number/ })).toHaveValue('DPS-10');
    await userEvent.click(within(form).getByRole('button', { name: 'Record acceptance' }));
    await waitFor(() =>
      expect(calls.recordNibrsAcceptance).toHaveBeenCalledWith(
        'inc-1',
        expect.objectContaining({ expectedFingerprint: 'fp-2', reference: 'DPS-10' }),
      ),
    );
  });

  it('counts its form as unsaved only once something is typed, and holds a date after today', async () => {
    view = emptyNibrs({ reportStatus: status() });
    const { onDraft } = show({ permissions: reporter });
    await openNibrs();
    const block = await screen.findByRole('region', { name: 'Report status' });
    await openAnswer(block, /Record acceptance/);
    const form = screen.getByRole('region', { name: "Record the state's acceptance" });
    expect(onDraft).not.toHaveBeenCalledWith(true);
    await userEvent.type(within(form).getByRole('textbox', { name: /confirmation number/ }), 'D');
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(true));
    await userEvent.clear(within(form).getByLabelText(/Accepted on/));
    await userEvent.type(within(form).getByLabelText(/Accepted on/), '2099-01-01');
    expect(within(form).getByText('The date cannot be after today.')).toBeInTheDocument();
    expect(within(form).getByRole('button', { name: 'Record acceptance' })).toBeDisabled();
    expect(calls.recordNibrsAcceptance).not.toHaveBeenCalled();
    await userEvent.click(within(form).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(false));
  });
});
