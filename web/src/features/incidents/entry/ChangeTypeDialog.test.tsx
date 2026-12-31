// "Change type" on a draft (roadmap 4.13, entry by type, E10): who is offered it, what it says before it is sent, what is
// sent, the version it hands on, and what it says afterwards. Which offenses go and come is typeChange.test.ts.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import type { CurrentUser } from '../../../auth/session';
import type { Incident } from '../api';

vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  hasPermission: () => mayWrite,
}));
let mayWrite = true;
const type = (id: string, name: string, pattern: string, over: object = {}) => ({
  id,
  name,
  pattern,
  hint: '',
  group: 'Crime',
  kind: null,
  openParts: [],
  charges: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  ...over,
});
const types = [
  type('t1', 'Theft', 'Theft'),
  type('t2', 'Shoplifting', 'Theft', { kind: 'Shoplifting' }),
  type('t3', 'Vehicle burglary', 'VehicleBurglary'),
  type('t5', 'Something new', 'SomethingNew'),
  type('t6', 'Parts taken', 'VehicleBurglary'),
  type('t7', 'Theft with a charge', 'Theft', {
    putsChargeOn: true,
    charges: [{ id: 'c1', name: 'Theft under $750', outsidePattern: false, nibrsCodes: ['23H'] }],
  }),
  type('t8', 'Assault', 'Assault'),
  type('t9', 'Burglary', 'Burglary'),
  type('t10', 'Fraud or identity theft', 'Fraud'),
  type('t11', 'Stolen vehicle', 'StolenVehicle'),
];
let nibrs: object;
let version = 'v1';
let typeNow: Incident['entryType'];
const put = vi.fn<(path: string, init: { body: Record<string, unknown> }) => Promise<unknown>>();
const draft = {
  id: 'i1',
  status: 'Draft',
  isDeleted: false,
  version: 'v0',
  entryType: { id: 't3', name: 'Vehicle burglary', pattern: 'VehicleBurglary' },
} as Incident;
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string) => {
      if (path === '/api/v1/entry-types/for-entry') return Promise.resolve({ data: { types } });
      if (path === '/api/v1/incidents/{id}/nibrs') return Promise.resolve({ data: nibrs });
      if (path === '/api/v1/nibrs/code-lists')
        return Promise.resolve({ data: { offenses: [{ code: '23C', name: 'Shoplifting' }] } });
      return Promise.resolve({ data: { ...draft, version, entryType: typeNow } });
    },
    PUT: (path: string, init: { body: Record<string, unknown> }) => put(path, init),
  },
}));
const { useChangeType } = await import('./ChangeTypeDialog');

const settled = vi.fn(async () => undefined);
const onMoved = vi.fn();
const follow = vi.fn<(read: Promise<unknown>) => void>();
function Host({
  incident = draft,
  canChange = true,
  held,
}: {
  incident?: Incident;
  canChange?: boolean;
  held?: string;
}) {
  const change = useChangeType(incident, {} as CurrentUser, { canChange, held, settled, onMoved, follow });
  return (
    <main>
      {change.notice}
      {change.button}
    </main>
  );
}
const mount = (props: Parameters<typeof Host>[0] = {}) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <Host {...props} />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const dialog = () => within(screen.getByRole('dialog', { name: 'Change type' }));
const openTypes = async () => {
  await user.click(screen.getByRole('button', { name: 'Change type' }));
  const list = await screen.findByRole('button', { name: /Type of report/ });
  // The dialog moves the focus to the list a frame after it shows it, and that move closes a list already open.
  await waitFor(() => expect(list).toHaveFocus());
  await user.click(list);
};
const chooseType = async (name: string) => {
  await openTypes();
  await user.click(await screen.findByRole('option', { name }));
};
const send = () => user.click(dialog().getByRole('button', { name: 'Change type' }));
const says = (term: string) => dialog().getByText(term).nextElementSibling;

