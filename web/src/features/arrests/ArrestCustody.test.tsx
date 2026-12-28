// The custody section with its API replaced: the questions each answer has, what a change of it clears, the clocks as the
// time passes, and what happens to a save that is refused.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import { dateTimeValue, setDateTime } from '../../test/dateTime';
import type { ArrestCustodyRecord, SaveArrestCustody } from './api';
import {
  at,
  custodyRecord,
  instant,
  juvenileRecord,
  magistrateClock,
  parentClock,
  processingClock,
  releaseClock,
} from './custodyFixtures';

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
} as AgencySettings;
let stored: ArrestCustodyRecord;
let reads = 0;
let refusal: ApiProblem | undefined;
const sent: SaveArrestCustody[] = [];
let jails: { id: string; value: string; label: string }[] = [];

vi.mock('@tanstack/react-router', () => ({ useBlocker: () => ({ status: 'idle' }) }));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  arrestCustodyQuery: (id: string) => ({
    queryKey: ['arrests', 'detail', id, 'custody'],
    queryFn: () => {
      reads++;
      return Promise.resolve(stored);
    },
  }),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () =>
      Promise.resolve(type === 'BookingFacility' ? jails : [{ id: `${type}-1`, value: 'One', label: `${type} one` }]),
  }),
  picklistLabelsQuery: (ids: string[]) => ({
    queryKey: ['labels', ids],
    queryFn: () => Promise.resolve(Object.fromEntries(ids.map((id) => [id, `Label of ${id}`]))),
  }),
  saveArrestCustody: (_id: string, body: SaveArrestCustody) => {
    sent.push(body);
    return refusal ? Promise.reject(refusal) : Promise.resolve(undefined);
  },
}));

const { ArrestCustody } = await import('./ArrestCustody');

function mount(props: Partial<React.ComponentProps<typeof ArrestCustody>> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ArrestCustody arrestId="a1" mayChange settings={settings} {...props} />
    </QueryClientProvider>,
  );
}
const edit = async () => userEvent.click(await screen.findByRole('button', { name: 'Edit the custody record' }));
const save = () => userEvent.click(screen.getByRole('button', { name: 'Save the custody record' }));
const where = () => screen.getByRole('button', { name: /Where the person went/ });
const answer = async (label: string) => {
  await userEvent.click(where());
  await userEvent.click(await screen.findByRole('option', { name: label }));
};
/** The custody form's questions by their labels, in order, without the marks and helps beside them. */
const times = () => screen.queryAllByLabelText(/, date/).map((f) => f.getAttribute('aria-label') ?? f.id);

beforeEach(() => {
  stored = custodyRecord();
  refusal = undefined;
  reads = 0;
  sent.length = 0;
  jails = [{ id: 'jail-1', value: 'City', label: 'Plano City Jail' }];
});

