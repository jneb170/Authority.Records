// A temporary password, shown this once (roadmap 1.5, D14; CJIS IA-5 e): on the Users page, and when an agency's setup made
// its first administrator (1.5 PR 9). Nothing keeps it: whoever shows it holds it in the screen's state alone.
import { useState } from 'react';
import { useShownOnce } from '../auth/activeAgency';
import { Button } from './Button';
import styles from './TemporaryPassword.module.css';

/** TemporaryPasswords.Lifetime (roadmap 1.5, D14): the user sets their own password within this many days. */
export const temporaryPasswordDays = 7;

/** The panel's heading, for whoever moves the focus to it. */
export const temporaryPasswordTitleId = 'temporary-password-title';

export function TemporaryPassword({
  password,
  forName,
  onDone,
}: {
  password: string;
  forName: string;
  /** Forgets it, where the page stays on screen afterwards. */
  onDone?: () => void;
}) {
  // Another agency's tab or a switch of agency must not take it away unasked.
  useShownOnce();
  const [copied, setCopied] = useState<string>();
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(password);
      setCopied('Copied.');
    } catch {
      setCopied('This browser did not allow copying. Select the password and copy it.');
    }
  };
  return (
    <section className={styles.panel} aria-labelledby={temporaryPasswordTitleId}>
      <h2 id={temporaryPasswordTitleId} tabIndex={-1} className={styles.title}>
        Temporary password for {forName}
      </h2>
      <p>Give this password to the user in person. It is shown only now.</p>
      <div className={styles.row}>
        {/* A code element cannot be named (ARIA 1.2): the group around it carries the name. */}
        <span role="group" aria-label="Temporary password">
          <code className={styles.value}>{password}</code>
        </span>
        <Button onPress={() => void copy()}>Copy</Button>
        <span role="status" className={styles.copied}>
          {copied}
        </span>
      </div>
      <p>
        <strong>The user must change it at first sign-in, within {temporaryPasswordDays} days.</strong>
      </p>
      {onDone && (
        <Button variant="primary" onPress={onDone}>
          Done
        </Button>
      )}
    </section>
  );
}
