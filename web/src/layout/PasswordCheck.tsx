// The password asked of somebody already signed in: to unlock their session (LockScreen.tsx, roadmap 1.5 PR 3b) or to confirm
// who they are before an administrator's change (ReauthenticatePrompt.tsx, PR 7b). One form, so both ask, refuse and clear the
// fields alike; POST /api/v1/auth/reauthenticate decides both.
import { useRef, useState, type FormEvent, type ReactNode } from 'react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import { TextField } from '../components/fields';
import styles from './PasswordCheck.module.css';

export interface PasswordCheckProps {
  /** Sends what was typed (nothing, for a demo visitor); throws the server's refusal, which is shown here. */
  check: (password: string | null, code: string | null) => Promise<void>;
  /** The server wants the second factor too. It is also asked for when a refusal says so. */
  needsCode?: boolean;
  /** A session the demo button issued: it has no password to give, and chooses Continue (D16). */
  demo?: boolean;
  explain: (withCode: boolean) => ReactNode;
  /** The title over the messages of fields left empty. */
  refusedTitle: string;
  /** What was being done, for an unexpected error: "Could not unlock". */
  failedAction: string;
  /** The buttons; the one that sends is a submit button. */
  actions: (busy: boolean) => ReactNode;
}

export function PasswordCheck({
  check,
  needsCode = false,
  demo = false,
  explain,
  refusedTitle,
  failedAction,
  actions,
}: PasswordCheckProps) {
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>();
  // The server asked for the code (the 30-minute mark passed while the form was up): the field stays, and is sent.
  const [codeAsked, setCodeAsked] = useState(false);
  const withCode = !demo && (needsCode || codeAsked);
  const passwordField = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      await check(demo ? null : password, withCode ? code : null);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation && e.problem.errors?.Code) setCodeAsked(true);
      setError(e);
      setPassword('');
      setCode('');
      passwordField.current?.focus();
    } finally {
      setBusy(false);
    }
  }

  const fieldErrors =
    error instanceof ApiProblem && error.code === ProblemCodes.validation ? error.problem.errors : undefined;
  // The fields' messages, also as one alert: focus goes back to the password, so the code's message is announced here.
  const fieldMessages = fieldErrors ? Object.values(fieldErrors).flat() : [];
  return (
    <form onSubmit={(event) => void submit(event)} className={styles.form} noValidate>
      <p className={styles.text}>{explain(withCode)}</p>
      {error !== undefined && !fieldErrors && <CheckError error={error} action={failedAction} />}
      {fieldMessages.length > 0 && (
        <StatusMessage kind="error" title={refusedTitle}>
          {fieldMessages.join(' ')}
        </StatusMessage>
      )}
      {!demo && (
        <>
          <TextField
            label="Password"
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={setPassword}
            error={fieldErrors?.Password?.[0]}
            inputRef={passwordField}
            isRequired
            // Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump.
            // eslint-disable-next-line jsx-a11y/no-autofocus
            autoFocus
          />
          {withCode && (
            <TextField
              label="Authenticator or recovery code"
              autoComplete="one-time-code"
              maxLength={32}
              value={code}
              onChange={setCode}
              error={fieldErrors?.Code?.[0]}
              isRequired
            />
          )}
        </>
      )}
      {actions(busy)}
    </form>
  );
}

function CheckError({ error, action }: { error: unknown; action: string }) {
  // The server's words: "That password or code was not accepted.", or "This session cannot be unlocked…".
  if (
    error instanceof ApiProblem &&
    (error.code === ProblemCodes.signInFailed || error.code === ProblemCodes.forbidden)
  )
    return (
      <StatusMessage kind="error" title={error.problem.title ?? 'Not accepted'}>
        {error.problem.detail}
      </StatusMessage>
    );
  return <ProblemMessage error={error} action={action} />;
}
