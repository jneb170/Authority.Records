// The restrictions panel with the API replaced (roadmap 1.3R PR 10): one line, or nothing, in the page's header; the
// dialog's read, which the server logs as a view, only once it is opened; and only what the server says this reader may do.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../api/problems';
import type { RecordRestrictions, RestrictionEntry } from '../api/restrictions';

const id = '11111111-1111-4111-8111-111111111111';
const sent: string[] = [];
let permissions: string[] = [];
let marks: { categories: string[]; canRestrict: boolean } | ApiProblem | Error;
let details: RecordRestrictions | ApiProblem | Error;
/** What a change is refused with, or what it leaves behind. */
let onChange: () => void = () => undefined;

vi.mock('../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('../api/client', async (original) => {
  const answer = (value: unknown) => {
    if (value instanceof Error) throw value;
    return value;
  };
  const step = (url: string, init?: { params?: { path?: Record<string, string> } }) =>
    Object.entries(init?.params?.path ?? {})
      .reduce((u, [k, v]) => u.replace(`{${k}}`, v), url)
      .replace(`/api/v1/records/`, '');
  const change = (method: string) => async (url: string, init?: { body?: unknown }) => {
    sent.push(`${method} ${step(url, init as never)} ${JSON.stringify(init?.body)}`);
    onChange();
  };
  return {
    ...(await original<typeof import('../api/client')>()),
    unwrap: async (f: () => unknown) => await f(),
    api: {
      GET: async (url: string, init?: object) => {
        sent.push(`GET ${step(url, init)}`);
        if (url.endsWith('/restriction-marks')) return answer(marks);
        if (url.endsWith('/restrictions')) return answer(details);
        return {
          users: [
            { userId: 'olga', name: 'Olga Officer', badgeNumber: 'A-1' },
            { userId: 'oscar', name: 'Oscar Officer', badgeNumber: null },
          ],
          units: [{ unitId: 'burglary', name: 'Burglary', within: 'Investigations' }],
        };
      },
      POST: change('POST'),
      PUT: change('PUT'),
    },
  };
});

const { RestrictionsPanel } = await import('./RestrictionsPanel');

const refused = (status: number, code: string, detail: string, errors?: Record<string, string[]>) =>
  new ApiProblem(status, { status, code, detail, ...(errors ? { errors } : {}) });
const entry = (change: Partial<RestrictionEntry> = {}): RestrictionEntry => ({
  id: 'e1',
  category: 'Sensitive',
  reason: 'Names an informant.',
  appliedBy: 'sam',
  appliedByName: 'Sam Sergeant',
  appliedAtUtc: '2026-12-01T18:30:00Z',
  liftedBy: null,
  liftedByName: null,
  liftedAtUtc: null,
  liftReason: null,
  ...change,
});
/** The record as the server answers about it, in both reads. */
function carries(change: Partial<RecordRestrictions>) {
  const answer: RecordRestrictions = {
    recordType: 'Incident',
    recordId: id,
    recordNumber: 41,
    categories: [],
    ledger: [],
    users: [],
    units: [],
    canRestrict: false,
    canLift: [],
    detailsWithheld: false,
    opensByRole: ['Sensitive'],
    ...change,
  };
  details = answer;
  marks = { categories: answer.categories, canRestrict: answer.canRestrict };
}
const sensitive = (change: Partial<RecordRestrictions> = {}) =>
  carries({
    categories: ['Sensitive'],
    ledger: [entry()],
    users: [{ userId: 'sam', name: 'Sam Sergeant', addedAtUtc: '2026-12-01T18:30:00Z', limitedTo: null }],
    canRestrict: true,
    canLift: ['Sensitive'],
    ...change,
  });

