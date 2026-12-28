// What recording and changing a contact sends, and in what order: the contact, a stop's answers and the submit are three
// requests, and one refused in between neither creates a second contact nor loses what was typed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import { contactsChanged, type FieldContact } from './api';
import { contact, contactOptions, stopOptions } from './testData';

type Sent = { step: string; body: Record<string, unknown> };
const server = vi.hoisted(() => ({
  sent: [] as Sent[],
  /** Refusals by step, each used once. */
  refuse: {} as Record<string, unknown[]>,
  version: 0,
  contact: undefined as unknown,
}));
const everything = ['fieldcontact.read', 'fieldcontact.write', 'location.read', 'vehicle.read', 'name.read'];
let permissions = everything;
const navigate = vi.hoisted(() => vi.fn(() => Promise.resolve()));
const stopEditing = vi.hoisted(() => vi.fn(() => Promise.resolve()));

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
  useNavigate: () => navigate,
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({
    userId: 'me',
    displayName: 'Officer Me',
    permissions,
  }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
const settings = vi.hoisted(() => ({
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  lockTimeoutSeconds: 600,
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Alt+R', next: 'Alt+J', previous: 'Alt+K' },
}));
vi.mock('../../api/agency', () => ({ useAgencySettings: () => ({ data: settings }) }));
vi.mock('../../api/client', async (original) => {
  const call = (method: string) => (url: string, init?: { body?: Record<string, unknown> }) => {
    if (method === 'GET')
      return url.endsWith('/{id}') ? server.contact : url.endsWith('/options') ? contactOptions() : [];
    const step = `${method} ${url.replace('/api/v1/field-contacts', '').replace('/{id}', '') || '/'}`;
    server.sent.push({ step, body: init?.body ?? {} });
    const refusal = server.refuse[step]?.shift();
    if (refusal) throw refusal;
    return { id: 'c1', recordNumber: 70010, version: `v${(server.version += 1)}` };
  };
  return {
    ...(await original<typeof import('../../api/client')>()),
    unwrap: async (f: () => unknown) => await f(),
    api: { GET: call('GET'), POST: call('POST'), PUT: call('PUT'), DELETE: call('DELETE') },
  };
});
vi.mock('../../components/LocationPicker', () => ({
  LocationPicker: ({ onChange }: { onChange: (id: string) => void }) => (
    <button type="button" onClick={() => onChange('l1')}>
      Choose the place
    </button>
  ),
}));
vi.mock('../arrests/ArresteePicker', () => ({ NameSearch: () => null }));
vi.mock('../vehicles/VehiclePicker', () => ({ VehiclePicker: () => null }));
vi.mock('../incidents/OfficersSection', () => ({ OfficersSection: () => null }));
vi.mock('../../locks/useRecordLock', () => ({
  useRecordLock: () => ({ mode: 'editing', noteActivity: () => undefined, stopEditing }),
}));
vi.mock('../../locks/LockBanner', () => ({
  LockBanner: ({ form, canEdit }: { form: string; canEdit: boolean }) => (
    <button type="submit" form={form} data-may-edit={canEdit}>
      Save
    </button>
  ),
}));

const { FieldContactCreateScreen } = await import('./FieldContactCreateScreen');
const { FieldContactEditor } = await import('./FieldContactEditor');

const show = (ui: ReactNode) =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {ui}
    </QueryClientProvider>,
  );
const steps = () => server.sent.map((s) => s.step);
const choose = (question: string | RegExp, words: string) =>
  userEvent.click(within(screen.getByRole('radiogroup', { name: question })).getByText(words));
const invalid = (errors: Record<string, string[]>) =>
  new ApiProblem(400, { status: 400, code: 'validation', detail: 'Check the request.', errors });
const incomplete = () =>
  new ApiProblem(409, { status: 409, code: 'field-contact.incomplete', detail: 'Something is missing.' });

beforeEach(() => {
  server.sent = [];
  server.refuse = {};
  server.version = 0;
  permissions = everything;
  navigate.mockClear();
  stopEditing.mockClear();
});

