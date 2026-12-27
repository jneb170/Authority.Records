// The sign-in screen with the API replaced: an account that must set a new password first (roadmap 1.5, D14) is told so,
// with no session, and sent to the web app's sign-in, which confines it to /account/set-password and comes back here. The
// server's notice comes before any field (roadmap 1.5 PR 4, CJIS AC-8), and the sign-in sends which notice was shown.
import type { ReactNode } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

const mock = vi.hoisted(() => ({
  signIn: vi.fn(),
  submitSecondFactor: vi.fn(),
  navigate: vi.fn(),
  options: vi.fn(),
  antiforgeryToken: vi.fn(),
}));

const notice = {
  demoSignIn: false,
  demoRoles: [] as { key: string; name: string; description: string }[],
  notice: 'You are accessing a restricted information system.\n\nThe agency asks you to read this.',
  noticeVersion: 'aaaaaaaaaaaaaaaa',
  noticeAcknowledgement: 'sign-in',
};

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useNavigate: () => mock.navigate,
  Link: ({ to, children }: { to: string; children: ReactNode }) => <a href={to}>{children}</a>,
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  signIn: (...args: unknown[]) => mock.signIn(...args) as unknown,
  submitSecondFactor: (...args: unknown[]) => mock.submitSecondFactor(...args) as unknown,
  signInOptionsQuery: {
    queryKey: ['auth', 'options'],
    queryFn: () => mock.options() as Promise<unknown>,
    staleTime: Infinity,
  },
}));
vi.mock('../../api/client', async (original) => ({
  ...(await original<typeof import('../../api/client')>()),
  antiforgeryToken: () => mock.antiforgeryToken() as unknown,
}));

const { SignInScreen } = await import('./SignInScreen');

function show(returnTo?: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <SignInScreen returnTo={returnTo} />
    </QueryClientProvider>,
  );
}

async function submit(email: string, password: string) {
  const user = userEvent.setup();
  await user.type(await screen.findByRole('textbox', { name: /Email/ }), email);
  await user.type(screen.getByLabelText(/Password/), password);
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
}

beforeEach(() => {
  mock.signIn.mockReset();
  mock.submitSecondFactor.mockReset();
  mock.navigate.mockReset();
  mock.options.mockReset().mockResolvedValue(notice);
  mock.antiforgeryToken.mockReset().mockResolvedValue({ token: 'a-token' });
});

