// The report's facts about a property item carry the incident's version the entry was read with when the form opened
// (roadmap 1.27 follow-up): a form opened while a victim's pseudonym was in force shows the remarks screened, and once the
// pseudonym is withdrawn the incident's version moves, so the server refuses the save rather than saving that copy.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import type { Incident } from '../incidents/api';
import type { ReportProperty } from './api';

const state = vi.hoisted(() => ({ entries: [] as unknown[] }));
const saveReportFacts = vi.fn();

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
  Link: ({ children }: { children: ReactNode }) => <a href="/app/x">{children}</a>,
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  useCurrentUser: () => ({
    userId: 'me',
    permissions: ['records.read', 'records.write', 'property.read', 'picklist.read'],
    roles: [],
  }),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  incidentPropertyQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'property'],
    queryFn: () => Promise.resolve(state.entries),
  }),
  picklistQuery: (type: string) => ({ queryKey: ['picklist', type], queryFn: () => Promise.resolve([]) }),
  saveReportFacts: (...a: unknown[]) => saveReportFacts(...a),
}));

const { IncidentPropertySection } = await import('./IncidentPropertySection');
const { vehicleWithheldHint } = await import('../../components/PseudonymNote');

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Ctrl+S', release: 'Escape' },
} as AgencySettings;
const incident = {
  id: 'inc-1',
  recordNumber: 41,
  status: 'Open',
  reviewStatus: 'NotRequired',
  isDeleted: false,
  isVoided: false,
} as Incident;

const entry = (over: Partial<ReportProperty> = {}) =>
  ({
    involvementId: 'inv-1',
    propertyItemId: 'item-1',
    itemRecordNumber: 7,
    itemNumber: 1,
    roleId: 'role-stolen',
    roleValue: '7',
    roleLabel: 'Stolen',
    nibrsLossType: '7',
    sequenceNumber: 1,
    involvedOn: null,
    propertyDescriptionCode: '13',
    propertyDescriptionLabel: 'Firearms',
    isIdentifiable: true,
    serialNumberState: 'Unknown',
    quantity: 1,
    value: 400,
    isValueUnknown: false,
    valueSourceId: null,
    locationId: null,
    ownerNameId: null,
    remarks: 'Taken from [A.B.]’s truck.',
    remarksWithheld: true,
    drugLines: [],
    copiedAtUtc: '2026-12-01T10:00:00Z',
    serialWithheld: false,
    incidentVersion: 'ver-1',
    ...over,
  }) as unknown as ReportProperty;

it('sends the version the facts form opened with once a newer read shows the entry changed, as a withdrawal does', async () => {
  state.entries = [entry()];
  saveReportFacts.mockRejectedValueOnce(
    new ApiProblem(409, {
      code: 'concurrency',
      status: 409,
      detail: 'This incident was changed after you opened it. Reload it to see the changes, then make yours again.',
    }),
  );
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  await userEvent.click(await screen.findByRole('button', { name: /Edit the facts/ }));
  // The pseudonym is withdrawn meanwhile: the entry is read again, in full, with the incident's newer version.
  state.entries = [
    entry({ remarks: 'Taken from Alma Pseudovictim’s truck.', remarksWithheld: false, incidentVersion: 'ver-2' }),
  ];
  await client.refetchQueries();
  await userEvent.click(screen.getByRole('button', { name: 'Save the facts' }));

  expect(saveReportFacts).toHaveBeenCalledTimes(1);
  const [incidentId, involvementId, facts, expectedVersion] = saveReportFacts.mock.calls[0] ?? [];
  expect([incidentId, involvementId, expectedVersion]).toEqual(['inc-1', 'inv-1', 'ver-1']);
  expect(facts).toMatchObject({ remarks: 'Taken from [A.B.]’s truck.' });
  expect(await screen.findByText(/This incident was changed after you opened it/)).toBeInTheDocument();
});