function mount(props: Partial<Parameters<typeof RestrictionsPanel>[0]> = {}, around?: (panel: ReactNode) => ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const panel = (
    <RestrictionsPanel type="incidents" id={id} noun="incident" recordKey={['incidents', 'detail', id]} {...props} />
  );
  return {
    client,
    ...render(<QueryClientProvider client={client}>{around ? around(panel) : panel}</QueryClientProvider>),
  };
}
const opened = async (name: string) => {
  await userEvent.click(await screen.findByRole('button', { name }));
  return screen.findByRole('dialog');
};
const reads = () => sent.filter((s) => s === `GET incidents/${id}/restrictions`).length;

beforeEach(() => {
  sent.length = 0;
  permissions = ['records.read', 'restricted.sensitive'];
  onChange = () => undefined;
  carries({});
});

describe('the line in the header', () => {
  it('draws nothing for a reader with no mark to be told of and none to put on', async () => {
    const { container } = mount();
    await waitFor(() => expect(sent).toEqual([`GET incidents/${id}/restriction-marks`]));
    expect(container).toBeEmptyDOMElement();
  });

  it('asks nothing without records.read, and says nothing of a record that is not there', async () => {
    permissions = [];
    const { container, unmount } = mount();
    expect(sent).toEqual([]);
    expect(container).toBeEmptyDOMElement();
    unmount();

    permissions = ['records.read'];
    marks = refused(404, 'not-found', 'Record not found.');
    const second = mount();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(second.container).toBeEmptyDOMElement();
  });

  it('says when it could not check, since no mark would read as none, and checks again', async () => {
    marks = new Error('offline');
    mount();
    expect(await screen.findByText('Could not check whether this incident is restricted.')).toBeInTheDocument();
    sensitive();
    await userEvent.click(screen.getByRole('button', { name: 'Check again' }));
    expect(await screen.findByText('Sensitive')).toBeInTheDocument();
  });

  it('says so when a later check fails too, rather than that there is still no mark, and keeps a mark it knew of', async () => {
    carries({ canRestrict: true });
    const { client } = mount();
    await screen.findByRole('button', { name: 'Restrict' });
    marks = new Error('offline');
    await client.invalidateQueries();
    expect(await screen.findByText('Could not check whether this incident is restricted.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restrict' })).toBeNull();
    sensitive();
    await userEvent.click(screen.getByRole('button', { name: 'Check again' }));
    expect(await screen.findByText('Sensitive')).toBeInTheDocument();
    marks = new Error('offline');
    await client.invalidateQueries();
    expect(screen.getByText('Sensitive')).toBeInTheDocument();
  });

  it('names each mark, a court order’s too, and reads the rest, logged as a view, only once it is opened', async () => {
    carries({ categories: ['Juvenile', 'Sensitive', 'Nondisclosed'] });
    const { container } = mount();
    expect(await screen.findByText('Juvenile')).toBeInTheDocument();
    expect(screen.getByText('Sensitive')).toBeInTheDocument();
    expect(screen.getByText('Restricted from the public')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    expect(reads()).toBe(0);
    await opened('Who can open this');
    expect(reads()).toBe(1);
  });

  it('on a case says that they are its incident’s', async () => {
    sensitive();
    mount({ onAnotherPage: true });
    expect(await screen.findByText('Incident:')).toBeInTheDocument();
    expect(await opened('Who can open the incident')).toHaveAccessibleName('Who can open this incident');
  });
});

