// The user's own keyboard shortcuts (roadmap 5.3; 3.11, D25): New, Modify, Save and Release, each in place of what their
// agency, its region or the product gives. Says where the one without theirs comes from, when the region or the agency has locked it (D7,
// D20), and when theirs is not used in this agency because another action has its keys here. The server refuses what cannot
// be a shortcut and what two actions would share, each on its field.
import { useRef, useState, type FormEvent } from 'react';
import { AlertTriangle, Lock, RotateCcw } from 'lucide-react';
import { mySetting, myShortcuts, type MySetting, type MySettingChange, type MySettings } from '../../api/mySettings';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { useSaveMySettings } from '../../api/useSaveMySettings';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useFocusFirstInvalid } from '../../components/useFocusFirstInvalid';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { showBinding } from '../../layout/shortcuts';
import styles from './mySettings.module.css';

type Label = (typeof myShortcuts)[number]['label'];

/** What each does, for a user who meets the word here first. */
const does: Record<Label, string> = {
  New: 'Starts a new record.',
  Modify: 'Opens the record for editing.',
  Save: 'Saves what you are editing.',
  Release: 'Stops editing and releases the record’s lock, so somebody else can edit it.',
};

/** Whose shortcut the user has without one of their own: "Agency", "Region" or "Standard" (the product's). */
const givenBy = (setting: MySetting) =>
  setting.inheritedSource === 'Agency' ? 'Agency' : setting.inheritedSource === 'Region' ? 'Region' : 'Standard';

/** The server's messages by the setting they are about: `Settings[1].Value` is the second change that was sent. */
function refusals(error: unknown, sent: MySettingChange[] | undefined): Record<string, string> | undefined {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation || !sent) return undefined;
  const found: Record<string, string> = {};
  for (const [field, messages] of Object.entries(error.problem.errors ?? {})) {
    const change = sent[Number(/^Settings\[(\d+)\]/.exec(field)?.[1] ?? NaN)];
    if (change && messages[0]) found[change.key] = messages[0];
  }
  return Object.keys(found).length > 0 ? found : undefined;
}

export function ShortcutsSection({ mine }: { mine: MySettings }) {
  // What was typed and not saved, by setting: anything else shows what the server holds, whenever it was read.
  const [typed, setTyped] = useState<Record<string, string>>({});
  const [notice, setNotice] = useState<string>();
  const form = useRef<HTMLFormElement>(null);
  const focusFirstInvalid = useFocusFirstInvalid(form);
  const save = useSaveMySettings({
    onSaved: (_, changes) =>
      setTyped((before) =>
        Object.fromEntries(Object.entries(before).filter(([k]) => !changes.some((c) => c.key === k))),
      ),
    onRefused: focusFirstInvalid,
  });

  const shortcuts = myShortcuts.flatMap(({ key, label }) => {
    const setting = mySetting(mine, key);
    return setting ? [{ key, label, setting }] : [];
  });
  const own = (s: MySetting) => s.ownValue ?? '';
  const changes: MySettingChange[] = shortcuts
    // Under a lock, theirs may only go: what was typed before it was locked is not sent.
    .filter(({ key, setting }) => !setting.lockedBy || typed[key] === '')
    .filter(({ key, setting }) => typed[key] !== undefined && typed[key].trim() !== own(setting))
    .map(({ key }) => ({ key, value: typed[key]?.trim() || null }));
  // Counted as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(changes.length > 0);

  const errors = refusals(save.error, save.variables);
  const send = (what: MySettingChange[], done: string) => {
    setNotice(undefined);
    save.mutate(what, { onSuccess: () => setNotice(done) });
  };
  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (save.isPending) return;
    if (changes.length > 0) send(changes, 'Your shortcuts are saved.');
    else {
      save.reset();
      setTyped({});
      setNotice('Nothing has changed, so there was nothing to save.');
    }
  };
  // A locked one too: it would come back with the lock's end, after the user asked for none of their own.
  const chosen = shortcuts.filter(({ setting }) => setting.ownValue !== null);

  return (
    <section aria-labelledby="my-shortcuts" className={styles.section}>
      <h2 id="my-shortcuts">Keyboard shortcuts</h2>
      {mine.canSave && (
        <p className={styles.note}>
          Leave a shortcut empty to use the one named under it. Type a shortcut such as Alt+N, Ctrl+Shift+S, F2 or
          Escape; a letter or digit needs Alt or Ctrl. Keys the browser keeps for itself, and keys two of your shortcuts
          would share, are refused.
        </p>
      )}
      <form ref={form} onSubmit={submit} noValidate className={styles.form}>
        {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
        {save.error && !errors && <ProblemMessage error={save.error} action="Could not save your shortcuts" />}
        {shortcuts.map(({ key, label, setting }) => (
          <ShortcutRow
            key={key}
            label={label}
            setting={setting}
            takenBy={shortcuts.find((other) => other.key === setting.keysTakenBy)}
            canSave={mine.canSave}
            typed={typed[key]}
            error={errors?.[key]}
            onType={(v) => setTyped((before) => ({ ...before, [key]: v }))}
          />
        ))}
        {mine.canSave && (
          <div className={styles.actions}>
            <Button type="submit" variant="primary" isPending={save.isPending}>
              Save shortcuts
            </Button>
            <Button
              isDisabled={save.isPending || chosen.length === 0}
              onPress={() => {
                setTyped({});
                send(
                  chosen.map(({ key }) => ({ key, value: null })),
                  'Your shortcuts are reset.',
                );
              }}
            >
              Reset all shortcuts
            </Button>
          </div>
        )}
      </form>
    </section>
  );
}

