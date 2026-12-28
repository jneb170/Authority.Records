// Signing in with the web app's accounts and second factor (POST /api/v1/auth/sign-in, /sign-in/mfa), and the public
// demo's visitor sign-in through the existing Razor handler (Documents/specs/frontend-shell.md, "Sign-in"). The server's
// notice about using the system comes before any field (roadmap 1.5 PR 4, CJIS AC-8).
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { Link, useNavigate } from '@tanstack/react-router';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { LogIn, PlayCircle } from 'lucide-react';
import { antiforgeryToken } from '../../api/client';
import { ApiProblem } from '../../api/problems';
import { signInTarget } from '../../auth/returnPath';
import {
  mustEnrol,
  mustSetPassword,
  noticeChanged,
  signIn,
  signInOptionsQuery,
  submitSecondFactor,
  type SignInOptions,
} from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { CheckboxField, TextField } from '../../components/fields';
import styles from './SignInScreen.module.css';

type Step = 'password' | 'second-factor' | 'must-enrol' | 'must-set-password';

export function SignInScreen({ returnTo }: { returnTo?: string | undefined }) {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const target = signInTarget(returnTo);
  const [step, setStep] = useState<Step>('password');
  // The new password was asked for after a code (a password that is too old, or on a list of leaked ones): which kind.
  const [codeGiven, setCodeGiven] = useState<'authenticator' | 'recovery'>();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [recovery, setRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>();
  const { data: options, error: optionsError, refetch: readOptions } = useQuery(signInOptionsQuery);
  // The version ticked, not a yes or no: a tick never carries over to a notice that has changed.
  const [ticked, setTicked] = useState<string>();
  const needsTick = options?.noticeAcknowledgement === 'checkbox';
  const acknowledged = options !== undefined && (!needsTick || ticked === options.noticeVersion);
  const heading = useRef<HTMLHeadingElement>(null);
  const acknowledgesId = useId();

  useEffect(() => {
    document.title = 'Sign in — Authority Records';
    heading.current?.focus();
  }, [step]);

  const finish = () => void navigate({ to: target.replace(/^\/app/, '') || '/' });

  async function submitPassword(event: FormEvent) {
    event.preventDefault();
    if (!options || !acknowledged) return;
    setBusy(true);
    setError(undefined);
    try {
      const result = await signIn(queryClient, email, password, options.noticeVersion);
      setPassword('');
      if (result.status === 'signed-in') finish();
      else setStep('second-factor');
    } catch (e) {
      if (mustSetPassword(e)) {
        setCodeGiven(undefined);
        setStep('must-set-password');
      } else if (mustEnrol(e)) setStep('must-enrol');
      else {
        // The server's notice is another by now: show that one before the user signs in again.
        if (noticeChanged(e)) await readOptions();
        setError(e);
      }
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
      // The account must set a new password first (roadmap 1.5, D14): no session was made, and an authenticator code is used up
      // (a recovery code is given back).
      if (mustSetPassword(e)) {
        setCodeGiven(recovery ? 'recovery' : 'authenticator');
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
            {options ? (
              <>
                <LogonNotice notice={options.notice} />
                {needsTick && (
                  <CheckboxField
                    label="I have read the notice above and acknowledge it"
                    isSelected={acknowledged}
                    onChange={(on) => setTicked(on ? options.noticeVersion : undefined)}
                    className={styles.tick}
                  />
                )}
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
                  <Button
                    variant="primary"
                    type="submit"
                    isDisabled={busy || !email || !password || !acknowledged}
                    aria-describedby={needsTick ? undefined : acknowledgesId}
                  >
                    <LogIn aria-hidden="true" />
                    {busy ? 'Signing in…' : 'Sign in'}
                  </Button>
                  {!needsTick && (
                    <p id={acknowledgesId} className={styles.acknowledges}>
                      Selecting Sign in acknowledges the notice above.
                    </p>
                  )}
                </form>
                {options.demoSignIn && (
                  <DemoSignIn returnTo={target} options={options} needsTick={needsTick} acknowledged={acknowledged} />
                )}
              </>
            ) : optionsError ? (
              // No notice, no sign-in: it is shown before any field.
              <ProblemMessage
                error={optionsError}
                action="Could not open the sign-in form"
                actions={<Button onPress={() => void readOptions()}>Try again</Button>}
              />
            ) : (
              <p role="status">Loading…</p>
            )}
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
              Your password is temporary, too old or on a list of leaked passwords, or your two-step sign-in was reset. Choose
              a new password in the classic view: sign in there again, set the new password, and you will come back here.
              {codeGiven === 'authenticator' && ' Your last authentication code is used up, so wait for the next one.'}
              {codeGiven === 'recovery' && ' Your recovery code still works, so use the same one again.'}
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

/** The server's notice, a paragraph at a time, as the Razor sign-in page shows it. */
function LogonNotice({ notice }: { notice: string }) {
  return (
    <section className={styles.notice} aria-label="Notice before you sign in">
      {notice.split('\n\n').map((paragraph, index) => (
        <p key={index}>{paragraph}</p>
      ))}
    </section>
  );
}

function SignInError({ error }: { error: unknown }) {
  if (noticeChanged(error))
    return (
      <StatusMessage kind="error" title="Read the notice first">
        The notice about using this system has changed since this page was opened. Read it below, then sign in.
      </StatusMessage>
    );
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
 * visitor account and redirects back here. Shown only when the server offers it (GET /api/v1/auth/options). It sends the
 * notice shown here, its tick where one is asked for, and the role chosen, as that page's own form does.
 */
function DemoSignIn({
  returnTo,
  options,
  needsTick,
  acknowledged,
}: {
  returnTo: string;
  options: SignInOptions;
  needsTick: boolean;
  acknowledged: boolean;
}) {
  const [token, setToken] = useState<string>();
  const [role, setRole] = useState<string>();
  const acknowledgesId = useId();
  useEffect(() => {
    antiforgeryToken()
      .then((t) => setToken(t.token))
      .catch(() => setToken(undefined));
  }, []);

  return (
    <form
      method="post"
      action={`/Account/Login?handler=Demo&returnUrl=${encodeURIComponent(returnTo)}`}
      className={styles.demo}
    >
      <input type="hidden" name="__RequestVerificationToken" value={token ?? ''} />
      <input type="hidden" name="NoticeVersion" value={options.noticeVersion} />
      {needsTick && acknowledged && <input type="hidden" name="NoticeAcknowledged" value="true" />}
      <p className={styles.demoText}>
        No account? Explore the demo at a fictional agency.
        {options.demoRoles.length > 0 && ' You can switch role inside it.'}
      </p>
      {options.demoRoles.length > 0 && (
        <ChoiceField
          label="Choose your role"
          name="DemoRole"
          options={options.demoRoles.map((r) => ({ id: r.key, label: r.name, description: r.description }))}
          value={role ?? options.demoRoles[0]?.key ?? ''}
          onChange={setRole}
        />
      )}
      <Button
        type="submit"
        isDisabled={!token || !acknowledged}
        aria-describedby={needsTick ? undefined : acknowledgesId}
      >
        <PlayCircle aria-hidden="true" />
        Explore the live demo
      </Button>
      {!needsTick && (
        <p id={acknowledgesId} className={styles.acknowledges}>
          Selecting Explore the live demo acknowledges the notice above.
        </p>
      )}
      <Link className={styles.aboutLink} to="/about">
        What this demo shows
      </Link>
    </form>
  );
}
