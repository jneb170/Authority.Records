import { Lock, Pencil, RotateCw, Save, Unlock } from 'lucide-react';
import { Button } from '../components/Button';
import { LockBadge } from '../components/LockBadge';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import type { RecordLockState } from './useRecordLock';
import styles from './LockBanner.module.css';

export interface LockBannerProps {
  lock: RecordLockState;
  /** Who holds the lock according to the record, when someone does. */
  holder?: { isYou: boolean; name?: string | undefined } | undefined;
  /** Whether the user may edit this record at all (permission and lifecycle); hides Modify when not. */
  canEdit: boolean;
  isSaving?: boolean;
  /** The same record in the classic interface, where a supervisor can take over a lock (#127). */
  classicHref?: string;
  shortcuts?: { modify?: string; save?: string; release?: string };
  /** Release, which a screen with unsaved changes confirms first. Defaults to releasing at once. */
  onRelease?: () => void;
}

function clock(seconds: number) {
  const m = Math.floor(seconds / 60);
  const s = seconds % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}

/**
 * The record's lock state and the actions that go with it, above the form. The Save button submits the form whose
 * id is `form`, so it works from the banner and from the keyboard shortcut alike.
 */
export function LockBanner({
  lock,
  holder,
  canEdit,
  isSaving,
  classicHref,
  shortcuts = {},
  onRelease,
  form,
}: LockBannerProps & { form: string }) {
  const { mode } = lock;

  if (mode === 'editing') {
    return (
      <>
        <div className={styles.banner} role="group" aria-label="Editing">
          <div className={styles.text}>
            <LockBadge holder="you" isYou />
            <span>
              You are editing. The lock lapses in <strong className={styles.clock}>{clock(lock.secondsLeft)}</strong>{' '}
              without input.
            </span>
          </div>
          <div className={styles.actions}>
            <Button onPress={() => (onRelease ? onRelease() : void lock.stopEditing())} isDisabled={isSaving}>
              <Unlock aria-hidden="true" />
              Release
              {shortcuts.release && <kbd aria-hidden="true">{shortcuts.release}</kbd>}
            </Button>
            <Button variant="primary" type="submit" form={form} isDisabled={isSaving}>
              <Save aria-hidden="true" />
              {isSaving ? 'Saving…' : 'Save'}
              {shortcuts.save && <kbd aria-hidden="true">{shortcuts.save}</kbd>}
            </Button>
          </div>
        </div>
        {lock.expiring && (
          <StatusMessage
            kind="warning"
            title={`Your lock lapses in ${lock.secondsLeft} seconds`}
            actions={
              <Button onPress={() => void lock.keepEditing()}>
                <RotateCw aria-hidden="true" />
                Keep editing
              </Button>
            }
          >
            Keep editing renews it. When it lapses, your changes stay on screen but cannot be saved until you modify
            again.
          </StatusMessage>
        )}
      </>
    );
  }

  const modify = (label: string) =>
    canEdit && (
      <Button variant="primary" onPress={() => void lock.startEditing()} isDisabled={mode === 'acquiring'}>
        <Pencil aria-hidden="true" />
        {mode === 'acquiring' ? 'Locking…' : label}
        {shortcuts.modify && <kbd aria-hidden="true">{shortcuts.modify}</kbd>}
      </Button>
    );

  return (
    <>
      {mode === 'lapsed' && (
        <StatusMessage kind="error" title="Your lock lapsed" actions={modify('Modify again')}>
          Your changes are still on screen. Modify again to take the lock and save them, if nobody else has taken it.
        </StatusMessage>
      )}
      {mode === 'lost' && (
        <ProblemMessage error={lock.problem} action="You no longer hold the lock" actions={modify('Modify again')} />
      )}
      {mode !== 'lost' && lock.problem && <ProblemMessage error={lock.problem} action="Could not lock the record" />}
      {mode !== 'lapsed' && mode !== 'lost' && (
        <div className={styles.bar}>
          {holder && !holder.isYou ? (
            <p className={styles.text}>
              <LockBadge holder={holder.name} />
              <span>Read only while {holder.name ?? 'another user'} edits it.</span>
              {classicHref && (
                <a href={classicHref} className={styles.link}>
                  Open in the classic view to take over the lock
                </a>
              )}
            </p>
          ) : holder?.isYou ? (
            <p className={styles.text}>
              <LockBadge holder="you" isYou />
              <span>You hold this record&rsquo;s lock from another tab or an earlier visit.</span>
            </p>
          ) : (
            <p className={styles.text}>
              <Lock aria-hidden="true" className={styles.icon} />
              <span>Not locked.</span>
            </p>
          )}
          <div className={styles.actions}>
            {(!holder || holder.isYou) && modify(holder?.isYou ? 'Resume editing' : 'Modify')}
          </div>
        </div>
      )}
    </>
  );
}