beforeEach(() => {
  mayWrite = true;
  version = 'v1';
  nibrs = {
    offenses: [
      { id: 'o1', offenseCode: '23F', offenseName: 'Theft From Motor Vehicle' },
      { id: 'o2', offenseCode: '290', offenseName: 'Destruction of Property' },
    ],
    offenders: [],
    charges: [],
    filledChargeIds: [],
    property: { segments: [] },
    filledAnswers: { answers: [{ answer: 'offense', entryId: 'o1' }] },
  };
  typeNow = draft.entryType;
  for (const fn of [put, settled, onMoved, follow]) fn.mockClear();
  put.mockImplementation(async () => ({
    data: {
      incidentId: 'i1',
      version: 'v2',
      entryType: { id: 't2', name: 'Shoplifting', pattern: 'Theft' },
      removedOffenseIds: ['o1'],
      keptOffenseIds: [],
      addedOffenses: [{ id: 'o9', offenseCode: '23C' }],
      alreadyReportedOffenseCodes: [],
      removedChargeIds: [],
      keptChargeIds: [],
      addedChargeIds: [],
      alreadyLinkedChargeIds: [],
      answersLeftBehind: [{ offenseId: 'o1', offenseCode: '23F', elements: ['10'] }],
    },
  }));
});

it('says what comes off, goes on and stays before it is sent, then what the server left behind', async () => {
  const { container } = mount();
  await chooseType('Shoplifting');
  expect(dialog().getByRole('radiogroup', { name: /Was any force or threat used/ })).toBeInTheDocument();
  await user.click(dialog().getByRole('radio', { name: 'No' }));
  expect(says('Comes off')).toHaveTextContent('23F Theft From Motor Vehicle');
  expect(says('Goes on')).toHaveTextContent('23C Shoplifting');
  expect(says('Stays')).toHaveTextContent('290 Destruction of Property');
  expect(says('Your answers')).toHaveTextContent(/left behind, and the report names it afterwards/);
  expect((await axe(container.ownerDocument.body)).violations).toEqual([]);

  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toEqual({
    entryTypeId: 't2',
    expectedVersion: 'v1',
    removeOffenseIds: ['o1'],
    removeChargeIds: [],
    addOffenseCodes: ['23C'],
    addChargeIds: [],
  });
  expect(onMoved).toHaveBeenCalledWith('v1', 'v2');
  expect(settled).toHaveBeenCalled();
  expect(await screen.findByText('This report is now: Shoplifting')).toBeInTheDocument();
  expect(screen.getByText(/went with 23F, and are on no other offense: premises entered/)).toBeInTheDocument();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

it('asks the kind of theft and about force before it is sent, and puts no offense on with force', async () => {
  mount();
  await chooseType('Theft');
  await send();
  await waitFor(() =>
    expect(dialog().getByRole('radiogroup', { name: 'What kind of theft?' })).toHaveAccessibleDescription(
      /Answer this before the type is changed/,
    ),
  );
  await user.click(dialog().getByRole('radio', { name: /purse/i }));
  await send();
  expect(put).not.toHaveBeenCalled();
  await user.click(dialog().getByRole('radio', { name: 'Yes' }));
  expect(says('Goes on')).toHaveTextContent(/Nothing.*this is a robbery for the state report/);
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ removeOffenseIds: ['o1'], addOffenseCodes: [] });
});

it('lists the types that have a page, without the one the report has', async () => {
  mount();
  await openTypes();
  expect((await screen.findAllByRole('option')).map((o) => o.textContent)).toEqual([
    'Theft',
    'Shoplifting',
    'Parts taken',
    'Theft with a charge',
    'Assault',
    'Burglary',
    'Fraud or identity theft',
    'Stolen vehicle',
  ]);
});

it('asks what they did for an assault, and says that the items taken are left with no offense', async () => {
  nibrs = {
    ...nibrs,
    offenses: [{ id: 'o1', offenseCode: '23F', offenseName: 'Theft From Motor Vehicle' }],
    property: { segments: [{ lossType: '7', descriptions: [{ code: '07' }] }] },
  };
  mount();
  await chooseType('Assault');
  await send();
  await waitFor(() =>
    expect(dialog().getByRole('radiogroup', { name: 'What did they do?' })).toHaveAccessibleDescription(
      /Answer this before the type is changed/,
    ),
  );
  expect(put).not.toHaveBeenCalled();
  // Chosen before what they did is known, nothing is said of what changes.
  expect(dialog().queryByText('Goes on')).not.toBeInTheDocument();
  await user.click(dialog().getByRole('radio', { name: /^Hit, pushed or grabbed/ }));
  expect(says('Goes on')).toHaveTextContent('13B');
  expect(says('Stays')).toHaveTextContent(/The items taken stay too, with no offense that takes them/);
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ removeOffenseIds: ['o1'], addOffenseCodes: ['13B'] });
});

