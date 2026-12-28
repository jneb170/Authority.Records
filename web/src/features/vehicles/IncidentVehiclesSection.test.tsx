// The incident's Vehicles panel with the session and the API replaced: each entry shows the report's copy and facts, a
// pseudonym victim's name stays withheld, the stolen or recovered vehicles are said withheld without property.read
// (never shown as none), the report's state decides what is offered, and taking a vehicle off asks first.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { AgencySettings } from '../../api/agency';
import type { components } from '../../api/schema.gen';
import { recentForm, recentRecord } from '../../test/recentFields';
import type { ReportVehicle } from './api';

const user = {
  userId: 'me',
  permissions: ['vehicle.read', 'records.write', 'picklist.read', 'name.read'],
};
const unlinkVehicle = vi.fn();
let answer: { vehicles: ReportVehicle[]; propertyVehicles: unknown } = { vehicles: [], propertyVehicles: null };
// Plain functions, not spies, for the writes a test refuses: each call is recorded, each answer set by the test.
type Call = { name: string; args: unknown[] };
const calls: Call[] = [];
const answers: Record<string, ((...args: unknown[]) => Promise<unknown>) | undefined> = {};
const recorded =
  (name: string) =>
  (...args: unknown[]) => {
    calls.push({ name, args });
    return answers[name]?.(...args) ?? Promise.resolve(undefined);
  };
const callsOf = (name: string) => calls.filter((c) => c.name === name).map((c) => c.args);
const lists: Record<string, unknown[]> = {
  VehicleInvolvementRole: [{ id: 'r1', value: 'SUSPECT', label: 'Suspect vehicle' }],
  PropertyDescription: [{ id: 'd3', value: '03', label: 'Automobiles' }],
  PropertyInvolvementRole: [
    { id: 'pr7', value: '7', label: 'Stolen' },
    { id: 'pr5', value: '5', label: 'Recovered' },
  ],
};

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
  Link: ({ children }: { children: ReactNode }) => <a href="/app/vehicles">{children}</a>,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => user,
  hasPermission: (u: typeof user, p: string) => u.permissions.includes(p),
}));
vi.mock('../../api/lookups', async (original) => ({
  ...(await original<typeof import('../../api/lookups')>()),
  picklistQuery: (type: string) => ({
    queryKey: ['picklists', type],
    queryFn: () => Promise.resolve(lists[type] ?? []),
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentVehiclesQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'vehicles'],
    queryFn: () => Promise.resolve(answer),
  }),
  unlinkVehicle: (...args: unknown[]) => unlinkVehicle(...args) as unknown,
  vehicleQuery: (id: string) => ({
    queryKey: ['vehicles', 'detail', id],
    queryFn: () =>
      Promise.resolve({
        id,
        plates: [
          { id: 'p1', number: 'ABC1234', stateCode: 'TX', stateLabel: 'Texas', isCurrent: true, isRemoved: false },
        ],
      }),
  }),
  vehicleByNumber: recorded('vehicleByNumber'),
  saveVehicleFacts: recorded('saveVehicleFacts'),
  linkVehicle: recorded('linkVehicle'),
  createVehicleProperty: recorded('createVehicleProperty'),
  linkVehicleProperty: recorded('linkVehicleProperty'),
}));

const { IncidentVehiclesSection } = await import('./IncidentVehiclesSection');
const { vehicleWithheldHint } = await import('../../components/PseudonymNote');

const settings = { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } as AgencySettings;
const incident = (status: string) =>
  ({
    id: 'inc-1',
    status,
    isDeleted: false,
    isVoided: false,
    reviewStatus: null,
    occurredOn: null,
    occurredOnTimeZoneId: null,
  }) as unknown as components['schemas']['IncidentDto'];

