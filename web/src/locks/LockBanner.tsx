import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Lock, Pencil, RotateCw, Save, Unlock, UserRoundCog } from 'lucide-react';
import { useAgencySettings } from '../api/agency';
import type { LockHolder, LockTakenOver } from '../api/problems';
import { Button } from '../components/Button';
import { StickyActions } from '../components/StickyActions';
import { editingBarButton, firstEditableField } from '../components/focusAfterDialog';
import { LockBadge } from '../components/LockBadge';
import { ProblemMessage } from '../components/ProblemMessage';
import { StatusMessage } from '../components/StatusMessage';
import { formatInstant, utcInstant } from '../time/zonedTime';
import { NewestReadNotSeen, TakeOverDialog } from './TakeOverDialog';
import type { RecordLockState } from './useRecordLock';
import styles from './LockBanner.module.css';

export interface LockBannerProps {
  lock: RecordLockState;
  /**
   * Who holds the lock according to the record, when someone does. With `userId` (the record's `lockedByUserId`), a
   * refused Modify that named someone else is taken as out of date: its name is not shown and no take-over is offered
   * from it until Modify is pressed again.
   */
  holder?: { isYou: boolean; name?: string | undefined; userId?: string | null | undefined } | undefined;
  /**
   * Whether the user may edit this record at all (permission and lifecycle); hides Modify when not. Lock take-over is
   * offered only to a user who may edit the record and whom the server's lock refusal allows to (`canTakeOver`).
   */
  canEdit: boolean;
  /** Something else on the screen holds the lock for a moment (Verify on a location): Modify waits until it has let it go. */
  isBusy?: boolean;
  isSaving?: boolean;
  /**
   * The same record in the classic interface, linked for taking over a lock where the API has no take-over route
   * for this record type. Where it has one (incidents, arrests, names, locations, narratives, property items) the banner takes over itself
   * and the link is not shown.
   */
  classicHref?: string;
  shortcuts?: { modify?: string; save?: string; release?: string };
  /**
   * Release, which a screen with unsaved changes confirms first. Defaults to releasing at once. Also what "Show the
   * newest version" does after the lock was taken over: the screen confirms discarding the changes left on screen
   * and puts the newest values back in the form.
   */
  onRelease?: () => void;
  /** What else the editing bar offers, between Release and Save. */
  editingActions?: ReactNode;
  /**
   * Modify, where the record needs more than taking its lock (an approved incident report asks for a reason first,
   * 1.1 PR 3). Defaults to `lock.startEditing()`.
   */
  onModify?: () => void;
  /**
   * The Modify button's words while viewing, where the record's action is something else ("Correct issued citation…"
   * on an issued citation, which asks first through `onModify`). Defaults to "Modify".
   */
  modifyLabel?: string;
  /**
   * Why Save cannot be pressed now, when it cannot (roadmap 1.23, owner ruling on question 4): a subform holding
   * input that the record's Save would drop or strand. Save is disabled and the reason is shown beside it. The screen
   * keeps its Save hotkey and its form's submit out of reach too.
   */
  saveBlocked?: string | undefined;
}

/** How long a take-over waits for the screen to show the record read again before it lets the lock go. */
const newestReadTimeoutMs = 15_000;

function clock(seconds: number) {
  const m = Math.floor(seconds / 60);
  const s = seconds % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}

/**
 * The record's lock state and the actions that go with it, in the mode bar stuck to the bottom of the screen
 * (`StickyActions`, roadmap 1.23 D14): Viewing with Modify, or Editing with the lock's clock, Release and Save, and the
 * lapse warning and the lapsed and taken-over notices above that row, so they are seen at any scroll position. A user
 * who may not edit the record sees the read-only state above the form instead. The Save button submits the form whose
 * id is `form`, so it works from the bar and from the keyboard shortcut alike.
 *
 * Lock take-over (issue #127) is here, for every record type the API can take a lock over on: Modify on a record
 * someone else holds asks the server, whose refusal names the holder and says whether this user may take over; the
 * banner then offers "Take over the lock", asks for the reason, and edits from the newest read. The former holder's
 * next save, renew or release is refused; the banner then says who took the lock, when and why, and leaves what they
 * typed on screen, read only, until they choose to show the newest version.
 */
