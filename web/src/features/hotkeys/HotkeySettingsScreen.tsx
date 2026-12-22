// My shortcuts (roadmap 5.3): a user's own keyboard shortcuts in place of the agency's, and a reset to the agency's. Four
// actions (New, Modify, Save, Release); an empty field uses the agency's shortcut. The server is the authority: it refuses
// a conflict with another action, a key the browser keeps for itself and anything that is not a shortcut, each on its field.
import { useEffect, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { RotateCcw } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding } from '../../layout/shortcuts';
import { hotkeyActions, myHotkeysQuery, refreshHotkeys, setMyHotkeys, type MyHotkeys } from './api';
import styles from './hotkeys.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

type Values = Record<(typeof hotkeyActions)[number]['key'], string>;

const valuesOf = (mine: MyHotkeys): Values => ({
  new: mine.overrides.new ?? '',
  modify: mine.overrides.modify ?? '',
  save: mine.overrides.save ?? '',
  release: mine.overrides.release ?? '',
});

export function HotkeySettingsScreen() {
  const { data, error } = useQuery(myHotkeysQuery);

  useEffect(() => {
    document.title = 'My shortcuts — Authority Records';
  }, []);

  return (
    <>
      <PageHeader
        eyebrow="Settings"
        title="My shortcuts"
        meta="Your own keyboard shortcuts, in place of the agency's"
      />
      {data?.canSave !== false && (
        <p className={styles.note}>
          Leave a shortcut empty to use the agency&rsquo;s. Type a shortcut such as Alt+N, Ctrl+Shift+S, F2 or Escape; a
          letter or digit needs Alt or Ctrl. Keys the browser keeps for itself, and a key two of your shortcuts would
          share, are refused.
        </p>
      )}
      {error ? (
        <ProblemMessage error={error} action="Could not load your shortcuts" />
      ) : !data ? (
        <p role="status">Loading your shortcuts…</p>
      ) : (
        // Keyed on what the server holds, so the fields start again from it after a save.
        <ShortcutForm key={JSON.stringify(data.overrides)} mine={data} />
      )}
    </>
  );
}

function ShortcutForm({ mine }: { mine: MyHotkeys }) {
  const queryClient = useQueryClient();
  // The shared demo account (roadmap 3.11, D27).
  const readOnly = !mine.canSave;
  const [values, setValues] = useState<Values>(valuesOf(mine));
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState<unknown>();
  const [notice, setNotice] = useState<string>();
  // Bindings typed and not saved count as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(JSON.stringify(values) !== JSON.stringify(valuesOf(mine)));

  // A 400 `validation` puts each message on its field (the command's property names); anything else is a message.
  const server =
    problem instanceof ApiProblem && problem.problem.code === ProblemCodes.validation
      ? problem.problem.errors
      : undefined;
  const other = problem !== undefined && !server ? problem : undefined;

  const save = async (next: Values, done: string) => {
    if (busy || readOnly) return;
    setBusy(true);
    setProblem(undefined);
    setNotice(undefined);
    try {
      await setMyHotkeys({
        new: next.new.trim() || null,
        modify: next.modify.trim() || null,
        save: next.save.trim() || null,
        release: next.release.trim() || null,
      });
      await refreshHotkeys(queryClient);
      setNotice(done);
    } catch (err) {
      setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  const submit = (e: FormEvent) => {
    e.preventDefault();
    void save(values, 'Your shortcuts are saved.');
  };
  const resetAll = () => {
    const empty: Values = { new: '', modify: '', save: '', release: '' };
    setValues(empty);
    void save(empty, 'Your shortcuts are back to the agency’s.');
  };
  const anyOverride = Object.values(mine.overrides).some(Boolean);

  return (
    <form onSubmit={submit} noValidate className={styles.form}>
      {readOnly && (
        <StatusMessage kind="info" title="Shortcuts can't be changed here">
          This demo account is shared by several visitors, so it keeps no shortcuts of its own.
        </StatusMessage>
      )}
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {other !== undefined && <ProblemMessage error={other} action="Could not save your shortcuts" />}
      {hotkeyActions.map(({ key, label, field }) => {
        const agency = mine.agency[key];
        return (
          <div key={key} className={styles.row}>
            <TextField
              label={label}
              description={`Agency shortcut: ${showBinding(agency)}`}
              placeholder={agency}
              mono
              value={values[key]}
              onChange={(v) => setValues((prev) => ({ ...prev, [key]: v }))}
              maxLength={40}
              error={server?.[field]?.[0]}
              isReadOnly={readOnly}
            />
            {!readOnly && (
              <Button onPress={() => setValues((prev) => ({ ...prev, [key]: '' }))} isDisabled={!values[key]}>
                <RotateCcw aria-hidden="true" />
                Use agency&rsquo;s <span className="sr-only">{label} shortcut</span>
              </Button>
            )}
          </div>
        );
      })}
      {!readOnly && (
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isPending={busy}>
            Save shortcuts
          </Button>
          <Button onPress={resetAll} isDisabled={busy || !anyOverride}>
            Reset all to the agency&rsquo;s
          </Button>
        </div>
      )}
    </form>
  );
}
