// The family violence section with its API replaced: what it says of a report that owes it, what the form asks after each
// answer, the whole section a save sends, and what happens to a save that is refused.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import type { CurrentUser } from '../../auth/session';
import { setDateTime } from '../../test/dateTime';
import type { Incident } from './api';
import type { FamilyViolence, SaveFamilyViolence } from './familyViolence';
import { answeredSection, at, child, emptySection, harlow } from './familyViolenceFixtures';

const settings = {
  timeZoneId: 'America/Chicago',
  timeDisplayFormat: '24h',
  ambiguousLocalTime: 'Ask',
  nonexistentLocalTime: 'Reject',
  hotkeys: { new: 'Alt+N', modify: 'F2', save: 'Alt+S', release: 'Escape' },
} as AgencySettings;
const incident = { id: 'i1', reviewStatus: 'None', isDeleted: false } as Incident;
const reader = { userId: 'me', permissions: [Permissions.recordsRead] } as unknown as CurrentUser;
let stored: FamilyViolence;
let refusal: ApiProblem | undefined;
const sent: SaveFamilyViolence[] = [];
const onDraft = vi.fn();
const onActivity = vi.fn();

vi.mock('./familyViolence', async (original) => ({
  ...(await original<typeof import('./familyViolence')>()),
  familyViolenceQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'readiness', 'family-violence'],
    queryFn: () => Promise.resolve(stored),
  }),
  saveFamilyViolence: (_id: string, body: SaveFamilyViolence) => {
    sent.push(body);
    return refusal ? Promise.reject(refusal) : Promise.resolve(undefined);
  },
}));
vi.mock('./people', async (original) => ({
  ...(await original<typeof import('./people')>()),
  incidentPersonsQuery: (id: string) => ({
    queryKey: ['incidents', 'detail', id, 'persons'],
    queryFn: () => Promise.resolve({ people: [{ involvementId: harlow, snapshot: { displayName: 'Harlow, Dana' } }] }),
  }),
}));

const { FamilyViolenceSection } = await import('./FamilyViolenceSection');

const element = (client: QueryClient, props: Partial<React.ComponentProps<typeof FamilyViolenceSection>>) => (
  <QueryClientProvider client={client}>
    <FamilyViolenceSection
      incident={incident}
      user={reader}
      settings={settings}
      editing
      canChange
      onActivity={onActivity}
      onDraft={onDraft}
      {...props}
    />
  </QueryClientProvider>
);
function mount(props: Partial<React.ComponentProps<typeof FamilyViolenceSection>> = {}) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(element(client, props));
  return {
    ...view,
    client,
    again: (next: Partial<React.ComponentProps<typeof FamilyViolenceSection>>) => view.rerender(element(client, next)),
  };
}
const open = async () =>
  userEvent.click(await screen.findByRole('button', { name: /^(Answer|Change) the family violence section$/ }));
const save = () => userEvent.click(screen.getByRole('button', { name: 'Save the family violence section' }));
/** The radio `answer` of the question `label`, in the whole form or in one victim's part. */
const pick = (label: string | RegExp, answer: string, within_: HTMLElement = document.body) =>
  userEvent.click(
    within(within(within_).getByRole('radiogroup', { name: label })).getByRole('radio', { name: answer }),
  );
const victim = (name: string) => screen.getByRole('group', { name });
const theAnswer = /^Is this family violence\?/;

beforeEach(() => {
  stored = emptySection();
  refusal = undefined;
  sent.length = 0;
  onDraft.mockClear();
  onActivity.mockClear();
});

