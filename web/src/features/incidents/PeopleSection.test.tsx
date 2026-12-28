// The People section: the people the server lists, with the report's copy of each and the linked arrests' and
// citations' people; Add, Edit, Refresh and Remove offered only where the rules (people.ts, tested there) allow, each
// sent as the API takes it. The API calls, the name search and the router link are replaced.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import type { CurrentUser } from '../../auth/session';
import { recentForm, recentRecord } from '../../test/recentFields';
import type { Incident } from './api';
import type { PeopleRules, ReportPerson, ReportPersonSnapshot, ReportPersons } from './people';
import { PeopleSection } from './PeopleSection';

let persons: ReportPersons = { people: [], arrestees: [] };
const linkPerson = vi.fn();
const updatePerson = vi.fn();
const refreshPerson = vi.fn();
const removePerson = vi.fn();
const createName = vi.fn();

// The tests of what a row holds start with every row open; those of the rows themselves start with them closed.
const rowsStart = vi.hoisted(() => ({ open: true }));
vi.mock('../../components/OpeningRow', async (original) => {
  const { useState } = await import('react');
  const row = await original<typeof import('../../components/OpeningRow')>();
  return {
    ...row,
    useOpenedRow: (headingId: string, held: boolean) => {
      const [opened, setOpened] = row.useOpenedRow(headingId, held);
      const [first, setFirst] = useState(rowsStart.open);
      const change = (open: boolean) => {
        setFirst(false);
        setOpened(open);
      };
      return [first || opened, change] as const;
    },
  };
});

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params ?? {}).reduce((p, [k, v]) => p.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
}));
vi.mock('./people', async (original) => ({
  ...(await original<typeof import('./people')>()),
  incidentPersonsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'persons'],
    queryFn: () => Promise.resolve(persons),
  }),
  linkPerson: (...args: unknown[]) => linkPerson(...args),
  updatePerson: (...args: unknown[]) => updatePerson(...args),
  refreshPerson: (...args: unknown[]) => refreshPerson(...args),
  removePerson: (...args: unknown[]) => removePerson(...args),
}));
let loadRoles: () => Promise<{ id: string; label: string; value: string }[]> = () =>
  Promise.resolve([
    { id: 'role-victim', label: 'Victim', value: 'V' },
    { id: 'role-witness', label: 'Witness', value: 'W' },
  ]);

// The name's own picklists, for someone not identified; every other list is the roles.
const namePicklists: Record<string, { id: string; label: string; value: string }[]> = {
  Sex: [
    { id: 'sex-m', label: 'Male', value: 'M' },
    { id: 'sex-f', label: 'Female', value: 'F' },
  ],
  Race: [{ id: 'race-w', label: 'White', value: 'W' }],
  Ethnicity: [],
  HairColor: [{ id: 'hair-brn', label: 'Brown', value: 'BRO' }],
  EyeColor: [],
};
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => namePicklists[type] ?? loadRoles(),
  }),
}));
vi.mock('../../api/names', async (original) => ({
  ...(await original<typeof import('../../api/names')>()),
  createName: (...args: unknown[]) => createName(...args),
}));
const noted = vi.fn();
vi.mock('../recent/api', async (original) => ({
  ...(await original<typeof import('../recent/api')>()),
  noteRecent: (_: unknown, ...what: unknown[]) => Promise.resolve(noted(...what)),
}));
// The name index search is the Arrests track's (tested there): here a choice is one button.
vi.mock('../arrests/ArresteePicker', () => ({
  NameSearch: ({
    id,
    label,
    onChoose,
    onTyped,
    fieldError,
  }: {
    id: string;
    label: string;
    onChoose: (n: unknown) => void;
    onTyped?: (term: string) => void;
    fieldError?: string;
  }) => (
    <div>
      <button id={id} type="button" onClick={() => onChoose({ id: 'name-9', label: 'Doe, John' })}>
        {label}
      </button>
      <button type="button" onClick={() => onTyped?.('Do')}>
        Type the start of a name
      </button>
      {fieldError && <p>{fieldError}</p>}
    </div>
  ),
}));

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const incident = { id: 'inc-1', status: 'Open', reviewStatus: 'NotSubmitted', isDeleted: false } as Incident;
const all: PeopleRules = {
  canAdd: true,
  canEdit: true,
  canChooseRole: true,
  canRefresh: true,
  canRemove: true,
  reason: undefined,
};
const none: PeopleRules = {
  canAdd: false,
  canEdit: false,
  canChooseRole: false,
  canRefresh: false,
  canRemove: false,
  reason: undefined,
};
const person = (over: Partial<ReportPerson> = {}) =>
  ({
    involvementId: 'inv-1',
    nameId: 'name-1',
    nameRecordNumber: 1042,
    nameRecordDeleted: false,
    nameRecordDiffers: false,
    roleId: 'role-victim',
    roleLabel: 'Victim',
    roleValue: 'V',
    sequenceNumber: 1,
    statementTaken: true,
    estimatedAgeLow: null,
    estimatedAgeHigh: null,
    descriptionAtTime: 'Red hooded sweatshirt',
    ageAtTime: 36,
    involvedOn: null,
    linkedAtUtc: '2026-11-26T18:00:00Z',
    incidentVersion: 'ver-1',
    snapshot: {
      displayName: 'Lee, Ann',
      nameType: 'Person',
      lastOrBusinessName: 'Lee',
      firstName: 'Ann',
      dateOfBirth: '1990-11-20T00:00:00',
      sex: 'Female',
      race: 'Asian',
      isUnidentified: false,
      address: '100 Main St',
      phone: '555-0100',
      phoneExtension: null,
      capturedAtUtc: '2026-11-26T18:00:00Z',
      sourceNameRecordNumber: 1042,
      heightInches: 64,
      weightLbs: null,
      hairColor: 'Black',
      eyeColor: null,
      skinTone: null,
      ethnicity: null,
      middleName: null,
      suffix: null,
    },
    ...over,
  }) as ReportPerson;

