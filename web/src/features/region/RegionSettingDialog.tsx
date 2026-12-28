// Changing one of the region's settings, or taking its value away (roadmap 3.11, D7): the value and the lock are chosen,
// then reviewed, and only the review saves. The review names the agencies whose own value stops or comes back, because the
// agencies of a region did not choose each other and somebody has to tell them. It is made from what the region holds at
// that moment, read again, so a colleague's change is seen before it is written over.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import {
  previewRegionSetting,
  refreshRegionSettings,
  regionSettingsQuery,
  resetRegionSetting,
  setRegionSetting,
  type RegionSetting,
  type RegionSettingEffect,
} from './api';
import {
  asKept,
  canonical,
  changeLines,
  heldNow,
  sameHeld,
  savedNotice,
  stricterWord,
  type Held,
} from './regionSettings';
import styles from './region.module.css';

export interface Review {
  to: Held;
  /** The setting as the region holds it now, read with the effect. */
  latest: RegionSetting;
  effect: RegionSettingEffect;
  /** The region holds something else than it did when the change was begun. */
  changedMeanwhile: boolean;
}

/** The setting as the region holds it now, read again. */
async function readAgain(client: QueryClient, setting: RegionSetting): Promise<RegionSetting> {
  const settings = await client.fetchQuery({ ...regionSettingsQuery, staleTime: 0 });
  return settings.find((s) => s.key === setting.key) ?? setting;
}

/** What the change would do to what the region holds now; `setting` is as it was when the change was begun. */
export async function loadReview(
  client: QueryClient,
  setting: RegionSetting,
  to: Held,
  latest?: RegionSetting,
): Promise<Review> {
  const now = latest ?? (await readAgain(client, setting));
  const effect = await previewRegionSetting(
    setting.key,
    to.value === null ? undefined : { value: to.value, locked: to.locked },
  );
  return { to, effect, latest: now, changedMeanwhile: !sameHeld(heldNow(now), heldNow(setting)) };
}

/** The setting's own refusal of a value or a lock, for its field; undefined for any other error. */
function refusalOf(error: unknown): string | undefined {
  if (!(error instanceof ApiProblem) || error.code !== ProblemCodes.validation) return undefined;
  return Object.values(error.problem.errors ?? {})[0]?.[0];
}

const isConflict = (error: unknown) => error instanceof ApiProblem && error.code === ProblemCodes.concurrency;