it('still says the owner came withheld once a newer read shows them, so the save does not take them off the report', async () => {
  state.entries = [entry({ ownerWithheld: true, ownerPseudonym: 'A.B.' })];
  saveReportFacts.mockReset().mockResolvedValueOnce(undefined);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  await userEvent.click(await screen.findByRole('button', { name: /Edit the facts/ }));
  // The owner's name record was corrected meanwhile and is no longer the victim's, which leaves the incident's version as it was.
  state.entries = [entry({ ownerNameId: 'n1' })];
  await userEvent.click(screen.getByRole('button', { name: 'Save the facts' }));

  await waitFor(() => expect(saveReportFacts).toHaveBeenCalledTimes(1));
  expect(saveReportFacts.mock.calls[0]?.[2]).toMatchObject({ ownerNameId: null, ownerWithheld: true });
});

it('reads the entry again on save and sends its newer incident version while it is as the form opened on it', async () => {
  // Another user's save of the report moves the incident's version but leaves the entry as it was: the form, whose list
  // has not been read again since, is not refused for it.
  state.entries = [entry()];
  saveReportFacts.mockReset().mockResolvedValueOnce(undefined);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  await userEvent.click(await screen.findByRole('button', { name: /Edit the facts/ }));
  state.entries = [entry({ incidentVersion: 'ver-2' })];
  await userEvent.click(screen.getByRole('button', { name: 'Save the facts' }));

  await waitFor(() => expect(saveReportFacts).toHaveBeenCalledTimes(1));
  expect(saveReportFacts.mock.calls[0]?.[3]).toBe('ver-2');
});

it('says once that the property actions add or change linked records, and says nothing where none is offered', async () => {
  state.entries = [entry()];
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const { unmount } = render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  expect(await screen.findAllByText(/add or change linked records. They do not need Modify/i)).toHaveLength(1);
  unmount();
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection
        incident={{ ...incident, isVoided: true }}
        settings={settings}
        headingId="sec-property"
      />
    </QueryClientProvider>,
  );
  await screen.findByText(/voided/);
  expect(screen.queryByText(/add or change linked records/i)).not.toBeInTheDocument();
});

it('names no item, serial or record of a vehicle that leads back to a protected victim', async () => {
  state.entries = [
    entry({ propertyItemId: null, itemRecordNumber: 0, itemWithheld: true, propertyDescriptionLabel: 'Automobiles' }),
  ];
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>,
  );
  expect(await screen.findByText(vehicleWithheldHint)).toBeInTheDocument();
  expect(screen.getByText('Withheld')).toBeInTheDocument();
  expect(screen.queryByRole('link', { name: /Open property item/ })).not.toBeInTheDocument();
});

