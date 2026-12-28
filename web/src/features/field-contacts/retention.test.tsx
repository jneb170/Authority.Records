// Keeping and disposing of contacts (roadmap 1.17 PR 8b, D19, D20): the queue and what may be chosen on it, a proposal, its
// confirmation by somebody else, and holds. And the review queue.
import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import type { Disposal, FieldContactRetention } from './api';
import { keptBy, monthsAfter } from './ContactRetention';
import { isScheduleItem } from './FieldContactRetentionScreen';
import { contact } from './testData';
import { listItem, openScreens, pageOf, refusal, resetServer, sentTo, server, type Sent } from './testScreens';

vi.mock('../../routes/base', async () => ({ signedInRoute: (await import('./testScreens')).testRoot }));
vi.mock('../../auth/session', async () => (await import('./testScreens')).fakeSession);
vi.mock('../../api/agency', async () => (await import('./testScreens')).fakeAgency);
vi.mock('../../api/client', async (original) => {
  const { fakeApi, fakeUnwrap } = await import('./testScreens');
  return { ...(await original<typeof import('../../api/client')>()), api: fakeApi, unwrap: fakeUnwrap };
});

const queue = 'GET /field-contacts/retention-queue';
const disposals = 'GET /field-contacts/disposals';
const row = (n: number, change: object = {}) => ({
  contact: listItem(n),
  periodEndsOn: '2026-06-30',
  hold: null,
  disposalId: null,
  ...change,
});
const hold = (change: object = {}) => ({
  id: 'h1',
  reason: 'Civil claim filed.',
  reviewOn: '2027-01-15',
  isInForce: true,
  placedAtUtc: '2026-12-01T15:00:00',
  placedBy: 'Jordan Pell',
  releasedAtUtc: null,
  releasedBy: null,
  releaseReason: null,
  ...change,
});
const disposal = (change: Partial<Disposal> = {}): Disposal => ({
  id: 'd1',
  version: 'v7',
  status: 'Proposed',
  contactCount: 2,
  contacts: [
    { id: 'c70001', recordNumber: 70001 },
    { id: 'c70002', recordNumber: 70002 },
  ],
  scheduleItem: 'PS4125-05b',
  reason: 'Three years are over.',
  reasonWithheld: false,
  proposedAtUtc: '2026-12-20T16:00:00',
  proposedBy: 'Jordan Pell',
  confirmedAtUtc: null,
  confirmedBy: null,
  canConfirm: true,
  needsAnotherUser: false,
  notOnQueueCount: 0,
  ...change,
});

beforeEach(() => {
  resetServer();
  server.permissions = ['fieldcontact.read', 'fieldcontact.review', 'fieldcontact.manage'];
  server.answers[disposals] = pageOf([]);
});

