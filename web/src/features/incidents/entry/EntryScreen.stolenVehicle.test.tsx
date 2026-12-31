// The stolen vehicle page (roadmap 4.13, entry by type, "Stolen vehicle"): what stolenVehicle.ts cannot reach. The vehicle looked up by
// its plate or typed as new and saved in one request, what holds a save and where the focus goes, the questions about whoever took it,
// the duplicate question, and what a change of type keeps and does not save.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  Link: ({ children, to }: { children: ReactNode; to: string }) => <a href={`/app${to}`}>{children}</a>,
  Navigate: ({ to }: { to: string }) => <p>Sent to {to}</p>,
  useNavigate: () => () => Promise.resolve(),
  useBlocker: () => ({ status: 'idle' }),
}));
vi.mock('../../../auth/session', async (original) => ({
  ...(await original<typeof import('../../../auth/session')>()),
  useCurrentUser: () => ({ userId: 'me', permissions: [] }),
  hasPermission: (_: unknown, permission: string) => !lacking.includes(permission),
}));
vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({
    data: {
      timeZoneId: 'America/Chicago',
      timeDisplayFormat: '24h',
      ambiguousLocalTime: 'Ask',
      nonexistentLocalTime: 'Reject',
      state: 'TX',
      hotkeys: { save: 'Alt+S' },
      incidentReviewOn: true,
      nibrsReportsCargoTheft: true,
    },
  }),
}));

/** The permissions a test takes from the officer. */
let lacking: string[] = [];
const type = (over: Record<string, unknown>) => ({
  hint: '',
  group: 'Crime',
  kind: null as string | null,
  openParts: [],
  putsChargeOn: false,
  sentencesStartNarrative: true,
  charges: [] as unknown[],
  ...over,
});
const stolen = type({
  id: 't1',
  name: 'Stolen vehicle',
  pattern: 'StolenVehicle',
  putsChargeOn: true,
  charges: [
    {
      id: 'c-use',
      name: 'Unauthorized use of a vehicle',
      statute: 'PC 31.07',
      level: null,
      outsidePattern: false,
      nibrsCodes: ['240', '280'],
    },
  ],
});
const burglary = type({ id: 't2', name: 'Burglary', pattern: 'Burglary' });

