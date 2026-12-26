// "Confirm it's you" (roadmap 1.5 PR 7b; D19, CJIS IA-11, AC-6(1)): shown over whatever the person is doing, a dialog
// included, when the server refuses an administrator's change because their password was given too long ago. The page behind
// keeps what was typed. Once the password is accepted the refused request is sent again as it was (api/client.ts); closing
// this leaves everything as it is. The server decides whether to ask; nothing here lets a change through.
import { useEffect, useState } from 'react';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { api, unwrap } from '../api/client';
import { reauthentication, useReauthenticationQuestion } from '../auth/reauthentication';
import type { CurrentUser } from '../auth/session';
import { Button } from '../components/Button';
import { ModalOverlay } from './actionSlot';
import { PasswordCheck } from './PasswordCheck';
import dialog from '../components/dialog.module.css';
import styles from './ReauthenticatePrompt.module.css';

export interface ReauthenticatePromptProps {
  user: CurrentUser;
  /** Where the person is. Leaving it closes the question: the screen the change was made on is gone. */
  page: string;
}

export function ReauthenticatePrompt({ user, page }: ReauthenticatePromptProps) {
  const question = useReauthenticationQuestion();
  useEffect(() => reauthentication.promptOnShow(), []);
  useEffect(() => () => reauthentication.answer(reauthentication.open(), 'cancelled'), [page]);
  const cancel = () => reauthentication.answer(question, 'cancelled');
  return (
    <ModalOverlay
      isOpen={question !== 0}
      // Escape cancels; a press outside does not, so a stray click never throws the change away.
      isDismissable={false}
      onOpenChange={(open) => !open && cancel()}
      className={dialog.overlay}
    >
      <Modal className={dialog.modal}>
        <Dialog className={dialog.dialog}>
          <Heading slot="title" className={dialog.title}>
            Confirm it’s you
          </Heading>
          <p className={styles.who}>
            Signed in as <strong>{user.displayName ?? user.email}</strong>
          </p>
          <Question key={question} question={question} mayBeDemo={user.isDemoUser} onCancel={cancel} />
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function Question({ question, mayBeDemo, onCancel }: { question: number; mayBeDemo: boolean; onCancel: () => void }) {
  // Only a session the demo button issued has no password to give, and only the server knows that it did (D16).
  const [demo, setDemo] = useState<boolean | undefined>(mayBeDemo ? undefined : false);
  useEffect(() => {
    if (!mayBeDemo) return;
    let current = true;
    unwrap(() => api.GET('/api/v1/auth/session')).then(
      (session) => current && setDemo(session.demo),
      () => current && setDemo(false),
    );
    return () => {
      current = false;
    };
  }, [mayBeDemo]);

  if (demo === undefined) return <p role="status">Checking your session…</p>;
  return (
    <PasswordCheck
      check={async (password, code) => {
        await unwrap(() => api.POST('/api/v1/auth/reauthenticate', { body: { password, code } }));
        reauthentication.answer(question, 'confirmed');
      }}
      demo={demo}
      explain={(withCode) =>
        demo
          ? 'This is an administrator’s change. Choose Continue to make it.'
          : withCode
            ? 'Enter your password and the code from your authenticator app, or a recovery code, to make this change.'
            : 'Enter your password again to make this change. Administrator changes ask for it when a few minutes have passed since you last gave it, or every time if an agency you belong to is set up that way.'
      }
      refusedTitle="Not confirmed"
      failedAction="Could not confirm your password"
      actions={(busy) => (
        <div className={dialog.actions}>
          <Button onPress={onCancel}>Cancel</Button>
          {/* eslint-disable-next-line jsx-a11y/no-autofocus -- the dialog pattern: Continue is the one thing to do */}
          <Button variant="primary" type="submit" isPending={busy} autoFocus={demo}>
            {demo ? 'Continue' : busy ? 'Checking…' : 'Confirm'}
          </Button>
        </div>
      )}
    />
  );
}