describe('recording a contact', () => {
  async function aStop() {
    show(<FieldContactCreateScreen />);
    await screen.findByRole('radiogroup', { name: /^Kind of contact/ });
    await choose(/^Kind of contact/, 'Motor vehicle stop');
    await userEvent.click(screen.getByRole('button', { name: 'Choose the place' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a vehicle not in the index' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Plate seen' }), 'ABC123');
  }

  it('asks which of two times only of a time that happens twice', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-11-01T07:30:00Z') });
    try {
      show(<FieldContactCreateScreen />);
      const began = await screen.findByLabelText('Began, date');
      expect(began).toHaveValue('2026-11-01');
      expect(screen.getByText(/that time happens twice/)).toBeInTheDocument();
      fireEvent.change(began, { target: { value: '2026-10-31' } });
      expect(screen.queryByText(/that time happens twice/)).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('puts the driver in the vehicle when a contact already entered is made a stop', async () => {
    show(<FieldContactCreateScreen />);
    await screen.findByRole('radiogroup', { name: /^Kind of contact/ });
    await choose(/^Kind of contact/, 'Detention');
    await userEvent.click(screen.getByRole('button', { name: 'Choose the place' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a vehicle not in the index' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Plate seen' }), 'ABC123');
    await userEvent.click(screen.getByRole('button', { name: 'Add a person not identified' }));
    await userEvent.type(screen.getByRole('textbox', { name: /^Description at the time/ }), 'Red cap');
    await choose(/^Kind of contact/, 'Motor vehicle stop');
    await userEvent.click(screen.getByRole('button', { name: /Save as draft/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(server.sent[0]?.body).toMatchObject({ details: { persons: [{ role: 'Driver', vehicleNumber: 1 }] } });
  });

  it('creates it, then saves the answers and submits it under one lock, each on the version before', async () => {
    await aStop();
    await choose('Reason for the stop', 'MOVING words');
    await userEvent.click(screen.getByRole('button', { name: 'Save and submit' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(steps()).toEqual(['POST /', 'POST /lock', 'PUT /stop-data', 'POST /submit', 'DELETE /lock']);
    expect(server.sent[0]?.body).toMatchObject({
      details: { kind: 'MotorVehicleStop', locationId: 'l1', reasonId: null },
    });
    expect(server.sent[2]?.body).toMatchObject({ expectedVersion: 'v1', stopData: { reason: 'MOVING' } });
    expect(server.sent[3]?.body).toEqual({ expectedVersion: 'v3' });
  });

  it('sends only the contact when it is kept as a draft with no question answered', async () => {
    await aStop();
    await userEvent.click(screen.getByRole('button', { name: /Save as draft/ }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(steps()).toEqual(['POST /']);
  });

  it('goes on with the draft it made when the answers are refused, and lets the lock go', async () => {
    server.refuse['PUT /stop-data'] = [invalid({ 'StopData.Reason': ['Not one of the state’s reasons.'] })];
    await aStop();
    await choose('Reason for the stop', 'MOVING words');
    await userEvent.click(screen.getByRole('button', { name: 'Save and submit' }));
    expect(await screen.findByText(/#70010 is saved as a draft, but not all of it/)).toBeInTheDocument();
    expect(screen.getByRole('radiogroup', { name: 'Reason for the stop' })).toBeInvalid();
    expect(navigate).not.toHaveBeenCalled();
    expect(steps().at(-1)).toBe('DELETE /lock');

    server.sent = [];
    await choose('Reason for the stop', 'LAW words');
    await userEvent.click(screen.getByRole('button', { name: 'Save and submit' }));
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    expect(steps()).toEqual(['POST /lock', 'PUT /', 'PUT /stop-data', 'POST /submit', 'DELETE /lock']);
  });

  it('goes on from the last step saved, however often the answers are refused', async () => {
    const refused = () => invalid({ 'StopData.Reason': ['Not one of the state’s reasons.'] });
    server.refuse['PUT /stop-data'] = [refused(), refused()];
    await aStop();
    await choose('Reason for the stop', 'MOVING words');
    const press = () => userEvent.click(screen.getByRole('button', { name: 'Save and submit' }));
    await press();
    await screen.findByText(/#70010 is saved as a draft/);
    await press();
    await waitFor(() => expect(steps().filter((s) => s === 'DELETE /lock')).toHaveLength(2));
    await press();
    await waitFor(() => expect(navigate).toHaveBeenCalled());
    // The contact's version after each save of it: the server refuses any older one.
    const answered = server.sent.filter((s) => s.step === 'PUT /stop-data').map((s) => s.body.expectedVersion);
    const contacts = server.sent.filter((s) => s.step === 'PUT /').map((s) => s.body.expectedVersion);
    expect(contacts[0]).toBe('v1');
    expect(contacts[1]).toBe(answered[1]);
    expect(steps().filter((s) => s === 'POST /')).toHaveLength(1);
  });

  it('opens the contact’s page when only the submit is refused: everything is saved there', async () => {
    server.refuse['POST /submit'] = [incomplete()];
    await aStop();
    await userEvent.click(screen.getByRole('button', { name: 'Save and submit' }));
    await waitFor(() =>
      expect(navigate).toHaveBeenCalledWith({ to: '/field-contacts/$contactId', params: { contactId: 'c1' } }),
    );
  });
});

describe('changing a contact', () => {
  const stop = contact({
    kind: 'MotorVehicleStop',
    status: 'Submitted',
    reasonId: null,
    vehicles: [{ lineId: 'v', plateNumber: 'ABC123' }] as never,
    stopData: { answers: { reason: 'LAW', searched: false }, textWithheld: false } as never,
  });
  function edit(c: FieldContact) {
    server.contact = c;
    server.version = 1; // the contact stands at v1
    show(
      <FieldContactEditor
        contact={c}
        settings={settings as never}
        options={contactOptions(stopOptions)}
        header={(notices) => notices}
        view={null}
      />,
    );
  }
  const save = () => userEvent.click(screen.getByRole('button', { name: 'Save' }));

  it('sends only what changed: the answers alone, or the contact alone', async () => {
    edit(stop);
    await choose('Reason for the stop', 'MOVING words');
    await save();
    await waitFor(() => expect(stopEditing).toHaveBeenCalled());
    expect(server.sent).toEqual([
      {
        step: 'PUT /stop-data',
        body: {
          reason: null,
          expectedVersion: 'v1',
          stopData: expect.objectContaining({ reason: 'MOVING' }) as unknown,
        },
      },
    ]);
  });

  it('saves the answers first when a submitted stop would be incomplete between the two', async () => {
    server.refuse['PUT /'] = [incomplete()];
    edit(stop);
    await choose('Was a search made?', 'Yes');
    await userEvent.type(screen.getByRole('textbox', { name: 'Legal basis' }), 'Smell of marijuana.');
    await save();
    await waitFor(() => expect(stopEditing).toHaveBeenCalled());
    expect(steps()).toEqual(['PUT /', 'PUT /stop-data', 'PUT /']);
    expect(server.sent[1]?.body).toMatchObject({ expectedVersion: 'v1' });
    expect(server.sent[2]?.body).toMatchObject({ expectedVersion: 'v2' });
  });

  it('saves a new search in three steps when its basis, the answers and the action each need the other', async () => {
    server.refuse['PUT /'] = [incomplete()];
    server.refuse['PUT /stop-data'] = [incomplete()];
    edit(stop);
    await choose('Was a search made?', 'Yes');
    await userEvent.click(screen.getByRole('checkbox', { name: 'Released' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Legal basis' }), 'Smell of marijuana.');
    await save();
    await waitFor(() => expect(stopEditing).toHaveBeenCalled());
    expect(steps()).toEqual(['PUT /', 'PUT /stop-data', 'PUT /', 'PUT /stop-data', 'PUT /']);
    const basisFirst = server.sent[2]?.body.details as { actions: unknown[]; legalBasis: string };
    expect(basisFirst).toMatchObject({ legalBasis: 'Matched a description.Smell of marijuana.', actions: [] });
    expect(server.sent[4]?.body).toMatchObject({ expectedVersion: 'v3', details: { actions: [{ actionId: 'a2' }] } });
  });

  it('offers no change the server would refuse: a submitted contact made a stop, or withheld words taken off', () => {
    const line = { role: 'Contacted', snapshot: { displayName: 'Doe, Jo' } };
    edit(
      contact({
        status: 'Submitted',
        textWithheld: true,
        locationDetail: 'By [name withheld]',
        persons: [
          { ...line, lineId: 'p1', nameId: 'n1' },
          { ...line, lineId: 'p2', nameId: 'n2', descriptionWithheld: true, descriptionAtTime: 'With [name withheld]' },
        ] as never,
        vehicles: [{ lineId: 'v1', description: 'Of [name withheld]', descriptionWithheld: true }] as never,
      }),
    );
    expect(screen.queryByRole('radio', { name: 'Motor vehicle stop' })).toBeNull();
    expect(screen.getByRole('radio', { name: 'Observation' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Where exactly' })).toHaveAttribute('readonly');
    expect(screen.getAllByRole('button', { name: /^Remove/ }).map((b) => b.textContent)).toEqual(['Remove person 1']);
  });

  it('says it is saved when only the read after it fails', async () => {
    edit(stop);
    await choose('Reason for the stop', 'MOVING words');
    server.contact = undefined; // the read answers nothing, which is an error
    await save();
    expect(await screen.findByText('Changes saved.')).toBeInTheDocument();
    expect(screen.queryByText(/Part of your changes/)).toBeNull();
    expect(stopEditing).toHaveBeenCalled();
  });

  it('lets a blank basis be typed where another text is shown in part, and is offered without location.read', async () => {
    permissions = permissions.filter((p) => p !== 'location.read');
    edit(
      contact({ textWithheld: true, narrative: 'Spoke to [name withheld]', legalBasis: null, vehicles: stop.vehicles }),
    );
    expect(screen.getByRole('textbox', { name: 'Narrative' })).toHaveAttribute('readonly');
    expect(screen.getByRole('textbox', { name: 'Legal basis' })).not.toHaveAttribute('readonly');
    expect(screen.getByRole('button', { name: 'Save' })).toHaveAttribute('data-may-edit', 'true');
  });

  it('warns that a stop made another kind loses its stop data', async () => {
    edit(stop);
    expect(screen.queryByText(/loses its stop data/)).toBeNull();
    await choose(/^Kind of contact/, 'Detention');
    expect(screen.getByText(/loses its stop data/)).toBeInTheDocument();
  });

  it('keeps the rest typed when one half is refused, and says a part was saved', async () => {
    server.refuse['PUT /stop-data'] = [invalid({ 'StopData.Reason': ['Not one of the state’s reasons.'] })];
    edit(stop);
    await choose('Reason for the stop', 'MOVING words');
    await userEvent.type(screen.getByRole('textbox', { name: 'Narrative' }), 'Stopped on Main.');
    await save();
    expect(await screen.findByText(/Part of your changes was saved/)).toBeInTheDocument();
    expect(
      within(screen.getByRole('radiogroup', { name: 'Reason for the stop' })).getByRole('radio', {
        name: 'MOVING words',
      }),
    ).toBeChecked();
    expect(stopEditing).not.toHaveBeenCalled();
  });

  it('asks why a reviewed contact changes before it sends anything', async () => {
    edit(
      contact({
        isReviewed: true,
        status: 'Submitted',
        vehicles: stop.vehicles,
        steps: { change: { allowed: true, needsReason: true } } as never,
      }),
    );
    await userEvent.type(screen.getByRole('textbox', { name: 'Narrative' }), 'Added later.');
    await save();
    expect(await screen.findByRole('alert')).toHaveTextContent('Say why the reviewed contact changes.');
    expect(server.sent).toEqual([]);
    await userEvent.type(screen.getByRole('textbox', { name: /^Reason for the change/ }), 'Left out');
    await save();
    await waitFor(() => expect(stopEditing).toHaveBeenCalled());
    expect(server.sent[0]?.body).toMatchObject({ reason: 'Left out' });
  });
});

it('has the marks at the top of a contact read again after a change, since a juvenile on it marks it', async () => {
  const client = new QueryClient();
  const marks = (type: string) => ['restrictions', type, 'c-1', 'marks'];
  for (const type of ['field-contacts', 'incidents'])
    client.setQueryData(marks(type), { categories: [], canRestrict: false });
  await contactsChanged(client);
  expect(client.getQueryState(marks('field-contacts'))?.isInvalidated).toBe(true);
  expect(client.getQueryState(marks('incidents'))?.isInvalidated).toBe(false);
});
