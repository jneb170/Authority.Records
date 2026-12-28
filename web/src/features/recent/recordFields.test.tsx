// From the Recent panel onto a form (roadmap 5.1, PR 2): "Use", the drag with the mouse and with the keyboard, a drop on a
// field of another kind, Undo, and what the panel shows where no form takes anything. The forms' own fields are tested with
// their forms (test/recentFields.tsx); here a form of three fields stands in for them.
import { useState } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import {
  createMemoryHistory,
  createRootRoute,
  createRoute,
  createRouter,
  RouterProvider,
} from '@tanstack/react-router';
import { act, createEvent, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { agencySettingsQuery } from '../../api/agency';
import { sessionQuery, type CurrentUser } from '../../auth/session';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { AppFrame } from '../../layout/AppFrame';
import type { RecentRecord } from './api';
import { RecentButton } from './RecentButton';
import { RecentPanel } from './RecentPanel';
import { RecentProvider } from './RecentProvider';
import { recentTitle } from './recentList';
import { UsedRecordLine, recordDragType, recordKind, useRecordField, type RecordKind } from './recordFields';

const row = (recordType: string, recordId: string, identifier: string, more?: Partial<RecentRecord>): RecentRecord => ({
  recordType,
  recordId,
  identifier,
  recordNumber: 10001,
  detail: null,
  nameType: null,
  fullName: null,
  dateOfBirth: null,
  status: null,
  pinned: false,
  lastAtUtc: new Date().toISOString(),
  ...more,
});
const carter = row('Name', 'n1', 'Carter, Marcus', { nameType: 'Person', detail: 'born 03/12/1994' });
const pawn = row('Name', 'n2', 'Lone Star Pawn', { nameType: 'Business' });
const place = row('Location', 'l1', '2300 E 14th St');
const truck = row('Vehicle', 'v1', '2019 FORD F-150');
const report = row('Incident', 'i1', '26-004613');

const hale = row('Name', 'n3', 'Hale, Rita', { nameType: 'Person' });

let notes: string[] = [];
let listed: RecentRecord[] = [];

function windowOf(rem: number) {
  vi.stubGlobal('matchMedia', (query: string) => {
    const [, side, width] = /\((min|max)-width: ([\d.]+)rem\)/.exec(query) ?? [];
    return {
      matches: side === 'min' ? rem >= Number(width) : side === 'max' ? rem <= Number(width) : false,
      media: query,
      addEventListener: () => {},
      removeEventListener: () => {},
    };
  });
}

const json = (body: unknown) =>
  new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

beforeEach(() => {
  notes = [];
  listed = [carter, pawn, place, truck, report];
  windowOf(85);
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'), init);
    const path = new URL(request.url).pathname.replace('/api/v1', '');
    if (path === '/auth/antiforgery') return json({ headerName: 'X-T', requestToken: 't' });
    if (request.method === 'GET') return json({ items: listed, pinnedItems: [], keptDays: 30 });
    notes.push(`${request.method} ${path} ${await request.text()}`);
    return new Response(null, { status: 204 });
  });
});
afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.clear();
});

/** A field of the form in short: what it holds, as text, and a box beside it. */
function Field({
  kind,
  label,
  enabled = true,
  start,
}: {
  kind: RecordKind;
  label: string;
  enabled?: boolean;
  start?: string;
}) {
  const [held, setHeld] = useState(start);
  const { fieldProps, note, taken } = useRecordField({
    kind,
    label,
    hint: `Drop here for ${label}.`,
    enabled,
    value: held,
    take: (record) => {
      setHeld(record.recordId);
      return { text: `${label} set to ${recentTitle(record)}.`, undo: () => setHeld(held) };
    },
  });
  return (
    <div {...fieldProps} data-testid={label}>
      <p>{`${label}: ${held ?? 'nobody'}`}</p>
      <input aria-label={`${label} search`} />
      <button type="button" onClick={() => setHeld('another')}>
        {`Choose another ${label}`}
      </button>
      {taken}
      {note}
    </div>
  );
}

