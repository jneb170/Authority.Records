// Records' check after approval (post-MVP item 14) as the incident page shows it: nothing while the agency has it off or
// the report is not covered; the plain mark; what is new since Records last looked; and the steps the read allows, each
// sent to its own route with what the page read (the basis and the latest step) unchanged. The reads and the API are
// replaced.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { ApiProblem } from '../../../api/problems';
import type { Incident } from '../api';
import { incidentSections } from '../incidentSections';
import { RecordsCheck, standingText } from './RecordsCheck';
import { recordsCheckMark, type RecordsCheck as Check } from './recordsCheckApi';

let check: Check;
let on = true;
let client: QueryClient;
const asked = vi.fn();
const post = vi.fn();

vi.mock('../../../api/agency', () => ({
  useAgencySettings: () => ({ data: { recordsReviewOn: on, timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' } }),
}));
vi.mock('./recordsCheckApi', async (original) => ({
  ...(await original<typeof import('./recordsCheckApi')>()),
  recordsCheckQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'records-check'],
    queryFn: () => {
      asked(id);
      return Promise.resolve(check);
    },
  }),
}));
vi.mock('../../../api/client', async (original) => ({
  ...(await original<typeof import('../../../api/client')>()),
  api: { POST: (...a: unknown[]) => post(...a) },
  unwrap: async (f: () => Promise<unknown>) => {
    await f();
    return undefined;
  },
}));

const incident = { id: 'inc-1', isDeleted: false, status: 'Open' } as Incident;
const basis = '2027-01-02T15:04:05.1234567Z';
const entry = (over: Record<string, unknown>) => ({
  id: 'step-1',
  outcome: 'SentBack',
  outcomeLabel: 'Sent back',
  answer: null,
  answerLabel: null,
  byUserId: 'clerk',
  byName: 'Rita Records',
  atUtc: '2027-01-03T18:00:00Z',
  note: 'The victim’s date of birth is missing.',
  noteHidden: false,
  ...over,
});
const checkWith = (over: Record<string, unknown>, actions: Record<string, unknown> = {}) =>
  ({
    incidentId: 'inc-1',
    on: true,
    state: 'Due',
    basisUtc: basis,
    beingChanged: false,
    beingCorrected: false,
    last: null,
    newSinceLast: [],
    history: [],
    actions: {
      canCheck: false,
      cannotCheckReason: null,
      canSendBack: false,
      cannotSendBackReason: null,
      canAnswer: false,
      cannotAnswerReason: null,
      howToCorrect: null,
      ...actions,
    },
    ...over,
  }) as unknown as Check;

function show(editing = false) {
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <RecordsCheck incident={incident} zone="America/Chicago" clock="24h" editing={editing} />
    </QueryClientProvider>,
  );
}

beforeEach(() => {
  on = true;
  asked.mockReset();
  post.mockReset().mockResolvedValue({});
});

describe('the plain mark', () => {
  it('says not yet checked, sent back with its date, and nothing for a report checked or not covered', () => {
    expect(recordsCheckMark('Due', undefined)).toBe('Not yet checked by Records');
    expect(recordsCheckMark('WithOfficer', 'Jan 3, 2027')).toBe('Sent back Jan 3, 2027, with the officer');
    expect(recordsCheckMark('Checked', undefined)).toBeUndefined();
    expect(recordsCheckMark('NotCovered', undefined)).toBeUndefined();
    expect(recordsCheckMark(null, undefined)).toBeUndefined();
  });

  it('names who checked a report and when', () => {
    const checked = checkWith({
      state: 'Checked',
      last: entry({ outcome: 'Checked', outcomeLabel: 'Checked', note: null }),
    });
    expect(standingText(checked, () => 'Jan 3, 2027')).toBe('Checked Jan 3, 2027 by Rita Records');
  });

  it('is a section the page’s Sections menu knows', () => {
    expect(incidentSections.some((s) => s.id === 'incident-records-check-heading')).toBe(true);
  });
});

describe('off means off', () => {
  it('asks nothing and shows nothing while the agency has the check off', async () => {
    on = false;
    check = checkWith({}, { canCheck: true });
    const { container } = show();
    await new Promise((r) => setTimeout(r, 0));
    expect(asked).not.toHaveBeenCalled();
    expect(container).toBeEmptyDOMElement();
  });

  it('shows nothing on a report the check does not cover', async () => {
    check = checkWith({ state: 'NotCovered', basisUtc: null });
    const { container } = show();
    await new Promise((r) => setTimeout(r, 0));
    expect(asked).toHaveBeenCalledWith('inc-1');
    expect(container).toBeEmptyDOMElement();
  });
});

