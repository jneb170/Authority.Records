// What a draft shows of the answers the entry page filled in (roadmap 4.13, entry by type, E13 and E14): the marks and the
// note in the NIBRS part, which stays open until the check; the list beside the button that is the check; who checked.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../../api/agency';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';
import type { IncidentNibrs, NibrsCodeLists } from './api';
import { checkedLine, FilledAnswersToCheck, filledWords, type FilledAnswers } from './filledAnswers';
import { NibrsSection } from './NibrsSection';
import { emptyNibrs, lists as smallLists } from './testLists';

const setPropertyLoss = vi.fn();
let view: IncidentNibrs;
vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: string }) => <a href="/app/x">{children}</a>,
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentNibrsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'nibrs'],
    queryFn: () => Promise.resolve(view),
  }),
  nibrsCodeListsQuery: () => ({ queryKey: ['nibrs-code-lists'], queryFn: () => Promise.resolve(lists) }),
  setPropertyLoss: (...a: unknown[]) => setPropertyLoss(...a),
}));

/** The burglary's own rules serve for a theft from a car: it takes a property answer, and None for an attempt. */
const lists: NibrsCodeLists = {
  ...smallLists,
  offenses: smallLists.offenses.flatMap((o) =>
    o.code === '220' ? [o, { ...o, code: '23F', name: 'Theft From Motor Vehicle', usesMethodOfEntry: false }] : [o],
  ),
};

const rows = (entryId: string | null, ...answers: string[]): FilledAnswers['answers'] =>
  answers.map((answer) => ({ answer, entryId, kind: answer === '8' || answer === '2A' ? 'Usual' : 'FromEntries' }));
const listed = [
  ...rows('o1', 'offense', '7', '9', '8', '14'),
  ...rows('v1', '24', '25'),
  ...rows('f1', '36'),
  ...rows(null, '2A'),
];
const checked = { checkedOnUtc: '2026-12-29T20:05:00Z', checkedBy: 'Ana Rivera', checkedAs: 'Checked' };

/** A vehicle burglary as the entry page saves it: an attempt, nothing taken, nobody seen, every answer filled in. */
const filledIn = (over: Partial<FilledAnswers> = {}, propertyLoss = '1'): IncidentNibrs =>
  emptyNibrs({
    offenses: [
      {
        id: 'o1',
        offenseCode: '23F',
        offenseName: 'Theft From Motor Vehicle',
        crimeAgainst: 'Property',
        details: {
          attemptedCompleted: 'A',
          offenderSuspectedOfUsing: ['N'],
          biasMotivations: ['88'],
          locationType: '20',
        },
        propertyLoss,
        propertyLossDerived: null,
        drugTypesNotSeized: [],
        incidentVersion: 'v7',
      },
    ],
    victims: [
      {
        id: 'v1',
        sequenceNumber: 1,
        sequenceLabel: '001',
        nameDisplay: 'Lee, Ann',
        nameRecordNumber: 7,
        details: { victimType: 'I', nameId: 'name-7', offenseCodes: ['23F'] },
      },
    ],
    offenders: [
      {
        id: 'f1',
        sequenceNumber: 0,
        sequenceLabel: '00',
        isUnknown: true,
        nameDisplay: null,
        nameRecordNumber: null,
        details: {},
      },
    ],
    administrative: { ...emptyNibrs().administrative, usesCargoTheft: true, cargoTheft: false },
    filledAnswers: { answers: listed, checkedOnUtc: null, checkedBy: null, checkedAs: null, ...over },
  });

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const user = { userId: 'me', permissions: ['incident.read', 'incident.write'], roles: [] } as unknown as CurrentUser;
const report = (status: string) =>
  ({ id: 'inc-1', recordNumber: 10005, status, isDeleted: false, isVoided: false }) as Incident;

function show({
  status = 'Draft',
  canChange = true,
  editing = false,
  onChanged = vi.fn<(read: Promise<unknown>) => Promise<void>>(async () => {}),
} = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const result = render(
    <QueryClientProvider client={client}>
      <section aria-labelledby="sec-nibrs">
        <NibrsSection
          incident={report(status)}
          user={user}
          settings={settings}
          editing={editing}
          canChange={canChange}
          headingId="sec-nibrs"
          onActivity={vi.fn()}
          onChanged={onChanged}
          followNotice={<p>What followed</p>}
        />
      </section>
    </QueryClientProvider>,
  );
  return { ...result, client, onChanged };
}
const fact = (term: string) => screen.getByText(term, { selector: 'dt' }).parentElement as HTMLElement;
const note = 'Some of these were filled in from the type. Check them.';

beforeEach(() => {
  view = filledIn();
  setPropertyLoss.mockReset().mockResolvedValue(undefined);
});