const item = (value: string, label: string) => ({ id: `id-${value}`, value, label, isActive: true });
const picklists: Record<string, unknown[]> = {
  NameInvolvementRole: [
    item('Victim', 'Victim'),
    item('ReportingParty', 'Reporting Party / Complainant'),
    item('Suspect', 'Suspect'),
  ],
  PropertyDescription: [item('03', 'Automobiles'), item('06', 'Clothes/Furs')],
  PropertyInvolvementRole: [item('7', 'Stolen'), item('5', 'Recovered')],
  VehicleInvolvementRole: [item('VictimVehicle', 'Victim Vehicle')],
  VehicleType: [item('Automobile', 'Automobile'), item('Trailer', 'Trailer'), item('Other', 'Other')],
};
let roleLists: Record<string, unknown[]> = {};
const list = (codes: [string, string][]) => ({ codes: codes.map(([code, meaning]) => ({ code, meaning })) });
const codeLists = {
  attemptedCompleted: list([
    ['A', 'Attempted'],
    ['C', 'Completed'],
  ]),
  locationType: list([['20', 'Residence/Home']]),
  methodOfEntry: list([]),
  biasMotivation: list([['88', 'None']]),
  offenderSuspectedOfUsing: list([['N', 'Not Applicable']]),
  victimType: list([['I', 'Individual']]),
  offenses: [
    { code: '240', name: 'Motor Vehicle Theft' },
    { code: '23H', name: 'All Other Larceny' },
  ],
  rules: { cyberspaceLocationType: '58', organizationVictimTypes: ['B'] },
};
const onFile = {
  id: 'veh-1',
  recordNumber: 12,
  modelYear: 2019,
  makeCode: 'TOYT',
  makeLabel: 'Toyota',
  model: 'Camry',
  primaryColorCode: 'BLU',
  primaryColorLabel: 'Blue',
  vehicleTypeCode: 'Automobile' as string | null,
  currentPlateNumber: 'KST4821',
  currentPlateStateCode: 'TX',
  isIdentified: true,
};
let found = onFile;
/** The agency's charges, as the picker's search returns them: one of another offense than this page's. */
const catalog = [
  {
    id: 'c-mischief',
    offenseName: 'CRIMINAL MISCHIEF >=$100<$750',
    readableName: 'Criminal mischief $100 to $750',
    nibrsCandidateCodes: '290',
    ucrCode: '290',
  },
];
interface Body {
  chargeIds: string[];
  vehicles?: {
    vehicleId?: string;
    new?: { details: Record<string, unknown>; plate: Record<string, unknown> | null } & Record<string, unknown>;
    roles: { roleId: string }[];
  }[];
  property?: {
    vehicleRef?: string;
    new: { details: Record<string, unknown> };
    roles: { roleId: string; involvedOn?: string; facts: Record<string, unknown> }[];
  }[];
  offenses: { offenseCode: string; propertyLoss: string | null; details: Record<string, unknown> }[];
  narrative?: { text?: string } | null;
}
const sent: Body[] = [];
/** What the save answers instead of a saved report, once each. */
let refusals: ApiProblem[] = [];
const saved = { id: 'i1', recordNumber: 10101, details: { incidentNum: '26-004600', description: '' } };
const answer = (data: unknown) => Promise.resolve({ data });
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  unwrap: async (send: () => Promise<{ data: unknown }>) => (await send()).data,
  api: {
    GET: (path: string, init?: { params?: { path?: { type?: string } } }) => {
      if (path === '/api/v1/entry-types/for-entry') return answer({ types: [stolen, burglary] });
      if (path === '/api/v1/nibrs/code-lists') return answer(codeLists);
      if (path === '/api/v1/charges') return answer(catalog);
      if (path === '/api/v1/incidents/{id}') return answer(saved);
      if (path.startsWith('/api/v1/picklists')) {
        const asked = init?.params?.path?.type ?? '';
        return answer(roleLists[asked] ?? picklists[asked] ?? []);
      }
      return answer([]);
    },
    POST: async (path: string, init: { body: Body }) => {
      if (path === '/api/v1/incidents/start') {
        sent.push(structuredClone(init.body));
        const refusal = refusals.shift();
        if (refusal) throw refusal;
        return { data: { incident: saved, recordNumber: 10101, linked: [] } };
      }
      if (path === '/api/v1/vehicles/search/plate') return answer({ items: [found] });
      return answer({ items: [] });
    },
  },
}));
const { EntryScreen } = await import('./EntryScreen');

const mount = (typeId = 't1') =>
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <EntryScreen typeId={typeId} />
    </QueryClientProvider>,
  );
const user = userEvent.setup();
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const choose = async (question: string | RegExp, option: string | RegExp) =>
  user.click(within(await screen.findByRole('radiogroup', { name: question })).getByRole('radio', { name: option }));
const block = () => within(screen.getByRole('region', { name: 'For the state report' }));
const saveDraft = async (times = 1) => {
  await user.click(button(/^Save as draft/));
  await waitFor(() => expect(sent).toHaveLength(times));
  return sent[times - 1] as Body;
};
const lookUp = async () => {
  await user.type(await screen.findByRole('combobox', { name: 'Vehicle in the index' }), 'KST4821');
  await user.click(await screen.findByRole('option', { name: /2019 Toyota Camry/ }));
};
const typeNew = async (plate = '') => {
  if (plate) {
    await user.type(await screen.findByRole('combobox', { name: 'Vehicle in the index' }), plate);
    await screen.findByRole('option');
    // The list of what was found closes as the field is left.
    await user.tab();
  }
  await user.click(await screen.findByRole('button', { name: 'Enter it as a new vehicle' }));
};
const kindOf = async (kind: string) => {
  await user.click(await screen.findByRole('button', { name: /Kind of vehicle/ }));
  await user.click(await screen.findByRole('option', { name: kind }));
};
const changeTo = async (name: string) => {
  await user.click(button('Change type'));
  await user.click(await screen.findByRole('button', { name: new RegExp(`^${name}`) }));
  await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
};

beforeEach(() => {
  sent.length = 0;
  refusals = [];
  lacking = [];
  roleLists = {};
  found = onFile;
});