describe('the family violence section as it is read', () => {
  it('says what is owed, of whom, and the law it rests on', async () => {
    stored = answeredSection({
      points: [
        {
          code: 'breathing',
          state: 'note',
          text: 'Impeding breathing makes the assault a felony.',
          law: 'PC 22.01(b)(2)(B)',
          involvementId: harlow,
          dueAt: null,
        },
        {
          code: 'notice',
          state: 'missing',
          text: 'Record when the victim was given the written notice.',
          law: 'CCP art. 5.04(b)',
          involvementId: child,
          dueAt: null,
        },
      ],
    });
    const { container } = mount({ editing: false });
    const owed = await screen.findByRole('list', { name: /still owed/ });
    const [breathing, notice] = within(owed).getAllByRole('listitem');
    await waitFor(() => expect(breathing).toHaveTextContent('Harlow, Dana'));
    expect(breathing).toHaveTextContent('PC 22.01(b)(2)(B)');
    // Whoever this reader is given no name for is said by role and number (D10).
    expect(notice).toHaveTextContent('Victim 2');
    expect(notice).toHaveTextContent('Still to do');
    expect(screen.getByText(/22:05 CDT$/)).toBeInTheDocument();
    expect(screen.getByText('The victim is a child')).toBeInTheDocument();
    expect(screen.getByText(/Press Modify to change this section/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /family violence section/ })).not.toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('asks nothing of a report without a sign of it, and offers nothing to who may not change it', async () => {
    stored = emptySection({ signaled: false });
    mount({ editing: false, canChange: false });
    expect(await screen.findByText(/Nothing on this report points to family violence/)).toBeInTheDocument();
    expect(screen.queryByText(/Press Modify/)).not.toBeInTheDocument();
  });

  it('does not say that anything else is missing under a "no"', async () => {
    stored = answeredSection({ answer: 'No' });
    mount({ editing: false });
    expect(await screen.findByText('The victim is a child')).toBeInTheDocument();
    expect(screen.queryByText('Children present')).not.toBeInTheDocument();
    expect(screen.queryByText('Not recorded')).not.toBeInTheDocument();
  });
});

describe('answering the section', () => {
  it('lists the report’s victims, asks each about the notice, and sends the whole section', async () => {
    const { container } = mount();
    await open();
    expect(document.activeElement).not.toBe(document.body);
    // Nothing but the first question until it is answered.
    expect(screen.queryByText('Who are the victims?')).not.toBeInTheDocument();
    await pick(theAnswer, 'Yes, this is family violence');
    expect(screen.getByRole('checkbox', { name: /Harlow, Dana/ })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Victim 2' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: /^Witness/ })).not.toBeChecked();
    expect(onDraft).toHaveBeenLastCalledWith(true);
    expect(onActivity).toHaveBeenCalled();

    const first = victim(screen.getByRole('checkbox', { name: /Harlow, Dana/ }).closest('label')?.textContent ?? '');
    await pick(/^Written notice given to the victim/, 'Yes', first);
    // Saved without the time: the summary says which field, of whom.
    await save();
    expect(sent).toHaveLength(0);
    expect(await screen.findByRole('link', { name: /Enter when the notice was given/ })).toBeInTheDocument();
    setDateTime('Written notice given', '2026-06-14T22:05');
    await pick(/^Breathing or circulation/, 'Yes', first);
    await userEvent.click(screen.getByRole('checkbox', { name: 'Victim 2' }));
    expect((await axe(container)).violations).toEqual([]);

    stored = answeredSection();
    await save();
    expect(await screen.findByText('The family violence section is saved.')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    expect(sent[0]).toMatchObject({
      expectedVersion: null,
      answer: 'Yes',
      entryTimeZoneId: 'America/Chicago',
      victims: [
        {
          involvementId: harlow,
          noticeGivenAt: { at: '2026-06-14T22:05:00', choice: null },
          breathingImpeded: true,
          injury: null,
        },
      ],
    });
    expect(onDraft).toHaveBeenLastCalledWith(false);
    // The section it reads back takes the form's place.
    expect(await screen.findByRole('button', { name: 'Change the family violence section' })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Family violence' })).toHaveFocus());
  });

  it('warns before a "no" clears the answers, and keeps the notices', async () => {
    stored = answeredSection();
    mount();
    await open();
    await pick(theAnswer, 'No');
    expect(screen.getByText(/Saving clears everything here but the written notice/)).toBeInTheDocument();
    expect(screen.getByText('Was anyone given the written notice?')).toBeInTheDocument();
    expect(screen.queryByRole('radiogroup', { name: /Children present/ })).not.toBeInTheDocument();
    await save();
    await waitFor(() => expect(sent).toHaveLength(1));
    expect(sent[0]).toMatchObject({ expectedVersion: 'v1', answer: 'No', childrenPresent: null, fosterHome: null });
    expect(sent[0]?.victims).toHaveLength(2);
  });

  it('asks what the state’s law asks only where that law is on file, and the lethality result only where it is used', async () => {
    mount();
    await open();
    await pick(theAnswer, 'It may be family violence');
    expect(screen.getByRole('radiogroup', { name: /foster home/i })).toBeInTheDocument();
    expect(screen.queryByText('Lethality assessment')).not.toBeInTheDocument();
  });

  it('asks neither elsewhere, and cites no law', async () => {
    stored = emptySection({ asksByStateLaw: false, asksLethality: true, law: null });
    const { container } = mount();
    await open();
    await pick(theAnswer, 'It may be family violence');
    expect(screen.queryByRole('radiogroup', { name: /foster home/i })).not.toBeInTheDocument();
    expect(screen.getAllByText('Lethality assessment').length).toBeGreaterThan(0);
    expect(container.textContent).not.toMatch(/CCP|PC 22|whether or not anyone is arrested/);
  });

  it('takes the whole section off the report, once asked', async () => {
    stored = answeredSection();
    mount();
    await open();
    await userEvent.click(screen.getByRole('button', { name: 'Clear the section' }));
    const dialog = await screen.findByRole('alertdialog');
    stored = emptySection();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Clear the section' }));
    expect(await screen.findByText('The family violence section is cleared.')).toBeInTheDocument();
    expect(sent[0]).toMatchObject({ expectedVersion: 'v1', answer: null, victims: [] });
  });
});

describe('a deadline that passes while the page is open', () => {
  afterEach(() => vi.useRealTimers());

  it('is past without another read', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date('2026-06-15T06:09:50Z') });
    stored = answeredSection({
      points: [
        {
          code: 'foster-home',
          state: 'due',
          text: 'Tell the department.',
          law: null,
          involvementId: null,
          dueAt: at('2026-06-15T01:10:00', '2026-06-15T06:10:00Z'),
        },
      ],
    });
    mount({ editing: false });
    expect(await screen.findByText(/Due by/)).toBeInTheDocument();
    act(() => vi.advanceTimersByTime(40_000));
    expect(screen.getByText(/Was due by/)).toBeInTheDocument();
  });
});

describe('a save that is refused, or an edit that ends', () => {
  it('keeps what was typed and shows the newest section when it changed meanwhile', async () => {
    mount();
    await open();
    await pick(theAnswer, 'Yes, this is family violence');
    refusal = new ApiProblem(409, { status: 409, code: 'concurrency', title: 'Changed' } as never);
    await save();
    expect(await screen.findByText('This section changed since you opened it')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save the family violence section' })).toBeDisabled();
    expect(screen.getByRole('radio', { name: 'Yes, this is family violence' })).toBeChecked();
    refusal = undefined;
    stored = answeredSection({ answer: 'No', version: 'v2' });
    await userEvent.click(screen.getByRole('button', { name: 'Show the newest section' }));
    await waitFor(() =>
      expect(
        within(screen.getByRole('radiogroup', { name: theAnswer })).getByRole('radio', { name: 'No' }),
      ).toBeChecked(),
    );
    await save();
    await waitFor(() => expect(sent.at(-1)?.expectedVersion).toBe('v2'));
  });

  it('puts a refusal on its field and in the summary', async () => {
    stored = answeredSection();
    mount();
    await open();
    refusal = new ApiProblem(400, {
      status: 400,
      code: 'validation',
      title: 'Invalid',
      errors: { 'Victims[0].NoticeGivenAt': ['The notice cannot be in the future.'] },
    } as never);
    await save();
    expect(await screen.findByRole('link', { name: /The notice cannot be in the future/ })).toBeInTheDocument();
    expect(onDraft).not.toHaveBeenLastCalledWith(true);
  });

  it('takes an error away with its field, when the answer that asked for it changes', async () => {
    mount();
    await open();
    await pick(theAnswer, 'Yes, this is family violence');
    await pick(/^Written notice given/, 'Yes', victim('Victim 2'));
    await pick(/^Written notice given/, 'No', victim('Victim 1: Harlow, Dana'));
    await save();
    const summary = async (text: RegExp) => screen.findAllByRole('link', { name: text });
    expect(await summary(/Victim 2, Written notice given: Enter when the notice was given/)).toHaveLength(1);
    expect(await summary(/Choose why the notice was not given/)).toHaveLength(1);

    await userEvent.click(screen.getByRole('checkbox', { name: 'Victim 2' }));
    expect(screen.queryByRole('link', { name: /Enter when the notice was given/ })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Choose why the notice was not given/ })).toBeInTheDocument();
    await pick(/^Written notice given/, 'Yes', victim('Victim 1: Harlow, Dana'));
    expect(screen.queryByRole('link', { name: /Choose why/ })).not.toBeInTheDocument();
  });

  it('keeps the input when the lock is lost, saves nothing, and goes with the edit when nothing was typed', async () => {
    const { again } = mount();
    await open();
    await pick(theAnswer, 'Yes, this is family violence');
    again({ editing: false });
    expect(await screen.findByText(/You are no longer editing this report/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save the family violence section' })).toBeDisabled();
    again({ editing: true });
    await userEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Discard' }));
    expect(onDraft).toHaveBeenLastCalledWith(false);
    await open();
    again({ editing: false });
    await waitFor(() =>
      expect(screen.queryByRole('button', { name: 'Save the family violence section' })).not.toBeInTheDocument(),
    );
  });

  it('stops holding the report when the section leaves the screen with input in it', async () => {
    const { unmount } = mount();
    await open();
    await pick(theAnswer, 'Yes, this is family violence');
    expect(onDraft).toHaveBeenLastCalledWith(true);
    unmount();
    expect(onDraft).toHaveBeenLastCalledWith(false);
  });

  it('shows a foster home time the way it was recorded', async () => {
    stored = answeredSection({ fosterHomeReportedAt: at('2026-11-01T01:30:00', '2026-11-01T07:30:00', 'CST') });
    mount({ editing: false });
    expect(await screen.findByText(/01:30 CST/)).toBeInTheDocument();
  });
});