it('marks each answer that was filled in, in words of their own, and no other', async () => {
  const { container } = show();
  expect(await screen.findByText(note)).toBeInTheDocument();
  expect(fact('Attempted or completed')).toHaveTextContent('Attempted filled in, check it');
  expect(fact('Location')).toHaveTextContent('Residence/Home filled in, check it');
  // One of the two usual answers, which rest on nothing entered (E16).
  expect(fact('Offender suspected of using')).toHaveTextContent('Not Applicable usual answer, check it');
  expect(fact('Property involved')).toHaveTextContent(/filled in, check it$/);
  expect(fact('Offenses')).toHaveTextContent('23F filled in, check it');
  expect(fact('Cargo theft (DE 2A)')).toHaveTextContent(/usual answer, check it$/);
  for (const heading of [/23F/, 'Victim 001', 'Offender 00'])
    expect(screen.getByRole('heading', { name: heading }).parentElement).toHaveTextContent('filled in, check it');
  // Bias is asked, never filled in (E15).
  expect(fact('Bias motivation')).toHaveTextContent(/^Bias motivationNone \(no bias\)$/);
  expect((await axe(container)).violations).toEqual([]);
});

it('marks the weapon, the injury and the relationship an assault had filled in', async () => {
  const assault = filledIn({ answers: [...rows('o1', '13'), ...rows('v1', '33', '35')] });
  view = {
    ...assault,
    offenses: assault.offenses.map((o) => ({ ...o, details: { ...o.details, weapons: [{ code: '40', automatic: false }] } })),
    victims: assault.victims.map((v) => ({
      ...v,
      details: { ...v.details, injuries: ['M'], relationships: [{ offenderSequenceNumber: 0, code: 'SE' }] },
    })),
  };
  show();
  await screen.findByText(note);
  for (const term of ['Weapon or force', 'Injury', 'Relationship'])
    expect(fact(term)).toHaveTextContent(/filled in, check it$/);
});

it('marks the method of entry a burglary had filled in, and lists it beside the button', async () => {
  const burglary = filledIn({ answers: rows('o1', '11') });
  view = {
    ...burglary,
    offenses: burglary.offenses.map((o) => ({
      ...o,
      offenseCode: '220',
      details: { ...o.details, methodOfEntry: 'F' },
    })),
  };
  expect(filledWords(view, lists)).toEqual(['method of entry: force']);
  show();
  await screen.findByText(note);
  expect(fact('Method of entry')).toHaveTextContent('Force filled in, check it');
});

it('stays open, with nothing to close it, on a draft nobody has checked, for whoever may change it', async () => {
  show();
  await screen.findByText(note);
  expect(screen.queryByRole('button', { name: /(Open|Close) NIBRS/ })).not.toBeInTheDocument();
});

it('is one line for a reader, who sees the note and can open it to the marks', async () => {
  show({ canChange: false });
  expect(await screen.findByText(note)).toBeInTheDocument();
  expect(screen.queryByText('Attempted or completed')).not.toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: 'Open NIBRS' }));
  expect(fact('Attempted or completed')).toHaveTextContent('filled in, check it');
});

it('closes after the check, and says inside who checked and when, with nothing left to check', async () => {
  view = filledIn(checked);
  show({ status: 'Open' });
  const open = await screen.findByRole('button', { name: 'Open NIBRS' });
  expect(screen.queryByText(note)).not.toBeInTheDocument();
  expect(screen.queryByText(/checked by/)).not.toBeInTheDocument();
  await userEvent.click(open);
  expect(
    screen.getByText('Filled in from the type, checked by Ana Rivera, Dec 29, 2026, 14:05 CST.'),
  ).toBeInTheDocument();
  expect(fact('Attempted or completed')).toHaveTextContent(/Attempted filled in$/);
  expect(screen.queryByText(/check it/)).not.toBeInTheDocument();
});

it('closes on a report returned to its officer too, which was checked when it was submitted', async () => {
  view = filledIn(checked);
  show();
  expect(await screen.findByRole('button', { name: 'Open NIBRS' })).toBeInTheDocument();
  expect(screen.queryByText(note)).not.toBeInTheDocument();
});

it('marks and says nothing on a report with nothing filled in', async () => {
  view = { ...filledIn(), filledAnswers: null };
  show();
  await userEvent.click(await screen.findByRole('button', { name: 'Open NIBRS' }));
  expect(screen.queryByText(/filled in|usual answer/i)).not.toBeInTheDocument();
});

it('has the other entries’ answers follow a change once it is saved and read again, and shows what followed', async () => {
  const seen: unknown[] = [];
  const onChanged = vi.fn(async (read: Promise<unknown>) => {
    seen.push(client.getQueryData<IncidentNibrs>(['incidents', 'detail', 'inc-1', 'nibrs'])?.offenses[0]?.propertyLoss);
    await read;
    seen.push(client.getQueryData<IncidentNibrs>(['incidents', 'detail', 'inc-1', 'nibrs'])?.offenses[0]?.propertyLoss);
  });
  setPropertyLoss.mockImplementation(async () => {
    view = filledIn({}, '8');
  });
  const { client } = show({ editing: true, onChanged });
  expect(await screen.findByText('What followed')).toBeInTheDocument();
  await userEvent.click(screen.getByRole('button', { name: /Property involved/ }));
  await userEvent.click(await screen.findByRole('option', { name: /Unknown/ }));
  await waitFor(() => expect(onChanged).toHaveBeenCalledTimes(1));
  // With the version of the read it was drawn from, since a follow can move the report under it (E13).
  expect(setPropertyLoss).toHaveBeenCalledWith('inc-1', 'o1', '8', null, 'v7');
  // Told at the save, before the part is read again, with that read to wait for.
  await waitFor(() => expect(seen).toEqual(['1', '8']));
});

