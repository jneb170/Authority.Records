// How large a file may be, or anything else that comes to a connection at one time, before a person confirms its count (roadmap
// 1G.0 PR 23, second part, automatic acceptance): a number, and "files of any size" for an interface whose files hold hundreds or
// thousands of records and need nobody. Where the agency requires a second person, what accepts more waits for one.
import { useState, type FormEvent } from 'react';
import { Button } from '../../components/Button';
import { CheckboxField, TextField } from '../../components/fields';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import type { Acceptance } from './api';
import { whole } from './AcceptanceStop';
import styles from './interfaces.module.css';

type FileRule = Acceptance['files'];

const count = (n: number) => n.toLocaleString('en-US');

/** What a rule lets through, in the page's words. */
const inWords = ({ anySize, largestUnasked }: Pick<FileRule, 'anySize' | 'largestUnasked'>) =>
  anySize
    ? `files of any size, and anything else of up to ${count(largestUnasked)} records`
    : `up to ${count(largestUnasked)} records`;

export function FileRulePart({
  rule,
  secondPersonRequired,
  canChange,
  isBusy,
  when,
  onSave,
  onConfirm,
  onTakeBack,
}: {
  rule: FileRule;
  secondPersonRequired: boolean;
  canChange: boolean;
  isBusy: boolean;
  when: (utc: string) => string;
  onSave: (anySize: boolean, largestUnasked: number) => void;
  onConfirm: () => void;
  onTakeBack: () => void;
}) {
  const [anySize, setAnySize] = useState(rule.anySize);
  const [largestText, setLargestText] = useState(String(rule.largestUnasked));
  const largest = whole(largestText, rule.minimum, rule.maximum);
  const changed = anySize !== rule.anySize || largestText.trim() !== String(rule.largestUnasked);
  useReportUnsaved(canChange && changed);
  const more = (anySize && !rule.anySize) || (largest !== undefined && largest > rule.largestUnasked);
  const waiting = rule.proposal;
  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (!isBusy && changed && largest !== undefined) onSave(anySize, largest);
  };
  return (
    <div className={styles.rule}>
      <div className={styles.ruleHead}>
        <h3>Files, and whatever else comes at one time</h3>
      </div>
      {canChange ? (
        <form aria-label="Size of a file" className={styles.ruleOption} onSubmit={submit} noValidate>
          <CheckboxField
            label="Accept files of any size without asking"
            description="For an interface whose files hold hundreds or thousands of records and need nobody’s approval."
            isSelected={anySize}
            onChange={setAnySize}
          />
          <TextField
            label="Most records accepted without asking"
            description={`${rule.minimum} to ${count(rule.maximum)}. ${rule.default} unless changed. More at one time wait until a person has seen the count and confirmed it: ${
              anySize ? '' : 'a file, '
            }messages processed again, or what waited while the connection was paused.`}
            value={largestText}
            onChange={setLargestText}
            inputMode="numeric"
            maxLength={5}
            spellCheck={false}
            error={
              largest === undefined ? `Enter a whole number from ${rule.minimum} to ${count(rule.maximum)}.` : undefined
            }
          />
          {secondPersonRequired && more && (
            <p className={styles.note}>Accepting more waits for a second person. Accepting less holds at once.</p>
          )}
          <Button type="submit" isDisabled={isBusy || !changed || largest === undefined}>
            {secondPersonRequired && more ? 'Propose the size' : 'Save the size'}
          </Button>
        </form>
      ) : (
        <p>
          Accepted without asking: <strong>{inWords(rule)}</strong>. More than that waits until a person confirms its
          count.
        </p>
      )}
      <p className={styles.note}>
        A large file still stops acceptance when people undo too many of the latest changes, or when tries fail one
        after another.
      </p>
      {waiting && (
        <StatusMessage
          kind="info"
          title={`Waiting for a second person: ${inWords(waiting)}, accepted without asking`}
          actions={
            canChange ? (
              <>
                {!waiting.proposedByMe && (
                  <Button variant="primary" isDisabled={isBusy} onPress={onConfirm} aria-label="Confirm the size">
                    Confirm
                  </Button>
                )}
                <Button isDisabled={isBusy} onPress={onTakeBack} aria-label="Take back the size">
                  Take back
                </Button>
              </>
            ) : undefined
          }
        >
          <p>
            Proposed by <strong>{waiting.proposedBy}</strong> on {when(waiting.proposedAtUtc)}. Until someone else
            confirms it, what is set above holds. Unconfirmed, it lapses on {when(waiting.lapsesUtc)}.
          </p>
          {waiting.proposedByMe && canChange && <p>You proposed it, so someone else confirms it.</p>}
        </StatusMessage>
      )}
    </div>
  );
}