export function RegionSettingDialog({
  setting,
  reset,
  onClose,
  onSaved,
}: {
  setting: RegionSetting;
  /** Taking the region's value away: its review, already read, is all there is to it. */
  reset?: Review | undefined;
  onClose: () => void;
  onSaved: (notice: string) => void;
}) {
  const queryClient = useQueryClient();
  const [value, setValue] = useState(setting.value ?? setting.defaultValue ?? '');
  const [locked, setLocked] = useState(setting.locked);
  const [review, setReview] = useState(reset);
  // What the change starts from: the page's, then what each review found.
  const [base, setBase] = useState(reset?.latest ?? setting);
  const [refusal, setRefusal] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  // Somebody saved at the same moment, and the review shown is already made again.
  const [conflict, setConflict] = useState(false);
  const [busy, setBusy] = useState(false);
  const formRef = useRef<HTMLFormElement>(null);
  const said = useRef<HTMLParagraphElement>(null);
  const reviewHeading = useRef<HTMLHeadingElement>(null);
  const cancelButton = useRef<HTMLButtonElement>(null);

  const reviewing = review !== undefined;
  const valueField = () => formRef.current?.querySelector<HTMLElement>('input, button:not([data-info-tip])');
  // A field's error is not announced by itself: the focus goes to the field, which is read with it. After Enter in the
  // field the focus is there already, and moving it says nothing: the error is said instead.
  useEffect(() => {
    if (reviewing || !said.current) return;
    const field = valueField();
    const isThere = refusal !== undefined && document.activeElement === field;
    said.current.textContent = isThere ? refusal : '';
    if (refusal !== undefined && !isThere) field?.focus();
  }, [refusal, reviewing]);
  // Each step replaces the other's controls, the pressed button among them: the focus goes to what the step starts with.
  useEffect(() => {
    if (reviewing) reviewHeading.current?.focus();
    else valueField()?.focus();
  }, [reviewing]);

  // A reset that cannot be saved any more: its Save button, just pressed, is turned off and would drop the focus.
  const isOver = reset !== undefined && isConflict(problem);
  useEffect(() => {
    if (isOver) cancelButton.current?.focus();
  }, [isOver]);

  const toReview = async (e: FormEvent) => {
    e.preventDefault();
    if (busy) return;
    setRefusal(undefined);
    setProblem(undefined);
    setBusy(true);
    try {
      // Whether it is a change at all is judged by what the region holds now, not by what the page shows.
      const latest = await readAgain(queryClient, base);
      const to = asKept(latest, { value: canonical(latest, value), locked });
      if (sameHeld(to, heldNow(latest))) {
        setRefusal(
          !sameHeld(heldNow(latest), heldNow(base))
            ? 'Someone else has just made this change: the region holds it already.'
            : to.value === null
              ? `That is the default, which an agency without its own value already uses. Choose another value${setting.canLock ? ', or lock it' : ''}.`
              : 'Nothing is changed yet.',
        );
      } else {
        setReview(await loadReview(queryClient, base, to, latest));
      }
      setBase(latest);
    } catch (err) {
      const refused = refusalOf(err);
      if (refused) setRefusal(refused);
      else setProblem(err);
    } finally {
      setBusy(false);
    }
  };

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (busy || !review) return;
    setProblem(undefined);
    setConflict(false);
    setBusy(true);
    try {
      if (review.to.value === null) await resetRegionSetting(setting.key);
      else await setRegionSetting(setting.key, review.to.value, review.to.locked);
      await refreshRegionSettings(queryClient);
      onSaved(savedNotice(setting, review.to));
    } catch (err) {
      const refused = refusalOf(err);
      if (refused && !reset) {
        // Two of the region's own shortcuts with the same keys are refused only here: back to the field that says so.
        setRefusal(refused);
        setReview(undefined);
      } else {
        // Somebody saved at the same moment: the review is made again from what the region holds now.
        const next = isConflict(err)
          ? await loadReview(queryClient, base, review.to).catch(() => undefined)
          : undefined;
        if (next && sameHeld(next.to, heldNow(next.latest))) {
          await refreshRegionSettings(queryClient);
          onSaved(`${setting.title}: someone else has just made the same change.`);
        } else if (next) {
          setBase(next.latest);
          setReview(next);
          setConflict(true);
        } else {
          setProblem(err);
          // Not read again, the review is out of date and is not saved from: the form's button makes a new one, and a reset
          // is started again from its card.
          if (isConflict(err) && !reset) setReview(undefined);
        }
      }
    } finally {
      setBusy(false);
    }
  };

  // A save under way cannot be called off, so the dialog stays until it is known how it ended.
  const saving = busy && reviewing;
  const cancel = () => {
    if (!saving) onClose();
  };
  const back = () => {
    setProblem(undefined);
    setConflict(false);
    setReview(undefined);
  };

  return (
    <FormDialog
      isOpen
      title={reset ? `Reset ${setting.title} to the default` : `Change ${setting.title}`}
      onCancel={cancel}
    >
      {review ? (
        <form onSubmit={(e) => void save(e)} noValidate className={styles.dialogForm}>
          <h3 ref={reviewHeading} tabIndex={-1}>
            Check before you save
          </h3>
          <ReviewBody review={review} />
          {conflict && (
            <StatusMessage kind="error" title="Not saved: someone else saved at the same moment">
              <p>What is above is made again from what the region has now. Check it, then save.</p>
            </StatusMessage>
          )}
          {problem !== undefined &&
            (refusalOf(problem) ? (
              // A reset has no field to put the reason on, such as default keys the region uses for another action.
              <StatusMessage kind="error" title="Could not save the region's setting">
                <p>{refusalOf(problem)}</p>
              </StatusMessage>
            ) : (
              <ProblemMessage error={problem} action="Could not save the region's setting" />
            ))}
          <div className={styles.dialogActions}>
            <Button ref={cancelButton} onPress={reset ? cancel : back} isDisabled={saving}>
              {reset ? 'Cancel' : 'Back'}
            </Button>
            <Button type="submit" variant="primary" isPending={busy} isDisabled={isConflict(problem)}>
              Save for the region
            </Button>
          </div>
        </form>
      ) : (
        <form ref={formRef} onSubmit={(e) => void toReview(e)} noValidate className={styles.dialogForm}>
          <ValueField setting={setting} value={value} onChange={setValue} error={refusal} />
          <p ref={said} role="alert" className="sr-only" />
          {setting.canLock && (
            <CheckboxField
              label={setting.lockMeans === 'Limit' ? 'Make it a limit' : 'Lock it for every agency'}
              description={
                (setting.lockMeans === 'Limit'
                  ? `An agency may still set a ${stricterWord(setting)} value. A looser one it has is kept but not used until the limit is lifted.`
                  : 'No agency can use a value of its own. One it has is kept, and comes back when the lock is lifted.') +
                (setting.kind === 'KeyCombination'
                  ? ' The same goes for people who chose a shortcut for themselves: tell them first.'
                  : '')
              }
              isSelected={locked}
              onChange={setLocked}
            />
          )}
          {problem !== undefined && <ProblemMessage error={problem} action="Could not check the change" />}
          <div className={styles.dialogActions}>
            <Button onPress={onClose}>Cancel</Button>
            <Button type="submit" variant="primary" isPending={busy}>
              Review the change
            </Button>
          </div>
        </form>
      )}
    </FormDialog>
  );
}