describe('the custody record', () => {
  it('says declared where nobody swore to it', async () => {
    stored = custodyRecord({
      version: 'v1',
      answer: 'Jail',
      affidavitWritten: false,
      swornAffidavit: { number: 1, swornAt: at('2026-11-20T18:05'), isDeclaration: true },
    });
    mount();
    expect(await screen.findByText('Yes, declared Nov 20, 2026, 18:05 CST (affidavit 1)')).toBeInTheDocument();
  });

  it('says when the affidavit was sworn, and that the box changes nothing then', async () => {
    stored = custodyRecord({
      version: 'v1',
      answer: 'Jail',
      affidavitWritten: false,
      swornAffidavit: { number: 2, swornAt: at('2026-11-20T18:05'), isDeclaration: false },
    });
    mount();
    expect(await screen.findByText('Yes, sworn Nov 20, 2026, 18:05 CST (affidavit 2)')).toBeInTheDocument();
    await edit();
    expect(screen.getByRole('checkbox', { name: 'Probable cause affidavit written' })).toHaveAccessibleDescription(
      'Affidavit 2 is sworn, so it counts as written either way.',
    );
  });

  it('asks only where the person went until that is answered, then what a jail asks, and saves the whole record', async () => {
    const { container } = mount();
    expect(await screen.findByText('Not recorded')).toBeInTheDocument();
    await edit();
    await waitFor(() => expect(where()).toHaveFocus());
    expect(times()).toHaveLength(0);
    expect(screen.queryByRole('checkbox')).toBeNull();

    await answer('Taken to jail');
    expect(times()).toHaveLength(5);
    expect(screen.getByRole('textbox', { name: 'Magistrate' })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(await screen.findByRole('button', { name: /Jail$/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Plano City Jail' }));
    setDateTime('Booked at', '2026-11-20T10:05');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Probable cause affidavit written' }));
    await save();
    expect(await screen.findByText('The custody record is saved.')).toBeInTheDocument();
    expect(sent).toEqual([
      expect.objectContaining({
        expectedVersion: null,
        answer: 'Jail',
        facilityId: 'jail-1',
        placeName: null,
        bookedAt: { at: '2026-11-20T10:05:00', choice: null },
        releasedAt: null,
        affidavitWritten: true,
        foreignNational: null,
        entryTimeZoneId: 'America/Chicago',
      }),
    ]);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Custody' })).toHaveFocus());
  });

  it.each([
    ['Cited and released', 1, undefined],
    ['Released without charges', 1, undefined],
    ['Held at a hospital', 4, 'Hospital'],
    ['Turned over to another agency', 1, 'Agency'],
  ])('%s asks only its own questions', async (label, count, place) => {
    mount();
    await edit();
    await answer(label);
    expect(times()).toHaveLength(count);
    expect(screen.queryByRole('button', { name: /Jail$/ })).toBeNull();
    const box = screen.queryByRole('textbox', { name: /^(Hospital|Agency)$/ });
    if (place) expect(box).toHaveAccessibleName(place);
    else expect(box).toBeNull();
  });

  it('says before saving what a changed answer clears, and keeps it when the answer is changed back', async () => {
    stored = custodyRecord({ version: 'v1', answer: 'Jail', facilityId: 'jail-1', bookedAt: at('2026-11-20T10:00') });
    mount();
    await edit();
    await answer('Cited and released');
    expect(screen.getByText('Saving clears what this answer does not ask for: Jail, Booked at.')).toBeInTheDocument();
    await answer('Taken to jail');
    expect(screen.queryByText(/Saving clears/)).toBeNull();
    expect(dateTimeValue('Booked at')).toBe('2026-11-20T10:00');
    await answer('Not recorded');
    expect(
      screen.getByText('Saving clears the whole custody record: Where the person went, Jail, Booked at.'),
    ).toBeInTheDocument();
    await save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ expectedVersion: 'v1', answer: null, facilityId: null, bookedAt: null });
  });

  it('asks of the consulate only for a foreign national, and warns with the link until the person and it were told', async () => {
    stored = custodyRecord({ version: 'v1', answer: 'Jail', foreignNational: true, countryId: 'mx' });
    const first = mount();
    expect(await screen.findByRole('link', { name: /consular notification page/ })).toHaveAttribute(
      'href',
      'https://travel.state.gov/cna',
    );
    expect(await screen.findByText('Label of mx')).toBeInTheDocument();
    await edit();
    expect(times()).toHaveLength(7);
    await userEvent.click(screen.getByRole('radio', { name: 'No' }));
    expect(times()).toHaveLength(5);
    expect(screen.queryByRole('link', { name: /consular notification page/ })).toBeNull();
    expect(screen.getByText(/Saving clears .*: Country\./)).toBeInTheDocument();
    first.unmount();
    const told = at('2026-11-20T10:00');
    stored = { ...stored, consularRightsAt: told, consulateToldAt: told };
    mount();
    expect(await screen.findByText('Told of the consulate')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /consular notification page/ })).toBeNull();
  });

  it('shows the server’s warning, and that the release limit still runs while no probable cause is recorded', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(instant('2026-11-20T20:00'));
    try {
      stored = custodyRecord({
        version: 'v1',
        answer: 'Jail',
        warning: 'The arrest type does not fit.',
        magistrateAt: at('2026-11-20T16:00'),
        clocks: [magistrateClock({ state: 'met', endedAt: at('2026-11-20T16:00') }), releaseClock()],
      });
      mount();
      expect(await screen.findByText('The arrest type does not fit.')).toBeInTheDocument();
      expect(screen.getByText(/the limit to release them still runs/)).toBeInTheDocument();
      // The magistrate's limit was met: only the release is left.
      expect(within(screen.getByRole('list', { name: 'Time limits' })).getAllByRole('listitem')).toHaveLength(1);
      await edit();
      await userEvent.click(screen.getByRole('button', { name: 'Probable cause was found then too' }));
      expect(dateTimeValue('Probable cause found')).toBe('2026-11-20T16:00');
      expect(screen.queryByRole('button', { name: 'Probable cause was found then too' })).toBeNull();
    } finally {
      vi.restoreAllMocks();
    }
  });

  it('offers no editing to who may not change it', async () => {
    mount({ mayChange: false });
    expect(await screen.findByText('Not recorded')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit the custody record' })).toBeNull();
  });
});

