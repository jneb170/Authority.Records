// "Confirm it's you" (roadmap 1.5 PR 7b): the password again before an administrator's change, with the real client over a
// server that is replaced. The change is made by a form in a dialog, as on the Users screen.
import { useState } from 'react';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe } from 'vitest-axe';
import { api, forgetAntiforgeryToken, unwrap } from '../api/client';
import { reauthentication } from '../auth/reauthentication';
import type { CurrentUser } from '../auth/session';
import { sessionEvents } from '../auth/sessionEvents';
import { Button } from '../components/Button';
import { FormDialog } from '../components/FormDialog';
import { ProblemMessage } from '../components/ProblemMessage';
import { TextField } from '../components/fields';
import { ReauthenticatePrompt } from './ReauthenticatePrompt';

const user = { userId: 'user-a', displayName: 'Pat Admin', email: 'pat@example.com', isDemoUser: false } as CurrentUser;
const CHANGE = '/api/v1/users/u-dana/unlock';
const CHECK = '/api/v1/auth/reauthenticate';

const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
  });
const accepted = () => json(200, { state: 'active' });
const refused = () => json(401, { code: 'reauthentication-required', status: 401, title: 'Password needed' });

let confirmed: boolean;
let check: () => Response | Promise<Response>;
let demoSession: boolean;
let sent: { path: string; body: string }[];

beforeEach(() => {
  confirmed = false;
  check = accepted;
  demoSession = false;
  sent = [];
  forgetAntiforgeryToken();
  sessionEvents.setUser('user-a');
  sessionEvents.connect({ onSignedOut: () => {}, onUserChanged: () => {}, onAgencyChanged: () => {} });
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL) => {
      const request = input instanceof Request ? input : new Request(new URL(String(input), 'http://localhost'));
      const path = new URL(request.url, 'http://localhost').pathname;
      if (path === '/api/v1/auth/antiforgery')
        return json(200, { headerName: 'RequestVerificationToken', requestToken: 't' });
      if (path === '/api/v1/auth/session') return json(200, { state: 'active', demo: demoSession });
      sent.push({ path, body: await request.text() });
      if (path === CHECK) {
        const answer = await check();
        confirmed ||= answer.ok;
        return answer;
      }
      return confirmed ? new Response(null, { status: 204 }) : refused();
    }),
  );
});
afterEach(() => {
  sessionEvents.setUser(undefined);
  vi.unstubAllGlobals();
});

function Screen() {
  const [open, setOpen] = useState(true);
  const [error, setError] = useState<unknown>();
  const save = () =>
    unwrap(() => api.POST('/api/v1/users/{id}/unlock', { params: { path: { id: 'u-dana' } } })).then(
      () => setOpen(false),
      setError,
    );
  return (
    <main>
      <h1>Users</h1>
      {!open && <p>Saved.</p>}
      <FormDialog isOpen={open} title="Edit Dana Rivera" onCancel={() => setOpen(false)}>
        {error !== undefined && <ProblemMessage error={error} action="Could not save" />}
        <TextField label="First name" defaultValue="Dana" />
        <Button onPress={() => void save()}>Save</Button>
      </FormDialog>
    </main>
  );
}

const page = (at: string, who = user) => (
  <>
    <Screen />
    <ReauthenticatePrompt user={who} page={at} />
  </>
);
const prompt = () => screen.findByRole('dialog', { name: 'Confirm it’s you' });
const promptGone = () => waitFor(() => expect(screen.queryByRole('dialog', { name: 'Confirm it’s you' })).toBeNull());

/** The form in its dialog with a changed name, saved, and the server's refusal answered with the prompt. */
async function saveAndBeAsked(who = user) {
  const u = userEvent.setup();
  const view = render(page('/users', who));
  const form = await screen.findByRole('dialog', { name: 'Edit Dana Rivera' });
  await u.type(within(form).getByRole('textbox', { name: 'First name' }), ' Maria');
  await u.click(within(form).getByRole('button', { name: 'Save' }));
  return { u, view, dialog: await prompt() };
}

