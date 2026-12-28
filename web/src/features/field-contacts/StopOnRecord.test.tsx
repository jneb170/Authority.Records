// A citation's or an arrest's motor vehicle stop (roadmap 1.17, A5): shown only where the state asks for a stop's data and
// to those who read field contacts, with the state's words from the server alone.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../api/problems';
import type { FieldContactListItem, FieldContactOptions } from './api';
import { contactOptions } from './testData';

let permissions: string[] = [];
let options: FieldContactOptions = contactOptions();
let stops: Partial<FieldContactListItem>[] = [];
const recordStopContact = vi.fn();
const readContacts = vi.fn();

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children }: { children: ReactNode }) => <a href="/app/field-contacts">{children}</a>,
}));
vi.mock('../../components/useUnsavedGuard', () => ({
  useUnsavedGuard: () => ({ status: 'idle' }),
  useReportUnsaved: () => undefined,
}));
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] }, p: string) => u.permissions.includes(p),
}));
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  recordStopContact: (...args: unknown[]): unknown => recordStopContact(...args),
  fieldContactOptionsQuery: () => ({
    queryKey: ['field-contacts', 'options'],
    queryFn: () => Promise.resolve(options),
  }),
  contactsOnRecordQuery: (type: string, id: string) => ({
    queryKey: ['field-contacts', 'on-record', type, id],
    queryFn: () => {
      readContacts();
      return Promise.resolve(stops);
    },
  }),
}));

const { StopOnRecord } = await import('./StopOnRecord');
type Props = Parameters<typeof StopOnRecord>[0];

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  state: 'TX',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
} as unknown as Props['settings'];
const record: Props['record'] = {
  type: 'Citation',
  id: 'cit1',
  fromMotorVehicleStop: true,
  stopDataMissing: true,
  day: '2026-11-20',
  needs: { time: false, place: false, vehicle: false },
  hasCharges: false,
  officer: 'J. Typed',
};

function show(change: Partial<Props['record']> = {}, isEditing = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <StopOnRecord record={{ ...record, ...change }} settings={settings} isEditing={isEditing} />
    </QueryClientProvider>,
  );
}
const choose = (question: string, words: string) =>
  userEvent.click(within(screen.getByRole('radiogroup', { name: question })).getByText(words));
const settled = () => new Promise((r) => setTimeout(r, 20));

beforeEach(() => {
  permissions = ['fieldcontact.read', 'fieldcontact.write'];
  options = contactOptions();
  stops = [];
  recordStopContact.mockReset();
  readContacts.mockReset();
});