describe('the clocks on an open page', () => {
  afterEach(() => vi.useRealTimers());

  it('turn amber and red at the right minute, in words too, without asking the server again', async () => {
    stored = custodyRecord({ version: 'v1', answer: 'Jail', clocks: [magistrateClock()] });
    vi.useFakeTimers({ now: instant('2026-11-22T01:59'), toFake: ['Date', 'setInterval', 'clearInterval'] });
    const { container } = mount();
    const clock = await screen.findByRole('listitem');
    expect(clock).toHaveTextContent('Magistrate by Nov 22, 2026, 08:00 CST (6 hours left).');
    expect(clock).toHaveTextContent('art. 15.17(a): 48 hours');
    expect(clock).toHaveAttribute('data-state', 'running');
    act(() => vi.advanceTimersByTime(61_000));
    expect(clock).toHaveAttribute('data-state', 'due');
    expect(clock).toHaveTextContent('Due soon:');
    act(() => vi.advanceTimersByTime(6 * 3_600_000 + 60_000));
    expect(clock).toHaveAttribute('data-state', 'past');
    expect(clock).toHaveTextContent('Past the limit: A magistrate was due by');
    expect(reads).toBe(1);
    vi.useRealTimers();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('count from the read when a save starts them on a page opened hours before', async () => {
    vi.useFakeTimers({ now: instant('2026-11-20T09:00'), toFake: ['Date', 'setInterval', 'clearInterval'] });
    stored = custodyRecord({ version: 'v1', answer: 'CitedAndReleased' });
    mount();
    await edit();
    await answer('Taken to jail');
    vi.setSystemTime(instant('2026-11-20T20:00'));
    stored = custodyRecord({ version: 'v2', answer: 'Jail', clocks: [magistrateClock()] });
    await save();
    expect(await screen.findByRole('listitem')).toHaveTextContent('(36 hours left)');
  });

  it('show another state only the hours, with no statute', async () => {
    vi.useFakeTimers({ now: instant('2026-11-21T15:00'), toFake: ['Date', 'setInterval', 'clearInterval'] });
    stored = custodyRecord({
      answer: 'Jail',
      clocks: [magistrateClock({ limitHours: null, dueAt: null, warnAt: null, law: null })],
    });
    mount();
    expect(await screen.findByRole('listitem')).toHaveTextContent(
      /^Not seen by a magistrate yet: 31 hours since the arrest\.$/,
    );
  });
});

describe('a custody save that is refused', () => {
  beforeEach(() => {
    stored = custodyRecord({ version: 'v1', answer: 'Jail', magistrateName: 'Ortiz' });
  });

  it('goes to its field, and is linked from the summary', async () => {
    refusal = new ApiProblem(422, {
      status: 422,
      code: 'arrest.custody.booked-at',
      detail: 'Booked at cannot be before the arrest.',
    });
    mount();
    await edit();
    setDateTime('Booked at', '2026-11-20T01:00');
    await save();
    expect(
      await screen.findByRole('link', { name: 'Booked at: Booked at cannot be before the arrest.' }),
    ).toBeInTheDocument();
    expect(dateTimeValue('Booked at')).toBe('2026-11-20T01:00');
    // The refusal goes when its field is changed.
    setDateTime('Booked at', '2026-11-20T09:00');
    expect(screen.queryByText('Booked at cannot be before the arrest.')).toBeNull();
  });

  it('keeps what was typed when someone else saved first, and starts again from the newest', async () => {
    refusal = new ApiProblem(409, { status: 409, code: 'concurrency' });
    mount();
    await edit();
    await userEvent.type(screen.getByRole('textbox', { name: 'Magistrate' }), ' mine');
    stored = custodyRecord({ version: 'v2', answer: 'Jail', magistrateName: 'Theirs' });
    await save();
    expect(await screen.findByText('This custody record changed since you opened it')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Magistrate' })).toHaveValue('Ortiz mine');
    expect(screen.getByRole('button', { name: 'Save the custody record' })).toBeDisabled();
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest record' }));
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Magistrate' })).toHaveValue('Theirs'));
    await waitFor(() => expect(where()).toHaveFocus());
    refusal = undefined;
    await userEvent.type(screen.getByRole('textbox', { name: 'Magistrate' }), '!');
    await save();
    await waitFor(() => expect(sent.at(-1)).toMatchObject({ expectedVersion: 'v2', magistrateName: 'Theirs!' }));
  });

  it('asks which of two times is meant before sending', async () => {
    mount();
    await edit();
    setDateTime('Booked at', '2026-11-01T01:30');
    await save();
    expect(
      await screen.findByRole('link', { name: 'Booked at, which time: Choose which of the two times you mean.' }),
    ).toBeInTheDocument();
    expect(sent).toHaveLength(0);
  });

  it('asks before what was typed is thrown away', async () => {
    mount();
    await edit();
    await userEvent.type(screen.getByRole('textbox', { name: 'Magistrate' }), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Discard' }));
    expect(await screen.findByRole('button', { name: 'Edit the custody record' })).toBeInTheDocument();
    expect(sent).toHaveLength(0);
  });
});

it('opens with what a new arrest could not save, and why, and saves it from there', async () => {
  mount({
    unsaved: {
      answer: 'Hospital',
      facilityId: '',
      processingOfficeId: '',
      juvenileFacilityId: '',
      placeName: 'Medical City',
      problem: new ApiProblem(500, { status: 500, code: 'server-error', detail: 'Try again.' }),
    },
  });
  expect(await screen.findByRole('textbox', { name: 'Hospital' })).toHaveValue('Medical City');
  expect(screen.getByText('Something went wrong')).toBeInTheDocument();
  await save();
  await waitFor(() =>
    expect(sent[0]).toMatchObject({ expectedVersion: null, answer: 'Hospital', placeName: 'Medical City' }),
  );
});

it('does not offer again an answer that a new arrest could not save because the person is a juvenile', async () => {
  stored = juvenileRecord();
  mount({
    unsaved: {
      answer: 'Jail',
      facilityId: 'jail-1',
      processingOfficeId: '',
      juvenileFacilityId: '',
      placeName: '',
      problem: new ApiProblem(422, { status: 422, code: 'arrest.custody.answer', detail: 'Not for a juvenile.' }),
    },
  });
  expect(await screen.findByText(/Not for a juvenile\./)).toBeInTheDocument();
  expect(where()).toHaveTextContent('Not recorded');
  expect(sent).toHaveLength(0);
});

describe('a juvenile’s custody record', () => {
  const facts = () =>
    Object.fromEntries(
      screen.getAllByRole('term').map((term) => [term.textContent, term.nextElementSibling?.textContent]),
    );

  it('asks a juvenile’s own questions, under their headings, and sends the whole of them', async () => {
    stored = juvenileRecord();
    const { container } = mount();
    await edit();
    await userEvent.click(where());
    expect(screen.queryByRole('option', { name: 'Taken to jail' })).toBeNull();
    await userEvent.click(await screen.findByRole('option', { name: 'Released to a parent or other adult' }));
    for (const heading of ['Processing office', 'Parent or guardian', 'Juvenile court', 'Statement'])
      expect(screen.getByRole('heading', { level: 3, name: heading })).toBeInTheDocument();
    expect(screen.getByText(/to be told promptly, with the reason \(Family Code 52\.02\(b\)\)/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: 'Magistrate' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.type(screen.getByRole('textbox', { name: 'Released to' }), 'Alex Doe');
    await userEvent.click(screen.getByRole('button', { name: /Who that is/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Parent' }));
    await userEvent.click(
      within(screen.getByRole('radiogroup', { name: /Promised to bring the juvenile/ })).getByRole('radio', {
        name: 'Yes',
      }),
    );
    setDateTime('Released at', '2026-11-20T11:00');
    setDateTime('Parent or guardian told', '2026-11-20T08:40');
    await userEvent.type(screen.getByRole('textbox', { name: /How they were told/ }), 'By telephone.');
    await userEvent.click(screen.getByRole('button', { name: /What became of the case/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'First offender program' }));
    await save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({
      answer: 'ReleasedToAdult',
      releasedAt: { at: '2026-11-20T11:00:00', choice: null },
      magistrateAt: null,
      juvenile: {
        releasedToName: 'Alex Doe',
        releasedToRelation: 'Parent',
        returnPromised: true,
        parentToldAt: { at: '2026-11-20T08:40:00', choice: null },
        parentNote: 'By telephone.',
        parentName: null,
        caseHandling: 'FirstOffender',
        facilityId: null,
      },
    });
  });

  it('says who took them and that this told the parent, and leaves out the groups nobody filled in', async () => {
    stored = juvenileRecord(
      { releasedToName: 'Alex Doe', releasedToRelation: 'Guardian', returnPromised: true, caseHandling: 'Informal' },
      { version: 'v1', answer: 'ReleasedToAdult', releasedAt: at('2026-11-20T11:00') },
    );
    const { container } = mount();
    await screen.findByText('Alex Doe');
    expect(facts()).toMatchObject({
      'Released to': 'Alex Doe',
      'Who that is': 'Guardian',
      'Promised to bring the juvenile to court': 'Yes',
      'Parent or guardian told': 'When the juvenile was released to them',
      'Juvenile court’s office told': 'Not recorded',
      'What became of the case': 'Handled by the agency, not referred',
    });
    expect(screen.queryByRole('heading', { name: 'Processing office' })).toBeNull();
    expect(screen.queryByRole('heading', { name: 'Statement' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('shows the juvenile’s clocks, and says from when the office’s is counted', async () => {
    stored = juvenileRecord(
      { clocks: [processingClock({ state: 'past' }), parentClock({ state: 'past' })] },
      { version: 'v1', answer: 'ProcessingOffice' },
    );
    mount();
    const list = await screen.findByRole('list', { name: 'Time limits' });
    expect(within(list).getAllByRole('listitem')).toHaveLength(2);
    expect(list).toHaveTextContent(/When they were brought there is not recorded, so this counts from the arrest\./);
    expect(list).toHaveTextContent(/Not told yet: /);
  });

  it('puts a refusal of a juvenile’s part on its field', async () => {
    stored = juvenileRecord({}, { version: 'v1', answer: 'JuvenileFacility' });
    refusal = new ApiProblem(422, {
      status: 422,
      code: 'arrest.custody.juvenile-facility',
      detail: 'Not on the list.',
    });
    mount();
    await edit();
    await save();
    expect(await screen.findByRole('link', { name: 'Juvenile facility: Not on the list.' })).toBeInTheDocument();
  });

  it('shows a protected victim’s name replaced, does not let it be changed, and sends it back as shown', async () => {
    stored = juvenileRecord(
      {
        parentName: '[A.B.]',
        parentRelation: 'Parent',
        parentNote: 'Left a message.',
        victimWithheldIn: ['parent-name'],
      },
      { version: 'v1', answer: 'School' },
    );
    mount();
    await edit();
    const name = screen.getByRole('textbox', { name: 'Parent or guardian' });
    expect(name).toHaveAttribute('readonly');
    expect(name).toHaveAccessibleDescription(/names a victim who has a pseudonym/);
    expect(screen.getByRole('textbox', { name: /How they were told/ })).not.toHaveAttribute('readonly');
    await save();
    await waitFor(() => expect(sent[0]?.juvenile?.parentName).toBe('[A.B.]'));
  });

  it('keeps what an adult was asked under the answer that stands, and shows it', async () => {
    const record = juvenileRecord();
    stored = {
      ...record,
      version: 'v1',
      answer: 'Hospital',
      magistrateAt: at('2026-11-20T12:00'),
      answers: record.answers.map((a) =>
        a.code === 'Hospital' ? { ...a, fields: [...a.fields, 'magistrate-at'] } : a,
      ),
    };
    mount();
    await edit();
    expect(screen.queryByRole('textbox', { name: 'Magistrate' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Probable cause was found then too/ })).toBeNull();
    await save();
    await waitFor(() => expect(sent[0]?.magistrateAt).toEqual({ at: '2026-11-20T12:00:00', choice: null }));
  });
});

describe('what stands from when the arrest was a juvenile’s', () => {
  const stands = () =>
    juvenileRecord(
      { applies: false, parentRelation: 'Parent', caseHandling: 'Referred', namesWithheld: true },
      { version: 'v1', answer: 'CitedAndReleased' },
    );

  it('is shown apart, says whose names are withheld, and is left as it is by a save', async () => {
    stored = stands();
    const { container } = mount();
    expect(await screen.findByRole('heading', { name: 'Recorded as a juvenile’s' })).toBeInTheDocument();
    expect(screen.getByText(/relatives are recorded and withheld from you/)).toBeInTheDocument();
    expect(screen.getByText('Referred to juvenile court')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await edit();
    expect(screen.queryByRole('heading', { name: 'Processing office' })).toBeNull();
    await userEvent.click(where());
    expect(await screen.findByRole('option', { name: 'Taken to jail' })).toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    await save();
    await waitFor(() => expect(sent[0]?.juvenile).toBeNull());
  });

  it('is cleared when that is asked for, and says what goes', async () => {
    stored = stands();
    mount();
    await edit();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Clear what is recorded as a juvenile’s' }));
    expect(screen.getByText('Saving clears: Relation to the juvenile, What became of the case.')).toBeInTheDocument();
    await save();
    await waitFor(() => expect(sent[0]?.juvenile).toEqual({}));
  });

  it('is not offered to be cleared where it names a victim whose name is replaced', async () => {
    stored = juvenileRecord(
      { applies: false, parentName: '[A.B.]', victimWithheldIn: ['parent-name'] },
      { version: 'v1', answer: 'CitedAndReleased' },
    );
    mount();
    await edit();
    expect(screen.queryByRole('checkbox', { name: /Clear what is recorded/ })).toBeNull();
    expect(screen.getByText(/only a user who may see the victim’s name can clear it/)).toBeInTheDocument();
  });
});

it('keeps the page’s Save hotkey to the custody form', async () => {
  const page = vi.fn();
  document.addEventListener('keydown', page);
  try {
    stored = custodyRecord({ version: 'v1', answer: 'Jail' });
    mount();
    await edit();
    fireEvent.keyDown(screen.getByRole('textbox', { name: 'Magistrate' }), { key: 's', code: 'KeyS', altKey: true });
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(page).not.toHaveBeenCalled();
  } finally {
    document.removeEventListener('keydown', page);
  }
});