describe('ReauthenticatePrompt', () => {
  it('asks over the open form, sends the password by itself, then makes the change', async () => {
    const { u, dialog } = await saveAndBeAsked();
    expect(within(dialog).getByText('Pat Admin')).toBeInTheDocument();
    const password = within(dialog).getByLabelText(/Password/);
    expect(password).toHaveFocus();
    expect(password).toHaveAttribute('type', 'password');
    expect(password).toHaveAttribute('autocomplete', 'current-password');
    expect(within(dialog).queryByLabelText(/code/)).toBeNull();
    expect((await axe(document.body)).violations).toEqual([]);

    await u.type(password, 'the password{Enter}');
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    await promptGone();
    expect(sent.map((r) => r.path)).toEqual([CHANGE, CHECK, CHANGE]);
    expect(JSON.parse(sent[1]?.body ?? '')).toEqual({ password: 'the password', code: null });
    expect(sent[2]).toEqual(sent[0]);
  });

  it.each(['Cancel', 'Escape'])('changes nothing on %s, says so, and leaves the form as it was typed', async (way) => {
    const { u, dialog } = await saveAndBeAsked();
    if (way === 'Cancel') await u.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    else await u.keyboard('{Escape}');
    await promptGone();
    const form = screen.getByRole('dialog', { name: 'Edit Dana Rivera' });
    expect(await within(form).findByText('Nothing was changed')).toBeInTheDocument();
    expect(within(form).getByRole('textbox', { name: 'First name' })).toHaveValue('Dana Maria');
    expect(sent.map((r) => r.path)).toEqual([CHANGE]);

    // Saving again asks again.
    await u.click(within(form).getByRole('button', { name: 'Save' }));
    expect(within(await prompt()).getByLabelText(/Password/)).toHaveValue('');
  });

  it('says a wrong password was not accepted, clears it, and takes the next one', async () => {
    check = () =>
      json(401, {
        code: 'sign-in-failed',
        status: 401,
        title: 'Not accepted',
        detail: 'That password was not accepted.',
      });
    const { u, dialog } = await saveAndBeAsked();
    const password = within(dialog).getByLabelText(/Password/);
    await u.type(password, 'wrong');
    await u.click(within(dialog).getByRole('button', { name: 'Confirm' }));
    expect(await within(dialog).findByText('That password was not accepted.')).toBeInTheDocument();
    expect(password).toHaveValue('');
    expect(password).toHaveFocus();
    expect(sent.map((r) => r.path)).toEqual([CHANGE, CHECK]);

    check = accepted;
    await u.type(password, 'right');
    await u.click(within(dialog).getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
  });

  it('shows how long to wait after too many tries, and takes the password after that', async () => {
    check = () =>
      json(429, {
        code: 'rate-limited',
        status: 429,
        title: 'Too many tries',
        detail: 'Too many tries. Wait 2 minutes and try again.',
      });
    const { u, dialog } = await saveAndBeAsked();
    await u.type(within(dialog).getByLabelText(/Password/), 'wrong{Enter}');
    expect(await within(dialog).findByText(/Wait 2 minutes and try again/)).toBeInTheDocument();
    expect(sent.map((r) => r.path)).toEqual([CHANGE, CHECK]);

    check = accepted;
    await u.type(within(dialog).getByLabelText(/Password/), 'right{Enter}');
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
  });

  it('asks for the code too when the server wants it', async () => {
    check = () =>
      json(400, { code: 'validation', status: 400, errors: { Code: ['Enter the code from your authenticator app.'] } });
    const { u, dialog } = await saveAndBeAsked();
    await u.type(within(dialog).getByLabelText(/Password/), 'the password{Enter}');
    const code = await within(dialog).findByLabelText(/Authenticator or recovery code/);
    check = accepted;
    await u.type(within(dialog).getByLabelText(/Password/), 'the password');
    await u.type(code, '123456{Enter}');
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(JSON.parse(sent[2]?.body ?? '')).toEqual({ password: 'the password', code: '123456' });
  });

  it('asks a demo visitor for Continue only, as they have no password to give', async () => {
    demoSession = true;
    const { u, dialog } = await saveAndBeAsked({ ...user, isDemoUser: true });
    const go = await within(dialog).findByRole('button', { name: 'Continue' });
    expect(within(dialog).queryByLabelText(/Password/)).toBeNull();
    await u.click(go);
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(JSON.parse(sent[1]?.body ?? '')).toEqual({ password: null, code: null });
  });

  it('asks a demo account that signed in with its password for it', async () => {
    const { dialog } = await saveAndBeAsked({ ...user, isDemoUser: true });
    expect(await within(dialog).findByLabelText(/Password/)).toBeInTheDocument();
  });

  it('closes when the person leaves the page, and an answer still on its way makes no change', async () => {
    let answer: (response: Response) => void = () => {};
    check = () => new Promise<Response>((resolve) => (answer = resolve));
    const { u, view, dialog } = await saveAndBeAsked();
    await u.type(within(dialog).getByLabelText(/Password/), 'the password{Enter}');
    await waitFor(() => expect(sent).toHaveLength(2));
    view.rerender(page('/incidents'));
    await promptGone();
    answer(accepted());
    await screen.findByText('Nothing was changed');
    expect(reauthentication.open()).toBe(0);
    expect(sent.map((r) => r.path)).toEqual([CHANGE, CHECK]);
  });
});