describe('who is shown it', () => {
  it('shows nothing where the state asks nothing about a stop', async () => {
    options = contactOptions(null);
    const { container } = show();
    await settled();
    expect(container).toBeEmptyDOMElement();
    expect(readContacts).not.toHaveBeenCalled();
  });

  it('shows nothing to a reader without field contacts, and does not ask for them', async () => {
    permissions = ['citation.read'];
    const { container } = show();
    await settled();
    expect(container).toBeEmptyDOMElement();
    expect(readContacts).not.toHaveBeenCalled();
  });

  it('offers no recording to a reader, once a stop is recorded, or where it was no stop', async () => {
    permissions = ['fieldcontact.read'];
    const reader = show();
    expect(await screen.findByText(/Stop data missing/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Record stop data' })).toBeNull();
    reader.unmount();

    permissions = ['fieldcontact.read', 'fieldcontact.write'];
    stops = [
      {
        id: 'c1',
        recordNumber: 70003,
        kind: 'MotorVehicleStop',
        status: 'Submitted',
        contactedAt: '2026-11-20T14:05:00-06:00',
      },
    ];
    const recorded = show({ stopDataMissing: false });
    expect(await screen.findByRole('link', { name: 'Motor vehicle stop #70003' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Record stop data' })).toBeNull();
    recorded.unmount();

    stops = [];
    show({ fromMotorVehicleStop: false, stopDataMissing: false });
    expect(await screen.findByText(/marked as not from a motor vehicle stop/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Record stop data' })).toBeNull();
  });

  it('waits for the record’s own edit to end', async () => {
    show({}, true);
    expect(await screen.findByRole('button', { name: 'Record stop data' })).toBeDisabled();
  });
});

describe('recording the stop', () => {
  it('asks the state’s questions in the state’s words, with none answered from the record', async () => {
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    const form = screen.getByRole('form', { name: 'Record the stop' });
    expect(form).toHaveTextContent('Asked by State Code 1.23.');
    expect(form).toHaveTextContent('Help from the state.');
    expect(form).not.toHaveTextContent(/Texas|TCOLE|2B\./);
    expect(form).toHaveTextContent('The citation names J. Typed as its officer.');
    expect(
      within(form)
        .getAllByRole('radio')
        .some((r) => (r as HTMLInputElement).checked),
    ).toBe(false);
    expect(within(form).getByRole('status')).toHaveTextContent('9 answers are still open');
    // A citation is no part of a warning: the server refuses such a result here.
    const results = screen.getByRole('radiogroup', { name: 'Result of the stop' });
    expect(within(results).getAllByRole('radio')).toHaveLength(1);
    expect(within(results).getByRole('radio', { name: 'CITE words' })).toBeInTheDocument();
  });

  it('sends the answers alone where the record has the rest, and says the stop is submitted', async () => {
    recordStopContact.mockResolvedValue({ contact: { recordNumber: 70009 }, missing: [] });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    await choose('Reason for the stop', 'MOVING words');
    await choose('Result of the stop', 'CITE words');
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    expect(await screen.findByText(/Field contact #70009 is recorded and submitted\./)).toBeInTheDocument();
    expect(recordStopContact).toHaveBeenCalledTimes(1);
    const [type, id, body] = recordStopContact.mock.calls[0] as [string, string, Record<string, unknown>];
    expect([type, id]).toEqual(['Citation', 'cit1']);
    expect(Object.keys(body).sort()).toEqual(['legalBasis', 'stopData']);
    expect(body).toMatchObject({ legalBasis: null, stopData: { reason: 'MOVING', result: 'CITE', gender: null } });
  });

  it('says what a stop recorded with something missing still needs', async () => {
    recordStopContact.mockResolvedValue({ contact: { recordNumber: 70009 }, missing: ['Say how it ended.'] });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    expect(await screen.findByText(/recorded as a draft\. Still needed: Say how it ended\./)).toBeInTheDocument();
  });

  it('asks an arrest for its vehicle and why the driver was stopped, and sends nothing without the vehicle', async () => {
    recordStopContact.mockResolvedValue({ contact: { recordNumber: 70009 }, missing: [] });
    show({ type: 'Arrest', id: 'arr1', hasCharges: true, needs: { time: false, place: false, vehicle: true } });
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    expect(screen.getByRole('alert')).toHaveTextContent('Give the plate, choose the vehicle or describe it.');
    expect(recordStopContact).not.toHaveBeenCalled();
    await userEvent.type(screen.getByRole('textbox', { name: 'Plate' }), 'abc 123');
    await userEvent.type(screen.getByRole('textbox', { name: 'Legal basis' }), 'No headlights.');
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    await screen.findByText(/#70009/);
    expect(recordStopContact.mock.calls[0]).toMatchObject([
      'Arrest',
      'arr1',
      { legalBasis: 'No headlights.', vehicle: { plateNumber: 'abc 123', plateStateCode: 'TX', vehicleId: null } },
    ]);
  });

  it('keeps the answers when the server refuses one, and names the question', async () => {
    recordStopContact.mockRejectedValue(
      new ApiProblem(400, {
        status: 400,
        code: 'validation',
        detail: 'Check the request.',
        errors: { 'StopData.Result': ['A citation is linked: the result must include one.'] },
      }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    await choose('Result of the stop', 'CITE words');
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('the result must include one');
    const result = screen.getByRole('radiogroup', { name: 'Result of the stop' });
    expect(result).toBeInvalid();
    expect(within(result).getByRole('radio', { name: 'CITE words' })).toBeChecked();
  });

  it('keeps the keyboard focus in the section as the form opens and closes', async () => {
    recordStopContact.mockResolvedValue({ contact: { recordNumber: 70009 }, missing: [] });
    show();
    const section = await screen.findByRole('heading', { name: 'Motor vehicle stop' });
    await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
    expect(screen.getByRole('heading', { name: 'Record the stop' })).toHaveFocus();
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(section).toHaveFocus();
    await userEvent.click(screen.getByRole('button', { name: 'Record stop data' }));
    await userEvent.click(screen.getByRole('button', { name: 'Record the stop' }));
    await screen.findByText(/Field contact #70009 is recorded/);
    expect(section).toHaveFocus();
  });

  it('does not blame the number when the citation itself is gone', async () => {
    recordStopContact.mockRejectedValueOnce(
      new ApiProblem(404, { status: 404, code: 'not-found', detail: 'There is no such citation in your agency.' }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Link a stop already recorded…' }));
    const dialog = screen.getByRole('dialog', { name: 'Link a stop already recorded' });
    await userEvent.type(within(dialog).getByRole('textbox', { name: /^Field contact number/ }), '70003');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Link the stop' }));
    expect(await within(dialog).findByText(/no such citation/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/no field contact with that number/)).toBeNull();
  });

  it('keeps the page’s hotkeys out of the form: Save records the stop, Modify does nothing', async () => {
    recordStopContact.mockResolvedValue({ contact: { recordNumber: 70009 }, missing: [] });
    const onPage = vi.fn();
    window.addEventListener('keydown', onPage);
    try {
      show();
      await userEvent.click(await screen.findByRole('button', { name: 'Record stop data' }));
      onPage.mockClear();
      await userEvent.keyboard('{F2}');
      expect(onPage).not.toHaveBeenCalled();
      await userEvent.keyboard('{Alt>}s{/Alt}');
      expect(await screen.findByText(/Field contact #70009 is recorded/)).toBeInTheDocument();
    } finally {
      window.removeEventListener('keydown', onPage);
    }
  });

  it('links a stop recorded before by its number', async () => {
    // As FieldContactApiEndpoints.StopContactAsync answers a number that is not there (FieldContactApiTests).
    recordStopContact.mockRejectedValueOnce(
      new ApiProblem(422, {
        status: 422,
        code: 'refused',
        detail:
          'Field contact not found. The record the route names is there; check the other records the request refers to.',
      }),
    );
    recordStopContact.mockResolvedValueOnce({ contact: { recordNumber: 70003 }, missing: [] });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Link a stop already recorded…' }));
    const dialog = screen.getByRole('dialog', { name: 'Link a stop already recorded' });
    const number = within(dialog).getByRole('textbox', { name: /^Field contact number/ });
    await userEvent.type(number, 'x1');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Link the stop' }));
    expect(recordStopContact).not.toHaveBeenCalled();
    await userEvent.clear(number);
    await userEvent.type(number, '#70003');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Link the stop' }));
    expect(await within(dialog).findByText(/no field contact with that number/)).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Link the stop' }));
    expect(await screen.findByText(/Field contact #70003 is linked\./)).toBeInTheDocument();
    expect(recordStopContact).toHaveBeenLastCalledWith('Citation', 'cit1', { stopNumber: 70003, reason: null });
  });
});
