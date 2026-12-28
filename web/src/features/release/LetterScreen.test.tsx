// The letter page and the wording page with the API replaced: a draft says what it still needs and that the wording
// is not reviewed, marks the statements the law fixes, and cannot be made final while a fact is missing or a change is
// unsaved; a final letter says nobody recorded it as sent and offers "Mark sent"; a reader without release.write
// gets no form and no action; the wording page shows the required statements and never as a field.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';
import type { ReleaseLetter, ReleaseLetterWording } from './api';
import { testFinalLetter, testLetter } from './testRelease';

vi.mock('@tanstack/react-router', () => ({
  Link: ({ children, to, params }: { children: ReactNode; to: string; params?: Record<string, string> }) => (
    <a href={`/app${Object.entries(params ?? {}).reduce((t, [k, v]) => t.replace(`$${k}`, v), to)}`}>{children}</a>
  ),
}));
let permissions: string[] = [];
vi.mock('../../auth/session', () => ({
  useCurrentUser: () => ({ userId: 'me', permissions }),
  hasPermission: (u: { permissions: string[] } | null | undefined, p: string) => !!u?.permissions.includes(p),
}));
vi.mock('../../api/agency', () => ({
  useAgencySettings: () => ({ data: { timeZoneId: 'America/Chicago', timeDisplayFormat: '24h' }, error: null }),
}));
vi.mock('../../components/DownloadButtons', () => ({
  DownloadPdfButton: ({ label }: { label: string }) => <button type="button">{label}</button>,
}));

let letter: ReleaseLetter;
let wordings: ReleaseLetterWording[] = [];
const saveLetter = vi.fn();
const finalizeLetter = vi.fn();
const markLetterSent = vi.fn();
const discardLetter = vi.fn();
const setLetterWording = vi.fn();
const markLetterWordingReviewed = vi.fn();
vi.mock('./api', async (original) => ({
  ...(await original<typeof import('./api')>()),
  releaseLetterQuery: (requestId: string, letterId: string) => ({
    queryKey: ['release', 'letter', requestId, letterId],
    queryFn: () => Promise.resolve(letter),
  }),
  letterWordingQuery: () => ({ queryKey: ['release', 'letter-wording'], queryFn: () => Promise.resolve(wordings) }),
  saveLetter: (...args: unknown[]) => saveLetter(...args) as unknown,
  finalizeLetter: (...args: unknown[]) => finalizeLetter(...args) as unknown,
  markLetterSent: (...args: unknown[]) => markLetterSent(...args) as unknown,
  discardLetter: (...args: unknown[]) => discardLetter(...args) as unknown,
  setLetterWording: (...args: unknown[]) => setLetterWording(...args) as unknown,
  markLetterWordingReviewed: (...args: unknown[]) => markLetterWordingReviewed(...args) as unknown,
}));

const { LetterScreen } = await import('./LetterScreen');
const { LetterWordingScreen } = await import('./LetterWordingScreen');

const client = () => new QueryClient({ defaultOptions: { queries: { retry: false } } });
const stale = () =>
  new ApiProblem(409, { code: 'concurrency', title: 'Changed', detail: 'It was changed by somebody else.' });

const mount = (queryClient = client()) =>
  render(
    <QueryClientProvider client={queryClient}>
      <LetterScreen requestId={letter.requestId} letterId={letter.id} />
    </QueryClientProvider>,
  );

beforeEach(() => {
  permissions = ['release.read', 'release.write'];
  letter = testLetter();
  // Today on the agency's clock is 3 December 2026, after the letter's date.
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-03T18:00:00Z') });
  saveLetter.mockReset().mockImplementation(() => Promise.resolve(letter));
  finalizeLetter.mockReset().mockResolvedValue({ id: letter.id });
  markLetterSent.mockReset().mockResolvedValue(undefined);
  discardLetter.mockReset().mockResolvedValue(undefined);
  setLetterWording.mockReset().mockResolvedValue(undefined);
  markLetterWordingReviewed.mockReset().mockResolvedValue(undefined);
});

