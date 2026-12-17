// The Texas drug seizure (DPS Segment 8's drug part; roadmap 1.10N PR 6, D17 and D20), as the classic
// TexasDrugSeizurePanel: shown only to a Texas agency. Marijuana fields and gardens (T4, T5), the clandestine labs
// seized by the type of drug made in them (T6 for each T7 type) and up to six precursor chemicals (T8, T9), as entered
// on the incident. The drug entries Segment 8 carries past the two the property segment reports (D19) come from the
// seized drugs and are listed, read-only, for a reader of the property. It changes while the report is edited under the
// user's lock; the command checks every DPS rule, and this only asks. A blank field is not answered, as DPS leaves it.
import { useEffect, useState } from 'react';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { Button } from '../../../components/Button';
import { TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import type { IncidentNibrs, NibrsTexasCodeLists } from './api';
import { EditorFrame, useEditor } from './NibrsEditors';
import { CodeSelect } from './NibrsFields';
import {
  isEmptySeizure,
  labTypes,
  overflowText,
  seizureFormErrors,
  seizureFormFrom,
  seizureLines,
  seizureSnapshot,
  toSeizure,
  type SeizureForm,
} from './texas';
import styles from './nibrs.module.css';
import incidentStyles from '../incidents.module.css';

export interface DrugSeizurePanelProps {
  nibrs: IncidentNibrs;
  texas: NibrsTexasCodeLists;
  /** The report is edited under this user's lock and the NIBRS segments may change. */
  canWrite: boolean;
  /** No other change is being sent and no other editor of the section is open: the buttons are offered. */
  free: boolean;
  hotkeys: AgencySettings['hotkeys'] | undefined;
  onActivity: () => void;
  /** Sends the seizure after checking nobody changed it since `base`. */
  saveSeizure: (form: SeizureForm, base: string) => Promise<void>;
  /** Asks before clearing it (the section's confirmation). */
  clearSeizure: () => void;
  /** Whether the editor is open, and whether it holds unsaved input: leaving asks first, and Submit waits for it. */
  onEditor: (open: boolean, hasInput: boolean) => void;
}

export function DrugSeizurePanel(props: DrugSeizurePanelProps) {
  const { nibrs, texas, canWrite, free, onEditor } = props;
  const seizure = nibrs.texas?.drugSeizure ?? null;
  const overflow = nibrs.property?.drugPriority?.texasOverflow ?? [];
  const [open, setOpen] = useState<{ base: string; form: SeizureForm }>();
  const [typed, setTyped] = useState<SeizureForm>();
  const dirty = open !== undefined && typed !== undefined && JSON.stringify(typed) !== JSON.stringify(open.form);
  useEffect(() => {
    onEditor(open !== undefined, dirty);
  }, [open, dirty, onEditor]);
  useEffect(() => () => onEditor(false, false), [onEditor]);

  if (!seizure && overflow.length === 0 && !canWrite && !open) return null;
  const close = () => {
    setOpen(undefined);
    setTyped(undefined);
  };
  return (
    <section className={styles.block} aria-labelledby="nibrs-texas-drug-seizure">
      <div className={styles.blockHead}>
        <h3
          id="nibrs-texas-drug-seizure"
          tabIndex={-1}
          className={[styles.blockTitle, incidentStyles.anchorTarget].join(' ')}
        >
          Drug seizure (Texas Segment 8)
        </h3>
        {canWrite && !open && (
          <div className={styles.actions}>
            <Button
              isDisabled={!free}
              onPress={() => {
                setTyped(undefined);
                setOpen({ base: seizureSnapshot(seizure), form: seizureFormFrom(seizure, texas) });
              }}
            >
              {seizure ? <Pencil aria-hidden="true" /> : <Plus aria-hidden="true" />}
              {seizure ? 'Edit the drug seizure' : 'Enter a drug seizure'}
            </Button>
            {seizure && (
              <Button variant="quiet" isDisabled={!free} onPress={props.clearSeizure}>
                <Trash2 aria-hidden="true" />
                Clear the drug seizure
              </Button>
            )}
          </div>
        )}
      </div>
      {seizure ? (
        seizureLines(seizure, texas).map((line) => <p key={line}>{line}</p>)
      ) : (
        <p className={styles.muted}>No fields, gardens, labs or precursor chemicals entered.</p>
      )}
      {overflow.length > 0 && <p>Drug entries past the two reported first: {overflowText(overflow)}</p>}
      {open && (
        <SeizureEditor
          {...props}
          title={seizure ? 'Edit the drug seizure' : 'Enter a drug seizure'}
          isNew={!seizure}
          initial={typed ?? open.form}
          onForm={setTyped}
          onSave={async (form) => {
            await props.saveSeizure(form, open.base);
            close();
          }}
          onCancel={() => {
            close();
            focusWhenPresent(() => document.getElementById('nibrs-texas-drug-seizure'));
          }}
        />
      )}
    </section>
  );
}

function SeizureEditor({
  texas,
  canWrite,
  hotkeys,
  onActivity,
  title,
  isNew,
  initial,
  onForm,
  onSave,
  onCancel,
}: DrugSeizurePanelProps & {
  title: string;
  /** No seizure is stored: an empty form has nothing to save (emptying a stored one clears it). */
  isNew: boolean;
  initial: SeizureForm;
  onForm: (form: SeizureForm) => void;
  onSave: (form: SeizureForm) => Promise<void>;
  onCancel: () => void;
}) {
  const { form, update, problem, setProblem, saving, save } = useEditor({ initial, onSave, onActivity, onForm });
  const id = 'nibrs-seg8';
  const errors = seizureFormErrors(form);
  const countHint = `1 to ${texas.maxSeizureCount}.`;
  const setPrecursor = (index: number, change: Partial<SeizureForm['precursors'][number]>) =>
    update((f) => ({ ...f, precursors: f.precursors.map((p, i) => (i === index ? { ...p, ...change } : p)) }));
  return (
    <EditorFrame
      id={id}
      title={title}
      canSave={canWrite}
      blocked={
        Object.keys(errors).length > 0
          ? 'Correct the numbers marked above to save.'
          : isNew && isEmptySeizure(toSeizure(form, texas))
            ? 'Enter what was seized to save, or cancel.'
            : undefined
      }
      hotkeys={hotkeys}
      problem={problem}
      onDismissProblem={() => setProblem(undefined)}
      saving={saving}
      onSave={() => void save()}
      onCancel={onCancel}
    >
      <fieldset className={styles.fieldset}>
        <legend>Marijuana fields and gardens</legend>
        <div className={styles.fieldGrid}>
          <CodeSelect
            id={`${id}-field-type`}
            label="Type (T4)"
            list={texas.marijuanaFieldType}
            value={form.fieldType}
            onChange={(fieldType) => update({ fieldType })}
            description="Where several types were seized, give the type the largest amount came from."
          />
          <TextField
            id={`${id}-field-count`}
            label="How many seized (T5)"
            inputMode="numeric"
            maxLength={String(texas.maxSeizureCount).length}
            value={form.fieldCount}
            onChange={(fieldCount) => update({ fieldCount })}
            description={countHint}
            error={errors['field-count']}
          />
        </div>
      </fieldset>
      <fieldset className={styles.fieldset}>
        <legend>Clandestine labs seized, by the drug made in them (T6, T7)</legend>
        <p className={styles.muted}>Each {countHint.toLowerCase()} Leave blank where none was seized.</p>
        <div className={styles.fieldGrid}>
          {labTypes(texas).map((t) => (
            <TextField
              key={t.code}
              id={`${id}-labs-${t.code}`}
              label={t.meaning}
              inputMode="numeric"
              maxLength={String(texas.maxSeizureCount).length}
              value={form.labs[t.code] ?? ''}
              onChange={(text) => update((f) => ({ ...f, labs: { ...f.labs, [t.code]: text } }))}
              error={errors[`labs-${t.code}`]}
            />
          ))}
        </div>
      </fieldset>
      <fieldset className={styles.fieldset}>
        <legend>Precursor chemicals (T8, T9)</legend>
        <p className={styles.muted}>Up to {texas.maxPrecursors}, one total per measurement.</p>
        {form.precursors.map((p, i) => (
          <div key={i} className={styles.choiceRow}>
            <TextField
              id={`${id}-precursor-${i}-quantity`}
              label={`Precursor ${i + 1} quantity, whole number`}
              inputMode="numeric"
              maxLength={String(texas.maxPrecursorQuantity).length}
              value={p.quantity}
              onChange={(quantity) => setPrecursor(i, { quantity })}
              error={errors[`precursor-${i}-quantity`]}
            />
            <CodeSelect
              id={`${id}-precursor-${i}-measurement`}
              label={`Precursor ${i + 1} measurement`}
              list={texas.precursorMeasurement}
              value={p.measurement}
              onChange={(measurement) => setPrecursor(i, { measurement })}
            />
            <Button
              variant="quiet"
              onPress={() => update((f) => ({ ...f, precursors: f.precursors.filter((_, j) => j !== i) }))}
            >
              <Trash2 aria-hidden="true" />
              Remove <span className="sr-only">precursor {i + 1}</span>
            </Button>
          </div>
        ))}
        {form.precursors.length < texas.maxPrecursors && (
          <Button
            onPress={() => update((f) => ({ ...f, precursors: [...f.precursors, { quantity: '', measurement: '' }] }))}
          >
            <Plus aria-hidden="true" />
            Add a precursor chemical
          </Button>
        )}
      </fieldset>
    </EditorFrame>
  );
}