function show(
  rules: PeopleRules,
  permissions = ['records.read', 'records.write', 'name.read', 'picklist.read'],
  onDraft?: (hasInput: boolean) => void,
  rows = false,
  { startWith }: { startWith?: ReturnType<typeof recentRecord> } = {},
) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onActivity = vi.fn();
  const recent = recentForm();
  rowsStart.open = !rows;
  const ui = (r: PeopleRules, takesRecent = !rows) => (
    <QueryClientProvider client={client}>
      <h2 id="sec-people" tabIndex={-1}>
        People
      </h2>
      <PeopleSection
        incident={incident}
        user={user(...permissions)}
        settings={settings}
        headingId="sec-people"
        rules={r}
        onActivity={onActivity}
        onDraft={onDraft}
        takesRecent={takesRecent}
        startAdding={startWith !== undefined}
        startWith={startWith}
      />
    </QueryClientProvider>
  );
  const { rerender, unmount } = render(ui(rules), { wrapper: ({ children }) => recent.around(children) });
  return {
    client,
    onActivity,
    recent,
    unmount,
    withRules: (r: PeopleRules) => rerender(ui(r)),
    /** Modify, Save and Release under the same people. */
    withEditing: (editing: boolean, r = rules) => rerender(ui(r, editing)),
  };
}

beforeEach(() => {
  persons = { people: [], arrestees: [] };
  loadRoles = () =>
    Promise.resolve([
      { id: 'role-victim', label: 'Victim', value: 'V' },
      { id: 'role-witness', label: 'Witness', value: 'W' },
    ]);
  for (const f of [linkPerson, updatePerson, refreshPerson, removePerson, createName, noted]) f.mockReset();
});