/** The control the setting's kind asks for. The server checks every value; the range is told, not enforced, here. */
function ValueField({
  setting,
  value,
  onChange,
  error,
}: {
  setting: RegionSetting;
  value: string;
  onChange: (value: string) => void;
  error: string | undefined;
}) {
  const shared = {
    label: 'Value for the region',
    isRequired: true,
    help: setting.description,
    ...(error ? { error } : {}),
  };
  if (setting.kind === 'Choice')
    return (
      <SelectField
        {...shared}
        options={setting.allowedValues.map((c) => ({ id: c.code, label: c.label }))}
        selectedKey={value}
        onSelectionChange={onChange}
      />
    );
  if (setting.kind === 'WholeNumber')
    return (
      <TextField
        {...shared}
        description={
          `A whole number from ${setting.minimum} to ${setting.maximum}.` +
          (setting.stricter ? ` The ${stricterWord(setting)}, the stricter.` : '')
        }
        inputMode="numeric"
        value={value}
        onChange={onChange}
      />
    );
  if (setting.kind === 'KeyCombination')
    return (
      <TextField
        {...shared}
        description="Typed, such as Alt+N, Ctrl+Shift+S or F2. A letter or digit needs Alt or Ctrl."
        mono
        spellCheck={false}
        value={value}
        onChange={onChange}
      />
    );
  return <TextField {...shared} value={value} onChange={onChange} />;
}

function ReviewBody({ review: { to, latest, effect, changedMeanwhile } }: { review: Review }) {
  const {
    ownValueStops: stops,
    ownValueResumes: resumes,
    regionValueRefused: refused,
    keysAlreadyUsed: clashes,
  } = effect;
  return (
    <>
      {changedMeanwhile && (
        <StatusMessage kind="warning" title="Someone else changed this setting meanwhile">
          <p>What follows starts from what the region has now.</p>
        </StatusMessage>
      )}
      <ul className={styles.changes}>
        {changeLines(latest, heldNow(latest), to).map((line) => (
          <li key={line}>{line}</li>
        ))}
        {stops.length > 0 && (
          <li>
            <strong>Own value no longer used:</strong> {stops.join(', ')}. It is kept, not deleted. Tell{' '}
            {stops.length === 1 ? 'its administrator' : 'their administrators'} first; their settings page will say the
            region did this.
          </li>
        )}
        {resumes.length > 0 && (
          <li>
            <strong>Own value used again:</strong> {resumes.join(', ')}.
          </li>
        )}
        {stops.length + resumes.length === 0 && <li>No agency&rsquo;s own value stops or comes back.</li>}
        {refused.length > 0 && (
          <li>
            <strong>Not reached by the region&rsquo;s value:</strong> {refused.join(', ')}. The state or the default
            there is stricter.
          </li>
        )}
        {clashes.length > 0 && (
          <li>
            <strong>Another action already has these keys:</strong> {clashes.join(', ')}. Only one of the two would work
            there.
          </li>
        )}
      </ul>
    </>
  );
}