function ShortcutRow({
  label,
  setting,
  takenBy,
  canSave,
  typed,
  error,
  onType,
}: {
  label: Label;
  setting: MySetting;
  /** The action that has the keys of the user's own shortcut, which is then not used here (D25). */
  takenBy: { label: Label; setting: MySetting } | undefined;
  canSave: boolean;
  typed: string | undefined;
  error: string | undefined;
  onType: (value: string) => void;
}) {
  const { ownValue, inheritedValue, lockedBy } = setting;
  const given = inheritedValue ?? '';
  const value = typed ?? ownValue ?? '';

  // The user may still take their own away, and only that: it goes with the next save.
  const going = !!lockedBy && typed === '';
  const clear = canSave && (
    <Button onPress={() => onType('')} isDisabled={going || !value}>
      <RotateCcw aria-hidden="true" />
      Clear <span className="sr-only">{lockedBy ? `your own ${label} shortcut` : `${label} shortcut`}</span>
    </Button>
  );

  if (lockedBy)
    return (
      <div className={styles.row}>
        <TextField
          label={label}
          help={does[label]}
          mono
          value={given}
          isReadOnly
          error={error}
          description={
            <span className={styles.locked}>
              <span className={styles.lock}>
                <Lock aria-hidden="true" />
                {/* What a role gives is the agency's to give and to lock. */}
                Locked by your {lockedBy === 'Region' ? 'region' : 'agency'}
              </span>{' '}
              {ownValue &&
                (going
                  ? `Your own, ${showBinding(ownValue)}, goes when you save.`
                  : `Your own, ${showBinding(ownValue)}, is kept and comes back when the lock is lifted.`)}
            </span>
          }
        />
        {ownValue && clear}
      </div>
    );

  return (
    <div className={styles.row}>
      <TextField
        label={label}
        help={does[label]}
        description={
          <>
            {givenBy(setting)} shortcut: {showBinding(given)}
            {takenBy && ownValue && (
              <span className={styles.caution}>
                <AlertTriangle aria-hidden="true" />
                {takenBy.setting.source === 'User'
                  ? `Not used, because you chose ${showBinding(ownValue)} for ${takenBy.label} too.`
                  : `Not used in this agency, where ${showBinding(ownValue)} is for ${takenBy.label}.`}{' '}
                Here, {label} is {showBinding(given)}.
              </span>
            )}
          </>
        }
        placeholder={given}
        mono
        value={value}
        onChange={onType}
        maxLength={40}
        error={error}
        isReadOnly={!canSave}
      />
      {clear}
    </div>
  );
}