describe('the sign-in screen', () => {
  it.each([
    [undefined, '/start'],
    ['/app/', '/start'],
    ['/app/names?q=lopez', '/names?q=lopez'],
  ])('goes to the page asked for, or to where the user starts: %s', async (returnTo, to) => {
    mock.signIn.mockResolvedValue({ status: 'signed-in' });
    show(returnTo);
    await submit('officer@example.test', 'a-password');
    await waitFor(() => expect(mock.navigate).toHaveBeenCalledWith({ to }));
  });

  it('tells an account that must set a new password where to set it, and passes axe', async () => {
    mock.signIn.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'password-change-required', title: 'New password required' }),
    );
    const { container } = show('/app/incidents');

    await submit('officer@example.test', 'temporary-pass');

    expect(await screen.findByRole('heading', { name: 'Choose a new password' })).toHaveFocus();
    expect(screen.getByText('This account needs a new password first')).toBeInTheDocument();
    expect(screen.queryByText(/wait for the next one/)).toBeNull();
    expect(screen.getByRole('link', { name: 'Set a new password' })).toHaveAttribute(
      'href',
      `/account/login?returnUrl=${encodeURIComponent('/app/incidents')}`,
    );
    // No session was made: nothing navigates into the app, and the form is gone with what was typed.
    expect(mock.navigate).not.toHaveBeenCalled();
    expect(screen.queryByLabelText(/Password/)).toBeNull();
    expect((await axe(container)).violations).toEqual([]);
  });

  it('tells it at the code step too, when the second step is refused for a new password', async () => {
    mock.signIn.mockResolvedValue({ status: 'second-factor-required' });
    mock.submitSecondFactor.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'password-change-required', title: 'New password required' }),
    );
    show();
    await submit('officer@example.test', 'temporary-pass');
    const user = userEvent.setup();
    await user.type(await screen.findByRole('textbox', { name: /Authentication code/ }), '123456');

    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByRole('heading', { name: 'Choose a new password' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Set a new password' })).toBeInTheDocument();
    // Signing in again to set it needs a code this one no longer is.
    expect(screen.getByText(/too old or on a list of leaked passwords/)).toHaveTextContent('wait for the next one');
    expect(mock.navigate).not.toHaveBeenCalled();
  });

  it('says that a recovery code given before it still works', async () => {
    mock.signIn.mockResolvedValue({ status: 'second-factor-required' });
    mock.submitSecondFactor.mockRejectedValue(
      new ApiProblem(403, { status: 403, code: 'password-change-required', title: 'New password required' }),
    );
    show();
    await submit('officer@example.test', 'an-old-pass');
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: /Use a recovery code/ }));
    await user.type(screen.getByRole('textbox', { name: /Recovery code/ }), 'ABCDE-FGHIJ');

    await user.click(screen.getByRole('button', { name: 'Continue' }));

    const told = await screen.findByText(/too old or on a list of leaked passwords/);
    expect(told).toHaveTextContent('Your recovery code still works');
    expect(told).not.toHaveTextContent('wait for the next one');
  });

  it('goes back to the password when the account changed while its code was checked', async () => {
    mock.signIn.mockResolvedValue({ status: 'second-factor-required' });
    mock.submitSecondFactor.mockRejectedValue(
      new ApiProblem(401, {
        status: 401,
        code: 'sign-in-failed',
        title: 'Sign in again',
        detail: 'Your account changed while you were signing in. Sign in again with your current password.',
      }),
    );
    show();
    await submit('officer@example.test', 'an-old-pass');
    const user = userEvent.setup();
    await user.type(await screen.findByRole('textbox', { name: /Authentication code/ }), '123456');

    await user.click(screen.getByRole('button', { name: 'Continue' }));

    expect(await screen.findByLabelText(/Password/)).toBeInTheDocument();
    expect(screen.getByText(/Sign in again with your current password/)).toBeInTheDocument();
    expect(screen.queryByRole('textbox', { name: /Authentication code/ })).toBeNull();
  });

  it('keeps the two-step refusal its own step', async () => {
    mock.signIn.mockRejectedValue(new ApiProblem(403, { status: 403, code: 'mfa-required' }));
    show();

    await submit('officer@example.test', 'a-long-enough-password');

    expect(await screen.findByRole('heading', { name: 'Set up two-step sign-in' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Choose a new password' })).toBeNull();
  });

  it('shows an expired temporary password as the refusal the server gives', async () => {
    mock.signIn.mockRejectedValue(
      new ApiProblem(401, {
        status: 401,
        code: 'sign-in-failed',
        title: 'Temporary password expired',
        detail: 'This temporary password has expired. Ask your administrator to reset your password.',
      }),
    );
    show();

    await submit('officer@example.test', 'temporary-pass');

    expect(await screen.findByText('Temporary password expired')).toBeInTheDocument();
    expect(screen.getByText(/Ask your administrator to reset your password/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
  });
});

describe('the notice before signing in', () => {
  const statement = 'You are accessing a restricted information system.';
  const tick = () => screen.getByRole('checkbox', { name: 'I have read the notice above and acknowledge it' });
  const demoForm = (container: HTMLElement) =>
    Object.fromEntries(new FormData(container.querySelector('form[action*="handler=Demo"]') as HTMLFormElement));

  it('comes before the fields, says what selecting the button means, and is sent as acknowledged', async () => {
    mock.signIn.mockResolvedValue({ status: 'signed-in' });
    const { container } = show();

    const shown = await screen.findByRole('region', { name: 'Notice before you sign in' });
    expect(within(shown).getByText(statement)).toBeInTheDocument();
    expect(within(shown).getByText('The agency asks you to read this.')).toBeInTheDocument();
    const email = screen.getByRole('textbox', { name: /Email/ });
    expect(shown.compareDocumentPosition(email) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Sign in' })).toHaveAccessibleDescription(
      'Selecting Sign in acknowledges the notice above.',
    );
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect((await axe(container)).violations).toEqual([]);

    await submit('officer@example.test', 'a-password');
    expect(mock.signIn).toHaveBeenCalledWith(
      expect.anything(),
      'officer@example.test',
      'a-password',
      notice.noticeVersion,
    );
  });

  it('takes no email or password until it is there, and can be asked for again', async () => {
    mock.options.mockRejectedValueOnce(new Error('offline'));
    show();

    expect(await screen.findByText('Could not open the sign-in form')).toBeInTheDocument();
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Sign in' })).toBeNull();

    await userEvent.setup().click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText(statement)).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Email/ })).toBeInTheDocument();
  });

  it('sends the notice shown with the demo sign-in too', async () => {
    mock.options.mockResolvedValue({ ...notice, demoSignIn: true });
    const { container } = show();

    const demo = await screen.findByRole('button', { name: 'Explore the live demo' });
    await waitFor(() => expect(demo).toBeEnabled());
    expect(demo).toHaveAccessibleDescription('Selecting Explore the live demo acknowledges the notice above.');
    expect(demoForm(container)).toEqual({
      __RequestVerificationToken: 'a-token',
      NoticeVersion: notice.noticeVersion,
    });
  });

  it('sends the role chosen for the demo, the first one offered until another is', async () => {
    const demoRoles = [
      { key: 'supervisor', name: 'Supervisor', description: 'Reviews reports.' },
      { key: 'patrol', name: 'Patrol officer', description: 'Writes reports.' },
    ];
    mock.options.mockResolvedValue({ ...notice, demoSignIn: true, demoRoles });
    const { container } = show();
    const user = userEvent.setup();

    const roles = await screen.findByRole('radiogroup', { name: 'Choose your role' });
    expect(within(roles).getByRole('radio', { name: 'Supervisor' })).toBeChecked();
    expect(within(roles).getByRole('radio', { name: 'Patrol officer' })).toHaveAccessibleDescription('Writes reports.');
    expect(demoForm(container)).toMatchObject({ DemoRole: 'supervisor' });
    expect((await axe(container)).violations).toEqual([]);

    await user.click(within(roles).getByRole('radio', { name: 'Patrol officer' }));
    expect(demoForm(container)).toMatchObject({ DemoRole: 'patrol' });
  });

  it('holds both buttons until it is ticked, where the server asks for a tick', async () => {
    mock.options.mockResolvedValue({ ...notice, demoSignIn: true, noticeAcknowledgement: 'checkbox' });
    const { container } = show();
    const user = userEvent.setup();
    await user.type(await screen.findByRole('textbox', { name: /Email/ }), 'officer@example.test');
    await user.type(screen.getByLabelText(/Password/), 'a-password{Enter}');

    expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Explore the live demo' })).toBeDisabled();
    expect(mock.signIn).not.toHaveBeenCalled();
    expect(screen.queryByText(/acknowledges the notice above/)).toBeNull();
    expect(demoForm(container)).not.toHaveProperty('NoticeAcknowledged');
    expect((await axe(container)).violations).toEqual([]);

    await user.click(tick());
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'Explore the live demo' })).toBeEnabled();
    expect(demoForm(container)).toMatchObject({ NoticeVersion: notice.noticeVersion, NoticeAcknowledged: 'true' });
  });

  it('shows the new notice, unticked, when the one acknowledged has changed', async () => {
    const changed = { ...notice, notice: 'The new wording.', noticeVersion: 'bbbbbbbbbbbbbbbb' };
    mock.options
      .mockResolvedValueOnce({ ...notice, noticeAcknowledgement: 'checkbox' })
      .mockResolvedValue({ ...changed, noticeAcknowledgement: 'checkbox' });
    mock.signIn
      .mockRejectedValueOnce(new ApiProblem(400, { status: 400, code: 'notice-not-acknowledged' }))
      .mockResolvedValue({ status: 'signed-in' });
    show();
    const user = userEvent.setup();
    await screen.findByText(statement);
    await user.click(tick());
    await submit('officer@example.test', 'a-password');

    expect(await screen.findByText('The new wording.')).toBeInTheDocument();
    expect(screen.queryByText(statement)).toBeNull();
    expect(screen.getByText('Read the notice first')).toBeInTheDocument();
    expect(tick()).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeDisabled();

    // What was typed is still there: tick the new notice and sign in.
    await user.click(tick());
    await user.click(screen.getByRole('button', { name: 'Sign in' }));
    await waitFor(() => expect(mock.navigate).toHaveBeenCalled());
    expect(mock.signIn).toHaveBeenLastCalledWith(
      expect.anything(),
      'officer@example.test',
      'a-password',
      changed.noticeVersion,
    );
  });
});