describe('a half-filled Add form when the rules stop offering Add (Save released the lock)', () => {
  it('keeps what was entered, says why, and offers no Add until the rules allow it again', async () => {
    const { withRules } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    withRules(none);
    expect(screen.getByText(/People cannot be added from here now/)).toBeInTheDocument();
    expect(screen.getByText('Doe, John')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add to the report' })).toBeDisabled();
    withRules(all);
    expect(screen.queryByText(/People cannot be added from here now/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add to the report' })).toBeEnabled();
  });

  it('sends nothing from the Save hotkey while Add is not offered, and reports whether the form holds input', async () => {
    const onDraft = vi.fn();
    const { withRules } = show(all, undefined, onDraft);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    expect(onDraft).toHaveBeenLastCalledWith(false);
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    expect(onDraft).toHaveBeenLastCalledWith(true);
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    withRules(none);
    await userEvent.keyboard('{Control>}s{/Control}');
    expect(linkPerson).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onDraft).toHaveBeenLastCalledWith(false);
  });

  it('closes an empty form when Add is no longer offered, and Cancel discards a kept one', async () => {
    const { withRules } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    withRules(none);
    expect(screen.queryByRole('form', { name: 'Add a person' })).not.toBeInTheDocument();

    withRules(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    withRules(none);
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('form', { name: 'Add a person' })).not.toBeInTheDocument();
  });
});

describe('the people on the report', () => {
  it('lists each person by role and number, as the report copied them, opening their name record', async () => {
    persons = { people: [person()], arrestees: [] };
    show(none);
    const card = (await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' })).closest('li') as HTMLElement;
    expect(card).toHaveTextContent('Nov 20, 1990 (36)');
    expect(card).toHaveTextContent('Female / Asian');
    expect(card).toHaveTextContent('Statement takenYes');
    expect(card).toHaveTextContent('Red hooded sweatshirt');
    expect(within(card).getByRole('link', { name: 'Open name No. 1042' })).toHaveAttribute('href', '/app/names/name-1');
    // The rest of the copy behind More details.
    expect(card).not.toHaveTextContent('100 Main St');
    await userEvent.click(within(card).getByRole('button', { name: /More details/ }));
    expect(card).toHaveTextContent('100 Main St');
    expect(card).toHaveTextContent('5′4″, Black hair');
    expect(card).toHaveTextContent('From name No. 1042 on');
    expect(within(card).getByRole('button', { name: /Fewer details/ })).toHaveAttribute('aria-expanded', 'true');
  });

  it('shows a victim with a pseudonym by it, without a name record, and says what is withheld (roadmap 1.27)', async () => {
    persons = {
      people: [
        person({
          nameId: '00000000-0000-0000-0000-000000000000',
          nameRecordNumber: null,
          pseudonym: 'A.B.',
          nameWithheld: true,
          snapshot: {
            ...(person().snapshot as ReportPersonSnapshot),
            displayName: 'A.B. (pseudonym)',
            dateOfBirth: null,
            address: null,
          },
        }),
      ],
      arrestees: [],
    };
    show(none);
    const card = (await screen.findByRole('heading', { name: 'Victim 1: A.B. (pseudonym)' })).closest(
      'li',
    ) as HTMLElement;
    expect(card).toHaveTextContent('Pseudonym on file: the victim is shown as A.B.');
    expect(within(card).queryByRole('link', { name: /Open name/ })).not.toBeInTheDocument();
  });

  it('shows a user who may see the true name the pseudonym beside it, and that the view is recorded', async () => {
    persons = { people: [person({ pseudonym: 'A.B.', nameWithheld: false })], arrestees: [] };
    show(none);
    const card = (await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' })).closest('li') as HTMLElement;
    expect(card).toHaveTextContent('use A.B. on anything that leaves');
    expect(card).toHaveTextContent('recorded in the audit log');
  });

  it('says when no one is on the report', async () => {
    show(all);
    expect(await screen.findByText('No people are recorded on this report.')).toBeInTheDocument();
  });

  it('links no name record the API gives no number for (a user without name.read)', async () => {
    persons = { people: [person({ nameRecordNumber: null })], arrestees: [] };
    show(none);
    await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' });
    expect(screen.queryByRole('link', { name: /Open name/ })).not.toBeInTheDocument();
  });

  it('says when the name record changed or was deleted since the report copied it', async () => {
    persons = {
      people: [
        person({ nameRecordDiffers: true }),
        person({ involvementId: 'inv-2', sequenceNumber: 2, nameRecordDeleted: true }),
      ],
      arrestees: [],
    };
    show(none);
    expect(await screen.findByText('Name record changed')).toBeInTheDocument();
    expect(screen.getByText('The name record has changed since this report copied it.')).toBeInTheDocument();
    expect(screen.getByText('Name record deleted')).toBeInTheDocument();
    // A deleted record is not linked.
    expect(screen.getAllByRole('link', { name: /Open name/ })).toHaveLength(1);
  });

  it('lists the linked arrests’ and citations’ people, opening those records', async () => {
    persons = {
      people: [],
      arrestees: [
        {
          recordType: 'Arrest',
          recordId: 'arr-1',
          recordNumber: 7,
          recordNum: 'A-26-0001',
          date: '2026-11-26T19:40:00',
          nameId: 'name-2',
          nameRecordNumber: 2000,
          displayName: 'Kim, Jason',
          dateOfBirth: null,
          ageAtTime: null,
          sex: 'Male',
          race: null,
        },
        {
          recordType: 'Citation',
          recordId: 'cit-1',
          recordNumber: 9,
          recordNum: null,
          date: '2026-11-26T20:10:00',
          nameId: null,
          nameRecordNumber: null,
          displayName: 'Ray, Sam',
          dateOfBirth: null,
          ageAtTime: null,
          sex: null,
          race: null,
        },
      ],
    };
    show(none);
    expect(await screen.findByRole('heading', { name: 'From the linked arrests and citations' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Arrest A-26-0001' })).toHaveAttribute('href', '/app/arrests/arr-1');
    expect(screen.getByRole('link', { name: 'Kim, Jason' })).toHaveAttribute('href', '/app/names/name-2');
    expect(screen.getByRole('link', { name: 'Citation No. 9' })).toHaveAttribute('href', '/app/citations/cit-1');
    expect(screen.queryByRole('link', { name: 'Ray, Sam' })).not.toBeInTheDocument();
    expect(screen.queryByText('No people are recorded on this report.')).not.toBeInTheDocument();
  });

  it('offers nothing the rules withhold, and says why', async () => {
    persons = { people: [person({ nameRecordDiffers: true })], arrestees: [] };
    show({ ...none, reason: 'This report is archived, so its people cannot change.' });
    await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' });
    expect(screen.getByText('This report is archived, so its people cannot change.')).toBeInTheDocument();
    for (const name of [/Add person/, /^Edit/, /Refresh/, /^Remove/])
      expect(screen.queryByRole('button', { name })).not.toBeInTheDocument();
  });
});

describe('changing the people', () => {
  it('adds a person from the name index in a role, and says what number they got', async () => {
    linkPerson.mockImplementation(async () => {
      persons = {
        people: [
          person({
            involvementId: 'inv-9',
            roleId: 'role-witness',
            roleLabel: 'Witness',
            sequenceNumber: 2,
            snapshot: { ...(person().snapshot as ReportPersonSnapshot), displayName: 'Doe, John' },
          }),
        ],
        arrestees: [],
      };
      return { involvementId: 'inv-9', linkedToExisting: false };
    });
    const { onActivity } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    // Nothing chosen yet: said on the fields, nothing sent.
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(screen.getByText('Choose the person from the name index.')).toBeInTheDocument();
    expect(linkPerson).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    expect(screen.getByText('Doe, John')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    expect(onActivity).toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));

    expect(linkPerson).toHaveBeenCalledWith('inc-1', 'name-9', 'role-witness');
    expect(await screen.findByText('Doe, John added to the report as Witness 2.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Witness 2: Doe, John' })).toHaveFocus());
  });

  it('says a person already on the report in that role is left as they were', async () => {
    persons = { people: [person()], arrestees: [] };
    linkPerson.mockResolvedValue({ involvementId: 'inv-1', linkedToExisting: true });
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Victim' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(
      await screen.findByText('Doe, John is already on this report as Victim 1. Nothing was changed.'),
    ).toBeInTheDocument();
  });

  it('shows the server’s refusal of an add as it comes', async () => {
    linkPerson.mockRejectedValue(
      new ApiProblem(422, { code: 'incident.amendment.required', status: 422, detail: 'This report is approved.' }),
    );
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Victim' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(await screen.findByText('Could not add the person')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add to the report' })).toBeInTheDocument();
  });

  it('saves the whole row, the server’s field errors on their fields', async () => {
    persons = {
      people: [
        person({ snapshot: { ...(person().snapshot as ReportPersonSnapshot), dateOfBirth: null }, ageAtTime: null }),
      ],
      arrestees: [],
    };
    updatePerson
      .mockRejectedValueOnce(
        new ApiProblem(400, {
          code: 'validation',
          status: 400,
          errors: { EstimatedAgeLow: ['The lower estimated age cannot be above the higher one.'] },
        }),
      )
      .mockResolvedValueOnce({ involvementId: 'inv-1' });
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    expect(screen.getByRole('heading', { name: 'Edit Victim 1: Lee, Ann' })).toHaveFocus();
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '30');
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, to/ }), '35');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenLastCalledWith('inc-1', 'inv-1', {
      roleId: 'role-victim',
      statementTaken: true,
      estimatedAgeLow: 30,
      estimatedAgeHigh: 35,
      descriptionAtTime: 'Red hooded sweatshirt',
      expectedVersion: 'ver-1',
    });
    // On the field, and in the summary, which takes focus.
    const summary = await screen.findByRole('alert', { name: '1 field needs attention' });
    await waitFor(() => expect(summary).toHaveFocus());
    expect(
      within(summary).getByRole('link', {
        name: 'Estimated age, from: The lower estimated age cannot be above the higher one.',
      }),
    ).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Estimated age, from/ })).toHaveAccessibleDescription(
      /cannot be above the higher one/,
    );
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByText('Lee, Ann saved.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
  });

  it('sends the version its editor opened with once a newer read shows the row changed, as a withdrawal does', async () => {
    // Roadmap 1.27 follow-up: a row opened while a victim's pseudonym was in force shows the screened description; once
    // the pseudonym is withdrawn the incident's version moves, and the save must be refused, not saved with the newer one.
    persons = { people: [person()], arrestees: [] };
    updatePerson.mockRejectedValueOnce(
      new ApiProblem(409, {
        code: 'concurrency',
        status: 409,
        detail: 'This incident was changed after you opened it. Reload it to see the changes, then make yours again.',
      }),
    );
    const { client } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    persons = {
      people: [person({ incidentVersion: 'ver-2', descriptionAtTime: 'Red hooded sweatshirt, A.B.' })],
      arrestees: [],
    };
    await client.refetchQueries();
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenLastCalledWith(
      'inc-1',
      'inv-1',
      expect.objectContaining({ descriptionAtTime: 'Red hooded sweatshirt', expectedVersion: 'ver-1' }),
    );
    // The refusal is shown as it comes, and what was typed stays to be copied.
    expect(await screen.findByText(/This incident was changed after you opened it/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();
  });

  it('reads the row again on save and sends its newer incident version while the row is as its editor opened on it', async () => {
    // Another user's save of the report moves the incident's version but leaves the row as it was: the editor, whose
    // list has not been read again since, is not refused for it.
    persons = { people: [person()], arrestees: [] };
    updatePerson.mockResolvedValueOnce({ involvementId: 'inv-1' });
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    persons = { people: [person({ incidentVersion: 'ver-2' })], arrestees: [] };
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenLastCalledWith(
      'inc-1',
      'inv-1',
      expect.objectContaining({ expectedVersion: 'ver-2' }),
    );
  });

  it('gives the focus back to Add person on Cancel even when the first frame comes before the commit', async () => {
    // The first animation frame fires before React has rendered the Add button again (a slow device): a one-frame
    // focus, or one that falls back to the heading at once, misses it.
    const raf = window.requestAnimationFrame.bind(window);
    let early = false;
    const spy = vi.spyOn(window, 'requestAnimationFrame').mockImplementation((cb) => {
      if (early) {
        early = false;
        cb(0);
        return 0;
      }
      return raf(cb);
    });
    try {
      show(all);
      await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
      const cancel = screen.getByRole('button', { name: 'Cancel' });
      early = true;
      await userEvent.click(cancel);
      await waitFor(() => expect(screen.getByRole('button', { name: /Add person/ })).toHaveFocus());
    } finally {
      spy.mockRestore();
    }
  });

  it('says what is wrong with the row before sending it, in the summary', async () => {
    persons = {
      people: [
        person({ snapshot: { ...(person().snapshot as ReportPersonSnapshot), dateOfBirth: null }, ageAtTime: null }),
      ],
      arrestees: [],
    };
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '130');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    const summary = await screen.findByRole('alert', { name: '1 field needs attention' });
    await waitFor(() => expect(summary).toHaveFocus());
    expect(summary).toHaveTextContent('An estimated age must be between 0 and 120.');
    expect(updatePerson).not.toHaveBeenCalled();
  });

  it('follows a change of role to the person’s new entry', async () => {
    persons = { people: [person()], arrestees: [] };
    updatePerson.mockImplementation(async () => {
      persons = {
        people: [person({ involvementId: 'inv-7', roleId: 'role-witness', roleLabel: 'Witness', sequenceNumber: 3 })],
        arrestees: [],
      };
      return { involvementId: 'inv-7' };
    });
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenCalledWith('inc-1', 'inv-1', expect.objectContaining({ roleId: 'role-witness' }));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Witness 3: Lee, Ann' })).toHaveFocus());
  });

  it('takes the row and the question away once the rules no longer allow them', async () => {
    persons = { people: [person()], arrestees: [] };
    const { withRules } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();
    // The amendment ended (Release, a take-over): an approved report takes no change now.
    withRules({ ...none, reason: 'This report is approved. To change its people, press Modify and say why.' });
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.getByText(/press Modify and say why/)).toBeInTheDocument();
  });

  it('checks the row before it is sent, and offers no estimated age for someone with a date of birth', async () => {
    persons = { people: [person()], arrestees: [] };
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    expect(screen.queryByRole('textbox', { name: /Estimated age/ })).not.toBeInTheDocument();
    const description = screen.getByRole('textbox', { name: /Description and clothing/ });
    await userEvent.clear(description);
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenCalledWith(
      'inc-1',
      'inv-1',
      expect.objectContaining({ descriptionAtTime: null, estimatedAgeLow: null }),
    );
  });

  it('keeps the role when the user cannot read the agency’s roles', async () => {
    persons = { people: [person()], arrestees: [] };
    updatePerson.mockResolvedValue({ involvementId: 'inv-1' });
    show({ ...all, canChooseRole: false });
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    expect(screen.getByRole('textbox', { name: 'Role' })).toHaveAttribute('readonly');
    await userEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(updatePerson).toHaveBeenCalledWith('inc-1', 'inv-1', expect.objectContaining({ roleId: 'role-victim' }));
  });

  it('refreshes the report’s copy only where the name record changed', async () => {
    persons = {
      people: [person(), person({ involvementId: 'inv-2', sequenceNumber: 2, nameRecordDiffers: true })],
      arrestees: [],
    };
    refreshPerson.mockResolvedValue(undefined);
    show(all);
    await screen.findByRole('heading', { name: 'Victim 2: Lee, Ann' });
    const refresh = screen.getAllByRole('button', { name: /Refresh from the name record/ });
    expect(refresh).toHaveLength(1);
    await userEvent.click(refresh[0] as HTMLElement);
    expect(refreshPerson).toHaveBeenCalledWith('inc-1', 'inv-2');
    expect(await screen.findByText("The report's copy of Lee, Ann now matches the name record.")).toBeInTheDocument();
  });

  it('removes a person after asking, saying the number is not reused, and returns focus to the section', async () => {
    persons = { people: [person()], arrestees: [] };
    removePerson.mockImplementation(async () => {
      persons = { people: [], arrestees: [] };
    });
    const { client } = show(all);
    client.setQueryData(['restrictions', 'incidents', 'inc-1', 'marks'], { categories: [], canRestrict: false });
    await userEvent.click(await screen.findByRole('button', { name: /^Remove Victim 1/ }));
    const dialog = screen.getByRole('alertdialog', { name: 'Remove Lee, Ann (Victim 1) from the report?' });
    expect(dialog).toHaveTextContent('the number 1 is not reused');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Remove' }));
    expect(removePerson).toHaveBeenCalledWith('inc-1', 'inv-1');
    expect(await screen.findByText('Victim 1 removed from the report.')).toBeInTheDocument();
    // Who is on it decides whether it is marked Juvenile, which the line at the report's top says.
    expect(client.getQueryState(['restrictions', 'incidents', 'inc-1', 'marks'])?.isInvalidated).toBe(true);
    await waitFor(() => expect(screen.getByRole('heading', { name: 'People' })).toHaveFocus());
  });

  it('does not reopen Edit, Add or Remove when rules turn back on after an amendment ends', async () => {
    persons = { people: [person()], arrestees: [] };
    const { withRules } = show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Add person' }));
    expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Add a person' })).toBeInTheDocument();

    withRules(none);
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Add a person' })).not.toBeInTheDocument();

    // Starting a new amendment later must not reopen the stale forms or steal focus.
    withRules(all);
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Add a person' })).not.toBeInTheDocument();

    // Same for a previously open Remove confirmation dialog.
    await userEvent.click(screen.getByRole('button', { name: /^Remove Victim 1/ }));
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
    withRules(none);
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    withRules(all);
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('stops the report’s Release hotkey inside the row form and lets Save submit the row', async () => {
    persons = { people: [person()], arrestees: [] };
    updatePerson.mockResolvedValue({ involvementId: 'inv-1' });
    const windowKeys: string[] = [];
    const onWindowKey = (e: KeyboardEvent) => {
      if (!e.defaultPrevented) windowKeys.push(e.key);
    };
    window.addEventListener('keydown', onWindowKey);
    try {
      show(all);
      await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
      const description = screen.getByRole('textbox', { name: /Description and clothing/ });
      description.focus();
      await userEvent.keyboard('{Escape}');
      expect(windowKeys).not.toContain('Escape');
      expect(screen.getByRole('button', { name: 'Save' })).toBeInTheDocument();

      await userEvent.keyboard('{Control>}s{/Control}');
      await waitFor(() => expect(updatePerson).toHaveBeenCalledTimes(1));
      expect(windowKeys).not.toContain('s');
    } finally {
      window.removeEventListener('keydown', onWindowKey);
    }
  });

  it('guards against double submit and disables Cancel while saving a person row', async () => {
    persons = { people: [person()], arrestees: [] };
    let resolveSave!: (value: { involvementId: string }) => void;
    updatePerson.mockImplementation(
      () =>
        new Promise<{ involvementId: string }>((resolve) => {
          resolveSave = resolve;
        }),
    );
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    const save = screen.getByRole('button', { name: 'Save' });
    const cancel = screen.getByRole('button', { name: 'Cancel' });
    const form = save.closest('form') as HTMLFormElement;
    form.requestSubmit();
    form.requestSubmit();
    // The save reads the row again first (roadmap 1.27 follow-up), then sends it once.
    await waitFor(() => expect(updatePerson).toHaveBeenCalled());
    expect(updatePerson).toHaveBeenCalledTimes(1);
    await waitFor(() => expect(cancel).toBeDisabled());
    resolveSave({ involvementId: 'inv-1' });
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Saving…' })).not.toBeInTheDocument());
  });

  it('shows a picklist load error in the row form without mislabelling the active role', async () => {
    persons = { people: [person()], arrestees: [] };
    loadRoles = () => Promise.reject(new ApiProblem(500, { title: 'Error', detail: 'Picklists down.' }));
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /^Edit Victim 1/ }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load the roles');
    expect(screen.getByRole('button', { name: /Role/ })).toHaveTextContent('Victim');
    expect(screen.getByRole('button', { name: /Role/ })).not.toHaveTextContent("not in your agency's list");
  });
});