describe('a draft letter', () => {
  it('says what it still needs, that the wording is not reviewed, and which statements are fixed', async () => {
    const { container } = mount();
    expect(await screen.findByRole('heading', { level: 1, name: 'More time needed' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'R-2026-000003' })).toHaveAttribute(
      'href',
      '/app/release/22222222-2222-4222-8222-222222222222',
    );
    expect(screen.getByText(/Give the hour the information will be available/)).toBeInTheDocument();
    expect(screen.getByText('Your attorney has not reviewed this wording')).toBeInTheDocument();
    const preview = screen.getByRole('region', { name: 'The letter as it will print' });
    expect(within(preview).getAllByText('Required statement')).toHaveLength(1);
    expect(within(preview).getByText(/certifies that it cannot produce/)).toBeInTheDocument();
    expect(within(preview).getByText('Dear Avery Quill:')).toBeInTheDocument();
    expect(screen.queryByText('How this letter has to go out')).toBeNull();
    // Nothing is missing a name, yet the page says what its check does not cover.
    expect(screen.getByText(/It does not read for anything else that must be withheld/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Make final' })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Mark sent' })).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('saves the hour as typed on either clock, as a time of day', async () => {
    const u = userEvent.setup();
    mount();
    await u.type(await screen.findByRole('textbox', { name: 'At' }), '2:30p');
    expect(screen.getByText('Save the draft before making the letter final.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(saveLetter).toHaveBeenCalledWith(
      letter.requestId,
      letter.id,
      expect.objectContaining({
        recipientName: 'Avery Quill',
        availableOn: '2026-12-18',
        availableAt: '14:30:00',
        body: null,
        saveAddressToRequest: false,
        expectedVersion: 'l1',
      }),
    );
    expect(await screen.findByText('The draft is saved.')).toBeInTheDocument();
  });

  it('refuses an hour that is not one, before anything is sent', async () => {
    const u = userEvent.setup();
    mount();
    await u.type(await screen.findByRole('textbox', { name: 'At' }), 'noonish');
    await u.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(await screen.findAllByText('Give an hour, such as 1430 or 2:30p.')).not.toHaveLength(0);
    expect(saveLetter).not.toHaveBeenCalled();
  });

  it('is made final only with the tick that it was read', async () => {
    letter = testLetter({
      availableAt: '14:30:00',
      missing: [],
      nameWarnings: ['The text you typed holds a name protected on a report this request names.'],
    });
    const u = userEvent.setup();
    mount();
    expect(await screen.findByRole('heading', { name: 'Check what you typed' })).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Make final' }));
    const dialog = await screen.findByRole('dialog', { name: 'Make the letter final' });
    expect(within(dialog).getByText(/The check found a protected victim/)).toBeInTheDocument();
    await u.click(within(dialog).getByRole('button', { name: 'Make final' }));
    expect(await within(dialog).findAllByText('Confirm that you have read the letter.')).not.toHaveLength(0);
    expect(finalizeLetter).not.toHaveBeenCalled();
    await u.click(within(dialog).getByRole('checkbox', { name: /I have read the letter as it prints/ }));
    await u.click(within(dialog).getByRole('button', { name: 'Make final' }));
    expect(finalizeLetter).toHaveBeenCalledWith(letter.requestId, letter.id, {
      textChecked: true,
      expectedVersion: 'l1',
      textFingerprint: 't1',
    });
  });

  it('keeps what was typed when the letter is read again behind it, and gives it up only when asked', async () => {
    const u = userEvent.setup();
    const queryClient = client();
    mount(queryClient);
    const about = await screen.findByRole('textbox', { name: /About/ });
    await u.type(about, 'The report of 4 May');

    // Another clerk saved the draft; the page reads it again (the window coming back to the front).
    letter = testLetter({ version: 'l9', about: 'Another clerk\u2019s line' });
    await act(() => queryClient.invalidateQueries());
    expect(screen.getByRole('textbox', { name: /About/ })).toHaveValue('The report of 4 May');

    // The save names the version the form began with, so the other clerk's save is not written over.
    saveLetter.mockRejectedValue(stale());
    await u.click(screen.getByRole('button', { name: 'Save the draft' }));
    expect(saveLetter).toHaveBeenCalledWith(
      letter.requestId,
      letter.id,
      expect.objectContaining({ expectedVersion: 'l1' }),
    );
    expect(await screen.findByText(/What you typed is still in the form/)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /About/ })).toHaveValue('The report of 4 May');

    await u.click(screen.getByRole('button', { name: 'Load the saved draft' }));
    expect(screen.getByRole('textbox', { name: /About/ })).toHaveValue('Another clerk\u2019s line');
    expect(screen.queryByRole('button', { name: 'Load the saved draft' })).toBeNull();
  });

  it('shows the itemized charges after its opening', async () => {
    const base = testLetter();
    letter = testLetter({
      kind: 'CostStatement',
      kindLabel: 'Statement of estimated charges',
      preview: {
        ...base.preview,
        fees: {
          title: 'Estimate R-2026-000003-C1',
          rows: [
            {
              what: 'Standard paper copies',
              quantity: '1,100 pages',
              rate: '$0.10 a page',
              amount: '$110.00',
              note: null,
            },
          ],
          total: '$110.00',
        },
      },
    });
    mount();
    const table = await screen.findByRole('table', { name: 'Estimate R-2026-000003-C1' });
    expect(within(table).getByRole('row', { name: /Estimated total \$110\.00/ })).toBeInTheDocument();
    const opening = screen.getByText(base.preview.paragraphs[0]?.text ?? '');
    expect(opening.compareDocumentPosition(table) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('says how it has to go out where the law makes that count', async () => {
    letter = testLetter({ delivery: 'Send this letter by certified mail to the requester\u2019s physical address.' });
    mount();
    expect(await screen.findByText('How this letter has to go out')).toBeInTheDocument();
    expect(screen.getByText(/^Send this letter by certified mail/)).toBeInTheDocument();
  });

  it('shows a reader without release.write the letter and nothing to press', async () => {
    permissions = ['release.read'];
    mount();
    expect(await screen.findByRole('region', { name: 'The letter as it will print' })).toBeInTheDocument();
    expect(screen.queryByRole('form')).toBeNull();
    expect(screen.queryByRole('button', { name: /Make final|Throw away|Save the draft/ })).toBeNull();
  });

  it('on a closed request takes no change', async () => {
    letter = testLetter({ requestClosed: true });
    mount();
    expect(await screen.findByText('The request is closed')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Make final|Save the draft/ })).toBeNull();
    expect(screen.getByRole('button', { name: 'Throw away' })).toBeInTheDocument();
  });
});

describe('a final letter', () => {
  it('on a closed request is marked sent only after the request is reopened', async () => {
    letter = testFinalLetter({ requestClosed: true });
    mount();
    expect(await screen.findByText(/Reopen the request to mark this letter sent/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Mark sent' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Throw away' })).toBeInTheDocument();
  });

  it('says nobody recorded it as sent, and is marked sent with how it went', async () => {
    letter = testFinalLetter();
    const u = userEvent.setup();
    mount();
    expect(await screen.findByText(/nobody has recorded that it was sent/)).toBeInTheDocument();
    expect(screen.getByText('Final, not sent')).toBeInTheDocument();
    expect(screen.getByText('Not recorded as sent')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Download the letter (PDF)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save the draft' })).toBeNull();

    await u.click(screen.getByRole('button', { name: 'Mark sent' }));
    const dialog = await screen.findByRole('dialog', { name: 'Mark the letter sent' });
    expect(within(dialog).queryByRole('textbox', { name: 'Certified mail number' })).toBeNull();
    await u.click(within(dialog).getByRole('button', { name: /Sent by/ }));
    await u.click(await screen.findByRole('option', { name: 'Certified mail' }));
    await u.type(within(dialog).getByRole('textbox', { name: 'Certified mail number' }), '7019 0000 0000 0000 0001');
    await u.click(within(dialog).getByRole('button', { name: 'Mark sent' }));
    expect(markLetterSent).toHaveBeenCalledWith(letter.requestId, letter.id, {
      sentOn: '2026-12-03',
      method: 'CertifiedMail',
      certifiedMailNumber: '7019 0000 0000 0000 0001',
      expectedVersion: 'l2',
    });
  });

  it('that was not confirmed is confirmed first, and is not sent or opened before', async () => {
    letter = testFinalLetter({ unconfirmed: true, fileReady: false });
    const u = userEvent.setup();
    mount();
    expect(await screen.findByText('This letter is not confirmed yet')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Mark sent|Download the letter/ })).toBeNull();
    expect(screen.queryByText(/nobody has recorded that it was sent/)).toBeNull();
    finalizeLetter.mockImplementation(() => {
      letter = testFinalLetter({ version: 'l3' });
      return Promise.resolve({ id: letter.id });
    });
    await u.click(screen.getByRole('button', { name: 'Confirm the letter' }));
    expect(finalizeLetter).toHaveBeenCalledWith(letter.requestId, letter.id, {
      textChecked: true,
      expectedVersion: 'l2',
      textFingerprint: 't1',
    });
    expect(await screen.findByRole('button', { name: 'Mark sent' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirm the letter' })).toBeNull();
  });

  it('says when the time it promises has passed, and still takes how it went', async () => {
    letter = testFinalLetter({ promisePassed: true });
    mount();
    expect(await screen.findByText('The day and hour this letter gives have passed')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Mark sent' })).toBeInTheDocument();
  });

  it('says why it cannot be marked sent, and does not offer it', async () => {
    letter = testFinalLetter({ cannotSend: 'A clarification request is already waiting for an answer.' });
    mount();
    expect(await screen.findByText('This letter cannot be marked sent now')).toBeInTheDocument();
    expect(screen.getByText('A clarification request is already waiting for an answer.')).toBeInTheDocument();
    expect(screen.queryByText(/Mark it sent once it has left/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Mark sent' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Throw away' })).toBeInTheDocument();
  });

  it('that was thrown away as a draft is not called final', async () => {
    letter = testLetter({ status: 'Discarded', discardReason: 'Wrong kind.' });
    mount();
    expect(await screen.findByText(/This draft was thrown away. It was never made final/)).toBeInTheDocument();
    expect(screen.queryByText(/The stored PDF is the record/)).toBeNull();
  });

  it('once sent shows when, how and by whom, and takes nothing more', async () => {
    letter = testFinalLetter({
      status: 'Sent',
      sentOn: '2026-12-02',
      sentMethod: 'Email',
      sentByName: 'Dana Reyes',
    });
    mount();
    expect(await screen.findByText('Dec 2, 2026')).toBeInTheDocument();
    expect(screen.getByText('E-mail, Dana Reyes')).toBeInTheDocument();
    expect(screen.queryByText(/nobody has recorded that it was sent/)).toBeNull();
    expect(screen.queryByRole('button', { name: /Mark sent|Throw away|Make final/ })).toBeNull();
  });

  it('is thrown away only with a reason', async () => {
    letter = testFinalLetter();
    const u = userEvent.setup();
    mount();
    await u.click(await screen.findByRole('button', { name: 'Throw away' }));
    const dialog = await screen.findByRole('dialog', { name: 'Throw the letter away' });
    await u.click(within(dialog).getByRole('button', { name: 'Throw away' }));
    expect(await within(dialog).findAllByText('Give the reason.')).not.toHaveLength(0);
    await u.type(within(dialog).getByRole('textbox', { name: /Reason/ }), 'Wrong date typed.');
    await u.click(within(dialog).getByRole('button', { name: 'Throw away' }));
    expect(discardLetter).toHaveBeenCalledWith(letter.requestId, letter.id, {
      reason: 'Wrong date typed.',
      expectedVersion: 'l2',
    });
  });
});

describe('the wording page', () => {
  const wording = (over: Partial<ReleaseLetterWording> = {}): ReleaseLetterWording => ({
    kind: 'NoRecords',
    label: 'No responsive information',
    citation: "Gov't Code 552.221(f)",
    suppliedOpening: 'This letter concerns your request for information.',
    suppliedClosing: 'Please contact this office with any question.',
    opening: null,
    closing: null,
    requiredStatements: ['This office has no information responsive to your request.'],
    reviewed: false,
    reviewedBy: null,
    reviewedAtUtc: null,
    fingerprint: 'f1',
    ...over,
  });
  const mountWording = () =>
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <LetterWordingScreen />
      </QueryClientProvider>,
    );

  it('shows the required statements as text, never as a field, and saves a blank text as the supplied one', async () => {
    wordings = [wording()];
    const u = userEvent.setup();
    const { container } = mountWording();
    expect(await screen.findByRole('heading', { level: 2, name: /No responsive information/ })).toBeInTheDocument();
    expect(screen.getByText('This office has no information responsive to your request.')).toBeInTheDocument();
    expect(screen.getAllByRole('textbox').map((t) => t.getAttribute('name'))).toEqual(['opening', 'closing']);
    expect((await axe(container)).violations).toEqual([]);

    await u.type(screen.getByRole('textbox', { name: 'Your opening' }), 'Thank you for your request.');
    // The review is of the wording as saved: it cannot be recorded over an unsaved change.
    expect(screen.getByRole('button', { name: 'Record that the attorney reviewed this wording' })).toBeDisabled();
    await u.click(screen.getByRole('button', { name: 'Save the wording' }));
    expect(setLetterWording).toHaveBeenCalledWith('NoRecords', {
      opening: 'Thank you for your request.',
      closing: null,
      fingerprint: 'f1',
    });
    expect(await screen.findByText('The wording is saved.')).toBeInTheDocument();
  });

  it('says that a review is lost only when the wording it was of has changed', async () => {
    wordings = [wording({ reviewed: true, reviewedBy: 'Dana Reyes', reviewedAtUtc: '2026-12-01T16:00:00' })];
    const u = userEvent.setup();
    mountWording();
    await u.click(await screen.findByRole('button', { name: 'Save the wording' }));
    expect(await screen.findByText('Nothing was changed.')).toBeInTheDocument();
    expect(setLetterWording).not.toHaveBeenCalled();

    await u.type(screen.getByRole('textbox', { name: 'Your closing' }), 'Call us.');
    await u.click(screen.getByRole('button', { name: 'Save the wording' }));
    expect(await screen.findByText(/The attorney\u2019s review was of the wording before it/)).toBeInTheDocument();
  });

  it('does not write over a wording somebody saved meanwhile, and keeps what was typed until theirs is loaded', async () => {
    wordings = [wording()];
    const u = userEvent.setup();
    mountWording();
    await u.type(await screen.findByRole('textbox', { name: 'Your closing' }), 'Call us.');
    wordings = [wording({ opening: 'Another opening.', fingerprint: 'f2' })];
    setLetterWording.mockRejectedValueOnce(stale());
    await u.click(screen.getByRole('button', { name: 'Save the wording' }));
    expect(await screen.findByText('Their opening: Another opening.')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Your closing' })).toHaveValue('Call us.');
    await u.click(screen.getByRole('button', { name: 'Load the saved wording' }));
    expect(screen.getByRole('textbox', { name: 'Your opening' })).toHaveValue('Another opening.');
    expect(screen.getByRole('textbox', { name: 'Your closing' })).toHaveValue('');
  });

  it('records a review of the wording that was read, and shows a newer one before it can be marked', async () => {
    wordings = [wording()];
    const u = userEvent.setup();
    mountWording();
    const record = await screen.findByRole('button', { name: 'Record that the attorney reviewed this wording' });
    // Another administrator saved a text of their own since the page was read.
    wordings = [wording({ opening: 'Another opening.', fingerprint: 'f2' })];
    markLetterWordingReviewed.mockRejectedValueOnce(stale());
    await u.click(record);
    expect(markLetterWordingReviewed).toHaveBeenLastCalledWith('NoRecords', true, 'f1');
    expect(await screen.findByText(/Someone saved this record meanwhile/)).toBeInTheDocument();
    expect(await screen.findByDisplayValue('Another opening.')).toBeInTheDocument();
    await u.click(screen.getByRole('button', { name: 'Record that the attorney reviewed this wording' }));
    expect(markLetterWordingReviewed).toHaveBeenLastCalledWith('NoRecords', true, 'f2');
  });

  it('records and removes the attorney\u2019s review', async () => {
    wordings = [wording()];
    const u = userEvent.setup();
    mountWording();
    await u.click(await screen.findByRole('button', { name: 'Record that the attorney reviewed this wording' }));
    expect(markLetterWordingReviewed).toHaveBeenCalledWith('NoRecords', true, 'f1');
  });

  it('names who recorded a review', async () => {
    wordings = [wording({ reviewed: true, reviewedBy: 'Dana Reyes', reviewedAtUtc: '2026-12-01T16:00:00' })];
    mountWording();
    expect(await screen.findByText(/Recorded by Dana Reyes, Dec 1, 2026, 10:00 CST/)).toBeInTheDocument();
    await userEvent.setup().click(screen.getByRole('button', { name: 'Remove the review' }));
    expect(markLetterWordingReviewed).toHaveBeenCalledWith('NoRecords', false, null);
  });
});
