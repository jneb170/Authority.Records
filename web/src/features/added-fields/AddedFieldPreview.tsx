// A field on a made-up incident, before it is saved or switched on (roadmap 4.11, D4): the same control an officer will have
// (AddedFieldInput), seen as each person its rules treat differently, and checked by the server as a real answer is. Nothing typed
// here is kept.
import { useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { AddedFieldInput } from '../../components/AddedFieldInput';
import { Button } from '../../components/Button';
import { SelectField } from '../../components/fields';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { checkAddedFieldValue, type AddedFieldKind } from './api';
import styles from './addedFields.module.css';

export interface PreviewedField {
  name: string;
  help: string | null | undefined;
  kind: AddedFieldKind;
  /** What the agency calls the role it is about; undefined for the event itself. */
  aboutRoleName: string | undefined;
  locked: boolean;
  restricted: boolean;
  required: boolean;
  prints: boolean;
}

type Viewer = 'changes' | 'reads' | 'neither';

/** The people the field's rules treat differently: everybody where it has none. */
function viewersOf(field: PreviewedField): { id: Viewer; label: string }[] {
  const viewers: { id: Viewer; label: string }[] = [
    {
      id: 'changes',
      label: field.locked || field.restricted ? 'Somebody allowed to change it' : 'Anyone who can edit the report',
    },
  ];
  if (field.locked) viewers.push({ id: 'reads', label: 'Somebody who may not change locked fields' });
  if (field.restricted) viewers.push({ id: 'neither', label: 'Somebody who may not see restricted fields' });
  return viewers;
}

export function AddedFieldPreview({ field }: { field: PreviewedField }) {
  const [chosen, setChosen] = useState<Viewer>('changes');
  const viewers = viewersOf(field);
  // The rule that made the viewer different may have been taken off since.
  const viewer = viewers.some((v) => v.id === chosen) ? chosen : 'changes';

  return (
    <div className={styles.previewBox}>
      {viewers.length > 1 && (
        <SelectField
          label="See it as"
          options={viewers}
          selectedKey={viewer}
          onSelectionChange={(key) => setChosen(key as Viewer)}
        />
      )}
      <div role="group" aria-label="Sample incident" className={styles.sample}>
        <p className={styles.sampleTitle}>Sample incident (made up)</p>
        {field.aboutRoleName !== undefined && (
          <div className={styles.samplePerson}>
            <p className={styles.sampleName}>Sample, Person</p>
            <p className={styles.note}>{field.aboutRoleName} · 555-0100 · not a real person</p>
          </div>
        )}
        {viewer === 'neither' ? (
          <p className={styles.note}>
            The field is not here for them, and nothing on the report says that there is one.
          </p>
        ) : (
          // Another kind of answer starts empty.
          <SampleAnswer key={field.kind} field={field} canChange={viewer === 'changes'} />
        )}
      </div>
      <p className={styles.note}>
        {field.prints
          ? 'It is set to print on the report, where it has an answer.'
          : 'It does not print on the report.'}
      </p>
    </div>
  );
}

function SampleAnswer({ field, canChange }: { field: PreviewedField; canChange: boolean }) {
  const [value, setValue] = useState('');
  const check = useMutation({
    mutationFn: (typed: string) => checkAddedFieldValue(field.kind, typed),
    networkMode: 'always',
  });
  // The answer to what stands there now, never to what stood there before.
  const checked = check.variables === value ? check.data : undefined;
  const isEmpty = checked && !checked.stored && !checked.problem;
  const missing = isEmpty && field.required ? 'A report could not be submitted while this is empty.' : undefined;
  // Longer than an answer of any kind: refused before its kind is asked.
  const tooLong =
    check.variables === value && check.error instanceof ApiProblem && check.error.code === ProblemCodes.validation
      ? check.error.problem.errors?.Value?.[0]
      : undefined;
  const refusal = checked?.problem ?? missing ?? tooLong;
  const run = () => check.mutate(value);

  return (
    <>
      <AddedFieldInput
        label={field.name.trim() || 'Name of the field'}
        help={field.help?.trim()}
        kind={field.kind}
        value={value}
        onChange={setValue}
        canChange={canChange}
        whyNot="Only people allowed to change locked fields can change this."
        isRequired={field.required}
        error={refusal}
        onEnter={run}
      />
      {canChange && (
        <div className={styles.check}>
          <Button onPress={run} isPending={check.isPending}>
            Check the answer
          </Button>
          {/* The refusal stands on the field. A screen reader hears it here, since the focus stays where it was. */}
          <p role="status" className={refusal ? 'sr-only' : styles.note}>
            {refusal
              ? refusal
              : checked?.stored
                ? `A report would keep it as ${checked.stored}`
                : isEmpty
                  ? 'Nothing is typed, and a report does not need an answer.'
                  : 'Try an answer. It is checked as a real one is, and not kept.'}
          </p>
        </div>
      )}
      {check.error && !tooLong && <ProblemMessage error={check.error} action="Could not check the answer" />}
    </>
  );
}