describe('someone not identified (usability item 5)', () => {
  const writer = ['records.read', 'records.write', 'name.read', 'name.write', 'picklist.read'];
  const unknownPerson = (over: Partial<ReportPerson> = {}) =>
    person({
      involvementId: 'inv-u',
      nameId: 'name-u',
      nameRecordNumber: 5001,
      roleId: 'role-witness',
      roleLabel: 'Witness',
      sequenceNumber: 1,
      statementTaken: null,
      estimatedAgeLow: 20,
      estimatedAgeHigh: 30,
      descriptionAtTime: 'Red hoodie',
      ageAtTime: null,
      snapshot: {
        ...(person().snapshot as ReportPersonSnapshot),
        displayName: 'Unknown',
        lastOrBusinessName: 'Unknown',
        firstName: null,
        dateOfBirth: null,
        isUnidentified: true,
      },
      ...over,
    });
  const created = { recordNumber: 5001, linkedToExisting: false, detailsProposed: false, name: { id: 'name-u' } };

  async function describeSomeone() {
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Not identified (an unknown person)' }));
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(screen.getByRole('button', { name: /Sex/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Male' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Height' }), '510');
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '20');
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, to/ }), '30');
    await userEvent.type(screen.getByRole('textbox', { name: /Description and clothing/ }), 'Red hoodie');
  }

  it('is not offered to a user who may not create names, and the form says where it is done', async () => {
    show(all);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    expect(screen.queryByRole('checkbox', { name: /Not identified/ })).not.toBeInTheDocument();
    expect(screen.getByText(/added on the Names screen as an unidentified person/)).toBeInTheDocument();
  });

  it('creates an unidentified name, puts it on the report in the role and saves its age and description', async () => {
    createName.mockResolvedValue(created);
    linkPerson.mockResolvedValue({ involvementId: 'inv-u', linkedToExisting: false });
    updatePerson.mockImplementation(async () => {
      persons = { people: [unknownPerson()], arrestees: [] };
      return { involvementId: 'inv-u' };
    });
    const { onActivity } = show(all, writer);
    await describeSomeone();
    expect(onActivity).toHaveBeenCalled();
    // The name search is not asked for.
    expect(screen.queryByRole('button', { name: 'Person (required)' })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));

    expect(createName).toHaveBeenCalledWith(
      expect.objectContaining({
        nameType: 'Person',
        isUnidentified: true,
        lastOrBusinessName: 'Unknown',
        sexId: 'sex-m',
        heightInches: 70,
      }),
    );
    expect(linkPerson).toHaveBeenCalledWith('inc-1', 'name-u', 'role-witness');
    expect(updatePerson).toHaveBeenCalledWith('inc-1', 'inv-u', {
      roleId: 'role-witness',
      statementTaken: null,
      estimatedAgeLow: 20,
      estimatedAgeHigh: 30,
      descriptionAtTime: 'Red hoodie',
    });
    expect(await screen.findByText('Unidentified person added to the report as Witness 1.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Witness 1: Unknown' })).toHaveFocus());
  });

  it('sends nothing while the role or an age is wrong, and lists what to fix', async () => {
    show(all, writer);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Not identified (an unknown person)' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, from/ }), '40');
    await userEvent.type(screen.getByRole('textbox', { name: /Estimated age, to/ }), '30');
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    const summary = await screen.findByRole('alert', { name: '2 fields need attention' });
    expect(within(summary).getByText(/Role is required/)).toBeInTheDocument();
    expect(within(summary).getByText(/The lower estimated age cannot be above the higher one/)).toBeInTheDocument();
    expect(createName).not.toHaveBeenCalled();
    expect(linkPerson).not.toHaveBeenCalled();
  });

  it('puts the name already created on the report when the first add was refused, and fixes how they looked', async () => {
    createName.mockResolvedValue(created);
    linkPerson
      .mockRejectedValueOnce(
        new ApiProblem(422, { code: 'incident.amendment.required', status: 422, detail: 'This report is approved.' }),
      )
      .mockResolvedValue({ involvementId: 'inv-u', linkedToExisting: false });
    updatePerson.mockResolvedValue({ involvementId: 'inv-u' });
    show(all, writer);
    await describeSomeone();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(await screen.findByText('Could not add the person')).toBeInTheDocument();
    expect(screen.getByText(/Their name record \(No\. 5001\) was created/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Height' })).toHaveAttribute('readonly');
    expect(screen.getByRole('checkbox', { name: /Not identified/ })).toHaveAttribute('aria-readonly', 'true');

    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    await screen.findByText('Unidentified person added to the report.');
    expect(createName).toHaveBeenCalledTimes(1);
    expect(linkPerson).toHaveBeenLastCalledWith('inc-1', 'name-u', 'role-witness');
    expect(updatePerson).toHaveBeenCalledWith(
      'inc-1',
      'inv-u',
      expect.objectContaining({ roleId: 'role-witness', estimatedAgeLow: 20 }),
    );
  });

  it('places the name’s validation errors on their fields and creates nothing', async () => {
    createName.mockRejectedValue(
      new ApiProblem(422, {
        code: 'validation',
        status: 422,
        errors: { WeightLbs: ['Weight must be between 1 and 1000 lbs.'] },
      }),
    );
    show(all, writer);
    await describeSomeone();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    const summary = await screen.findByRole('alert', { name: '1 field needs attention' });
    expect(within(summary).getByText(/Weight must be between 1 and 1000 lbs/)).toBeInTheDocument();
    expect(linkPerson).not.toHaveBeenCalled();
  });

  it('counts the ticked box as input, and what is described behind an unticked one as none', async () => {
    const onDraft = vi.fn();
    show(all, writer, onDraft);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    const box = screen.getByRole('checkbox', { name: 'Not identified (an unknown person)' });
    await userEvent.click(box);
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(true));
    await userEvent.type(screen.getByRole('textbox', { name: /Description and clothing/ }), 'Red hoodie');
    await userEvent.click(box);
    await waitFor(() => expect(onDraft).toHaveBeenLastCalledWith(false));
    // Ticked again, what was described is back.
    await userEvent.click(box);
    expect(screen.getByRole('textbox', { name: /Description and clothing/ })).toHaveValue('Red hoodie');
  });

  it('gives a validation refusal of the row its messages, not the generic detail', async () => {
    createName.mockResolvedValue(created);
    linkPerson.mockResolvedValue({ involvementId: 'inv-u', linkedToExisting: false });
    updatePerson.mockRejectedValue(
      new ApiProblem(400, {
        code: 'validation',
        status: 400,
        detail: 'One or more fields are not valid.',
        errors: { EstimatedAgeLow: ['An estimated age must be between 0 and 120.'] },
      }),
    );
    show(all, writer);
    await describeSomeone();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(
      await screen.findByText(/were not saved\. An estimated age must be between 0 and 120\. Edit the person/),
    ).toBeInTheDocument();
  });

  it('says when the person was added but their age and description were not saved', async () => {
    createName.mockResolvedValue(created);
    linkPerson.mockImplementation(async () => {
      persons = {
        people: [unknownPerson({ estimatedAgeLow: null, estimatedAgeHigh: null, descriptionAtTime: null })],
        arrestees: [],
      };
      return { involvementId: 'inv-u', linkedToExisting: false };
    });
    updatePerson.mockRejectedValue(
      new ApiProblem(409, { code: 'concurrency', status: 409, detail: 'The report changed meanwhile.' }),
    );
    show(all, writer);
    await describeSomeone();
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
    expect(
      await screen.findByText(
        'Unidentified person added to the report as Witness 1, but the estimated age and description were not saved. The report changed meanwhile. Edit the person to give them again (about 20 to 30; “Red hoodie”).',
      ),
    ).toBeInTheDocument();
  });
});