describe('the retention queue', () => {
  it('proposes what is chosen, and leaves out what is proposed already', async () => {
    server.answers[queue] = {
      contacts: pageOf([row(70001), row(70002), row(70003, { disposalId: 'd0' })]),
      restrictedCount: 1,
    };
    const { container } = await openScreens('/field-contacts/retention');
    const all = await screen.findByRole('button', { name: 'Choose all on this page' });
    expect(screen.getByText(/1 field contact past its period is restricted from you/)).toBeInTheDocument();
    expect(screen.queryByRole('checkbox', { name: /70003/ })).toBeNull();
    expect(screen.getByRole('button', { name: 'Propose disposal…' })).toBeDisabled();
    expect((await axe(container)).violations).toEqual([]);

    await userEvent.click(all);
    await userEvent.click(screen.getByRole('button', { name: 'Propose disposal of 2…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Propose disposal of 2 field contacts' });
    expect(within(dialog).getByText(/^#70001, #70002\./)).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/Retention schedule item/), 'old ones');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Propose disposal' }));
    expect(await within(dialog).findByText(/with a figure among them/)).toBeInTheDocument();
    expect(within(dialog).getByText('Give the reason to dispose of these field contacts.')).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([]);

    await userEvent.clear(within(dialog).getByLabelText(/Retention schedule item/));
    await userEvent.type(within(dialog).getByLabelText(/Retention schedule item/), 'PS4125-05b');
    await userEvent.type(within(dialog).getByLabelText(/Reason/), 'Three years are over.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Propose disposal' }));
    expect(await screen.findByText(/2 field contacts proposed for disposal/)).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([
      {
        call: 'POST /field-contacts/disposals',
        body: { fieldContactIds: ['c70001', 'c70002'], scheduleItem: 'PS4125-05b', reason: 'Three years are over.' },
      },
    ] satisfies Sent[]);
    // It leads to where the proposal waits.
    expect(screen.getByRole('tab', { name: 'Proposed for disposal' })).toHaveAttribute('aria-selected', 'true');
  });

  it('opens the proposals from the keyboard, not the row the link is on', async () => {
    server.answers[queue] = { contacts: pageOf([row(70003, { disposalId: 'd0' })]), restrictedCount: 0 };
    await openScreens('/field-contacts/retention');
    const link = await screen.findByRole('link', { name: 'Proposed' });
    act(() => link.focus());
    await userEvent.keyboard('{Enter}');
    expect(await screen.findByText('No proposal waits to be decided on.')).toBeInTheDocument();
  });

  it('keeps the dialog when the server refuses, and asks for the queue again', async () => {
    server.answers[queue] = { contacts: pageOf([row(70001)]), restrictedCount: 0 };
    server.answers['POST /field-contacts/disposals'] = refusal(
      409,
      'field-contact.disposal',
      'Something keeps #70001 now.',
    );
    await openScreens('/field-contacts/retention');
    await userEvent.click(await screen.findByRole('button', { name: 'Choose all on this page' }));
    await userEvent.click(screen.getByRole('button', { name: /Propose disposal of 1/ }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByLabelText(/Retention schedule item/), 'PS4125-05b');
    await userEvent.type(within(dialog).getByLabelText(/Reason/), 'Over.');
    const before = sentTo(queue).length;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Propose disposal' }));
    expect(await within(dialog).findByText(/Something keeps #70001 now/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText(/Reason/)).toHaveValue('Over.');
    await waitFor(() => expect(sentTo(queue).length).toBeGreaterThan(before));
  });

  it('says of a contact on hold until when, why, and when the hold keeps nothing any more', async () => {
    server.answers[queue] = (sent: Sent) => ({
      contacts:
        sent.query?.view === 'Held'
          ? pageOf([
              row(70005, { hold: hold() }),
              row(70006, { hold: hold({ isInForce: false, reviewOn: '2026-12-01' }) }),
            ])
          : pageOf([]),
      restrictedCount: 0,
    });
    await openScreens('/field-contacts/retention?tab=held');
    expect(await screen.findAllByText('Civil claim filed.')).toHaveLength(2);
    expect(screen.getAllByText(/it keeps nothing any more/)).toHaveLength(1);
  });

  it('says which are deleted or drafts, since they are disposed of like the others', async () => {
    server.answers[queue] = {
      contacts: pageOf([
        row(70001, { contact: listItem(70001, { isDeleted: true }) }),
        row(70002, { contact: listItem(70002, { status: 'Draft' }) }),
        row(70003),
      ]),
      restrictedCount: 0,
    };
    await openScreens('/field-contacts/retention');
    expect(await screen.findByText('Deleted')).toBeInTheDocument();
    expect(screen.getByText('Draft')).toBeInTheDocument();
    expect(screen.queryByText('Submitted')).toBeNull();
  });

  it('proposes what its dialog was opened for, whatever the queue behind it says meanwhile', async () => {
    server.answers[queue] = { contacts: pageOf([row(70001), row(70002)]), restrictedCount: 0 };
    const { client } = await openScreens('/field-contacts/retention');
    await userEvent.click(await screen.findByRole('button', { name: 'Choose all on this page' }));
    await userEvent.click(screen.getByRole('button', { name: 'Propose disposal of 2…' }));
    const dialog = await screen.findByRole('dialog');
    server.answers[queue] = { contacts: pageOf([row(70001)]), restrictedCount: 0 };
    await act(() => client.invalidateQueries({ queryKey: ['field-contacts', 'retention'] }));
    expect(within(dialog).getByText(/^#70001, #70002\./)).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/Retention schedule item/), 'PS4125-05b');
    await userEvent.type(within(dialog).getByLabelText(/Reason/), 'Over.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Propose disposal' }));
    await waitFor(() => expect(sentTo('POST')).toHaveLength(1));
    expect(sentTo('POST')[0]?.body).toMatchObject({ fieldContactIds: ['c70001', 'c70002'] });
  });

  it('keeps no choice from a page that was left', async () => {
    server.answers[queue] = (sent: Sent) => ({
      contacts: sent.query?.pageNumber === 2 ? pageOf([row(70051)], 51, 2) : pageOf([row(70001), row(70002)], 51),
      restrictedCount: 0,
    });
    await openScreens('/field-contacts/retention');
    await userEvent.click(await screen.findByRole('button', { name: 'Choose all on this page' }));
    await userEvent.click(screen.getByRole('button', { name: 'Next page' }));
    expect(await screen.findByRole('checkbox', { name: /70051/ })).not.toBeChecked();
    await userEvent.click(screen.getByRole('button', { name: 'Previous page' }));
    expect(await screen.findByRole('checkbox', { name: /70001/ })).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Propose disposal…' })).toBeDisabled();
  });

  it('leaves a user who has gone elsewhere where they are when a proposal is answered', async () => {
    let answer = () => {};
    server.answers[queue] = { contacts: pageOf([row(70001)]), restrictedCount: 0 };
    server.answers['POST /field-contacts/disposals'] = () =>
      new Promise((resolve) => {
        answer = () => resolve({});
      });
    const { router } = await openScreens('/field-contacts/retention');
    await userEvent.click(await screen.findByRole('button', { name: 'Choose all on this page' }));
    await userEvent.click(screen.getByRole('button', { name: /Propose disposal of 1/ }));
    const dialog = await screen.findByRole('dialog');
    await userEvent.type(within(dialog).getByLabelText(/Retention schedule item/), 'PS4125-05b');
    await userEvent.type(within(dialog).getByLabelText(/Reason/), 'Over.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Propose disposal' }));
    await waitFor(() => expect(sentTo('POST')).toHaveLength(1));
    await act(() => router.navigate({ to: '/field-contacts/search' } as never));
    await act(async () => {
      answer();
      await new Promise((done) => setTimeout(done, 20));
    });
    expect(router.state.location.pathname).toBe('/field-contacts/search');
  });

  it('does not say that nothing is past its period when some are restricted from the reader', async () => {
    server.answers[queue] = { contacts: pageOf([]), restrictedCount: 2 };
    await openScreens('/field-contacts/retention');
    expect(await screen.findByText(/2 field contacts past their period are restricted from you/)).toBeInTheDocument();
    expect(await screen.findByText('No other field contact is past its period.')).toBeInTheDocument();
  });

  it('is there for nobody without fieldcontact.manage', async () => {
    server.permissions = ['fieldcontact.read', 'fieldcontact.review'];
    await openScreens('/field-contacts/retention');
    expect(await screen.findByRole('heading', { name: 'Page not found' })).toBeInTheDocument();
    expect(server.sent).toEqual([]);
  });
});

describe('a proposal', () => {
  it('is confirmed after its words are agreed to, at the version that was read', async () => {
    server.answers[disposals] = pageOf([disposal()]);
    await openScreens('/field-contacts/retention?tab=proposed');
    await userEvent.click(await screen.findByRole('button', { name: /^Confirm the disposal…/ }));
    const dialog = await screen.findByRole('alertdialog');
    expect(within(dialog).getByText(/cannot be undone/)).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([]);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Dispose of 2 field contacts' }));
    expect(await screen.findByText('2 field contacts disposed of.')).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([
      { call: 'POST /field-contacts/disposals/d1/confirm', body: { expectedVersion: 'v7' } },
    ]);
  });

  it('says what stays, and leaves the focus on the tab once its card is gone', async () => {
    let gone = false;
    server.answers[disposals] = () => pageOf(gone ? [] : [disposal()]);
    server.answers['POST /field-contacts/disposals/d1/confirm'] = () => {
      gone = true;
      return {};
    };
    await openScreens('/field-contacts/retention?tab=proposed');
    await userEvent.click(await screen.findByRole('button', { name: /^Confirm the disposal…/ }));
    const dialog = await screen.findByRole('alertdialog');
    expect(
      within(dialog).getByText(/What stays: the number, agency and unit, the day, kind, reason and status/),
    ).toBeVisible();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Dispose of 2 field contacts' }));
    expect(await screen.findByText('No proposal waits to be decided on.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('tab', { name: 'Proposed for disposal' })).toHaveFocus());
  });

  it('is confirmed at the version whose words were agreed to, not one read behind the dialog', async () => {
    server.answers[disposals] = pageOf([disposal()]);
    const { client } = await openScreens('/field-contacts/retention?tab=proposed');
    await userEvent.click(await screen.findByRole('button', { name: /^Confirm the disposal…/ }));
    server.answers[disposals] = pageOf([disposal({ version: 'v8' })]);
    await act(() => client.invalidateQueries({ queryKey: ['field-contacts', 'disposals'] }));
    await userEvent.click(await screen.findByRole('button', { name: 'Dispose of 2 field contacts' }));
    await waitFor(() => expect(sentTo('POST')).toHaveLength(1));
    expect(sentTo('POST')[0]?.body).toEqual({ expectedVersion: 'v7' });
  });

  it('says that a confirmation was refused, also when its tab was left before the answer', async () => {
    let refuse = () => {};
    server.answers[queue] = { contacts: pageOf([]), restrictedCount: 0 };
    server.answers[disposals] = pageOf([disposal()]);
    server.answers['POST /field-contacts/disposals/d1/confirm'] = () =>
      new Promise((_, reject) => {
        refuse = () => reject(refusal(409, 'field-contact.disposal-selection-changed', 'Something keeps #70001 now.'));
      });
    await openScreens('/field-contacts/retention?tab=proposed');
    await userEvent.click(await screen.findByRole('button', { name: /^Confirm the disposal…/ }));
    await userEvent.click(await screen.findByRole('button', { name: 'Dispose of 2 field contacts' }));
    await userEvent.click(screen.getByRole('tab', { name: 'On hold' }));
    await act(async () => {
      refuse();
      await Promise.resolve();
    });
    expect(await screen.findByText(/Nothing was disposed of/)).toBeInTheDocument();
    expect(screen.getByText(/Something keeps #70001 now/)).toBeInTheDocument();
  });

  it('says why it cannot be confirmed, and can still be withdrawn', async () => {
    server.answers[disposals] = pageOf([
      disposal({ canConfirm: false, needsAnotherUser: true }),
      disposal({ id: 'd2', canConfirm: false, notOnQueueCount: 1, reason: null, reasonWithheld: true }),
    ]);
    await openScreens('/field-contacts/retention?tab=proposed');
    expect(await screen.findByText(/Somebody else has to confirm it/)).toBeInTheDocument();
    expect(screen.getByText(/One of its contacts is not on your queue now/)).toBeInTheDocument();
    expect(screen.getByText('The reason is not shown to you.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Confirm the disposal…/ })).toBeNull();
    const [first] = screen.getAllByRole('button', { name: /^Withdraw…/ });
    if (!first) throw new Error('no proposal');
    await userEvent.click(first);
    await userEvent.click(await screen.findByRole('button', { name: 'Withdraw the proposal' }));
    expect(await screen.findByText(/The proposal is withdrawn/)).toBeInTheDocument();
    expect(sentTo('POST').map((s) => s.call)).toEqual(['POST /field-contacts/disposals/d1/withdraw']);
  });

  it('is on the record once carried out, with nothing left to do or open', async () => {
    server.answers[disposals] = pageOf([
      disposal({
        status: 'Confirmed',
        confirmedAtUtc: '2026-12-22T16:00:00',
        confirmedBy: 'Alex Rivera',
        canConfirm: false,
      }),
    ]);
    await openScreens('/field-contacts/retention?tab=disposed');
    expect(await screen.findByText(/confirmed .* by Alex Rivera/)).toBeInTheDocument();
    expect(sentTo(disposals).at(-1)?.query).toMatchObject({ view: 'Confirmed' });
    expect(screen.queryByRole('button', { name: /Withdraw|Confirm/ })).toBeNull();
    expect(screen.queryByRole('link', { name: '#70001' })).toBeNull();
  });
});

describe('a hold', () => {
  const retention = (change: Partial<FieldContactRetention> = {}): FieldContactRetention => ({
    periodEndsOn: '2026-06-30',
    periodIsPast: true,
    isExpired: false,
    keptOtherwise: false,
    holds: [hold()],
    ...change,
  });
  const retained = 'GET /field-contacts/retention-queue/c1';

  it('is placed with its reason and a day within twelve months', async () => {
    server.answers[retained] = contact({ retention: retention({ isExpired: true, holds: [] }) });
    const { container } = await openScreens('/field-contacts/retention/c1');
    expect(await screen.findByText(/only the retention queue shows it/)).toBeInTheDocument();
    expect((await axe(container)).violations).toEqual([]);
    await userEvent.click(screen.getByRole('button', { name: 'Place a hold…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Place a hold' });
    await userEvent.type(within(dialog).getByLabelText(/Why it is held/), 'Subpoena.');
    await userEvent.type(within(dialog).getByLabelText(/Decide again by/), '2020-01-01');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Place the hold' }));
    expect(await within(dialog).findByText('The day is already past.')).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([]);
    const day = monthsAfter(new Date().toISOString().slice(0, 10), 6);
    await userEvent.clear(within(dialog).getByLabelText(/Decide again by/));
    await userEvent.type(within(dialog).getByLabelText(/Decide again by/), day);
    await userEvent.click(within(dialog).getByRole('button', { name: 'Place the hold' }));
    expect(await screen.findByText('The hold is placed.')).toBeInTheDocument();
    expect(sentTo('POST')).toEqual([
      { call: 'POST /field-contacts/c1/holds', body: { reason: 'Subpoena.', reviewOn: day } },
    ]);
  });

  it('is released with a reason, and says so when nothing keeps the contact then', async () => {
    server.answers[retained] = contact({ retention: retention() });
    server.answers['DELETE /field-contacts/c1/holds/h1'] = { fieldContactId: 'c1', holdId: 'h1', isExpired: true };
    await openScreens('/field-contacts/retention/c1');
    await userEvent.click(await screen.findByRole('button', { name: /Release the hold/ }));
    const dialog = await screen.findByRole('alertdialog');
    await userEvent.type(within(dialog).getByLabelText(/Why the hold is released/), 'Claim settled.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await screen.findByText(/nothing keeps the contact now/)).toBeInTheDocument();
    expect(sentTo('DELETE')).toEqual([
      { call: 'DELETE /field-contacts/c1/holds/h1', body: { reason: 'Claim settled.' } },
    ]);
  });

  it('is said to be released when the contact leaves the queue because its period still runs', async () => {
    let gone = false;
    server.answers[retained] = () =>
      gone
        ? refusal(404, 'not-found', 'Not found.')
        : contact({ retention: retention({ periodEndsOn: '2029-01-01', periodIsPast: false }) });
    server.answers['DELETE /field-contacts/c1/holds/h1'] = () => {
      gone = true;
      return { fieldContactId: 'c1', holdId: 'h1', isExpired: false };
    };
    await openScreens('/field-contacts/retention/c1');
    await userEvent.click(await screen.findByRole('button', { name: /Release the hold/ }));
    const dialog = await screen.findByRole('alertdialog');
    await userEvent.type(within(dialog).getByLabelText(/Why the hold is released/), 'Claim settled.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await screen.findByRole('heading', { name: 'Not on the retention queue' })).toBeInTheDocument();
    expect(await screen.findByText('The hold is released.')).toBeInTheDocument();
  });

  it('reads the contact again when a release is refused, and keeps the focus in the section when one is done', async () => {
    let holds = [hold()];
    let refuse = true;
    server.answers[retained] = () => contact({ retention: retention({ keptOtherwise: true, holds }) });
    server.answers['DELETE /field-contacts/c1/holds/h1'] = () => {
      if (refuse) return refusal(422, 'field-contact.hold', 'The hold is released already.');
      holds = [];
      return { fieldContactId: 'c1', holdId: 'h1', isExpired: false };
    };
    await openScreens('/field-contacts/retention/c1');
    await userEvent.click(await screen.findByRole('button', { name: /Release the hold/ }));
    const dialog = await screen.findByRole('alertdialog');
    await userEvent.type(within(dialog).getByLabelText(/Why the hold is released/), 'Claim settled.');
    const before = sentTo(retained).length;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await within(dialog).findByText(/released already/)).toBeInTheDocument();
    await waitFor(() => expect(sentTo(retained).length).toBeGreaterThan(before));

    refuse = false;
    await userEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: /Release the hold/ })).toBeNull());
    await waitFor(() => expect(screen.getByRole('heading', { name: 'Retention' })).toHaveFocus());
  });

  it('leads from the contact’s own page to the queue’s when its release left nothing that keeps it', async () => {
    server.answers['GET /field-contacts/c1'] = contact({ retention: retention() });
    server.answers['GET /restrictions/field-contacts/c1'] = refusal(403, 'forbidden', 'No.');
    server.answers[retained] = contact({ retention: retention({ isExpired: true, holds: [] }) });
    server.answers['DELETE /field-contacts/c1/holds/h1'] = { fieldContactId: 'c1', holdId: 'h1', isExpired: true };
    const { router } = await openScreens('/field-contacts/c1');
    await userEvent.click(await screen.findByRole('button', { name: /Release the hold/ }));
    const dialog = await screen.findByRole('alertdialog');
    await userEvent.type(within(dialog).getByLabelText(/Why the hold is released/), 'Claim settled.');
    await userEvent.click(within(dialog).getByRole('button', { name: 'Release' }));
    expect(await screen.findByText(/nothing keeps this contact now/)).toBeInTheDocument();
    expect(router.state.location.pathname).toBe('/field-contacts/retention/c1');
  });

  it('says what keeps the contact, and that something it may not name does', () => {
    expect(keptBy(retention({ periodIsPast: false }))).toMatch(/^Kept until/);
    expect(keptBy(retention())).toMatch(/A hold keeps it/);
    expect(keptBy(retention({ keptOtherwise: true, holds: [hold({ isInForce: false }) as never] }))).toMatch(
      /you may not be able to see which/,
    );
  });

  it('counts months as the server does, to the month’s last day', () => {
    expect(monthsAfter('2026-12-26', 12)).toBe('2027-12-26');
    expect(monthsAfter('2027-08-31', 6)).toBe('2028-02-29');
  });
});

it('a schedule item is a code, not words', () => {
  expect(['PS4125-05b', 'GR 1000-26(a)', '3.2.1'].filter(isScheduleItem)).toHaveLength(3);
  expect(['Jane Doe', 'PS4125, Jane', ''].filter(isScheduleItem)).toEqual([]);
});

describe('the review queue', () => {
  it('is what waits for this reviewer, as the server gives it, not the list of what waits for anybody', async () => {
    server.answers['GET /field-contacts/review-queue'] = pageOf([listItem(70001, { awaitsReview: true })]);
    await openScreens('/field-contacts/review');
    expect(await screen.findByText('70001')).toBeInTheDocument();
    expect(screen.getByText('1 contact waits for you, the longest first')).toBeInTheDocument();
    expect(sentTo('/review-queue')[0]?.query).toEqual({ pageNumber: 1, pageSize: 50 });
    expect(server.sent.filter((s) => s.call === 'GET /field-contacts')).toEqual([]);
  });

  it('is offered to reviewers, and the retention queue to those who keep it', async () => {
    server.permissions = ['fieldcontact.read'];
    server.answers['GET /field-contacts'] = pageOf([]);
    await openScreens('/field-contacts');
    const pages = await screen.findByRole('navigation', { name: 'Field contact screens' });
    expect(within(pages).queryByRole('link', { name: /review|Retention/ })).toBeNull();
    expect(within(pages).getByRole('link', { name: 'Find' })).toBeInTheDocument();
  });
});