describe('the stolen vehicle page', () => {
  it('asks for the vehicle first, and saves one on file as the item that names it', async () => {
    const { container } = mount();
    expect(await screen.findByText(/put on by the type/)).toBeInTheDocument();
    const headings = await screen.findAllByRole('heading', { level: 2 });
    expect(headings[0]).toHaveTextContent('The vehicle');
    expect(screen.queryByRole('heading', { name: 'What was taken' })).not.toBeInTheDocument();
    await lookUp();
    expect(screen.getByText('2019 Toyota Camry · Blue').closest('[tabindex="-1"]')).toHaveFocus();
    expect(screen.queryByRole('button', { name: /Kind of vehicle/ })).not.toBeInTheDocument();
    expect(block().getByText('Motor Vehicle Theft (240)')).toBeInTheDocument();
    await choose('Did they take the vehicle?', 'Yes');
    await user.type(screen.getByRole('textbox', { name: 'Value of the vehicle, in dollars' }), '18500');
    expect(block().getByText(/The vehicle, stolen \(7\)/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);

    const body = await saveDraft();
    expect(body.vehicles).toEqual([{ ref: 'vehicle', vehicleId: 'veh-1', roles: [] }]);
    expect(body.property).toEqual([
      expect.objectContaining({
        vehicleRef: 'vehicle',
        new: expect.objectContaining({
          details: expect.objectContaining({ propertyDescriptionCode: '03' }) as unknown,
        }) as unknown,
        roles: [{ roleId: 'id-7', facts: { value: 18500, isValueUnknown: false } }],
      }),
    ]);
    expect(body.chargeIds).toEqual(['c-use']);
    expect(body.offenses).toEqual([
      expect.objectContaining({
        offenseCode: '240',
        details: expect.objectContaining({ attemptedCompleted: 'C' }) as unknown,
      }),
    ]);
  });

  it('carries the plate typed in the search to a new vehicle, and holds a save for its state and its kind', async () => {
    const { container } = mount();
    await typeNew('KST9999');
    const plate = screen.getByRole('textbox', { name: 'License plate' });
    expect(plate).toHaveValue('KST9999');
    await waitFor(() => expect(plate).toHaveFocus());
    expect(screen.queryByText('Choose what kind of vehicle it is.')).not.toBeInTheDocument();
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Choose what kind of vehicle it is.')).toBeInTheDocument();
    expect(sent).toHaveLength(0);
    // The first field with a problem, in the order of the page.
    await waitFor(() => expect(document.activeElement).toHaveAttribute('id', 'entry-vehicle-plateStateCode'));
    expect((await axe(container)).violations).toEqual([]);
    await user.click(screen.getByRole('checkbox', { name: 'State of the plate not known' }));
    await kindOf('Automobile');
    const body = await saveDraft();
    expect(body.vehicles?.[0]?.new).toMatchObject({
      details: { vehicleTypeCode: 'Automobile', vinState: 'Unknown' },
      plate: { number: 'KST9999', stateCode: null },
    });
    // Nobody has said that they took it: it is on the report in a role, and no property is.
    expect(body.vehicles?.[0]?.roles).toEqual([{ roleId: 'id-VictimVehicle' }]);
    expect(body.property).toEqual([]);
  });

  it('asks what a vehicle on file is where its record does not say, and files a trailer as another theft', async () => {
    found = { ...onFile, vehicleTypeCode: null };
    mount();
    await lookUp();
    await kindOf('Trailer');
    await choose('Did they take the vehicle?', 'Yes');
    expect(block().getByText('All Other Larceny (23H)')).toBeInTheDocument();
    expect(block().getByText(/not counted among stolen vehicles/)).toBeInTheDocument();
    expect(screen.getByText(/goes with a motor vehicle, so it is not put on for this one/)).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.property?.[0]?.vehicleRef).toBeUndefined();
    expect(body.property?.[0]?.new.details).toMatchObject({ propertyDescriptionCode: '78', make: 'Toyota' });
    expect(body.vehicles?.[0]?.roles).toEqual([{ roleId: 'id-VictimVehicle' }]);
    expect(body.offenses.map((o) => o.offenseCode)).toEqual(['23H']);
    // The type's charge is a motor vehicle's.
    expect(body.chargeIds).toEqual([]);
  });

  it('holds a submit, and no draft, for the motor of another kind of vehicle', async () => {
    mount();
    await typeNew();
    await kindOf('Other');
    await user.click(button('Save and submit'));
    const motor = await screen.findByRole('radiogroup', { name: 'Does it drive on land by its own motor?' });
    expect(motor).toHaveAccessibleDescription(/Answer this before the report is submitted\./);
    await waitFor(() => expect(motor.contains(document.activeElement)).toBe(true));
    expect(sent).toHaveLength(0);
    const body = await saveDraft();
    expect(body.offenses).toEqual([]);
  });

  it('holds a draft too where the motor is not answered and a value would be left out', async () => {
    mount();
    await typeNew();
    await kindOf('Other');
    await choose('Did they take the vehicle?', 'Yes');
    await user.type(screen.getByRole('textbox', { name: 'Value of the vehicle, in dollars' }), '900');
    await user.click(button(/^Save as draft/));
    const motor = await screen.findByRole('radiogroup', { name: 'Does it drive on land by its own motor?' });
    await waitFor(() =>
      expect(motor).toHaveAccessibleDescription(/the value and where it was found are saved with it/),
    );
    await waitFor(() => expect(motor.contains(document.activeElement)).toBe(true));
    expect(sent).toHaveLength(0);
    await choose('Does it drive on land by its own motor?', 'Yes');
    const body = await saveDraft();
    expect(body.property?.[0]?.roles).toEqual([{ roleId: 'id-7', facts: { value: 900, isValueUnknown: false } }]);
  });

  it('puts a charge of no offense of this page on any kind of vehicle, and fills in no offense', async () => {
    const own = stolen.charges;
    stolen.charges = [
      {
        id: 'c-own',
        name: 'Criminal mischief',
        statute: 'PC 28.03',
        level: null,
        outsidePattern: true,
        nibrsCodes: ['290'],
      },
    ];
    try {
      mount();
      await lookUp();
      expect(block().getByText('None filled in.')).toBeInTheDocument();
      expect(screen.queryByText(/so it is not put on for this one/)).not.toBeInTheDocument();
      const body = await saveDraft();
      expect(body.chargeIds).toEqual(['c-own']);
      expect(body.offenses).toEqual([]);
    } finally {
      stolen.charges = own;
    }
  });

  it('asks when and where it was found, and saves it as recovered too', async () => {
    mount();
    await lookUp();
    await choose('Did they take the vehicle?', 'Yes');
    await choose('Has it been found?', 'Yes');
    await user.click(button(/^Save as draft/));
    expect(await screen.findByText('Enter the date the vehicle was found.')).toBeInTheDocument();
    const day = screen.getByLabelText(/^Date it was found/);
    await waitFor(() => expect(day).toHaveFocus());
    await user.type(day, '2025-12-28');
    expect(block().getByText(/and recovered \(5\)/)).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.property?.[0]?.roles).toEqual([
      expect.objectContaining({ roleId: 'id-7' }),
      expect.objectContaining({ roleId: 'id-5', involvedOn: '2025-12-28' }),
    ]);
  });

  it('asks whoever they know of about permission, and files nothing after a Yes', async () => {
    mount();
    await lookUp();
    await choose('Did they take the vehicle?', 'Yes');
    expect(screen.queryByRole('radiogroup', { name: /ever have permission/ })).not.toBeInTheDocument();
    await choose('Do we know who did it?', 'We know who');
    await choose(/ever have permission/, 'Yes');
    expect(
      block().getByText(
        /The state report may not count this as a stolen vehicle\. Choose the offense in the NIBRS part/,
      ),
    ).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.offenses).toEqual([]);
    // The report still says what was taken.
    expect(body.property).toHaveLength(1);
  });

  it('says why nothing is saved where the agency has no role for the vehicle', async () => {
    roleLists = { VehicleInvolvementRole: [item('Other', 'Other')] };
    mount();
    await lookUp();
    await choose('Did they take the vehicle?', 'No');
    await user.click(button(/^Save as draft/));
    const why = await screen.findByText(/Nothing is saved yet: the agency’s list of vehicle roles has none/);
    await waitFor(() => expect(why).toHaveFocus());
    expect(sent).toHaveLength(0);
    await user.click(button('Choose another vehicle'));
    expect((await saveDraft()).vehicles).toBeUndefined();
  });

  it('offers no vehicle to somebody whose roles cannot put one on, and saves the report without it', async () => {
    lacking = [Permissions.vehicleRead];
    mount();
    expect(await screen.findByText(/Your roles don’t let you put a stolen vehicle on a report/)).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Vehicle in the index' })).not.toBeInTheDocument();
    expect((await saveDraft()).vehicles).toBeUndefined();
  });

  it('offers no new vehicle without the permission to add one', async () => {
    lacking = [Permissions.vehicleWrite];
    mount();
    expect(await screen.findByRole('combobox', { name: 'Vehicle in the index' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Enter it as a new vehicle' })).not.toBeInTheDocument();
  });

  it('writes the vehicle in the sentences by its colour, make and model, and never by its plate', async () => {
    mount();
    await lookUp();
    await choose('Did they take the vehicle?', 'Yes');
    const body = await saveDraft();
    expect(JSON.stringify(body.narrative ?? '')).not.toContain('KST');
    expect(JSON.stringify(body)).not.toContain('KST4821');
  });
});

describe('the question about a new vehicle', () => {
  const duplicate = (over: object = {}) =>
    new ApiProblem(409, {
      code: 'report.possible-duplicates',
      people: [],
      reports: [],
      property: [],
      vehicles: [
        {
          ref: 'vehicle',
          matches: [
            {
              vehicleId: 'veh-9',
              recordNumber: 9,
              modelYear: 2019,
              makeCode: 'TOYT',
              makeLabel: 'Toyota',
              model: 'Camry',
              primaryColorCode: null,
              primaryColorLabel: null,
              vehicleTypeCode: 'Automobile',
              currentPlate: null,
              otherPlates: [],
              otherVins: [],
              evidence: [],
              notices: [],
              strength: 3,
              score: 80,
            },
          ],
          blocked: false,
          reasonRequired: false,
          vinWarnings: [],
          ...over,
        },
      ],
    } as never);

  it('uses the vehicle on file in its place', async () => {
    refusals = [duplicate()];
    mount();
    await typeNew();
    await kindOf('Trailer');
    await saveDraft();
    await user.click(await screen.findByRole('button', { name: /^Use/ }));
    await user.click(button(/^Save/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.vehicles?.[0]).toMatchObject({ vehicleId: 'veh-9' });
    expect(sent[1]?.vehicles?.[0]?.new).toBeUndefined();
    // The one on file is an automobile, not a trailer: its offense goes on, and the type's charge with it.
    expect(sent[0]?.chargeIds).toEqual([]);
    expect(sent[1]?.offenses[0]?.offenseCode).toBe('240');
    expect(sent[1]?.chargeIds).toEqual(['c-use']);
  });

  it('files the offense of the vehicle on file, beside a charge of another offense added by hand', async () => {
    refusals = [duplicate()];
    mount();
    await typeNew();
    await kindOf('Trailer');
    // With the type's charge left off a trailer, this one stands alone: nothing is filled in while it does.
    const charges = screen.queryByRole('button', { name: /Charges$/ });
    if (charges) await user.click(charges);
    await user.type(await screen.findByRole('combobox', { name: 'Add an offense' }), 'mis');
    await user.click(await screen.findByRole('option', { name: /^Criminal mischief/ }));
    expect(block().getByText('None filled in.')).toBeInTheDocument();
    await saveDraft();
    await user.click(await screen.findByRole('button', { name: /^Use/ }));
    await user.click(button(/^Save the report|^Save/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[0]?.offenses).toEqual([]);
    expect([...(sent[1]?.chargeIds ?? [])].sort()).toEqual(['c-mischief', 'c-use']);
    expect(sent[1]?.offenses.map((o) => o.offenseCode)).toEqual(['240']);
  });

  /** The same question, where the vehicle on file is of this kind. */
  const duplicateOfKind = (vehicleTypeCode: string) => {
    const asked = duplicate();
    const [vehicle] = (asked.problem as unknown as { vehicles: { matches: Record<string, unknown>[] }[] }).vehicles;
    Object.assign(vehicle?.matches[0] ?? {}, { vehicleTypeCode });
    return asked;
  };

  it('fills in no offense where the vehicle on file takes the type’s charge off, and only one of another offense is left', async () => {
    refusals = [duplicateOfKind('Trailer')];
    mount();
    await typeNew();
    await kindOf('Automobile');
    const charges = screen.queryByRole('button', { name: /Charges$/ });
    if (charges) await user.click(charges);
    await user.type(await screen.findByRole('combobox', { name: 'Add an offense' }), 'mis');
    await user.click(await screen.findByRole('option', { name: /^Criminal mischief/ }));
    await saveDraft();
    await user.click(await screen.findByRole('button', { name: /^Use/ }));
    await user.click(button(/^Save the report|^Save/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[0]?.offenses.map((o) => o.offenseCode)).toEqual(['240']);
    expect(sent[1]?.chargeIds).toEqual(['c-mischief']);
    expect(sent[1]?.offenses).toEqual([]);
  });

  it('asks for the motor of the vehicle on file before the value typed is left out', async () => {
    refusals = [duplicateOfKind('Other')];
    mount();
    await typeNew();
    await kindOf('Automobile');
    await choose('Did they take the vehicle?', 'Yes');
    await user.type(screen.getByRole('textbox', { name: 'Value of the vehicle, in dollars' }), '900');
    await saveDraft();
    await user.click(await screen.findByRole('button', { name: /^Use/ }));
    await user.click(button(/^Save the report|^Save/));
    const motor = await screen.findByRole('radiogroup', { name: 'Does it drive on land by its own motor?' });
    expect(motor).toHaveAccessibleDescription(/the value and where it was found are saved with it/);
    await waitFor(() => expect(motor.contains(document.activeElement)).toBe(true));
    expect(sent).toHaveLength(1);
    await choose('Does it drive on land by its own motor?', 'No');
    const body = await saveDraft(2);
    expect(body.vehicles?.[0]).toMatchObject({ vehicleId: 'veh-9', roles: [{ roleId: 'id-VictimVehicle' }] });
    expect(body.property?.[0]?.roles).toEqual([{ roleId: 'id-7', facts: { value: 900, isValueUnknown: false } }]);
  });

  it('holds the save where the agency has no role for the vehicle on file', async () => {
    refusals = [duplicateOfKind('Trailer')];
    roleLists = { VehicleInvolvementRole: [] };
    mount();
    await typeNew();
    await kindOf('Automobile');
    await choose('Did they take the vehicle?', 'Yes');
    await saveDraft();
    await user.click(await screen.findByRole('button', { name: /^Use/ }));
    await user.click(button(/^Save the report|^Save/));
    const held = await screen.findByText(/vehicle roles has none for a victim’s vehicle/);
    await waitFor(() => expect(held).toHaveFocus());
    expect(sent).toHaveLength(1);
  });

  it('says that it is another vehicle and why, and why its VIN is right, where those are asked', async () => {
    refusals = [duplicate({ reasonRequired: true, vinWarnings: ['CHECK_DIGIT'] })];
    mount();
    await typeNew();
    await kindOf('Automobile');
    await saveDraft();
    await user.click(await screen.findByRole('checkbox', { name: /^Not the same: the vehicle is another vehicle/ }));
    await user.click(button(/^Save the report|^Save/));
    expect(await screen.findByText('Your agency asks for the reason.')).toBeInTheDocument();
    expect(screen.getByText('Say why the VIN is right, or go back and correct it.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    await user.type(screen.getByRole('textbox', { name: /How you know it is another vehicle/ }), 'Two owners');
    await user.type(screen.getByRole('textbox', { name: /Why the VIN is right/ }), 'Read twice');
    await user.click(button(/^Save the report|^Save/));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]?.vehicles?.[0]?.new).toMatchObject({
      reviewedMatchVehicleIds: ['veh-9'],
      notDuplicateReason: 'Two owners',
      vinOverrideReason: 'Read twice',
    });
  });
});

describe('"Change type" from a stolen vehicle', () => {
  it('keeps the vehicle on the page, says so, and saves none of it', async () => {
    mount();
    await lookUp();
    await choose('Did they take the vehicle?', 'Yes');
    await changeTo('Burglary');
    expect(screen.queryByRole('heading', { name: 'The vehicle' })).not.toBeInTheDocument();
    expect(
      screen.getByText(/The stolen vehicle, and what you answered about it, is kept on this page/),
    ).toBeInTheDocument();
    const body = await saveDraft();
    expect(body.vehicles).toBeUndefined();
    expect(body.property).toEqual([]);
  });
});