describe('Records', () => {
  it('checks the report with the basis the page read, unchanged', async () => {
    check = checkWith({}, { canCheck: true, canSendBack: true });
    show();
    expect(
      await screen.findByRole('heading', { name: 'Records check: Not yet checked by Records' }),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Records checked' }));
    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/records-check/check', {
      params: { path: { id: 'inc-1' } },
      body: { basisUtc: basis, latestStepId: null },
    });
    expect(await screen.findByText(/Marked as checked by Records/)).toBeInTheDocument();
  });

  it('sends it back only with a note', async () => {
    check = checkWith({}, { canCheck: true, canSendBack: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Send back for a correction…' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Send back' }));
    expect(await screen.findByText('Say what the officer should correct.')).toBeInTheDocument();
    expect(post).not.toHaveBeenCalled();
    await userEvent.type(screen.getByLabelText(/What to correct/), 'Add the victim’s date of birth.');
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/records-check/send-back', {
      params: { path: { id: 'inc-1' } },
      body: { basisUtc: basis, latestStepId: null, note: 'Add the victim’s date of birth.' },
    });
    expect(await screen.findByText(/^Sent back\. The report stays approved/)).toBeInTheDocument();
  });

  it('sends what the page showed when the dialog was opened, not what was read again behind it', async () => {
    check = checkWith({}, { canCheck: true, canSendBack: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Send back for a correction…' }));
    await userEvent.type(await screen.findByLabelText(/What to correct/), 'Add the plate.');
    // Read again behind the dialog, as on coming back to the window: a colleague checked it, and a supplement was added.
    check = checkWith(
      { basisUtc: '2027-01-05T09:00:00Z', last: entry({ id: 'step-2', outcome: 'Checked', note: null }) },
      { canCheck: true, canSendBack: true },
    );
    asked.mockReset();
    await act(() => client.invalidateQueries());
    expect(asked).toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    // The server refuses it as changed: the clerk never saw either.
    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/records-check/send-back', {
      params: { path: { id: 'inc-1' } },
      body: { basisUtc: basis, latestStepId: null, note: 'Add the plate.' },
    });
  });

  it('keeps the dialog and the note typed when the report stops being covered behind it', async () => {
    check = checkWith({}, { canCheck: true, canSendBack: true });
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Send back for a correction…' }));
    await userEvent.type(await screen.findByLabelText(/What to correct/), 'Add the plate.');

    // Reopened by a supervisor, or the check switched off: nothing on the page speaks of the check any more.
    check = checkWith({ state: 'NotCovered', basisUtc: null });
    await act(() => client.invalidateQueries());
    await waitFor(() => expect(screen.queryByText('Not yet checked by Records')).not.toBeInTheDocument());
    expect(screen.getByLabelText(/What to correct/)).toHaveValue('Add the plate.');

    // The server refuses what no longer applies, in its own words, and the box closes with the dialog.
    post.mockRejectedValueOnce(
      new ApiProblem(422, {
        title: 'Refused',
        detail: 'Records checks only approved reports that are open or closed.',
        code: 'records-review.not-covered',
      }),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    expect(await screen.findByText(/Records checks only approved reports/)).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('is told of a refusal after the agency switched the check off behind an open dialog', async () => {
    check = checkWith({}, { canCheck: true, canSendBack: true });
    const { rerender } = show();
    await userEvent.click(await screen.findByRole('button', { name: 'Send back for a correction…' }));
    await userEvent.type(await screen.findByLabelText(/What to correct/), 'Add the plate.');
    on = false;
    rerender(
      <QueryClientProvider client={client}>
        <RecordsCheck incident={incident} zone="America/Chicago" clock="24h" />
      </QueryClientProvider>,
    );
    post.mockRejectedValueOnce(
      new ApiProblem(422, { title: 'Refused', detail: 'Records does not check reports here.', code: 'off' }),
    );
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    expect(await screen.findByText(/Records does not check reports here/)).toBeInTheDocument();
    expect(screen.queryByRole('group', { name: 'Records check actions' })).toBeNull();
  });

  it('is told why somebody else checks a report they wrote, and is offered no step', async () => {
    check = checkWith({}, { cannotCheckReason: 'You wrote this report, so somebody else checks it for Records.' });
    show();
    expect(
      await screen.findByText('You wrote this report, so somebody else checks it for Records.'),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Records checked' })).not.toBeInTheDocument();
  });

  it('sees what is new since it last looked, and the officer’s answer', async () => {
    check = checkWith({
      last: entry({
        outcome: 'Answered',
        outcomeLabel: 'Answered',
        answer: 'Fixed',
        answerLabel: 'Fixed',
        byName: 'Officer Diaz',
        note: 'Added it.',
      }),
      newSinceLast: [
        {
          kind: 'Amended',
          atUtc: '2027-01-04T15:00:00Z',
          byUserId: 'o',
          byName: 'Officer Diaz',
          reason: 'Date of birth added',
        },
      ],
    });
    show();
    expect(await screen.findByText(/Officer Diaz answered on/)).toBeInTheDocument();
    expect(screen.getByText('Added it.')).toBeInTheDocument();
    expect(screen.getByText(/Changed after approval by Officer Diaz/)).toBeInTheDocument();
    expect(screen.getByText('Date of birth added')).toBeInTheDocument();
  });

  it('is offered no step while the report is being edited on this page, nor told that somebody is changing it', async () => {
    check = checkWith({ beingChanged: true }, { canCheck: true, canSendBack: true });
    show(true);
    expect(await screen.findByRole('heading', { name: /Records check/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Records checked' })).not.toBeInTheDocument();
    expect(screen.queryByText(/Somebody is changing this report now/)).not.toBeInTheDocument();
  });

  it('is told when somebody else is changing the report', async () => {
    check = checkWith({ beingChanged: true });
    show();
    expect(await screen.findByText(/Somebody is changing this report now/)).toBeInTheDocument();
  });

  it('keeps the note typed when something newer stands, and offers it again for the next try', async () => {
    check = checkWith(
      { last: entry({ outcome: 'Checked', outcomeLabel: 'Checked' }) },
      { canCheck: true, canSendBack: true },
    );
    post.mockRejectedValueOnce(
      new ApiProblem(422, {
        title: 'Refused',
        detail: 'Something newer is on this report since you opened it. Look at it again.',
        code: 'records-review.changed',
      }),
    );
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Send back for a correction…' }));
    await userEvent.type(await screen.findByLabelText(/What to correct/), 'Add the plate.');
    // Somebody took a step meanwhile: the refusal reads the check again, and the next try carries what then stands.
    check = checkWith(
      { last: entry({ id: 'step-2', outcome: 'Answered', answerLabel: 'Fixed' }) },
      { canCheck: true, canSendBack: true },
    );
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    expect(await screen.findByText(/Something newer is on this report/)).toBeInTheDocument();
    expect(screen.getByText(/Your note is kept/)).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Send back for a correction…' }));
    expect(await screen.findByLabelText(/What to correct/)).toHaveValue('Add the plate.');
    await userEvent.click(screen.getByRole('button', { name: 'Send back' }));
    expect(await screen.findByText(/^Sent back\. The report stays approved/)).toBeInTheDocument();
    expect(post).toHaveBeenLastCalledWith('/api/v1/incidents/{id}/records-check/send-back', {
      params: { path: { id: 'inc-1' } },
      body: { basisUtc: basis, latestStepId: 'step-2', note: 'Add the plate.' },
    });
    // Sent: the next send-back starts empty.
    await userEvent.click(screen.getByRole('button', { name: 'Send back for a correction…' }));
    expect(await screen.findByLabelText(/What to correct/)).toHaveValue('');
  });
});

describe('the officer of a report sent back', () => {
  const sentBack = () =>
    checkWith(
      { state: 'WithOfficer', last: entry({}), history: [entry({})] },
      {
        canAnswer: true,
        howToCorrect: 'Modify the report and say why, or write a supplement. It then returns to Records by itself.',
      },
    );

  it('reads Records’ note and how such a report is corrected', async () => {
    check = sentBack();
    show();
    expect(
      await screen.findByRole('heading', { name: 'Records check: Sent back Jan 3, 2027, with the officer' }),
    ).toBeInTheDocument();
    expect(screen.getAllByText('The victim’s date of birth is missing.').length).toBeGreaterThan(0);
    expect(screen.getByText(/Modify the report and say why, or write a supplement/)).toBeInTheDocument();
  });

  it('keeps Records’ note in view while the report is taken back and corrected, until it is approved again', async () => {
    check = checkWith({
      state: 'NotCovered',
      basisUtc: null,
      beingCorrected: true,
      last: entry({}),
      history: [entry({})],
    });
    show();
    expect(await screen.findByRole('heading', { name: 'Records check: Being corrected' })).toBeInTheDocument();
    expect(screen.getByText(/The report returns to Records once it is approved again/)).toBeInTheDocument();
    expect(screen.getAllByText('The victim’s date of birth is missing.').length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Fixed…' })).not.toBeInTheDocument();
  });

  it('answers “Fixed” with a few words', async () => {
    check = sentBack();
    show();
    await userEvent.click(await screen.findByRole('button', { name: 'Fixed…' }));
    await userEvent.type(await screen.findByLabelText(/A few words for Records/), 'Corrected in a supplement.');
    await userEvent.click(screen.getByRole('button', { name: 'Send answer' }));
    expect(post).toHaveBeenCalledWith('/api/v1/incidents/{id}/records-check/answer', {
      params: { path: { id: 'inc-1' } },
      body: { latestStepId: 'step-1', answer: 'Fixed', note: 'Corrected in a supplement.' },
    });
  });

  it('says a note is kept from a reader who neither checks nor answers', async () => {
    check = checkWith({ state: 'WithOfficer', last: entry({ note: null, noteHidden: true }) });
    show();
    expect(await screen.findByText(/The note is shown to Records and to the report’s officer/)).toBeInTheDocument();
  });
});
