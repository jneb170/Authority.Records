// The sign-in screen with the API replaced: an account that must set a new password first (roadmap 1.5, D14) is told so,
// with no session, and sent to the web app's sign-in, which confines it to /account/set-password and comes back here.
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { vi } from 'vitest';
import { axe } from 'vitest-axe';
import { ApiProblem } from '../../api/problems';

const mock = vi.hoisted(() => ({
  signIn: vi.fn(),
  submitSecondFactor: vi.fn(),
  navigate: vi.fn(),
}));

vi.mock('@tanstack/react-router', async (original) => ({
  ...(await original<typeof import('@tanstack/react-router')>()),
  useNavigate: () => mock.navigate,
}));
vi.mock('../../auth/session', async (original) => ({
  ...(await original<typeof import('../../auth/session')>()),
  signIn: (...args: unknown[]) => mock.signIn(...args) as unknown,
  submitSecondFactor: (...args: unknown[]) => mock.submitSecondFactor(...args) as unknown,
  signInOptionsQuery: { queryKey: ['auth', 'options'], queryFn: () => Promise.resolve({ demoSignIn: false }) },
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
  await user.type(screen.getByRole('textbox', { name: /Email/ }), email);
  await user.type(screen.getByLabelText(/Password/), password);
  await user.click(screen.getByRole('button', { name: 'Sign in' }));
}

beforeEach(() => {
  mock.signIn.mockReset();
  mock.submitSecondFactor.mockReset();
  mock.navigate.mockReset();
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
    expect(mock.navigate).not.toHaveBeenCalled();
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
