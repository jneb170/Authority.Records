// What recording and changing a contact sends, and in what order: the contact, a stop's answers and the submit are three
// requests, and one refused in between neither creates a second contact nor loses what was typed.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { FieldContact } from './api';
import { contact, contactOptions, stopOptions } from './testData';

type Sent = { step: string; body: Record<string, unknown> };
const server = vi.hoisted(() => ({
  sent: [] as Sent[],
  /** Refusals by step, each used once. */
  refuse: {} as Record<string, unknown[]>,
  version: 0,
  contact: undefined as unknown,
}));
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
    permissions: ['fieldcontact.read', 'fieldcontact.write', 'location.read', 'vehicle.read', 'name.read'],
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
  LockBanner: ({ form }: { form: string }) => (
    <button type="submit" form={form}>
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
  navigate.mockClear();
  stopEditing.mockClear();
});

describe('recording a contact', () => {
  async function aStop() {
    show(<FieldContactCreateScreen />);
    await screen.findByRole('radiogroup', { name: /^Kind of contact/ });
    await choose(/^Kind of contact/, 'Motor vehicle stop');
    await userEvent.click(screen.getByRole('button', { name: 'Choose the place' }));
    await userEvent.click(screen.getByRole('button', { name: 'Add a vehicle by plate or description' }));
    await userEvent.type(screen.getByRole('textbox', { name: 'Plate seen' }), 'ABC123');
  }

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
      <FieldContactEditor contact={c} settings={settings as never} options={contactOptions(stopOptions)} view={null} />,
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