describe('the property as short rows while the report is read (roadmap 4.13, D4)', () => {
  beforeEach(() => {
    rowsStart.open = false;
  });
  afterEach(() => {
    rowsStart.open = true;
  });
  const show = () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
      </QueryClientProvider>,
    );
  };
  const rowOf = async (name: string | RegExp) => {
    const row = (await screen.findByRole('heading', { level: 3, name })).closest('li');
    if (!row) throw new Error('No row');
    return row;
  };

  it('shows a closed row with the item, its role and value, and opens to what the card holds', async () => {
    state.entries = [
      entry({ serialNumberState: 'Known', serialNumberAsMarked: 'SN-778', remarks: 'In the glove box.' }),
    ];
    show();
    const row = await rowOf('Item 1: Firearms');
    expect(row).toHaveTextContent('Stolen');
    expect(row).toHaveTextContent('SN-778');
    expect(row).toHaveTextContent('$400');
    expect(row.querySelectorAll('button')).toHaveLength(1);
    expect(row).not.toHaveTextContent('Serial number');
    expect(row).not.toHaveTextContent('In the glove box.');

    await userEvent.click(screen.getByRole('button', { name: 'Open Item 1: Firearms (Stolen)' }));
    expect(row).toHaveTextContent('Serial number');
    expect(row).toHaveTextContent('In the glove box.');
    expect(screen.getByRole('button', { name: /Edit the facts/ })).toBeInTheDocument();
  });

  it('leaves a serial number that is unknown, and a value that is, to the opened row', async () => {
    state.entries = [entry({ isValueUnknown: true, value: null })];
    show();
    const row = await rowOf('Item 1: Firearms');
    expect(row).not.toHaveTextContent('Unknown');
  });

  it('says on the closed row that an item which leads to a protected victim is withheld', async () => {
    state.entries = [entry({ propertyItemId: null, itemWithheld: true, serialNumberAsMarked: null })];
    show();
    const row = await rowOf(/^Item 1/);
    expect(row).toHaveTextContent(vehicleWithheldHint);
    expect(row).toHaveTextContent('Withheld');
    expect(row.querySelector('a')).toBeNull();
  });

  it('says on the closed row that the owner’s name is withheld, or which pseudonym to use on what leaves', async () => {
    state.entries = [entry({ ownerNameId: null, ownerWithheld: true, ownerPseudonym: 'Jane Roe' })];
    show();
    expect(await rowOf(/^Item 1/)).toHaveTextContent('Owner: Jane Roe (pseudonym)');
  });

  it('says on the closed row which pseudonym to use for an owner whose name the reader may see', async () => {
    state.entries = [entry({ ownerNameId: 'n1', ownerWithheld: false, ownerPseudonym: 'Jane Roe' })];
    show();
    const row = await rowOf(/^Item 1/);
    expect(row).toHaveTextContent('Owner: pseudonym on file, use Jane Roe on anything that leaves');
  });

  it('holds a row with its facts form open, and keeps what was typed in it', async () => {
    state.entries = [entry({ remarksWithheld: false, remarks: 'In the glove box.' })];
    show();
    const row = await rowOf('Item 1: Firearms');
    await userEvent.click(screen.getByRole('button', { name: 'Open Item 1: Firearms (Stolen)' }));
    await userEvent.click(screen.getByRole('button', { name: /Edit the facts/ }));
    const remarks = await screen.findByRole('textbox', { name: /Remarks/ });
    await userEvent.type(remarks, ' Half typed');
    // A row with a form open offers no button to close it.
    expect(screen.queryByRole('button', { name: /^Close Item 1/ })).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Remarks/ })).toHaveValue('In the glove box. Half typed');
    expect(row).toBeInTheDocument();
  });
});

it('tells the screen of a save at once, with the reads it set going, so whatever is pressed meanwhile can wait', async () => {
  state.entries = [entry()];
  saveReportFacts.mockReset().mockImplementationOnce(async () => {
    state.entries = [entry({ quantity: 2 })];
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const seen: unknown[] = [];
  const quantity = () =>
    client.getQueryData<ReportProperty[]>(['incidents', 'detail', 'inc-1', 'property'])?.[0]?.quantity;
  const onChanged = vi.fn(async (read: Promise<unknown>) => {
    seen.push(quantity());
    await read;
    seen.push(quantity());
  });
  render(
    <QueryClientProvider client={client}>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" onChanged={onChanged} />
    </QueryClientProvider>,
  );
  await userEvent.click(await screen.findByRole('button', { name: /Edit the facts/ }));
  await userEvent.click(screen.getByRole('button', { name: 'Save the facts' }));
  await waitFor(() => expect(seen).toEqual([1, 2]));
  expect(onChanged).toHaveBeenCalledTimes(1);
});

it('takes the focus to its heading once its items are read, when a link named it, and to nothing else', async () => {
  state.entries = [entry()];
  const page = () => (
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <h2 id="sec-property" tabIndex={-1}>
        Property
      </h2>
      <IncidentPropertySection incident={incident} settings={settings} headingId="sec-property" />
    </QueryClientProvider>
  );
  const unlinked = render(page());
  await screen.findByRole('button', { name: /Edit the facts/ });
  expect(screen.getByRole('heading', { name: 'Property' })).not.toHaveFocus();
  unlinked.unmount();
  window.location.hash = '#sec-property';
  render(page());
  await waitFor(() => expect(screen.getByRole('heading', { name: 'Property' })).toHaveFocus());
  window.location.hash = '';
});