const entry = {
  involvementId: 'inv-1',
  vehicleId: 'veh-1',
  vehicleRecordNumber: 4,
  vehicleNumber: 2,
  roleId: 'r1',
  roleValue: 'SUSPECT',
  roleLabel: 'Suspect vehicle',
  sequenceNumber: 1,
  involvedOn: '2026-11-20T00:00:00',
  vinState: 'Known',
  vin: '1HGCM82633A004352',
  vinWarnings: [],
  modelYear: 2003,
  makeCode: 'HOND',
  makeLabel: 'Honda',
  modelCode: null,
  model: 'Accord',
  styleCode: null,
  styleLabel: null,
  primaryColorCode: 'BLU',
  primaryColorLabel: 'Blue',
  secondaryColorCode: null,
  secondaryColorLabel: null,
  vehicleTypeCode: null,
  vehicleTypeLabel: null,
  ownerAppliedNumberAsMarked: null,
  features: null,
  plateId: 'p1',
  plateNumber: 'ABC1234',
  plateStateCode: 'TX',
  plateExpiryYear: null,
  plateIsNonExpiring: false,
  plateTypeCode: null,
  driverNameId: null,
  driverWithheld: true,
  driverPseudonym: 'Jane Roe',
  ownerNameId: null,
  ownerWithheld: false,
  ownerPseudonym: null,
  isCommercial: true,
  carriesHazardousMaterial: false,
  damage: 'Front bumper',
  remarks: null,
  textWithheld: false,
  copiedAtUtc: null,
  incidentVersion: 'iv-1',
} as unknown as ReportVehicle;

function show(status = 'Open', rows = false, startWith?: ReturnType<typeof recentRecord>) {
  const recent = recentForm();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  rowsStart.open = !rows;
  const ui = (editing: boolean) => (
    <QueryClientProvider client={client}>
      <h2 id="sec-vehicles">Vehicles</h2>
      <IncidentVehiclesSection
        incident={incident(status)}
        settings={settings}
        headingId="sec-vehicles"
        takesRecent={editing}
        startAdding={startWith !== undefined}
        startWith={startWith}
      />
    </QueryClientProvider>
  );
  const view = render(ui(!rows), { wrapper: ({ children }) => recent.around(children) });
  return { ...view, recent, withEditing: (editing: boolean) => view.rerender(ui(editing)) };
}