const threeFields = (
  <>
    <h1>The form</h1>
    <Field kind="place" label="Location" />
    <Field kind="person" label="Arrestee" />
    <Field kind="person" label="Witness" />
  </>
);

async function open(form: React.ReactNode, { takesPeople = true } = {}) {
  const root = createRootRoute({
    component: () => (
      <RecentProvider userId="u1" hasPanel takesPeople={takesPeople}>
        <AppFrame nav={null} header={<RecentButton />} side={<RecentPanel />}>
          {form}
          <UsedRecordLine />
        </AppFrame>
      </RecentProvider>
    ),
  });
  const router = createRouter({
    routeTree: root.addChildren([createRoute({ getParentRoute: () => root, path: '/' })]),
    basepath: '/app',
    history: createMemoryHistory({ initialEntries: ['/app/'] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  client.setQueryDefaults(sessionQuery.queryKey, { staleTime: Infinity });
  client.setQueryData(sessionQuery.queryKey, { userId: 'u', permissions: ['records.read'] } as unknown as CurrentUser);
  client.setQueryDefaults(agencySettingsQuery.queryKey, { staleTime: Infinity });
  client.setQueryData(agencySettingsQuery.queryKey, {
    timeZoneId: 'America/Chicago',
    timeDisplayFormat: '24h',
  } as never);
  const user = userEvent.setup();
  const view = render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>,
  );
  await user.click(await screen.findByRole('button', { name: 'Recent' }));
  await screen.findByRole('link', { name: /2300 E 14th St/ });
  return { user, ...view };
}

/** The drag's data, as a browser keeps it. */
function dataTransfer() {
  const data = new Map<string, string>();
  return {
    data,
    effectAllowed: 'all',
    dropEffect: 'none',
    items: {
      add: (value: string, type: string) => void data.set(type, value),
      [Symbol.iterator]: () => [...data].map(([type]) => ({ kind: 'string', type }))[Symbol.iterator](),
    },
    files: [],
    get types() {
      return [...data.keys()];
    },
    setData: (type: string, value: string) => void data.set(type, value),
    getData: (type: string) => data.get(type) ?? '',
    clearData: () => data.clear(),
    setDragImage: () => {},
  };
}
type Transfer = ReturnType<typeof dataTransfer>;

function send(kind: 'dragStart' | 'dragEnter' | 'dragOver' | 'drop' | 'dragEnd', on: Element, transfer: Transfer) {
  const event = createEvent[kind](on);
  Object.defineProperty(event, 'dataTransfer', { value: transfer });
  fireEvent(on, event);
}

const rowOf = (record: RecentRecord) =>
  screen.getByRole('link', { name: new RegExp(record.identifier) }).closest('li > div') as HTMLElement;

/** Takes hold of a row with the mouse: a frame later the form knows, as React Aria waits for the browser's picture of it. */
async function take(record: RecentRecord) {
  const transfer = dataTransfer();
  send('dragStart', rowOf(record), transfer);
  await act(() => new Promise((resolve) => requestAnimationFrame(() => resolve(undefined))));
  return transfer;
}

/** Lets the row go on a field. */
function letGo(record: RecentRecord, on: string, transfer: Transfer) {
  const field = screen.getByTestId(on);
  send('dragEnter', field, transfer);
  send('dragOver', field, transfer);
  send('drop', field, transfer);
  send('dragEnd', rowOf(record), transfer);
}

const said = (text: string) =>
  waitFor(() => expect(screen.getAllByRole('status').map((s) => s.textContent?.trim())).toContain(text));

describe('the kind of field a record goes in', () => {
  it('is by its type alone, and a business is no person', () => {
    expect([carter, pawn, place, truck, report].map(recordKind)).toEqual([
      'person',
      undefined,
      'place',
      'vehicle',
      undefined,
    ]);
  });
});

describe('where no form takes anything', () => {
  it('shows plain links', async () => {
    const { container } = await open(<h1>A list</h1>);
    expect(screen.queryByRole('button', { name: /^(Use|Drag) / })).toBeNull();
    expect(container.querySelector('[draggable="true"]')).toBeNull();
    // Nor does the browser drag the link, with the person's name and date of birth in it.
    for (const link of container.querySelectorAll('[data-recent-link]'))
      expect(link).toHaveAttribute('draggable', 'false');
    expect(screen.getByText(/Choose a record to open it/)).not.toHaveTextContent('Use');
  });

  it('shows plain links on a form that is not being edited', async () => {
    await open(<Field kind="place" label="Location" enabled={false} />);
    expect(screen.queryByRole('button', { name: /^(Use|Drag) / })).toBeNull();
  });

  it('is a field like any other for a user who has no list', async () => {
    const root = render(
      <QueryClientProvider client={new QueryClient()}>
        <RecentProvider userId="u1" hasPanel={false} takesPeople>
          <Field kind="place" label="Location" />
        </RecentProvider>
      </QueryClientProvider>,
    );
    expect(root.getByTestId('Location')).not.toHaveAttribute('role');
  });
});

describe('Use', () => {
  it('is offered on the rows of a kind the form takes, and passes axe', async () => {
    const { container } = await open(threeFields);
    expect(screen.getAllByRole('button', { name: /^Use / }).map((b) => b.getAttribute('aria-label'))).toEqual([
      'Use Carter, Marcus',
      'Use 2300 E 14th St',
    ]);
    expect(screen.getByText(/Drag a person or a place onto the form, or press Use\./)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('gives the only field of the kind the record, says so, notes it, and takes the user there', async () => {
    const { user } = await open(threeFields);
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    expect(screen.getByText('Location: l1')).toBeInTheDocument();
    await said('Location set to 2300 E 14th St.');
    await waitFor(() => expect(screen.getByTestId('Location')).toHaveFocus());
    await waitFor(() => expect(notes).toEqual(['PUT /me/recent/Location/l1 {"act":"Used"}']));
    // At a desk the panel stays for the next one.
    expect(screen.getByRole('complementary', { name: 'Recent' })).toBeInTheDocument();
  });

  it('asks which field when there are several, in the order of the page', async () => {
    const { user } = await open(threeFields);
    await user.click(screen.getByRole('button', { name: 'Use Carter, Marcus' }));
    const menu = await screen.findByRole('menu', { name: 'Use Carter, Marcus' });
    expect(
      within(menu)
        .getAllByRole('menuitem')
        .map((i) => i.textContent),
    ).toEqual(['Arrestee', 'Witness']);
    await user.click(within(menu).getByRole('menuitem', { name: 'Witness' }));
    expect(screen.getByText('Witness: n1')).toBeInTheDocument();
    expect(screen.getByText('Arrestee: nobody')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('Witness')).toHaveFocus());
  });

  it('offers Undo beside the entry, which puts back what was there, until the field changes', async () => {
    const { user } = await open(<Field kind="place" label="Location" start="before" />);
    const use = screen.getByRole('button', { name: 'Use 2300 E 14th St' });
    await user.click(use);
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.getByText('Location: before')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    await said('Undone.');

    await user.click(use);
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Choose another Location' }));
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
  });
});

describe('for a user who could not find every person without the panel', () => {
  it('no field takes a person, whoever they are; a place goes as before', async () => {
    await open(threeFields, { takesPeople: false });
    expect(screen.getAllByRole('button', { name: /^Use / }).map((b) => b.getAttribute('aria-label'))).toEqual([
      'Use 2300 E 14th St',
    ]);
    expect(screen.getByText(/Drag a place onto the form, or press Use\./)).toBeInTheDocument();
  });
});

describe('the offer to undo', () => {
  /** A field whose record waits for the form's save, beside one that asks first and may take nothing. */
  function Staged() {
    const [saved, setSaved] = useState('n0');
    const [staged, setStaged] = useState<string>();
    const arrestee = useRecordField({
      kind: 'person',
      label: 'Arrestee',
      enabled: true,
      value: staged ?? saved,
      saved,
      take: (record) => {
        setStaged(record.recordId);
        return { text: `${recentTitle(record)} on save.`, undo: () => setStaged(staged) };
      },
    });
    const asks = useRecordField({
      kind: 'place',
      label: 'Location',
      enabled: true,
      value: null,
      take: () => undefined,
    });
    return (
      <>
        <div {...arrestee.fieldProps}>{arrestee.taken}</div>
        <div {...asks.fieldProps} />
        <button type="button" onClick={() => [setSaved(staged ?? saved), setStaged(undefined)]}>
          Save
        </button>
      </>
    );
  }

  it('goes with the save of what was staged', async () => {
    const { user } = await open(<Staged />);
    await user.click(screen.getByRole('button', { name: 'Use Carter, Marcus' }));
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
  });

  it('still leads back to what was there before when "Use" is pressed twice', async () => {
    const { user } = await open(<Field kind="place" label="Location" start="l0" />);
    await user.dblClick(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    expect(screen.getByText('Location: l1')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Undo' }));
    expect(screen.getByText('Location: l0')).toBeInTheDocument();
  });

  it('stays when another field takes nothing yet', async () => {
    const { user } = await open(<Staged />);
    await user.click(screen.getByRole('button', { name: 'Use Carter, Marcus' }));
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
  });
});

describe('what was said of a field', () => {
  function Form() {
    const [open, setOpen] = useState(true);
    return (
      <>
        {open && <Field kind="person" label="Arrestee" />}
        <button type="button" onClick={() => setOpen(false)}>
          Leave
        </button>
      </>
    );
  }
  const everySaying = () =>
    screen
      .getAllByRole('status')
      .map((s) => s.textContent)
      .join();

  it('goes with its form: no name stays on the next page', async () => {
    const { user } = await open(<Form />);
    await user.click(screen.getByRole('button', { name: 'Use Carter, Marcus' }));
    await said('Arrestee set to Carter, Marcus.');
    await user.click(screen.getByRole('button', { name: 'Leave' }));
    expect(everySaying()).not.toContain('Carter');
  });

  it('is not said once the form has gone', async () => {
    await open(<Form />);
    // In one go, before the words are read out, two frames after the record was put there.
    fireEvent.click(screen.getByRole('button', { name: 'Use Carter, Marcus' }));
    fireEvent.click(screen.getByRole('button', { name: 'Leave' }));
    await act(() => new Promise((resolve) => setTimeout(resolve, 100)));
    expect(everySaying()).not.toContain('Carter');
  });
});

describe('a drag with the mouse', () => {
  it('carries which record it is and nothing it is called', async () => {
    await open(threeFields);
    const { data } = await take(carter);
    expect(JSON.parse(data.get(recordDragType) ?? '')).toEqual({ recordType: 'Name', recordId: 'n1' });
    const all = [...data].flat().join(' ');
    expect(all).not.toMatch(/Carter|Marcus|1994/);
    expect(data.has('text/plain') || data.has('text/uri-list') || data.has('text/html')).toBe(false);
    // The link would be dragged by itself, with its address and its words.
    expect(screen.getByRole('link', { name: /Carter/ })).toHaveAttribute('draggable', 'false');
  });

  it('lights up every field of the kind, one that holds this very record too, and no other', async () => {
    await open(
      <>
        <Field kind="place" label="Location" />
        <Field kind="person" label="Arrestee" start="n1" />
        <Field kind="person" label="Witness" />
      </>,
    );
    expect(screen.queryByRole('group', { name: 'Arrestee' })).toBeNull();
    const transfer = await take(carter);
    expect(screen.getByRole('group', { name: 'Arrestee' })).toHaveTextContent('Drop here for Arrestee.');
    expect(screen.getByRole('group', { name: 'Witness' })).toHaveTextContent('Drop here for Witness.');
    expect(screen.queryByRole('group', { name: 'Location' })).toBeNull();
    send('dragEnd', rowOf(carter), transfer);
    expect(screen.queryByText(/Drop here/)).toBeNull();
  });

  it('gives the field the record as "Use" does', async () => {
    await open(threeFields);
    letGo(carter, 'Witness', await take(carter));
    expect(screen.getByText('Witness: n1')).toBeInTheDocument();
    expect(screen.queryByText(/Drop here/)).toBeNull();
    await said('Witness set to Carter, Marcus.');
    expect(screen.getByRole('button', { name: 'Undo' })).toBeInTheDocument();
    await waitFor(() => expect(notes).toEqual(['PUT /me/recent/Name/n1 {"act":"Used"}']));
  });

  it('changes nothing on a field of another kind, which says where to drop it until the user goes on', async () => {
    const { user } = await open(threeFields);
    letGo(place, 'Arrestee', await take(place));
    expect(screen.getByText('Arrestee: nobody')).toBeInTheDocument();
    const why = "A place can't go in Arrestee. Drop it on Location.";
    expect(within(screen.getByTestId('Arrestee')).getByText(why)).toBeInTheDocument();
    await said(why);
    expect(notes).toEqual([]);
    await user.click(screen.getByRole('textbox', { name: 'Location search' }));
    expect(within(screen.getByTestId('Arrestee')).queryByText(why)).toBeNull();
  });

  it('is over when it is let go, though the form stopped being edited meanwhile', async () => {
    function Lapsing() {
      const [editing, setEditing] = useState(true);
      return (
        <>
          <Field kind="person" label="Arrestee" enabled={editing} />
          <button type="button" onClick={() => setEditing(!editing)}>
            {editing ? 'Lapse' : 'Modify'}
          </button>
        </>
      );
    }
    const { container } = await open(<Lapsing />);
    const transfer = await take(carter);
    expect(screen.getByText('Drop here for Arrestee.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Lapse' }));
    expect(screen.queryByText('Drop here for Arrestee.')).toBeNull();
    send('dragEnd', rowOf(carter), transfer);
    fireEvent.click(screen.getByRole('button', { name: 'Modify' }));
    expect(screen.queryByText('Drop here for Arrestee.')).toBeNull();
    expect(container.querySelector('[data-dragging]')).toBeNull();
  });

  it('leaves a piece of text dragged into a box alone', async () => {
    await open(threeFields);
    const box = screen.getByRole('textbox', { name: 'Location search' });
    const event = createEvent.dragOver(box);
    Object.defineProperty(event, 'dataTransfer', { value: dataTransfer() });
    fireEvent(box, event);
    expect(event.defaultPrevented).toBe(false);
  });
});

describe('a drag with the keyboard', () => {
  it('goes from the grip to each field of the kind, and Enter drops', async () => {
    const { user } = await open(threeFields);
    act(() => screen.getByRole('button', { name: 'Drag Carter, Marcus' }).focus());
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.getByTestId('Arrestee')).toHaveFocus());
    await user.keyboard('{Tab}');
    expect(screen.getByTestId('Witness')).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(screen.getByText('Witness: n1')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByTestId('Witness')).toHaveFocus());
    await said('Witness set to Carter, Marcus.');
  });

  it('ends with Escape, back on the grip, with nothing changed', async () => {
    const { user } = await open(threeFields);
    act(() => screen.getByRole('button', { name: 'Drag 2300 E 14th St' }).focus());
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.getByTestId('Location')).toHaveFocus());
    await user.keyboard('{Escape}');
    expect(screen.getByRole('button', { name: 'Drag 2300 E 14th St' })).toHaveFocus();
    expect(screen.getByText('Location: nobody')).toBeInTheDocument();
    expect(notes).toEqual([]);
  });

  it('is not needed to move between the rows: the arrow keys work from "Use" too', async () => {
    const { user } = await open(threeFields);
    act(() => screen.getByRole('button', { name: 'Use 2300 E 14th St' }).focus());
    await user.keyboard('{ArrowDown}');
    expect(screen.getByRole('link', { name: /2019 FORD F-150/ })).toHaveFocus();
  });
});

describe('over the page, where there is no room beside it', () => {
  it('gets out of the way when a record is used', async () => {
    windowOf(64);
    const { user } = await open(threeFields);
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    expect(screen.queryByRole('complementary', { name: 'Recent' })).toBeNull();
    await waitFor(() => expect(screen.getByTestId('Location')).toHaveFocus());
    expect(screen.getByText('Location: l1')).toBeInTheDocument();
  });

  it('gives the focus back to the tab that opens it when the question the form asks first is cancelled', async () => {
    windowOf(64);
    function AsksFirst() {
      const [asking, setAsking] = useState(false);
      const { fieldProps } = useRecordField({
        kind: 'place',
        label: 'Location',
        enabled: true,
        value: null,
        take: () => void setAsking(true),
      });
      return (
        <div {...fieldProps}>
          <ConfirmDialog
            isOpen={asking}
            title="Change it?"
            confirmLabel="Change"
            onConfirm={() => setAsking(false)}
            onCancel={() => setAsking(false)}
          />
        </div>
      );
    }
    const { user } = await open(<AsksFirst />);
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.getByRole('button', { name: 'Recent' })).toHaveFocus());
  });

  it('stays through a drag by keyboard, whose fields are in the page, and shuts after the drop', async () => {
    windowOf(64);
    const { user } = await open(threeFields);
    act(() => screen.getByRole('button', { name: 'Drag Carter, Marcus' }).focus());
    await user.keyboard('{Enter}');
    await waitFor(() => expect(screen.getByTestId('Arrestee')).toHaveFocus());
    expect(document.getElementById('recent-panel')).not.toBeNull();
    await user.keyboard('{Enter}');
    expect(screen.getByText('Arrestee: n1')).toBeInTheDocument();
    await waitFor(() => expect(document.getElementById('recent-panel')).toBeNull());
  });
});