describe('what the dialog tells', () => {
  it('who can open it, why it is marked, by whom and when, to a reader whose role opens it', async () => {
    sensitive({
      units: [{ unitId: 'vice', name: 'Vice', addedAtUtc: '2026-12-01T18:30:00Z', limitedTo: ['Sensitive'] }],
    });
    mount();
    const dialog = await opened('Who can open this');
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
    expect(within(dialog).getByText(/^People whose role opens Sensitive records, whoever wrote/)).toBeInTheDocument();
    const list = within(dialog).getByRole('list', { name: 'On the list' });
    expect(
      within(list)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Sam Sergeant', 'Vice (unit), Sensitive only']);
    expect(within(dialog).getByText(/^Sam Sergeant, .*12:30/)).toBeInTheDocument();
    expect((await axe(document.body)).violations).toEqual([]);
  });

  it('only that it is marked, with no way to change it, to whoever only took part in it', async () => {
    permissions = ['records.read'];
    carries({ categories: ['Internal'], detailsWithheld: true, opensByRole: [] });
    mount();
    const dialog = await opened('Who can open this');
    expect(
      await within(dialog).findByText('Why, and who marked it, is shown to people whose role opens Internal records.'),
    ).toBeInTheDocument();
    expect(within(dialog).getByText(/^Who is on the list is shown to people/)).toBeInTheDocument();
    expect(within(dialog).queryByText('Nobody is on the list.')).toBeNull();
    expect(
      within(dialog)
        .getAllByRole('button')
        .map((b) => b.textContent),
    ).toEqual(['Close']);
  });

  it('a mark nobody puts on by hand, and never offers to lift it or to put it on', async () => {
    carries({ categories: ['Juvenile'], canRestrict: true });
    mount();
    const dialog = await opened('Who can open this');
    expect(await within(dialog).findByText(/^Worked out from the people on the record/)).toBeInTheDocument();
    expect(
      within(dialog).getByText('People whose role opens Juvenile records, and whoever wrote or worked on it.'),
    ).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: /^Lift/ })).toBeNull();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Sensitive or Internal' }));
    expect(
      within(dialog)
        .getAllByRole('radio')
        .map((r) => r.closest('label')?.textContent),
    ).toEqual(['Sensitive', 'Internal']);
  });

  it('the marks lifted before, and that a kind this role does not open is left out', async () => {
    sensitive({
      ledger: [
        entry({
          id: 'e0',
          reason: 'Too early.',
          liftedAtUtc: '2026-12-02T18:30:00Z',
          liftedByName: 'Sam Sergeant',
          liftReason: 'Arrest made.',
        }),
        entry(),
      ],
    });
    mount();
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByText('Earlier marks (1)'));
    expect(within(dialog).getByText('Lifted: Arrest made.')).toBeInTheDocument();
    expect(within(dialog).getByText('Others of a kind your role does not open are not listed.')).toBeInTheDocument();
  });

  it.each([
    ['a role that opens both kinds', ['Sensitive', 'Internal'], false],
    ['a role that does not', ['Sensitive'], true],
  ])('that a mark lifted before may be left out, with none to show, to %s only', async (_, opensByRole, said) => {
    // What the server says of this record, not what the role holds elsewhere: a role may open them for one unit only.
    permissions = ['records.read', 'restricted.sensitive', 'restricted.internal'];
    sensitive({ opensByRole });
    mount();
    const dialog = await opened('Who can open this');
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
    expect(within(dialog).queryByText(/^Earlier marks of a kind your role/) !== null).toBe(said);
    expect(within(dialog).queryByText(/^Earlier marks \(/)).toBeNull();
  });

  it('that a mark its reader put on was lifted, and not by whom or why where the server leaves it out', async () => {
    sensitive({
      ledger: [
        entry(),
        entry({ id: 'e0', category: 'Internal', reason: 'A complaint.', liftedAtUtc: '2026-12-02T18:30:00Z' }),
      ],
    });
    mount();
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByText('Earlier marks (1)'));
    expect(within(dialog).getByText(/A complaint\./)).toBeInTheDocument();
    expect(
      within(dialog).getByText('Lifted. Why, and by whom, is shown to people whose role opens Internal records.'),
    ).toBeInTheDocument();
    expect(within(dialog).queryByText(/null|^Lifted:/)).toBeNull();
  });

  it('a mark somebody else put on since the page was read, which the header then says too', async () => {
    carries({ canRestrict: true });
    mount();
    const restrict = await screen.findByRole('button', { name: 'Restrict' });
    sensitive();
    marks = { categories: [], canRestrict: true };
    await userEvent.click(restrict);
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(await screen.findByRole('button', { name: 'Who can open this' })).toBeInTheDocument();
    expect(sent.filter((s) => s.endsWith('/restriction-marks'))).toHaveLength(1);
  });

  it('a read that failed, with a way to ask again', async () => {
    sensitive();
    const answer = details;
    details = refused(500, 'server-error', 'An unexpected error occurred.');
    mount();
    const dialog = await opened('Who can open this');
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
    details = answer;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Try again' }));
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
  });
});