it('asks about permission and force of a stolen vehicle whose offender the report has, and nothing where it has none', async () => {
  const car = { segments: [{ lossType: '7', descriptions: [{ code: '03' }] }] };
  nibrs = { ...nibrs, property: car, offenders: [{ isUnknown: false }] };
  mount();
  await chooseType('Stolen vehicle');
  await send();
  const permission = dialog().getByRole('radiogroup', { name: /ever have permission to use it/ });
  await waitFor(() => expect(permission).toHaveAccessibleDescription(/Answer this before the type is changed/));
  const force = dialog().getByRole('radiogroup', { name: /Was any force or threat used/ });
  expect(force).toHaveAccessibleDescription(/Answer this before the type is changed/);
  expect(put).not.toHaveBeenCalled();
  await user.click(within(permission).getByRole('radio', { name: 'Yes' }));
  expect(says('Goes on')).toHaveTextContent(/Nothing.*may not count this as a stolen vehicle/);
  await user.click(within(permission).getByRole('radio', { name: 'No' }));
  await user.click(within(force).getByRole('radio', { name: 'No' }));
  expect(says('Goes on')).toHaveTextContent('240');
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ removeOffenseIds: ['o1'], addOffenseCodes: ['240'] });
});

it('corrects what they did on a draft that is an assault already, by its own type', async () => {
  const own = { id: 't8', name: 'Assault', pattern: 'Assault' };
  typeNow = own;
  nibrs = {
    ...nibrs,
    offenses: [{ id: 'o1', offenseCode: '13B', offenseName: 'Simple Assault' }],
  };
  mount({ incident: { ...draft, entryType: own } as Incident });
  await chooseType('Assault');
  await user.click(dialog().getByRole('radio', { name: /^Choked/ }));
  expect(says('Comes off')).toHaveTextContent('13B Simple Assault');
  expect(says('Goes on')).toHaveTextContent('13A');
});

it('does not put back a charge the officer took off, where the report’s own type is chosen to correct the kind', async () => {
  const own = { id: 't7', name: 'Theft with a charge', pattern: 'Theft' };
  typeNow = own;
  mount({ incident: { ...draft, entryType: own } as Incident });
  await chooseType('Theft with a charge');
  await user.click(dialog().getByRole('radio', { name: /yard or a porch/ }));
  expect(says('Goes on')).toHaveTextContent('23H');
  expect(says('Goes on')).not.toHaveTextContent('Theft under $750');
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ entryTypeId: 't7', addOffenseCodes: ['23H'], addChargeIds: [] });
});

it('reads the report again after a refusal, and says why with the dialog open', async () => {
  put.mockImplementationOnce(async () => {
    version = 'v7';
    nibrs = { ...nibrs, filledAnswers: { answers: [] } };
    throw new ApiProblem(409, { status: 409, code: 'concurrency', detail: 'Somebody saved the report.' });
  });
  mount();
  await chooseType('Shoplifting');
  await user.click(dialog().getByRole('radio', { name: 'No' }));
  await send();
  expect(await dialog().findByRole('alert')).toBeInTheDocument();
  await waitFor(() => expect(says('Comes off')).toHaveTextContent('Nothing'));
  expect(onMoved).not.toHaveBeenCalled();
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(2));
  // What somebody changed meanwhile is not asked to go.
  expect(put.mock.calls[1]?.[1].body).toMatchObject({ expectedVersion: 'v7', removeOffenseIds: [] });
});

it('brings the filled-in answers in step after the change, once what it read again is under way', async () => {
  mount();
  await chooseType('Shoplifting');
  await user.click(dialog().getByRole('radio', { name: 'No' }));
  expect(follow).not.toHaveBeenCalled();
  await send();
  expect(await screen.findByText('This report is now: Shoplifting')).toBeInTheDocument();
  expect(follow).toHaveBeenCalledTimes(1);
  expect(follow.mock.calls[0]?.[0]).toBeInstanceOf(Promise);
});

it('stays open while the change is being sent, and says there what came of it', async () => {
  let fail: (error: unknown) => void = () => undefined;
  put.mockImplementationOnce(() => new Promise((_, reject) => (fail = reject)));
  mount();
  await chooseType('Shoplifting');
  await user.click(dialog().getByRole('radio', { name: 'No' }));
  await send();
  expect(await dialog().findByRole('button', { name: 'Changing…' })).toBeDisabled();
  // A press outside it, and Escape, close a dialog that has nothing on its way.
  await user.click(document.body);
  await user.keyboard('{Escape}');
  expect(screen.getByRole('dialog', { name: 'Change type' })).toBeInTheDocument();
  fail(new TypeError('Failed to fetch'));
  expect(await dialog().findByRole('alert')).toHaveTextContent('It is not known whether the type was changed');
  await user.click(document.body);
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
});

