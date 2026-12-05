// The NIBRS section: what the server's view holds, drawn over its code lists; the segments changed only while the
// report is edited, each change sent as the API takes it; the findings with their source; the clearance for holders of
// incident.clear where the view allows it. The API calls, the name search and the router link are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../../api/agency';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';
import type { IncidentNibrs, NibrsOffense } from './api';
import { NibrsSection } from './NibrsSection';
import { emptyNibrs, lists } from './testLists';

let view: IncidentNibrs = emptyNibrs();
const calls = {
  addOffense: vi.fn(),
  updateOffense: vi.fn(),
  removeOffense: vi.fn(),
  addOffensesFromCharges: vi.fn(),
  addVictim: vi.fn(),
  addUnknownOffender: vi.fn(),
  setCargoTheft: vi.fn(),
  setClearance: vi.fn(),
  removeClearance: vi.fn(),
};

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
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => Promise.resolve(lists) }),
  addOffense: (...a: unknown[]) => calls.addOffense(...a),
  updateOffense: (...a: unknown[]) => calls.updateOffense(...a),
  removeOffense: (...a: unknown[]) => calls.removeOffense(...a),
  addOffensesFromCharges: (...a: unknown[]) => calls.addOffensesFromCharges(...a),
  addVictim: (...a: unknown[]) => calls.addVictim(...a),
  addUnknownOffender: (...a: unknown[]) => calls.addUnknownOffender(...a),
  setCargoTheft: (...a: unknown[]) => calls.setCargoTheft(...a),
  setClearance: (...a: unknown[]) => calls.setClearance(...a),
  removeClearance: (...a: unknown[]) => calls.removeClearance(...a),
}));
// The name index search is the Arrests track's (tested there): here a choice is one button.
vi.mock('../../arrests/ArresteePicker', () => ({
  NameSearch: ({ id, label, onChoose }: { id: string; label: string; onChoose: (n: unknown) => void }) => (
    <button id={id} type="button" onClick={() => onChoose({ id: 'name-9', label: 'Doe, John' })}>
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

function show({ editing = false, permissions = writer }: { editing?: boolean; permissions?: string[] } = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onActivity = vi.fn();
  const onDraft = vi.fn();
  const result = render(
    <QueryClientProvider client={client}>
      <h2 id="sec-nibrs" tabIndex={-1}>
        NIBRS
      </h2>
      <NibrsSection
        incident={incident}
        user={user(...permissions)}
        settings={settings}
        editing={editing}
        canChange
        headingId="sec-nibrs"
        onActivity={onActivity}
        onDraft={onDraft}
      />
    </QueryClientProvider>,
  );
  return { ...result, onActivity, onDraft };
}

beforeEach(() => {
  view = emptyNibrs();
  for (const fn of Object.values(calls)) fn.mockReset().mockResolvedValue(undefined);
});

describe('reading', () => {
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
    expect(screen.getByRole('link', { name: /classic view/ })).toHaveAttribute(
      'href',
      '/incidents/10005#nibrs-section',
    );
    expect((await axe(container)).violations).toEqual([]);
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

    // No offense chosen: nothing to save yet, and no conditional field.
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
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
    expect(details).toMatchObject({ locationType: '14', premisesEntered: 4, weapons: [] });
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
});

describe('the exceptional clearance', () => {
  it('is offered to a holder of incident.clear, with the four conditions, and sent with the reason', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ permissions: ['incident.read', 'incident.clear'] });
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
    expect(await screen.findByText('The case is still open: close it to clear the incident.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Clear exceptionally' })).not.toBeInTheDocument();
  });

  it('is not offered without incident.clear', async () => {
    view = emptyNibrs({ offenses: [assault()] });
    show({ editing: true });
    await screen.findByRole('heading', { name: '13A Aggravated Assault' });
    expect(screen.queryByRole('button', { name: /exceptional|Clear exceptionally/ })).not.toBeInTheDocument();
  });
});