describe('marking', () => {
  it('asks for the mark and the reason, sends them, and shows what the record carries then', async () => {
    carries({ canRestrict: true });
    const behind = vi.fn((e: React.FormEvent) => e.preventDefault());
    mount({}, (panel) => <form onSubmit={behind}>{panel}</form>);
    const dialog = await opened('Restrict');
    const submit = await within(dialog).findByRole('button', { name: 'Mark it' });
    expect(within(dialog).getByRole('radio', { name: 'Sensitive' })).toHaveFocus();

    await userEvent.click(submit);
    expect(within(dialog).getByText('Choose one.')).toBeInTheDocument();
    expect(within(dialog).getByText('Give the reason.')).toBeInTheDocument();
    expect(sent.some((s) => s.startsWith('POST'))).toBe(false);

    await userEvent.click(within(dialog).getByRole('radio', { name: 'Sensitive' }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Why\?/ }), '  Names an informant. ');
    onChange = () => sensitive();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Sensitive' }));
    expect(await within(dialog).findByText('Marked Sensitive.')).toBeInTheDocument();
    expect(sent).toContain(`POST incidents/${id}/restrictions {"category":"Sensitive","reason":"Names an informant."}`);
    expect(within(dialog).getByRole('button', { name: 'Lift Sensitive' })).toBeInTheDocument();
    await waitFor(() =>
      expect(within(dialog).getByRole('heading', { name: 'Who can open this incident' })).toHaveFocus(),
    );
    expect(behind).not.toHaveBeenCalled();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(await screen.findByRole('button', { name: 'Who can open this' })).toBeInTheDocument();
  });

  it('warns whoever would lose hold of the mark, by the kind they chose', async () => {
    carries({ canRestrict: true });
    mount();
    const dialog = await opened('Restrict');
    await userEvent.click(await within(dialog).findByRole('radio', { name: 'Sensitive' }));
    expect(within(dialog).queryByText(/^Your role does not open/)).toBeNull();
    await userEvent.click(within(dialog).getByRole('radio', { name: 'Internal' }));
    expect(within(dialog).getByText(/^Your role does not open Internal records/)).toBeInTheDocument();
    // They set no list then, so none is promised.
    expect(within(dialog).getByText(/the people and units on its list will be able to open it/)).toBeInTheDocument();
  });

  it('says that a court’s order decides as well, on a record that carries one', async () => {
    carries({ categories: ['Sealed'], canRestrict: true });
    mount();
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Mark it Sensitive or Internal' }));
    expect(within(dialog).getByText(/^A court order limits it further/)).toBeInTheDocument();
  });

  it('shows the record as it is now when somebody else marked it first, and in the header too', async () => {
    carries({ canRestrict: true });
    mount();
    const dialog = await opened('Restrict');
    await userEvent.click(await within(dialog).findByRole('radio', { name: 'Sensitive' }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Why\?/ }), 'Mine.');
    onChange = () => {
      sensitive();
      throw refused(422, 'record.restriction.applied', 'This record is already Sensitive.');
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Sensitive' }));
    expect(await within(dialog).findByText('This record is already Sensitive.')).toBeInTheDocument();
    expect(within(dialog).getByText('Names an informant.')).toBeInTheDocument();
    await waitFor(() =>
      expect(within(dialog).getByRole('heading', { name: 'Who can open this incident' })).toHaveFocus(),
    );
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(await screen.findByRole('button', { name: 'Who can open this' })).toBeInTheDocument();
  });

  it('keeps what was typed when the server refuses, says why, and offers the one mark left on a marked record', async () => {
    sensitive();
    mount();
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Mark it Internal' }));
    const reason = within(dialog).getByRole('textbox', { name: /^Why\?/ });
    expect(reason).toHaveFocus();
    expect(within(dialog).queryByRole('radio')).toBeNull();
    await userEvent.type(reason, 'A complaint.');
    onChange = () => {
      throw refused(429, 'demo-limit', 'You have made as many changes as a visitor may.');
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Internal' }));
    expect(await within(dialog).findByText('You have made as many changes as a visitor may.')).toBeInTheDocument();
    expect(reason).toHaveValue('A complaint.');

    onChange = () => {
      throw refused(400, 'validation', 'Check the values.', { Reason: ['Give the reason.'] });
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Internal' }));
    expect(await within(dialog).findByText('Give the reason.')).toBeInTheDocument();
    expect(reason).toHaveFocus();
    // A press outside does not drop what is typed; Escape, which asks for it, does.
    await userEvent.click(document.body);
    expect(screen.getByRole('dialog')).toBeInTheDocument();
  });
});

describe('lifting', () => {
  it('is offered for what the server says, says what is left, and leaves the record open', async () => {
    sensitive({ categories: ['Sensitive', 'Internal'], ledger: [entry(), entry({ id: 'e2', category: 'Internal' })] });
    mount();
    let dialog = await opened('Who can open this');
    expect(await within(dialog).findByRole('button', { name: 'Lift Sensitive' })).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Lift Internal' })).toBeNull();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Lift Sensitive' }));
    expect(within(dialog).getByText('It stays Internal, so who can open it is still limited.')).toBeInTheDocument();
    await userEvent.keyboard('{Escape}');
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());

    // An order of nondisclosure limits who opens it only where the agency chose that.
    sensitive({ categories: ['Sensitive', 'Nondisclosed'] });
    dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Lift Sensitive' }));
    expect(
      within(dialog).getByText(
        /^Everybody at your agency .* unless your agency limits who opens records under a court/,
      ),
    ).toBeInTheDocument();
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Why is it lifted/ }), 'Arrest made.');
    onChange = () => carries({ canRestrict: true });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Lift Sensitive' }));
    expect(await within(dialog).findByText('Sensitive is lifted.')).toBeInTheDocument();
    expect(within(dialog).getByText('It carries no mark.')).toBeInTheDocument();
    expect(sent).toContain(`POST incidents/${id}/restrictions/Sensitive/lift {"reason":"Arrest made."}`);

    // The last mark lifted by mistake, or to be marked as the other kind, is put right from here.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Mark it Sensitive or Internal' }));
    expect(within(dialog).getByRole('heading', { name: /^Mark this incident/ })).toBeInTheDocument();
    // Back goes back, not to the form a record with no mark opens at.
    await userEvent.click(within(dialog).getByRole('button', { name: 'Back' }));
    expect(within(dialog).getByText('It carries no mark.')).toBeInTheDocument();
  });

  it.each([
    ['record.restriction.not-applied', 422, 'This record is not Sensitive.'],
    ['forbidden', 403, 'This needs a permission your role does not hold.'],
  ])('shows the record as it is now after a refusal that says it changed (%s)', async (code, status, why) => {
    sensitive();
    mount();
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Lift Sensitive' }));
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Why is it lifted/ }), 'Arrest made.');
    onChange = () => {
      carries({ canRestrict: true });
      throw refused(status, code, why);
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Lift Sensitive' }));
    expect(await within(dialog).findByText(why)).toBeInTheDocument();
    expect(within(dialog).getByText('It carries no mark.')).toBeInTheDocument();
  });

  it.each([
    ['the button', () => userEvent.click(screen.getByRole('button', { name: 'Close' }))],
    ['Escape', () => userEvent.keyboard('{Escape}')],
  ])(
    'says so when the change costs this reader the record, and the screen reads it again, closed by %s',
    async (_, close) => {
      sensitive({ categories: ['Sensitive', 'Juvenile'] });
      const { client } = mount();
      client.setQueryData(['incidents', 'detail', id], 'the record');
      const dialog = await opened('Who can open this');
      await userEvent.click(await within(dialog).findByRole('button', { name: 'Lift Sensitive' }));
      await userEvent.type(within(dialog).getByRole('textbox', { name: /^Why is it lifted/ }), 'Arrest made.');
      onChange = () => {
        details = refused(404, 'not-found', 'Record not found.');
        marks = details;
      };
      await userEvent.click(within(dialog).getByRole('button', { name: 'Lift Sensitive' }));
      expect(await within(dialog).findByText('You can no longer open this incident.')).toBeInTheDocument();
      expect(within(dialog).getByText('Sensitive is lifted.')).toBeInTheDocument();
      expect(client.getQueryState(['incidents', 'detail', id])?.isInvalidated).toBe(false);
      // The message is drawn a frame before focus returns to the dialog, and until then Escape never reaches it.
      await waitFor(() =>
        expect(within(dialog).getByRole('heading', { name: 'Who can open this incident' })).toHaveFocus(),
      );
      await close();
      await waitFor(() => expect(client.getQueryState(['incidents', 'detail', id])?.isInvalidated).toBe(true));
    },
  );
});