describe('on a phone', () => {
  it('has "Use" and no grip; the sheet goes, and the bar at the bottom says what happened, with Undo', async () => {
    windowOf(24);
    const { user, container } = await open(threeFields);
    expect(screen.queryByRole('button', { name: /^Drag / })).toBeNull();
    expect(screen.getByText(/Press Use to put a person or a place in the form\./)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    expect(await screen.findByText('Location: l1')).toBeInTheDocument();
    const bar = container.querySelector('#main-actions') as HTMLElement;
    expect(within(bar).getByText('Location set to 2300 E 14th St.')).toBeInTheDocument();
    // Once: not beside the field as well.
    expect(screen.getAllByRole('button', { name: 'Undo' })).toHaveLength(1);
    await user.click(within(bar).getByRole('button', { name: 'Undo' }));
    expect(screen.getByText('Location: nobody')).toBeInTheDocument();
    expect(within(bar).queryByText(/Location set to/)).toBeNull();
  });

  it('lets the line be sent away', async () => {
    windowOf(24);
    const { user } = await open(threeFields);
    await user.click(screen.getByRole('button', { name: 'Use 2300 E 14th St' }));
    await waitFor(() => expect(screen.getByTestId('Location')).toHaveFocus());
    await user.click(await screen.findByRole('button', { name: 'Dismiss' }));
    expect(screen.queryByRole('button', { name: 'Undo' })).toBeNull();
    expect(screen.getByText('Location: l1')).toBeInTheDocument();
    // The button is gone: the keyboard goes on from the field.
    await waitFor(() => expect(screen.getByTestId('Location')).toHaveFocus());
  });

  it('offers Undo again for the next record put in the same field', async () => {
    windowOf(24);
    listed = [carter, hale, place];
    const { user } = await open(threeFields);
    const use = async (name: string) => {
      if (!screen.queryByRole('dialog')) await user.click(screen.getByRole('button', { name: 'Recent' }));
      await user.click(await screen.findByRole('button', { name: `Use ${name}` }));
      await user.click(await screen.findByRole('menuitem', { name: 'Arrestee' }));
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      await waitFor(() => expect(screen.getByTestId('Arrestee')).toHaveFocus());
    };
    await use('Carter, Marcus');
    await screen.findByText('Arrestee: n1');
    await use('Hale, Rita');
    await screen.findByText('Arrestee: n3');
    await user.click(await screen.findByRole('button', { name: 'Undo' }));
    expect(screen.getByText('Arrestee: n1')).toBeInTheDocument();
  });
});