describe('the people as short rows while the report is read (roadmap 4.13, D4)', () => {
  const victim = () =>
    person({
      nameId: '00000000-0000-0000-0000-000000000000',
      nameRecordNumber: null,
      pseudonym: 'A.B.',
      nameWithheld: true,
      snapshot: {
        ...(person().snapshot as ReportPersonSnapshot),
        displayName: 'A.B. (pseudonym)',
        dateOfBirth: null,
        address: null,
      },
    });

  it('shows a closed row with the name, role, age, sex and race, and one button', async () => {
    persons = { people: [person()], arrestees: [] };
    show(all, undefined, undefined, true);
    const row = (await screen.findByRole('heading', { level: 3, name: 'Victim 1: Lee, Ann' })).closest(
      'li',
    ) as HTMLElement;
    expect(row).toHaveTextContent('Female / Asian');
    expect(row).toHaveTextContent('(36)');
    // What the card holds is behind the one button: no term, no action, no link to the name record yet.
    expect(within(row).getAllByRole('button')).toHaveLength(1);
    expect(within(row).queryByText('Statement taken')).not.toBeInTheDocument();
    expect(within(row).queryByRole('link', { name: /Open name/ })).not.toBeInTheDocument();

    await userEvent.click(within(row).getByRole('button', { name: 'Open Victim 1: Lee, Ann' }));
    expect(within(row).getByText('Statement taken')).toBeInTheDocument();
    expect(within(row).getByRole('link', { name: 'Open name No. 1042' })).toBeInTheDocument();
    expect(within(row).getByRole('button', { name: 'Edit Victim 1: Lee, Ann' })).toBeInTheDocument();
    expect(within(row).getByRole('button', { name: 'Close Victim 1: Lee, Ann' })).toHaveAttribute(
      'aria-expanded',
      'true',
    );
  });

  it('keeps a protected victim’s pseudonym, its note and its tag on the closed row, and never the name', async () => {
    persons = { people: [victim()], arrestees: [] };
    show(none, undefined, undefined, true);
    const row = (await screen.findByRole('heading', { name: 'Victim 1: A.B. (pseudonym)' })).closest(
      'li',
    ) as HTMLElement;
    expect(row).toHaveTextContent('Pseudonym on file: the victim is shown as A.B.');
    expect(within(row).getByText('Pseudonym')).toBeInTheDocument();
    expect(row).not.toHaveTextContent('Lee');
    await userEvent.click(within(row).getByRole('button', { name: /^Open Victim 1/ }));
    // Opened, the row holds what the card holds: still no name record to open.
    expect(row).toHaveTextContent('Pseudonym on file: the victim is shown as A.B.');
    expect(within(row).queryByRole('link', { name: /Open name/ })).not.toBeInTheDocument();
    expect(row).not.toHaveTextContent('Lee');
  });

  it('says on the closed row that the name record changed, and that the copy can be refreshed', async () => {
    persons = {
      people: [
        person({ nameRecordDiffers: true }),
        person({ involvementId: 'inv-2', sequenceNumber: 2, nameRecordDeleted: true }),
      ],
      arrestees: [],
    };
    show(all, undefined, undefined, true);
    const changed = (await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' })).closest('li') as HTMLElement;
    expect(changed).toHaveTextContent('The name record has changed since this report copied it.');
    expect(changed).toHaveTextContent('Refresh the copy to take the record as it is now.');
    expect(within(changed).getByText('Name record changed')).toBeInTheDocument();
    const deleted = screen.getByRole('heading', { name: 'Victim 2: Lee, Ann' }).closest('li') as HTMLElement;
    expect(deleted).toHaveTextContent('The name record was deleted.');
  });

  it('holds a row being edited open, and keeps what was typed through Modify, Save and Release', async () => {
    persons = { people: [person()], arrestees: [] };
    const { withEditing } = show(all, undefined, undefined, true);
    const row = (await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' })).closest('li') as HTMLElement;
    await userEvent.click(within(row).getByRole('button', { name: 'Open Victim 1: Lee, Ann' }));
    await userEvent.click(within(row).getByRole('button', { name: 'Edit Victim 1: Lee, Ann' }));
    const typed = await within(row).findByRole('textbox', { name: /Description and clothing at the time/ });
    await userEvent.clear(typed);
    await userEvent.type(typed, 'Half typed');
    // A row with input offers no button to close it.
    expect(within(row).queryByRole('button', { name: /^Close Victim 1/ })).not.toBeInTheDocument();

    // Modify: the report is edited, and nothing about the row changes.
    withEditing(true);
    expect(screen.getByRole('textbox', { name: /Description and clothing at the time/ })).toHaveValue('Half typed');
    expect(screen.queryByRole('button', { name: /^(Open|Close) Victim 1/ })).not.toBeInTheDocument();
    // Save or Release: it is still open.
    withEditing(false);
    expect(screen.getByRole('textbox', { name: /Description and clothing at the time/ })).toHaveValue('Half typed');
  });

  it('keeps the Add form and what was typed in it through Modify, Save and Release', async () => {
    persons = { people: [person()], arrestees: [] };
    const { withEditing } = show(all, undefined, undefined, true);
    await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' });
    await userEvent.click(screen.getByRole('button', { name: 'Add person' }));
    // The test's name picker chooses Doe, John when pressed.
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    expect(screen.getByText('Doe, John')).toBeInTheDocument();
    withEditing(true);
    expect(screen.getByText('Doe, John')).toBeInTheDocument();
    withEditing(false);
    expect(screen.getByText('Doe, John')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add to the report' })).toBeInTheDocument();
  });

  it('opens the row of a person just added, where the focus goes, and leaves the others closed', async () => {
    persons = { people: [person()], arrestees: [] };
    linkPerson.mockImplementation(() => {
      persons = {
        people: [
          person(),
          person({
            involvementId: 'inv-9',
            roleId: 'role-witness',
            roleLabel: 'Witness',
            sequenceNumber: 2,
            snapshot: { ...(person().snapshot as ReportPersonSnapshot), displayName: 'Doe, John' },
          }),
        ],
        arrestees: [],
      };
      return Promise.resolve({ involvementId: 'inv-9', linkedToExisting: false });
    });
    show(all, undefined, undefined, true);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));

    const added = await screen.findByRole('heading', { name: 'Witness 2: Doe, John' });
    await waitFor(() => expect(added).toHaveFocus());
    expect(screen.getByRole('button', { name: 'Edit Witness 2: Doe, John' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Close Witness 2: Doe, John' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Open Victim 1: Lee, Ann' })).toBeInTheDocument();
  });

  it('lists the linked arrests’ people as rows too, with their pseudonym note', async () => {
    persons = {
      people: [],
      arrestees: [
        {
          recordType: 'Arrest',
          recordId: 'arr-1',
          recordNumber: 7,
          recordNum: 'AR-2026-000007',
          displayName: 'Carter, Marcus',
          nameId: 'name-9',
          nameRecordNumber: 1099,
          dateOfBirth: '1994-03-12T00:00:00',
          ageAtTime: 32,
          sex: 'Male',
          race: 'Black',
          date: '2026-12-24T00:00:00',
        } as unknown as ReportPersons['arrestees'][number],
      ],
    };
    show(none, undefined, undefined, true);
    expect(await screen.findByRole('link', { name: 'Carter, Marcus' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Arrest AR-2026-000007' })).toBeInTheDocument();
  });
});

describe('a person from the Recent panel (roadmap 5.1)', () => {
  const carter = recentRecord('Name', 'name-9', 'Doe, John');
  const add = async () => {
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add to the report' }));
  };
  const bySearch = async () => {
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Person (required)' }));
  };
  const fromRecent = async (recent: ReturnType<typeof recentForm>) => {
    recent.use(carter, 'People');
    // The focus is sent to the role: opened before that, its list would shut again.
    await waitFor(() => expect(screen.getByRole('button', { name: /Role/ })).toHaveFocus());
  };

  it('opens the Add form with them chosen, at the role, and saves nothing until they are added', async () => {
    const { recent, onActivity } = show(all);
    await screen.findByText('No people are recorded on this report.');
    recent.use(carter, 'People');
    const form = screen.getByRole('form', { name: 'Add a person' });
    expect(form).toHaveTextContent('Person: Doe, John');
    await waitFor(() => expect(within(form).getByRole('button', { name: /Role/ })).toHaveFocus());
    expect(linkPerson).not.toHaveBeenCalled();
    expect(onActivity).toHaveBeenCalled();
    expect(noted).toHaveBeenCalledExactlyOnceWith('Name', 'name-9', 'Used');
  });

  it('is added by the same request as one found by the search, and refused in the same words', async () => {
    const refusals: (string | null)[] = [];
    for (const from of ['search', 'recent']) {
      linkPerson.mockRejectedValueOnce(
        new ApiProblem(422, { status: 422, code: 'refused', title: 'Refused', detail: 'That person cannot be added.' }),
      );
      const { recent, unmount } = show(all);
      await screen.findByText('No people are recorded on this report.');
      if (from === 'search') await bySearch();
      else await fromRecent(recent);
      await add();
      refusals.push((await screen.findByRole('alert')).textContent);
      unmount();
    }
    expect(linkPerson.mock.calls).toEqual([
      ['inc-1', 'name-9', 'role-witness'],
      ['inc-1', 'name-9', 'role-witness'],
    ]);
    expect(refusals[1]).toEqual(refusals[0]);
    expect(refusals[0]).toContain('That person cannot be added.');
    // The search's choice goes on the list of recent records as well.
    expect(noted.mock.calls).toEqual([
      ['Name', 'name-9', 'Used'],
      ['Name', 'name-9', 'Used'],
    ]);
  });

  it('is taken whoever is on the report already: only the server says that they are', async () => {
    persons = { people: [person({ nameId: 'name-9' })], arrestees: [] };
    linkPerson.mockResolvedValue({ involvementId: 'inv-1', linkedToExisting: true });
    const { recent } = show(all);
    await screen.findByRole('heading', { name: 'Victim 1: Lee, Ann' });
    expect(recent.offers('person')).toEqual(['People']);
    await fromRecent(recent);
    await add();
    expect(await screen.findByText(/Doe, John is already on this report as Victim 1/)).toBeInTheDocument();
  });

  it('goes with Undo, which shuts the form it opened, or puts back who was chosen in one that was open', async () => {
    const { recent } = show(all);
    await screen.findByText('No people are recorded on this report.');
    await fromRecent(recent);
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.queryByRole('form', { name: 'Add a person' })).not.toBeInTheDocument();

    await bySearch();
    recent.use(recentRecord('Name', 'name-7', 'Lee, Ann'), 'People');
    expect(screen.getByRole('form')).toHaveTextContent('Person: Lee, Ann');
    await waitFor(() => expect(screen.getByRole('button', { name: /Role/ })).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.getByRole('form')).toHaveTextContent('Person: Doe, John');
  });

  it('lets go of what was typed to search for somebody, so that Undo leaves nothing unsaved', async () => {
    const onDraft = vi.fn();
    const { recent } = show(all, undefined, onDraft);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Type the start of a name' }));
    expect(onDraft).toHaveBeenLastCalledWith(true);
    await fromRecent(recent);
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(onDraft).toHaveBeenLastCalledWith(false);
  });

  it('leaves the form open after Undo where a role was chosen meanwhile', async () => {
    const { recent } = show(all);
    await screen.findByText('No people are recorded on this report.');
    await fromRecent(recent);
    await userEvent.click(screen.getByRole('button', { name: /Role/ }));
    await userEvent.click(await screen.findByRole('option', { name: 'Witness' }));
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    const form = screen.getByRole('form', { name: 'Add a person' });
    expect(form).not.toHaveTextContent('Person: Doe, John');
    expect(within(form).getByRole('button', { name: /Role/ })).toHaveTextContent('Witness');
  });

  it('is no longer undone once somebody not identified is described instead', async () => {
    const { recent } = show(all, ['records.read', 'records.write', 'name.read', 'name.write', 'picklist.read']);
    await screen.findByText('No people are recorded on this report.');
    await fromRecent(recent);
    expect(recent.line()).toContain('Doe, John chosen.');
    await userEvent.click(screen.getByRole('checkbox', { name: /Not identified/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Description and clothing/ }), 'Red hat');
    expect(recent.undo()).toBe(false);
    expect(screen.getByRole('textbox', { name: /Description and clothing/ })).toHaveValue('Red hat');
  });

  it('takes the place of somebody not identified who was being described, and Undo brings the description back', async () => {
    const { recent } = show(all, ['records.read', 'records.write', 'name.read', 'name.write', 'picklist.read']);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('checkbox', { name: /Not identified/ }));
    await userEvent.type(screen.getByRole('textbox', { name: /Description and clothing/ }), 'Red hat');
    recent.use(carter, 'People');
    expect(screen.getByRole('checkbox', { name: /Not identified/ })).not.toBeChecked();
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.getByRole('textbox', { name: /Description and clothing/ })).toHaveValue('Red hat');
  });

  it('is not taken in the place of a person whose name record was just created, nor of one being added', async () => {
    createName.mockResolvedValue({ recordNumber: 77, name: { id: 'name-77' } });
    let refuse: (e: unknown) => void = () => {};
    linkPerson.mockReturnValueOnce(new Promise((_, reject) => (refuse = reject)));
    const { recent } = show(all, ['records.read', 'records.write', 'name.read', 'name.write', 'picklist.read']);
    await userEvent.click(await screen.findByRole('button', { name: /Add person/ }));
    await userEvent.click(screen.getByRole('checkbox', { name: /Not identified/ }));
    expect(recent.offers('person')).toEqual(['People']);
    await userEvent.type(screen.getByRole('textbox', { name: /Description and clothing/ }), 'Red hat');
    await add();
    await waitFor(() => expect(linkPerson).toHaveBeenCalled());
    expect(recent.offers('person')).toEqual([]);
    refuse(new ApiProblem(422, { status: 422, code: 'refused', title: 'Refused', detail: 'No.' }));
    await screen.findByRole('alert');
    expect(recent.offers('person')).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(recent.offers('person')).toEqual(['People']);
  });

  it('is taken only while the report is edited, or the Add form is open, by a user who may add', async () => {
    const { recent, withEditing, withRules } = show(all, undefined, undefined, true);
    await screen.findByText('No people are recorded on this report.');
    expect(recent.offers('person')).toEqual([]);
    withEditing(true);
    expect(recent.offers('person')).toEqual(['People']);
    withRules(none);
    expect(recent.offers('person')).toEqual([]);
    withEditing(true, all);
    await userEvent.click(screen.getByRole('button', { name: /Add person/ }));
    expect(recent.offers('person')).toEqual(['People']);
  });

  it('is in the form of a part that was folded and opens with them, and Undo shuts it', async () => {
    show(all, undefined, undefined, false, { startWith: carter });
    const form = await screen.findByRole('form', { name: 'Add a person' });
    expect(form).toHaveTextContent('Person: Doe, John');
    await waitFor(() => expect(within(form).getByRole('button', { name: /Role/ })).toHaveFocus());
    await userEvent.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.queryByRole('form', { name: 'Add a person' })).toBeNull();
  });
});