describe('the list', () => {
  const openList = async () => {
    const dialog = await opened('Who can open this');
    await userEvent.click(await within(dialog).findByRole('button', { name: 'Change the list' }));
    // The form moves the focus to its heading a frame later: typed before that, the text would lose it part way.
    await waitFor(() =>
      expect(within(dialog).getByRole('heading', { name: 'Who else can open this incident' })).toHaveFocus(),
    );
    return dialog;
  };

  it('is not changed by a reader the server says may not', async () => {
    sensitive({ canRestrict: false });
    mount();
    const dialog = await opened('Who can open this');
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Change the list' })).toBeNull();
    expect(sent.some((s) => s.endsWith('access-list-choices'))).toBe(false);
  });

  it('takes people by name or badge and units by name, and is sent whole', async () => {
    sensitive();
    const { client } = mount();
    client.setQueryData(['incidents', 'detail', id], 'the record');
    const dialog = await openList();
    const box = within(dialog).getByRole('combobox', { name: 'Add a person or unit' });
    await userEvent.type(box, 'a-1');
    await userEvent.click(await screen.findByRole('option', { name: /^Olga Officer/ }));
    await userEvent.type(box, 'burg');
    await userEvent.click(await screen.findByRole('option', { name: /^Burglary/ }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take Sam Sergeant off the list' }));
    expect(
      within(dialog)
        .getAllByRole('listitem')
        .map((li) => li.textContent),
    ).toEqual(['Olga Officer · badge A-1', 'Burglary · unit in Investigations']);
    // What tells two of one name apart is said of their buttons too.
    expect(
      within(dialog).getByRole('button', { name: 'Take Olga Officer (badge A-1) off the list' }),
    ).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(await within(dialog).findByText('The list is saved.')).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    // A change can release somebody's lock on the record, which the screen behind shows.
    expect(client.getQueryState(['incidents', 'detail', id])?.isInvalidated).toBe(true);
    expect(sent).toContain(
      `PUT incidents/${id}/access-list {"userIds":["olga"],"unitIds":["burglary"],"fromUserIds":["sam"],"fromUnitIds":[]}`,
    );
  });

  it.each([
    ['somebody else changed it first', 409, 'record.access-list.changed'],
    ['its last mark was lifted', 422, 'record.access-list.not-restricted'],
  ])('starts the focus on its title, and shows the list as it is now when %s', async (_, status, code) => {
    sensitive();
    mount();
    const dialog = await openList();
    await waitFor(() =>
      expect(within(dialog).getByRole('heading', { name: 'Who else can open this incident' })).toHaveFocus(),
    );
    await userEvent.type(within(dialog).getByRole('combobox'), 'olga');
    await userEvent.click(await screen.findByRole('option', { name: /^Olga Officer/ }));
    onChange = () => {
      sensitive({
        users: [{ userId: 'oscar', name: 'Oscar Officer', addedAtUtc: '2026-12-02T18:30:00Z', limitedTo: null }],
      });
      throw refused(status, code, 'Nothing was saved.');
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(await within(dialog).findByText('Nothing was saved.')).toBeInTheDocument();
    expect(within(dialog).getByRole('list', { name: 'On the list' })).toHaveTextContent(/^Oscar Officer$/);
  });

  it('is saved as a change to the list it was opened on, not to one read since, which the server then refuses', async () => {
    sensitive();
    const { client } = mount();
    const dialog = await openList();
    const before = reads();
    sensitive({
      users: [{ userId: 'oscar', name: 'Oscar Officer', addedAtUtc: '2026-12-02T18:30:00Z', limitedTo: null }],
    });
    await client.invalidateQueries();
    expect(reads()).toBe(before + 1);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take Sam Sergeant off the list' }));
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    await waitFor(() =>
      expect(sent).toContain(
        `PUT incidents/${id}/access-list {"userIds":[],"unitIds":[],"fromUserIds":["sam"],"fromUnitIds":[]}`,
      ),
    );
  });

  it.each([
    ['one mark only', ['Sensitive'], true],
    ['every mark', null, false],
  ])('says what a name of a mark on it means where somebody gets past %s', async (_, limitedTo, said) => {
    sensitive({
      users: [{ userId: 'sam', name: 'Sam Sergeant', addedAtUtc: '2026-12-01T18:30:00Z', limitedTo }],
    });
    mount();
    const dialog = await openList();
    expect(within(dialog).queryByText(/Where the list names a mark, they get past that mark only\./) !== null).toBe(
      said,
    );
  });

  it('says that the reader can no longer open a record that is gone when it is saved', async () => {
    sensitive();
    mount();
    const dialog = await openList();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Take Sam Sergeant off the list' }));
    onChange = () => {
      details = marks = refused(404, 'not-found', 'Record not found.');
      throw details;
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(await within(dialog).findByText('You can no longer open this incident.')).toBeInTheDocument();
    expect(within(dialog).queryByText('Record not found.')).toBeNull();
  });

  it('keeps the list when the server names somebody to take off', async () => {
    sensitive({
      users: [{ userId: 'gone', name: 'Gina Gone', addedAtUtc: '2026-12-01T18:30:00Z', limitedTo: null }],
    });
    mount();
    const dialog = await openList();
    await userEvent.type(within(dialog).getByRole('combobox'), 'oscar');
    await userEvent.click(await screen.findByRole('option', { name: 'Oscar Officer' }));
    onChange = () => {
      throw refused(400, 'validation', 'Check the values.', {
        UserIds: ['Gina Gone is no longer a user of your agency. Take them off the list.'],
      });
    };
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Gina Gone is no longer a user of your agency.');
    expect(within(dialog).getByText('Oscar Officer')).toBeInTheDocument();
  });

  it('is not sent with a name typed and nobody chosen, which would be on no list', async () => {
    sensitive();
    mount();
    const dialog = await openList();
    await userEvent.type(within(dialog).getByRole('combobox', { name: 'Add a person or unit' }), 'olga');
    await userEvent.keyboard('{Escape}');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(within(dialog).getByText('Choose somebody from the matches, or clear the box.')).toBeInTheDocument();
    expect(sent.some((s) => s.startsWith('PUT'))).toBe(false);
  });

  it('is sent only when it changed', async () => {
    sensitive();
    mount();
    const dialog = await openList();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Save the list' }));
    expect(await within(dialog).findByText('Names an informant.')).toBeInTheDocument();
    expect(sent.some((s) => s.startsWith('PUT'))).toBe(false);
  });
});