it('has nothing follow a change that was refused', async () => {
  setPropertyLoss.mockRejectedValue(new Error('refused'));
  const { onChanged } = show({ editing: true });
  await userEvent.click(await screen.findByRole('button', { name: /Property involved/ }));
  await userEvent.click(await screen.findByRole('option', { name: /Unknown/ }));
  expect(await screen.findByRole('alert')).toBeInTheDocument();
  expect(onChanged).not.toHaveBeenCalled();
});

it('puts each answer in plain words, once, in the order the part shows them', () => {
  expect(filledWords(filledIn(), lists)).toEqual([
    'offense 23F Theft From Motor Vehicle',
    'attempted',
    'no property taken',
    'place Residence/Home',
    'no sign of alcohol, drugs or a computer used',
    'victim 001: individual, 23F',
    'offender unknown (00)',
    'not a cargo theft',
  ]);
  // Of a victim only the half that is listed: the officer chose the other.
  expect(filledWords(filledIn({ answers: rows('v1', '25') }), lists)).toEqual(['victim 001: individual']);
  expect(filledWords(filledIn({ answers: rows('v1', '24') }), lists)).toEqual(['victim 001: 23F']);
  // An answer the officer chose is off the list, and out of the words.
  expect(filledWords(filledIn({ answers: rows('o1', '9') }), lists)).toEqual(['place Residence/Home']);
});

it('puts an assault’s weapon, injuries and relationships in plain words, and leaves out one the officer chose', () => {
  const nibrs = filledIn({ answers: [...rows('o1', '13'), ...rows('v1', '33', '35')] });
  const assault = (weapon: string, injuries: string[]): IncidentNibrs => ({
    ...nibrs,
    offenses: nibrs.offenses.map((o) => ({
      ...o,
      details: { ...o.details, weapons: [{ code: weapon, automatic: false }] },
    })),
    victims: nibrs.victims.map((v) => ({
      ...v,
      details: { ...v.details, injuries, relationships: [{ offenderSequenceNumber: 1, code: 'SE' }] },
    })),
  });
  expect(filledWords(assault('12', ['M', 'B']), lists)).toEqual([
    'handgun',
    'victim 001: apparent Minor Injury and apparent Broken Bones, spouse to offender 1',
  ]);
  expect(filledWords(assault('99', ['N']), lists)).toEqual([
    'no weapon or force',
    'victim 001: no injury, spouse to offender 1',
  ]);
  const own = filledIn({ answers: rows('v1', '33') });
  expect(filledWords({ ...assault('12', ['M']), filledAnswers: own.filledAnswers }, lists)).toEqual([
    'victim 001: apparent Minor Injury',
  ]);
});

it('says "checked by" only of whoever started the report', () => {
  const said = (checkedAs: string | null) =>
    checkedLine({ answers: listed, ...checked, checkedAs }, 'America/Chicago', '24h');
  expect(said('Checked')).toBe('Filled in from the type, checked by Ana Rivera, Dec 29, 2026, 14:05 CST.');
  expect(said('Submitted')).toBe('Filled in from the type, submitted by Ana Rivera, Dec 29, 2026, 14:05 CST.');
  expect(said('Opened')).toBe('Filled in from the type, opened by Ana Rivera, Dec 29, 2026, 14:05 CST.');
  // What this screen does not know is not said to be a check.
  expect(said('SomethingNew')).toMatch(/submitted by/);
  expect(checkedLine({ answers: listed }, 'America/Chicago', '24h')).toBeUndefined();
});

describe('the list beside the button that is the check', () => {
  const mount = (inDialog = false) => {
    const client = new QueryClient();
    client.setQueryData(['incidents', 'detail', 'inc-1', 'nibrs'], view);
    return render(
      <QueryClientProvider client={client}>
        <FilledAnswersToCheck incidentId="inc-1" doing={inDialog ? 'Opening' : 'Submitting'} inDialog={inDialog} />
      </QueryClientProvider>,
    );
  };

  it('names what was filled in, what pressing the button records, and leads to the part', async () => {
    mount();
    const said = await screen.findByText(/Filled in for you for the state report/);
    expect(said).toHaveTextContent('attempted; no property taken; place Residence/Home;');
    expect(said).toHaveTextContent('Submitting the report records that you checked them.');
    expect(within(said).getByRole('link', { name: 'See them in the NIBRS part' })).toHaveAttribute(
      'href',
      '#sec-nibrs',
    );
  });

  it('has no link in a question, which would lead behind it', async () => {
    mount(true);
    expect(await screen.findByText(/Opening the report records that you checked them\./)).toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
  });

  it('is not there where nothing was filled in', async () => {
    view = { ...filledIn(), filledAnswers: null };
    const { container } = mount();
    await Promise.resolve();
    expect(container).toBeEmptyDOMElement();
  });
});