describe('IncidentVehiclesSection', () => {
  beforeEach(() => {
    calls.length = 0;
    for (const k of Object.keys(answers)) answers[k] = undefined;
    answers.vehicleByNumber = () =>
      Promise.resolve({
        id: 'veh-9',
        recordNumber: 9,
        modelYear: 2019,
        makeLabel: 'Ford',
        model: 'F-150',
        plates: [],
        isIdentified: true,
      });
    answer = { vehicles: [entry], propertyVehicles: null };
    user.permissions = ['vehicle.read', 'records.write', 'picklist.read', 'name.read'];
    unlinkVehicle.mockReset();
  });

  it('shows the report’s copy and facts, keeps a pseudonym victim withheld, and passes axe', async () => {
    const { container } = show();
    const card = (await screen.findByRole('heading', { name: 'Vehicle 2: 2003 Honda Accord' })).closest('li');
    if (!card) throw new Error('No entry card');
    expect(within(card).getByText('Suspect vehicle')).toBeInTheDocument();
    expect(within(card).getByText('ABC1234 (TX)')).toBeInTheDocument();
    expect(within(card).getByText('Jane Roe (pseudonym)')).toHaveClass('standIn');
    expect(within(card).getByText('Commercial vehicle')).toBeInTheDocument();
    expect(within(card).getByText('Front bumper')).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('says the stolen or recovered vehicles are withheld without property.read, and offers no property step', async () => {
    show();
    expect(await screen.findByText(/Stolen or recovered vehicles are withheld/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a vehicle' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a stolen or recovered vehicle' })).not.toBeInTheDocument();
  });

  it('offers no refresh on a closed report and nothing on an archived one but a recovery as property', async () => {
    const { unmount } = show('Closed');
    await screen.findByRole('heading', { name: /Vehicle 2/ });
    expect(screen.queryByRole('button', { name: /Refresh/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Take off the report' })).toBeInTheDocument();
    unmount();
    user.permissions = [...user.permissions, 'property.read', 'property.write'];
    show('Archived');
    await screen.findByRole('heading', { name: /Vehicle 2/ });
    expect(screen.queryByRole('button', { name: 'Take off the report' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Add a vehicle' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a stolen or recovered vehicle' })).toBeInTheDocument();
  });

  it('offers no facts edit or refresh for a vehicle the reader cannot see (record number 0)', async () => {
    answer = { vehicles: [{ ...entry, vehicleRecordNumber: 0 } as ReportVehicle], propertyVehicles: null };
    show();
    await screen.findByRole('heading', { name: /Vehicle 2/ });
    expect(screen.queryByRole('button', { name: /^Edit the facts/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Refresh/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Take off the report' })).toBeInTheDocument();
  });

  it('identifies no vehicle that leads back to a protected victim, and a save keeps the plate it did not show', async () => {
    const u = userEvent.setup();
    answer = {
      vehicles: [
        {
          ...entry,
          vehicleWithheld: true,
          vehicleId: null,
          vehicleRecordNumber: 0,
          vinState: 'Unknown',
          vin: null,
          plateId: null,
          plateNumber: null,
          plateStateCode: null,
        } as ReportVehicle,
      ],
      propertyVehicles: [
        {
          involvementId: 'inv-p',
          propertyItemId: null,
          vehicleId: null,
          vehicleWithheld: true,
          itemNumber: 3,
          roleId: 'r',
          roleValue: 'Stolen',
          roleLabel: 'Stolen',
          isValueUnknown: false,
        },
      ],
    };
    const { container } = show();
    const card = (await screen.findByRole('heading', { name: 'Vehicle 2: 2003 Honda Accord' })).closest('li');
    if (!card) throw new Error('No entry card');
    expect(within(card).getAllByText('Withheld')).toHaveLength(2);
    expect(within(card).queryByText('None seen')).not.toBeInTheDocument();
    expect(screen.queryByRole('link')).not.toBeInTheDocument();
    expect(screen.getByText('Its record is withheld from you.')).toBeInTheDocument();
    // What it looks like can still be brought up to date, as the property section offers.
    expect(screen.getByRole('button', { name: /Refresh/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await u.click(screen.getByRole('button', { name: /^Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByRole('textbox', { name: 'Plate seen' })).toHaveValue('Withheld');
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(1));
    expect(callsOf('saveVehicleFacts')[0]?.[2]).toMatchObject({
      plateId: null,
      noPlateSeen: false,
      plateWithheld: true,
    });
  });

  it('still says the plate came withheld once a later read shows it, so the save does not take it off the report', async () => {
    const u = userEvent.setup();
    answer = {
      vehicles: [
        { ...entry, vehicleWithheld: true, vehicleId: null, vehicleRecordNumber: 0, plateId: null } as ReportVehicle,
      ],
      propertyVehicles: null,
    };
    show();
    await u.click(await screen.findByRole('button', { name: /^Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    // What tied it to the victim is gone; the first save, which fails, reads the vehicles again.
    answer = { vehicles: [entry as ReportVehicle], propertyVehicles: null };
    answers.saveVehicleFacts = () => Promise.reject(new Error('Offline'));
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(1));
    await screen.findByText('1HGCM82633A004352');
    answers.saveVehicleFacts = undefined;
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(2));
    expect(callsOf('saveVehicleFacts')[1]?.[2]).toMatchObject({
      plateId: null,
      noPlateSeen: false,
      plateWithheld: true,
    });
  });

  it('keeps a protected victim’s vehicle in that role for a user it is withheld from, and lets them change the date', async () => {
    const u = userEvent.setup();
    const victims = { ...entry, vehicleWithheld: true, vehicleId: null, vehicleRecordNumber: 0, plateId: null };
    answer = {
      vehicles: [{ ...victims, roleValue: 'VictimVehicle', roleLabel: 'Victim Vehicle' } as ReportVehicle],
      propertyVehicles: [],
    };
    show();
    await u.click(await screen.findByRole('button', { name: 'Change role or date' }));
    expect(screen.queryByRole('button', { name: 'Take off the report' })).not.toBeInTheDocument();
    const dialog = await screen.findByRole('dialog');
    const role = within(dialog).getByRole('textbox', { name: 'Role on this report' });
    expect(role).toHaveValue('Victim Vehicle');
    expect(role).toHaveAttribute('readonly');
    expect(within(dialog).getByLabelText('Date')).toBeEnabled();
  });

  it('takes a vehicle off the report only once the user confirms', async () => {
    const u = userEvent.setup();
    unlinkVehicle.mockResolvedValue(undefined);
    show();
    await u.click(await screen.findByRole('button', { name: 'Take off the report' }));
    expect(unlinkVehicle).not.toHaveBeenCalled();
    await u.click(screen.getByRole('button', { name: 'Take off' }));
    await waitFor(() => expect(unlinkVehicle).toHaveBeenCalledWith('inc-1', 'inv-1'));
    expect(await screen.findByText('Vehicle 2 taken off the report as Suspect vehicle.')).toBeInTheDocument();
  });

  it('sends a withheld driver back as none, so the server keeps them, and the plate seen as it is', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    expect(within(dialog).getByText(/Jane Roe \(pseudonym\)\. The driver is a victim/)).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(1));
    expect(callsOf('saveVehicleFacts')[0]).toEqual([
      'inc-1',
      'inv-1',
      expect.objectContaining({
        driverNameId: null,
        driverWithheld: true,
        ownerWithheld: false,
        plateId: 'p1',
        noPlateSeen: false,
        isCommercial: true,
      }),
      'iv-1',
    ]);
  });

  it('sends the version of a newer read whose entry is unchanged, and the opened one once the entry has changed', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    // The report was saved meanwhile (a new version), but not this entry: the newer version goes, so it is not refused.
    answer = { vehicles: [{ ...entry, incidentVersion: 'iv-2' } as ReportVehicle], propertyVehicles: null };
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(1));
    expect(callsOf('saveVehicleFacts')[0]?.[3]).toBe('iv-2');
  });

  it('sends the version the form opened with once a pseudonym was withdrawn, so the server refuses the stale save', async () => {
    const u = userEvent.setup();
    show();
    await u.click(await screen.findByRole('button', { name: /^Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    // Withdrawn since: the driver is shown in full now, so the entry is not the one the form opened on.
    answer = {
      vehicles: [{ ...entry, driverWithheld: false, driverNameId: 'n1', incidentVersion: 'iv-3' } as ReportVehicle],
      propertyVehicles: null,
    };
    await u.click(within(dialog).getByRole('button', { name: 'Save facts' }));
    await waitFor(() => expect(callsOf('saveVehicleFacts')).toHaveLength(1));
    expect(callsOf('saveVehicleFacts')[0]?.[3]).toBe('iv-1');
    // Nor does it take the driver off where only their name record changed, which leaves the version as it was.
    expect(callsOf('saveVehicleFacts')[0]?.[2]).toMatchObject({ driverNameId: null, driverWithheld: true });
  });

  async function chooseByNumber(u: ReturnType<typeof userEvent.setup>, dialog: HTMLElement) {
    await u.click(within(dialog).getByRole('button', { name: /Find the vehicle by/ }));
    await u.click(screen.getByRole('option', { name: 'Record number' }));
    await u.type(within(dialog).getByRole('textbox', { name: /^Record number/ }), '9');
    await u.click(within(dialog).getByRole('button', { name: 'Find' }));
    await within(dialog).findByText('2019 Ford F-150');
  }

  async function choose(u: ReturnType<typeof userEvent.setup>, dialog: HTMLElement, label: RegExp, option: string) {
    await u.click(within(dialog).getByRole('button', { name: label }));
    await u.click(await screen.findByRole('option', { name: option }));
  }

  it('puts a vehicle on the report with no plate seen when the user says none was', async () => {
    const u = userEvent.setup();
    answers.linkVehicle = () => Promise.resolve({ involvementId: 'inv-2', linkedToExisting: false });
    show();
    await u.click(await screen.findByRole('button', { name: 'Add a vehicle' }));
    const dialog = await screen.findByRole('dialog');
    await chooseByNumber(u, dialog);
    await choose(u, dialog, /Role on this report/, 'Suspect vehicle');
    await choose(u, dialog, /Plate seen/, 'No plate seen');
    await u.click(within(dialog).getByRole('button', { name: 'Add to report' }));
    await waitFor(() => expect(callsOf('linkVehicle')).toHaveLength(1));
    expect(callsOf('linkVehicle')[0]).toEqual([
      'inc-1',
      expect.objectContaining({
        vehicleId: 'veh-9',
        roleId: 'r1',
        facts: expect.objectContaining({ plateId: null, noPlateSeen: true }) as unknown,
      }),
    ]);
  });

  describe('a vehicle from the Recent panel (roadmap 5.1)', () => {
    const truck = recentRecord('Vehicle', 'veh-9', '2019 Ford F-150', { recordNumber: 9 });

    it('opens the Add form with it, and is put on the report by the same request as one found there', async () => {
      const u = userEvent.setup();
      answers.linkVehicle = () => Promise.resolve({ involvementId: 'inv-2', linkedToExisting: false });
      const { recent } = show();
      await screen.findByRole('heading', { name: /Vehicle 2/ });
      const add = async (dialog: HTMLElement) => {
        await choose(u, dialog, /Role on this report/, 'Suspect vehicle');
        await u.click(within(dialog).getByRole('button', { name: 'Add to report' }));
        expect(await screen.findByText('Vehicle No. 9 put on the report.')).toBeInTheDocument();
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
      };
      await u.click(screen.getByRole('button', { name: 'Add a vehicle' }));
      const found = await screen.findByRole('dialog');
      await chooseByNumber(u, found);
      await add(found);

      recent.use(truck, 'Vehicles');
      const given = await screen.findByRole('dialog', { name: 'Add a vehicle to the report' });
      expect(given).toHaveTextContent('Vehicle: 2019 Ford F-150 · No. 9');
      await add(given);
      const [bySearch, fromRecent] = callsOf('linkVehicle');
      expect(fromRecent).toEqual(bySearch);
    });

    it('is not in the form that is opened next', async () => {
      const u = userEvent.setup();
      const { recent } = show();
      await screen.findByRole('heading', { name: /Vehicle 2/ });
      recent.use(truck, 'Vehicles');
      await u.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Cancel' }));
      await u.click(screen.getByRole('button', { name: 'Add a vehicle' }));
      expect(await screen.findByRole('dialog')).not.toHaveTextContent('2019 Ford F-150');
    });

    it('is taken only while the report is edited, by a user who may add one', async () => {
      const { recent, withEditing, unmount } = show('Open', true);
      await screen.findByRole('heading', { name: /Vehicle 2/ });
      expect(recent.offers('vehicle')).toEqual([]);
      withEditing(true);
      expect(recent.offers('vehicle')).toEqual(['Vehicles']);
      unmount();
      const archived = show('Archived');
      await screen.findByRole('heading', { name: /Vehicle 2/ });
      expect(archived.recent.offers('vehicle')).toEqual([]);
    });

    it('is in the form of a part that was folded and opens with it', async () => {
      show('Open', false, truck);
      expect(await screen.findByRole('dialog')).toHaveTextContent('2019 Ford F-150');
    });
  });

  describe('a stolen or recovered vehicle (D24)', () => {
    beforeEach(() => {
      user.permissions = [...user.permissions, 'property.read', 'property.write'];
    });

    it('uses again the item this report already lists for the vehicle, and makes none', async () => {
      const u = userEvent.setup();
      answer = {
        vehicles: [],
        propertyVehicles: [
          {
            involvementId: 'pi-1',
            propertyItemId: 'item-1',
            vehicleId: 'veh-9',
            itemNumber: 1,
            roleId: 'pr7',
            roleLabel: 'Stolen',
            roleValue: '7',
          },
        ],
      };
      answers.linkVehicleProperty = () => Promise.resolve({ involvementId: 'pi-2', linkedToExisting: false });
      show();
      await u.click(await screen.findByRole('button', { name: 'Add a stolen or recovered vehicle' }));
      const dialog = await screen.findByRole('dialog');
      await chooseByNumber(u, dialog);
      expect(within(dialog).getByText(/already lists the vehicle as property/)).toBeInTheDocument();
      await choose(u, dialog, /Stolen or recovered/, 'Recovered');
      await u.type(within(dialog).getByLabelText(/^Date recovered/), '2026-11-21');
      await u.click(within(dialog).getByRole('button', { name: 'Add to report' }));
      await waitFor(() => expect(callsOf('linkVehicleProperty')).toHaveLength(1));
      expect(callsOf('createVehicleProperty')).toEqual([]);
      expect(callsOf('linkVehicleProperty')[0]).toEqual([
        'inc-1',
        expect.objectContaining({ propertyItemId: 'item-1', roleId: 'pr5', involvedOn: '2026-11-21' }),
      ]);
    });

    it('makes the item for the vehicle, and a retry after a refused link links that item rather than make another', async () => {
      const u = userEvent.setup();
      answer = { vehicles: [], propertyVehicles: [] };
      answers.createVehicleProperty = () => Promise.resolve({ id: 'item-2', recordNumber: 12, crossReferences: [] });
      answers.linkVehicleProperty = () =>
        Promise.reject(
          new ApiProblem(422, {
            type: 'about:blank',
            title: 'Refused',
            status: 422,
            code: 'refused',
            detail: 'No.',
          } as never),
        );
      show();
      await u.click(await screen.findByRole('button', { name: 'Add a stolen or recovered vehicle' }));
      const dialog = await screen.findByRole('dialog');
      await chooseByNumber(u, dialog);
      await choose(u, dialog, /Property description/, '03 · Automobiles');
      await choose(u, dialog, /Stolen or recovered/, 'Stolen');
      await u.type(within(dialog).getByRole('textbox', { name: /^Value/ }), '18000');
      await u.click(within(dialog).getByRole('button', { name: 'Add to report' }));
      expect(await within(dialog).findByText(/Property item No\. 12 was made for the vehicle/)).toBeInTheDocument();
      answers.linkVehicleProperty = () => Promise.resolve({ involvementId: 'pi-3', linkedToExisting: false });
      await u.click(within(dialog).getByRole('button', { name: 'Add to report' }));
      await waitFor(() => expect(callsOf('linkVehicleProperty')).toHaveLength(2));
      // One item, made kept to the agency (api.ts), linked both times.
      expect(callsOf('createVehicleProperty')).toEqual([['veh-9', '03']]);
      for (const [, body] of callsOf('linkVehicleProperty'))
        expect(body).toMatchObject({
          propertyItemId: 'item-2',
          roleId: 'pr7',
          facts: { value: 18000, isValueUnknown: false },
        });
    });
  });
});

describe('the vehicles as short rows while the report is read (roadmap 4.13, D4)', () => {
  beforeEach(() => {
    answer = { vehicles: [entry], propertyVehicles: [] };
    user.permissions = ['vehicle.read', 'records.write', 'picklist.read', 'name.read'];
  });

  it('shows a closed row with the vehicle, its role and date, the plate and the color, and passes axe', async () => {
    const u = userEvent.setup();
    const { container } = show('Open', true);
    const row = (await screen.findByRole('heading', { level: 3, name: 'Vehicle 2: 2003 Honda Accord' })).closest('li');
    if (!row) throw new Error('No row');
    expect(within(row).getByText('Suspect vehicle')).toBeInTheDocument();
    expect(within(row).getByText('ABC1234 (TX)')).toBeInTheDocument();
    expect(within(row).getByText('Blue')).toBeInTheDocument();
    // The driver's withheld name never folds.
    expect(within(row).getByText('Driver: Jane Roe (pseudonym)')).toHaveClass('standIn');
    // Behind the one button: the terms and what may be done.
    expect(within(row).getAllByRole('button')).toHaveLength(1);
    expect(within(row).queryByText('Driver')).not.toBeInTheDocument();
    expect(within(row).queryByText('Front bumper')).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    await u.click(within(row).getByRole('button', { name: 'Open Vehicle 2: 2003 Honda Accord (Suspect vehicle)' }));
    expect(within(row).getByText('Jane Roe (pseudonym)')).toHaveClass('standIn');
    expect(within(row).getByText('Front bumper')).toBeInTheDocument();
    expect(within(row).getByRole('button', { name: /Edit the facts of vehicle 2/ })).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('keeps every warning on the closed row: a pseudonym to use, hazardous material, an accepted VIN warning', async () => {
    answer = {
      vehicles: [
        {
          ...entry,
          driverWithheld: false,
          driverNameId: null,
          driverPseudonym: null,
          ownerNameId: 'n1',
          ownerPseudonym: 'Jane Roe',
          carriesHazardousMaterial: true,
          vinWarnings: ['CheckDigit'],
        } as ReportVehicle,
      ],
      propertyVehicles: [],
    };
    show('Open', true);
    const row = (await screen.findByRole('heading', { level: 3, name: /^Vehicle 2/ })).closest('li');
    if (!row) throw new Error('No row');
    expect(row).toHaveTextContent('Owner: pseudonym on file, use Jane Roe on anything that leaves');
    expect(row).toHaveTextContent('Hazardous material');
    expect(row).toHaveTextContent(/VIN check: .*Accepted by override\./);
    expect(row).not.toHaveTextContent('Driver');
  });

  it('stays open once a dialog opened from it closes, and gives the focus back to its button', async () => {
    const u = userEvent.setup();
    // Opened while the report was edited; the lock then lapses.
    const { withEditing } = show('Open', false);
    await u.click(await screen.findByRole('button', { name: /Edit the facts of vehicle 2/ }));
    const dialog = await screen.findByRole('dialog');
    withEditing(false);
    await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(screen.getByRole('button', { name: /Edit the facts of vehicle 2/ })).toHaveFocus());
  });

  it('says on the closed row that a protected victim’s vehicle is withheld, and never its plate', async () => {
    answer = {
      vehicles: [
        {
          ...entry,
          vehicleWithheld: true,
          vehicleId: null,
          vehicleRecordNumber: 0,
          vinState: 'Unknown',
          vin: null,
          plateId: null,
          plateNumber: null,
          plateStateCode: null,
        } as ReportVehicle,
      ],
      propertyVehicles: [],
    };
    show('Open', true);
    const heading = await screen.findByRole('heading', { level: 3, name: /^Vehicle 2/ });
    const row = heading.closest('li');
    if (!row) throw new Error('No row');
    expect(within(row).getByText('Withheld')).toHaveClass('standIn');
    expect(within(row).getByText(vehicleWithheldHint)).toBeInTheDocument();
    expect(row).not.toHaveTextContent('ABC1234');
    // The vehicle's record is not linked from the row either.
    expect(within(heading).queryByRole('link')).not.toBeInTheDocument();
  });
});
