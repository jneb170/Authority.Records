// The lock screen (roadmap 1.5 PR 3b; D5, D16; CJIS AC-11 and IA-5 j (11)): once the session has locked, it covers the
// whole viewport, not the outlet alone. The header, the navigation, the action slot, the agency selector and anything
// open in a portal (a dialog, a popover) are hidden and inert behind it, it is the top-most layer, and the document title
// drops the record's number. The page under it keeps its state and unsaved work; after the unlock it shows again as it
// was, with the focus back where it was. auth/sessionLock.ts decides when it shows; the server decides whether the
// session is locked (D5), so nothing here unlocks without POST /api/v1/auth/reauthenticate.
import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from './actionSlot';
import { useQueryClient } from '@tanstack/react-query';
import { Lock, LogOut } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { readAfterUnlock } from '../auth/activeAgency';
import { signOut, type CurrentUser } from '../auth/session';
import { checkSessionLock, unlockSession, useSessionLock, type UnlockInfo } from '../auth/sessionLock';
import { Button } from '../components/Button';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import { TextField } from '../components/fields';
import styles from './LockScreen.module.css';

/** The title while locked: a record's number in the tab or the taskbar would show past the cover. */
export const lockedTitle = 'Session locked — Authority Records';

/** Marks what the lock hides (LockScreen.module.css hides it). */
const hiddenMark = 'data-session-hidden';
const coverMark = 'data-session-cover';