export function LockBanner({
  lock,
  holder,
  canEdit,
  isBusy = false,
  isSaving,
  classicHref,
  shortcuts = {},
  onRelease,
  editingActions,
  onModify,
  modifyLabel = 'Modify',
  saveBlocked,
  form,
}: LockBannerProps & { form: string }) {
  const { mode } = lock;
  const [takeOverFrom, setTakeOverFrom] = useState<LockHolder>();
  const [tookOverFrom, setTookOverFrom] = useState<LockHolder>();
  // The refusal of the last take-over, so the banner heads it as one (a 403 `forbidden` carries no take-over code).
  const [takeOverRefusal, setTakeOverRefusal] = useState<unknown>();
  const focusFormAfterTakeOver = useRef(false);
  const focusRefusalAfterTakeOver = useRef(false);
  const refusalMessage = useRef<HTMLDivElement>(null);

  // Whether the record has shown a holder since the current refusal arrived (see `outOfDate` below).
  const [refusalSeen, setRefusalSeen] = useState<{ problem: unknown; sawHolder: boolean }>({
    problem: undefined,
    sawHolder: false,
  });
  if (refusalSeen.problem !== lock.problem) setRefusalSeen({ problem: lock.problem, sawHolder: holder !== undefined });
  else if (!refusalSeen.sawHolder && holder !== undefined) setRefusalSeen({ ...refusalSeen, sawHolder: true });

  // The success message belongs to the edit the take-over started; it goes when that edit ends.
  const [shownMode, setShownMode] = useState(mode);
  if (shownMode !== mode) {
    setShownMode(mode);
    if (mode !== 'editing') setTookOverFrom(undefined);
  }

  // A fresh read of the record says someone else holds the lock while this screen edits under it, after a read had
  // shown it as this user's: ask the server now (a renewal), so its refusal says who took it over before the user
  // types more. (Right after Modify the record may still show the previous holder until it is read again.)
  const holderIsYou = holder?.isYou === true;
  const holderIsOther = holder !== undefined && !holder.isYou;
  const keepEditing = useRef(lock.keepEditing);
  const sawYouWhileEditing = useRef(false);
  useEffect(() => {
    keepEditing.current = lock.keepEditing;
  });
  useEffect(() => {
    if (mode !== 'editing') sawYouWhileEditing.current = false;
    else if (holderIsYou) sawYouWhileEditing.current = true;
    else if (holderIsOther && sawYouWhileEditing.current) void keepEditing.current();
  }, [mode, holderIsYou, holderIsOther]);

  // After a take-over, editing starts only once the screen shows the record read again with this user holding the lock,
  // whatever the screen's onLockChanged returns: a save replaces every field, so editing older values would undo
  // what the previous holder saved. The dialog stays open, busy, until then.
  const holderIsYouNow = useRef(holderIsYou);
  const newestReadArrived = useRef<() => void>(undefined);
  useEffect(() => {
    holderIsYouNow.current = holderIsYou;
    if (holderIsYou) newestReadArrived.current?.();
  }, [holderIsYou]);
  // Called by the hook once the lock is this user's, so the time allowed starts then. Cancelled by `stop`.
  const newestRead = () => {
    let timer = 0;
    const wait = () =>
      new Promise<void>((resolve, reject) => {
        if (holderIsYouNow.current) return resolve(); // read again already
        newestReadArrived.current = resolve;
        timer = window.setTimeout(() => reject(new NewestReadNotSeen()), newestReadTimeoutMs);
      });
    return {
      wait,
      stop: () => {
        window.clearTimeout(timer);
        newestReadArrived.current = undefined;
      },
    };
  };

  // After a refused take-over, focus goes to the refusal once the dialog has closed (its trigger is gone) and the
  // refusal is on screen: one naming a new holder shows once the record is read again.
  useEffect(() => {
    if (!focusRefusalAfterTakeOver.current || takeOverFrom || !refusalMessage.current) return;
    focusRefusalAfterTakeOver.current = false;
    let inner = 0;
    const outer = requestAnimationFrame(() => {
      inner = requestAnimationFrame(() => refusalMessage.current?.focus());
    });
    return () => {
      cancelAnimationFrame(outer);
      cancelAnimationFrame(inner);
    };
  });

  // After a take-over, focus goes to the form's first field, or to the bar's first button where the form opens by part
  // (components/FormPart.tsx) and none is open, once the dialog has closed and returned focus.
  useEffect(() => {
    if (mode !== 'editing' || !focusFormAfterTakeOver.current) return;
    focusFormAfterTakeOver.current = false;
    let inner = 0;
    const outer = requestAnimationFrame(() => {
      inner = requestAnimationFrame(() => (firstEditableField(form) ?? editingBarButton())?.focus());
    });
    return () => {
      cancelAnimationFrame(outer);
      cancelAnimationFrame(inner);
    };
  }, [mode, form]);

  const dialog = lock.takeOver && (
    <TakeOverDialog
      holder={takeOverFrom}
      onCancel={() => setTakeOverFrom(undefined)}
      onConfirm={async (reason, holderId) => {
        if (!lock.takeOver) throw new Error('This record type has no take-over route.');
        focusFormAfterTakeOver.current = true;
        const read = newestRead();
        try {
          return await lock.takeOver(reason, holderId, read.wait);
        } catch (e) {
          focusFormAfterTakeOver.current = false;
          setTakeOverRefusal(e);
          throw e;
        } finally {
          read.stop();
        }
      }}
      onDone={(outcome) => {
        // Released meanwhile: the lock was simply taken, with nobody's taken over.
        if (outcome === 'taken-over') setTookOverFrom(takeOverFrom);
        setTakeOverFrom(undefined);
      }}
      onRefused={() => {
        // The offer the dialog opened from is gone with the refusal: focus goes to the message that says why.
        focusRefusalAfterTakeOver.current = true;
        setTakeOverFrom(undefined);
      }}
    />
  );

  if (mode === 'editing') {
    const blockedId = `${form}-save-blocked`;
    return (
      <>
        {tookOverFrom && (
          <StatusMessage kind="success" title="You hold the lock now" dismissible>
            You took over {tookOverFrom.displayName || 'the other user'}&rsquo;s lock. The form shows the newest saved
            version.
          </StatusMessage>
        )}
        <StickyActions>
          {lock.expiring && (
            // Marked for the crawl's R5, which does not count this short-lived warning (D15).
            <div className={styles.warning} data-lapse-warning>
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
            </div>
          )}
          <div className={styles.banner} role="group" aria-label="Editing" data-editing-bar>
            <div className={styles.text}>
              <span className={`${styles.mode} ${styles.modeEditing}`}>Editing</span>
              <span>
                {/* The label says it on a phone, where the bar is kept to one line of text (R5). */}
                <span className={styles.onWide}>You are editing. </span>The lock lapses in{' '}
                <strong className={styles.clock}>{clock(lock.secondsLeft)}</strong>
                <span className={styles.onWide}> without input</span>.
              </span>
            </div>
            {saveBlocked && (
              <p id={blockedId} className={styles.blocked} role="status">
                {saveBlocked}
              </p>
            )}
            <div className={styles.actions}>
              <Button onPress={() => (onRelease ? onRelease() : void lock.stopEditing())} isDisabled={isSaving}>
                <Unlock aria-hidden="true" />
                Release
                {shortcuts.release && <kbd aria-hidden="true">{shortcuts.release}</kbd>}
              </Button>
              {editingActions}
              <Button
                variant="primary"
                type="submit"
                form={form}
                isDisabled={isSaving || saveBlocked !== undefined}
                aria-describedby={saveBlocked ? blockedId : undefined}
              >
                <Save aria-hidden="true" />
                {isSaving ? 'Saving…' : 'Save'}
                {shortcuts.save && <kbd aria-hidden="true">{shortcuts.save}</kbd>}
              </Button>
            </div>
          </div>
        </StickyActions>
        {dialog}
      </>
    );
  }

  // Leaves an edit that ended unsaved (lapsed, lost): the screen confirms discarding what is on screen and shows the
  // newest version. The only way out of a lock taken over, so nothing typed is dropped without the user choosing to.
  const showNewest = (
    <Button onPress={() => (onRelease ? onRelease() : void lock.stopEditing())}>Show the newest version</Button>
  );

  const modify = (label: string) =>
    canEdit && (
      <Button
        variant="primary"
        onPress={() => {
          focusRefusalAfterTakeOver.current = false;
          if (onModify) onModify();
          else void lock.startEditing();
        }}
        isDisabled={mode === 'acquiring' || isBusy}
      >
        <Pencil aria-hidden="true" />
        {mode === 'acquiring' ? 'Locking…' : label}
        {shortcuts.modify && <kbd aria-hidden="true">{shortcuts.modify}</kbd>}
      </Button>
    );

  // The refusal of Modify (or of a take-over) while viewing. When it names another holder and says this user may take
  // over, and the record still shows them holding it, take-over is offered with it.
  const shown = mode === 'view' || mode === 'acquiring' ? lock.problem : undefined;
  // A refusal naming a holder is out of date once the record, read since, shows the lock changed hands: held by this
  // user, held by someone else (with `holder.userId`), or free after it had shown a holder. Until such a read, the
  // refusal stands (the record may not have been read again yet, or the screen may not pass `holder`).
  const lockedBy = shown?.problem.lockedBy;
  const outOfDate =
    lockedBy !== undefined &&
    lockedBy !== null &&
    (holderIsYou ||
      (holder?.userId != null && holder.userId !== lockedBy.userId) ||
      (holder === undefined && refusalSeen.sawHolder));
  const refusal = outOfDate ? undefined : shown;
  const offerFrom =
    lock.takeOver &&
    canEdit &&
    mode === 'view' &&
    holder !== undefined &&
    !holder.isYou &&
    refusal?.problem.canTakeOver === true &&
    refusal.problem.lockedBy
      ? refusal.problem.lockedBy
      : undefined;
  const holderName = holder?.name ?? refusal?.problem.lockedBy?.displayName ?? undefined;
  const isTakeOverRefusal =
    refusal !== undefined &&
    (refusal === takeOverRefusal || (refusal.code?.startsWith('record.lock.takeover') ?? false));

  const notices = (
    <>
      {mode === 'lapsed' && (
        <StatusMessage
          kind="error"
          title="Your lock lapsed"
          actions={
            <>
              {modify(modifyLabel === 'Modify' ? 'Modify again' : modifyLabel)}
              {showNewest}
            </>
          }
        >
          Your changes are still on screen. Modify again to take the lock and save them, if nobody else has taken it.
        </StatusMessage>
      )}
      {mode === 'lapsed' && lock.problem && <ProblemMessage error={lock.problem} action="Could not lock the record" />}
      {mode === 'lost' && lock.takenOver && <TakenOverNotice takenOver={lock.takenOver} actions={showNewest} />}
      {mode === 'lost' && !lock.takenOver && (
        <ProblemMessage
          error={lock.problem}
          action="You no longer hold the lock"
          actions={
            <>
              {modify(modifyLabel === 'Modify' ? 'Modify again' : modifyLabel)}
              {showNewest}
            </>
          }
        />
      )}
    </>
  );
  const refused = refusal && (
    <div ref={refusalMessage} tabIndex={-1}>
      <ProblemMessage
        error={refusal}
        action={isTakeOverRefusal ? 'Could not take over the lock' : 'Could not lock the record'}
        actions={
          offerFrom && (
            <Button variant="danger" onPress={() => setTakeOverFrom(offerFrom)}>
              <UserRoundCog aria-hidden="true" />
              Take over the lock…
            </Button>
          )
        }
      />
    </div>
  );
  const viewing = mode !== 'lapsed' && mode !== 'lost' && (
    <div className={styles.bar} role="group" aria-label="Viewing">
      <p className={styles.text}>
        {canEdit && <span className={styles.mode}>Viewing</span>}
        {holder && !holder.isYou ? (
          <>
            <LockBadge holder={holderName} />
            <span>Read only while {holderName ?? 'another user'} edits it.</span>
            {classicHref && !lock.takeOver && (
              <a href={classicHref} className={styles.link}>
                Open in the classic view to take over the lock
              </a>
            )}
          </>
        ) : holder?.isYou ? (
          <>
            <LockBadge holder="you" isYou />
            <span>You hold this record&rsquo;s lock from another tab or an earlier visit.</span>
          </>
        ) : (
          <>
            <Lock aria-hidden="true" className={styles.icon} />
            <span>Not locked.</span>
          </>
        )}
      </p>
      {/* Modify also on a record someone else holds: the server gives the lock if they have let it go, or says
          who holds it and whether this user may take it over. */}
      {canEdit && <div className={styles.actions}>{modify(holder?.isYou ? 'Resume editing' : modifyLabel)}</div>}
    </div>
  );

  // The mode bar with Modify, and what Modify or the lock's end can bring up, stay in reach in the action slot. A user
  // who may not edit the record has nothing to press there: the read-only state sits above the form, in place.
  const content = (
    <>
      {notices}
      {refused}
      {viewing}
    </>
  );
  return (
    <>
      {canEdit || mode === 'lapsed' || mode === 'lost' || refused ? <StickyActions>{content}</StickyActions> : content}
      {dialog}
    </>
  );
}

/** What the former holder sees once a save, renew or release was refused because their lock was taken over. */
function TakenOverNotice({ takenOver, actions }: { takenOver: LockTakenOver; actions: ReactNode }) {
  const { data: settings } = useAgencySettings();
  const who = takenOver.displayName || 'Another user';
  const at = utcInstant(takenOver.takenAt);
  // The agency's zone and clock; stated as UTC when the settings cannot be read, never a guessed zone.
  const when = Number.isFinite(at)
    ? formatInstant(at, settings?.timeZoneId ?? 'UTC', settings?.timeDisplayFormat ?? '24h')
    : undefined;
  return (
    <StatusMessage kind="error" title={`${who} took over your lock`} actions={actions}>
      <p>
        {who} took over your lock on this record
        {when && (
          <>
            {' '}
            on <time dateTime={takenOver.takenAt}>{when}</time>
          </>
        )}
        . Their reason: &ldquo;{takenOver.reason}&rdquo;
      </p>
      <p>
        Your changes since your last save were not saved. They stay on screen, read only, so you can copy them. To edit
        again, show the newest version first.
      </p>
    </StatusMessage>
  );
}