it('keeps a Yes to force, and its question, where another type is chosen in the dialog', async () => {
  mount();
  await chooseType('Shoplifting');
  await user.click(dialog().getByRole('radio', { name: 'Yes' }));
  await user.click(dialog().getByRole('button', { name: /Type of report/ }));
  await user.click(await screen.findByRole('option', { name: 'Parts taken' }));
  expect(says('Goes on')).toHaveTextContent(/Nothing.*this is a robbery for the state report/);
  await user.click(dialog().getByRole('radio', { name: 'No' }));
  // Between two types of a theft from a car the offense stays.
  expect(says('Goes on')).toHaveTextContent('Nothing');
  expect(says('Stays')).toHaveTextContent('23F Theft From Motor Vehicle');
  expect(dialog().getByRole('radio', { name: 'No' })).toHaveFocus();
});

it('puts a burglary on where force was answered Yes, and asks for the robbery beside it', async () => {
  mount();
  await chooseType('Shoplifting');
  await user.click(dialog().getByRole('radio', { name: 'Yes' }));
  await user.click(dialog().getByRole('button', { name: /Type of report/ }));
  await user.click(await screen.findByRole('option', { name: 'Burglary' }));
  expect(says('Goes on')).toHaveTextContent(/220.*Add the robbery \(120\) in the NIBRS part/);
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ addOffenseCodes: ['220'] });
});

it('asks the kind of fraud before it is sent', async () => {
  mount();
  await chooseType('Fraud or identity theft');
  await send();
  const kind = dialog().getByRole('radiogroup', { name: 'What kind of fraud?' });
  await waitFor(() => expect(kind).toHaveAccessibleDescription(/Answer this before the type is changed/));
  expect(put).not.toHaveBeenCalled();
  await user.click(within(kind).getByRole('radio', { name: /identity/ }));
  await send();
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1));
  expect(put.mock.calls[0]?.[1].body).toMatchObject({ addOffenseCodes: ['26F'] });
});

describe('with no answer to the request', () => {
  const lose = (then: () => void) =>
    put.mockImplementationOnce(async () => {
      then();
      throw new TypeError('Failed to fetch');
    });

  it('says that the type is changed where the report has it, and claims nothing of what came off', async () => {
    lose(() => {
      version = 'v2';
      typeNow = { id: 't2', name: 'Shoplifting', pattern: 'Theft' };
    });
    mount();
    await chooseType('Shoplifting');
    await user.click(dialog().getByRole('radio', { name: 'No' }));
    await send();
    const said = (await screen.findByText('This report is now: Shoplifting')).closest('[tabindex="-1"]');
    expect(said).toHaveTextContent('No answer came back');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    // Somebody else may have saved between the two versions, so edits on screen do not go on from the new one.
    expect(onMoved).not.toHaveBeenCalled();
    expect(follow).toHaveBeenCalledTimes(1);
  });

  it('never says that the type was not changed where nobody knows', async () => {
    lose(() => undefined);
    mount();
    await chooseType('Shoplifting');
    await user.click(dialog().getByRole('radio', { name: 'No' }));
    await send();
    const alert = await dialog().findByRole('alert');
    expect(alert).toHaveTextContent('It is not known whether the type was changed');
    expect(alert).not.toHaveTextContent('was not changed');
  });
});

it('sends nothing while an entry of the NIBRS part is being written', async () => {
  mount({ held: 'Save or cancel the NIBRS entry first.' });
  await user.click(screen.getByRole('button', { name: 'Change type' }));
  expect(dialog().getByText('Save or cancel the NIBRS entry first.')).toBeInTheDocument();
  expect(dialog().queryByRole('button', { name: 'Change type' })).not.toBeInTheDocument();
});

it.each([
  ['a report past Draft', { incident: { ...draft, status: 'Open' } as Incident }],
  ['a deleted one', { incident: { ...draft, isDeleted: true } as Incident }],
  ['one begun from no type', { incident: { ...draft, entryType: null } as Incident }],
  ['one somebody else holds', { canChange: false }],
])('is not offered on %s', (_, props) => {
  mount(props);
  expect(screen.queryByRole('button', { name: 'Change type' })).not.toBeInTheDocument();
});
it('is not offered without incident.write', () => {
  mayWrite = false;
  mount();
  expect(screen.queryByRole('button', { name: 'Change type' })).not.toBeInTheDocument();
});
