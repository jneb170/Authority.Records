// Signing in with the web app's accounts and second factor (POST /api/v1/auth/sign-in, /sign-in/mfa), and the public
// demo's visitor sign-in through the existing Razor handler (Documents/specs/frontend-shell.md, "Sign-in").
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { LogIn, PlayCircle } from 'lucide-react';
import { antiforgeryToken } from '../../api/client';
import { ApiProblem } from '../../api/problems';
import { safeReturnPath } from '../../auth/returnPath';
import { mustEnrol, mustSetPassword, signIn, signInOptionsQuery, submitSecondFactor } from '../../auth/session';
import { Button } from '../../components/Button';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { TextField } from '../../components/fields';
import styles from './SignInScreen.module.css';

type Step = 'password' | 'second-factor' | 'must-enrol' | 'must-set-password';

export function SignInScreen({ returnTo }: { returnTo?: string | undefined }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const target = safeReturnPath(returnTo);
  const [step, setStep] = useState<Step>('password');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [recovery, setRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>();
  const heading = useRef<HTMLHeadingElement>(null);

  useEffect(() => {
    document.title = 'Sign in — Authority Records';
    heading.current?.focus();
  }, [step]);

  const finish = () => void navigate({ to: target.replace(/^\/app/, '') || '/' });

  async function submitPassword(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      const result = await signIn(queryClient, email, password);
      setPassword('');
      if (result.status === 'signed-in') finish();
      else setStep('second-factor');
    } catch (e) {
      if (mustSetPassword(e)) setStep('must-set-password');
      else if (mustEnrol(e)) setStep('must-enrol');
      else setError(e);
    } finally {
      setBusy(false);
    }
  }

  async function submitCode(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(undefined);
    try {
      const result = await submitSecondFactor(queryClient, code, recovery);
      if (result.status === 'signed-in') finish();
    } catch (e) {
      // The account must set a new password first (roadmap 1.5, D14): no session was made, and the code was not checked.
      if (mustSetPassword(e)) {
        setStep('must-set-password');
        return;
      }
      // "Sign in again": the password step expired; start over.
      if (e instanceof ApiProblem && e.status === 401 && e.problem.title === 'Sign in again') setStep('password');
      setError(e);
    } finally {
      setCode('');
      setBusy(false);
    }
  }

  return (
    <div className={styles.page}>
      <main className={styles.card} id="main-content">
        <p className={styles.brand}>
          <span className={styles.brandMark} aria-hidden="true">
            AR
          </span>
          Authority Records
        </p>

        {step === 'password' && (
          <>
            <h1 ref={heading} tabIndex={-1}>
              Sign in
            </h1>
            {error !== undefined && <SignInError error={error} />}
            <form onSubmit={submitPassword} className={styles.form} noValidate>
              <TextField
                label="Email"
                type="email"
                autoComplete="username"
                value={email}
                onChange={setEmail}
                isRequired
              />
              <TextField
                label="Password"
                type="password"
                autoComplete="current-password"
                value={password}
                onChange={setPassword}
                isRequired
              />
              <Button variant="primary" type="submit" isDisabled={busy || !email || !password}>
                <LogIn aria-hidden="true" />
                {busy ? 'Signing in…' : 'Sign in'}
              </Button>
            </form>
            <DemoSignIn returnTo={target} />
          </>
        )}

        {step === 'second-factor' && (
          <>
            <h1 ref={heading} tabIndex={-1}>
              Two-step sign-in
            </h1>
            {error !== undefined && <SignInError error={error} />}
            <form onSubmit={submitCode} className={styles.form} noValidate>
              {recovery ? (
                <TextField label="Recovery code" autoComplete="off" value={code} onChange={setCode} isRequired />
              ) : (
                <TextField
                  label="Authentication code"
                  description="The six-digit code from your authenticator app."
                  autoComplete="one-time-code"
                  value={code}
                  onChange={setCode}
                  isRequired
                />
              )}
              <Button variant="primary" type="submit" isDisabled={busy || !code}>
                {busy ? 'Checking…' : 'Continue'}
              </Button>
            </form>
            <button type="button" className={styles.linkButton} onClick={() => setRecovery((r) => !r)}>
              {recovery ? 'Use your authenticator app' : 'Lost your device? Use a recovery code'}
            </button>
          </>
        )}

        {step === 'must-enrol' && (
          <>
            <h1 ref={heading} tabIndex={-1}>
              Set up two-step sign-in
            </h1>
            <StatusMessage kind="info" title="This account needs a second factor first">
              Your agency requires two-step sign-in. Set it up in the classic view: sign in there again, add an
              authenticator app, and you will come back here.
            </StatusMessage>
            <a className={styles.primaryLink} href={`/account/login?returnUrl=${encodeURIComponent(target)}`}>
              Set up two-step sign-in
            </a>
          </>
        )}

        {step === 'must-set-password' && (
          <>
            <h1 ref={heading} tabIndex={-1}>
              Choose a new password
            </h1>
            <StatusMessage kind="info" title="This account needs a new password first">
              Your administrator gave you a temporary password, or reset your two-step sign-in. Choose your own password
              in the classic view: sign in there again, set the new password, and you will come back here.
            </StatusMessage>
            <a className={styles.primaryLink} href={`/account/login?returnUrl=${encodeURIComponent(target)}`}>
              Set a new password
            </a>
          </>
        )}
      </main>
    </div>
  );
}

function SignInError({ error }: { error: unknown }) {
  if (error instanceof ApiProblem && error.status === 401)
    return (
      <StatusMessage kind="error" title={error.problem.title ?? 'Sign-in failed'}>
        {error.problem.detail}
      </StatusMessage>
    );
  return <ProblemMessage error={error} action="Could not sign in" />;
}

/**
 * The public demo's visitor sign-in: a plain form post to the Razor sign-in page's demo handler, which creates the
 * visitor account and redirects back here. Shown only when the server offers it (GET /api/v1/auth/options).
 */
function DemoSignIn({ returnTo }: { returnTo: string }) {
  const { data: options } = useQuery(signInOptionsQuery);
  const [token, setToken] = useState<string>();
  useEffect(() => {
    if (!options?.demoSignIn) return;
    antiforgeryToken()
      .then((t) => setToken(t.token))
      .catch(() => setToken(undefined));
  }, [options?.demoSignIn]);

  if (!options?.demoSignIn) return null;
  return (
    <form
      method="post"
      action={`/Account/Login?handler=Demo&returnUrl=${encodeURIComponent(returnTo)}`}
      className={styles.demo}
    >
      <input type="hidden" name="__RequestVerificationToken" value={token ?? ''} />
      <p className={styles.demoText}>No account? Explore the demo as a supervisor at a fictional agency.</p>
      <Button type="submit" isDisabled={!token}>
        <PlayCircle aria-hidden="true" />
        Explore the live demo
      </Button>
      <Link className={styles.aboutLink} to="/about">
        What this demo shows
      </Link>
    </form>
  );
}