export function LockScreen({ user }: { user: CurrentUser }) {
  const { locked, unlock, unreachable } = useSessionLock();
  useHideOutside(locked);
  useLockedTitle(locked);
  useReadAgainAfterUnlock(locked);
  return (
    <ModalOverlay
      isOpen={locked}
      isDismissable={false}
      isKeyboardDismissDisabled
      className={styles.cover}
      data-session-cover=""
      // React Aria leaves a top layer usable when another modal opens later (it would otherwise make the cover inert,
      // and the lock impossible to unlock), and lets focus move into it from that modal's focus scope.
      data-react-aria-top-layer=""
    >
      <Modal className={styles.modal}>
        <Dialog className={styles.dialog}>
          <p className={styles.brand}>
            <span className={styles.brandMark} aria-hidden="true">
              AR
            </span>
            Authority Records
          </p>
          <Heading slot="title" className={styles.title}>
            <Lock aria-hidden="true" className={styles.titleIcon} />
            Session locked
          </Heading>
          <p className={styles.who}>
            Signed in as <strong>{user.displayName ?? user.email}</strong>
          </p>
          <LockBody unlock={unlock} unreachable={unreachable} />
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function LockBody({ unlock, unreachable }: { unlock: UnlockInfo | undefined; unreachable: boolean }) {
  if (unreachable)
    return (
      <>
        <StatusMessage kind="warning" title="Cannot reach the server">
          Your session locked after a period without activity, and the server cannot be reached to unlock it. Your work
          on this page is kept. Check the connection, then try again.
        </StatusMessage>
        <div className={styles.actions}>
          {/* Initial focus inside a modal dialog is the dialog pattern (WAI-ARIA APG), not a page-load jump. */}
          {/* eslint-disable-next-line jsx-a11y/no-autofocus */}
          <Button variant="primary" autoFocus onPress={checkSessionLock}>
            Try again
          </Button>
          <SignOutButton />
        </div>
      </>
    );
  if (!unlock)
    return (
      <>
        <p className={styles.text} role="status">
          Your session has been inactive. Checking it with the server…
        </p>
        <div className={styles.actions}>
          <SignOutButton />
        </div>
      </>
    );
  if (!unlock.canUnlock)
    return (
      <>
        <p className={styles.text}>
          {unlock.demo
            ? 'The demo has been switched off, so this session cannot continue. Sign in again.'
            : 'You have been away too long to unlock with a password alone, and this account has no authenticator. Sign out and sign in again.'}
        </p>
        <div className={styles.actions}>
          <SignOutButton label="Sign out and sign in again" primary />
        </div>
      </>
    );
  return <UnlockForm needsCode={unlock.needsCode} demo={unlock.demo} />;
}

function UnlockForm({ needsCode, demo }: { needsCode: boolean; demo: boolean }) {
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<unknown>();
  // The server asked for the code (the 30-minute mark passed while the cover was up): the field stays, and is sent.
  const [codeAsked, setCodeAsked] = useState(false);
  const withCode = !demo && (needsCode || codeAsked);
  const passwordField = useRef<HTMLInputElement & HTMLTextAreaElement>(null);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setError(undefined);
    try {
      await unlockSession(demo ? null : password, withCode ? code : null);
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
      <p className={styles.text}>
        {demo
          ? 'Your demo session locked after a period without activity. Choose Continue to carry on.'
          : withCode
            ? 'Your session locked after a period without activity. You have been away 30 minutes or more, so enter your password and the code from your authenticator app, or a recovery code.'
            : 'Your session locked after a period without activity. Enter your password to carry on.'}
      </p>
      {error !== undefined && !fieldErrors && <UnlockError error={error} />}
      {fieldMessages.length > 0 && (
        <StatusMessage kind="error" title="Not unlocked">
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
      <div className={styles.actions}>
        {/* eslint-disable-next-line jsx-a11y/no-autofocus -- the dialog pattern, as above: Continue is the one action */}
        <Button variant="primary" type="submit" isPending={busy} autoFocus={demo}>
          {demo ? 'Continue' : busy ? 'Unlocking…' : 'Unlock'}
        </Button>
        <SignOutButton />
      </div>
    </form>
  );
}

function UnlockError({ error }: { error: unknown }) {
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
  return <ProblemMessage error={error} action="Could not unlock" />;
}

function SignOutButton({ label = 'Sign out', primary = false }: { label?: string; primary?: boolean }) {
  const queryClient = useQueryClient();
  const [busy, setBusy] = useState(false);
  return (
    <Button
      variant={primary ? 'primary' : 'quiet'}
      isPending={busy}
      onPress={() => {
        setBusy(true);
        void signOut(queryClient).finally(() => setBusy(false));
      }}
    >
      <LogOut aria-hidden="true" />
      {label}
    </Button>
  );
}

/**
 * While locked, everything on the page but the lock screen is hidden and inert: the app, and every other portal (an
 * open dialog, popover or menu), including one that opens while locked. Only what this hook changed is put back, so a
 * dialog that was open before the lock is still modal after it.
 */
function useHideOutside(locked: boolean) {
  useLayoutEffect(() => {
    if (!locked) return;
    const changed: { element: HTMLElement; inert: boolean; ariaHidden: boolean }[] = [];
    const hide = (node: Node) => {
      if (!(node instanceof HTMLElement) || keepShown(node) || node.hasAttribute(hiddenMark)) return;
      const entry = {
        element: node,
        inert: !node.hasAttribute('inert'),
        ariaHidden: node.getAttribute('aria-hidden') !== 'true',
      };
      node.setAttribute(hiddenMark, '');
      if (entry.inert) node.setAttribute('inert', '');
      if (entry.ariaHidden) node.setAttribute('aria-hidden', 'true');
      changed.push(entry);
    };
    Array.from(document.body.children).forEach(hide);
    const observer = new MutationObserver((records) => records.forEach((record) => record.addedNodes.forEach(hide)));
    observer.observe(document.body, { childList: true });
    return () => {
      observer.disconnect();
      for (const { element, inert, ariaHidden } of changed) {
        element.removeAttribute(hiddenMark);
        if (inert) element.removeAttribute('inert');
        if (ariaHidden) element.removeAttribute('aria-hidden');
      }
    };
  }, [locked]);
}

/**
 * The lock screen's own portal, React Aria's live announcer and the focus scope's markers stay as they are, and so do
 * custom elements: this app renders none, and a browser extension's overlay (a password manager filling the unlock form)
 * is one.
 */
function keepShown(element: HTMLElement): boolean {
  return (
    element.tagName.includes('-') ||
    element.hasAttribute(coverMark) ||
    element.querySelector(`[${coverMark}]`) !== null ||
    element.hasAttribute('data-live-announcer') ||
    element.hasAttribute('data-focus-scope-start') ||
    element.hasAttribute('data-focus-scope-end') ||
    ['SCRIPT', 'STYLE', 'LINK', 'TEMPLATE', 'NOSCRIPT'].includes(element.tagName)
  );
}

/** While locked the title is the lock's; the page's own (or the one a screen set meanwhile) comes back at the unlock. */
function useLockedTitle(locked: boolean) {
  useLayoutEffect(() => {
    if (!locked) return;
    let pageTitle = document.title;
    document.title = lockedTitle;
    const observer = new MutationObserver(() => {
      if (document.title === lockedTitle) return;
      pageTitle = document.title;
      document.title = lockedTitle;
    });
    observer.observe(document.head, { subtree: true, childList: true, characterData: true });
    return () => {
      observer.disconnect();
      document.title = pageTitle;
    };
  }, [locked]);
}

/** Reads refused while locked waited (auth/activeAgency.ts, `retryQuery`); after the unlock they are made anew. */
function useReadAgainAfterUnlock(locked: boolean) {
  const queryClient = useQueryClient();
  const wasLocked = useRef(false);
  useEffect(() => {
    if (wasLocked.current && !locked) readAfterUnlock(queryClient);
    wasLocked.current = locked;
  }, [locked, queryClient]);
}
