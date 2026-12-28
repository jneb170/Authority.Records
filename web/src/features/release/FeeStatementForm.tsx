// The lines of an estimate or a final charge (Documents/specs/3.4-letters-and-fees.md, part "Fees"). The clerk types what
// was used and what a thing cost; the server works out every amount at the agency's rates and the state's rules, and the
// saved statement shows each rule beside its line. An empty line is left out, so the usual two cost nothing to ignore.
import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useFieldArray, useForm, useWatch, type Control, type Path } from 'react-hook-form';
import { Plus, Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ErrorSummary, fieldId, Form, FormTextField } from '../../components/form';
import { CheckboxField, SelectField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import type { ReleaseFees, ReleaseFeeStatement, SaveFeeStatementBody } from './api';
import {
  feeSchema,
  feeServerField,
  feeValues,
  isEmptyLine,
  maxLines,
  newLine,
  toFeeBody,
  type FeeValues,
} from './feeForm';
import { feeLineKinds, laborPurposes } from './labels';
import { BoolField, useSend } from './RequestDialogs';
import styles from './release.module.css';
import fees from './fees.module.css';

const formId = 'release-fees-form';

export function FeeStatementForm({
  request,
  from,
  kind,
  submitLabel,
  onSend,
  onDone,
  onCancel,
}: {
  request: ReleaseFees;
  /** The statement whose lines the form opens with: the one being changed, or the one before a new one. */
  from: ReleaseFeeStatement | undefined;
  /** Only an estimate names a less costly way: its letter is where the law wants one. */
  kind: 'Estimate' | 'FinalCharge';
  submitLabel: string;
  onSend: (body: Omit<SaveFeeStatementBody, 'expectedVersion'>) => Promise<unknown>;
  onDone: () => void;
  onCancel: () => void;
}) {
  const form = useForm<FeeValues>({
    resolver: zodResolver(feeSchema),
    defaultValues: { ...feeValues(from), ...(kind === 'FinalCharge' && { lessCostlyWay: '' }) },
    shouldFocusError: false,
  });
  const { control } = form;
  const { fields, append, remove } = useFieldArray({ control, name: 'lines' });
  const [added, setAdded] = useState<number>();
  const { problem, unplaced, send } = useSend(form, (name) => feeServerField(name) as Path<FeeValues> | undefined);
  const submit = form.handleSubmit((v) => send(() => onSend(toFeeBody(v)), onDone));
  const labels = Object.fromEntries([
    ...fields.flatMap((_, i) => [
      [`lines.${i}.amount`, `Line ${i + 1}`],
      [`lines.${i}.note`, `Line ${i + 1}, note`],
      [`lines.${i}.purpose`, `Line ${i + 1}, what the labor was for`],
    ]),
    ['lessCostlyWay', 'A less costly way'],
  ]);
  return (
    <Form id={formId} label={submitLabel} onSubmit={(e) => (e.preventDefault(), void submit())} className={fees.form}>
      <ErrorSummary
        formId={formId}
        errors={form.formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={form.formState.submitCount}
      />
      {problem !== undefined && <ProblemMessage error={problem} action="Could not work it out" />}
      <ol className={fees.lines} aria-label="Lines">
        {fields.map((f, i) => (
          <FeeLine
            key={f.id}
            index={i}
            control={control}
            focus={i === added}
            onRemove={() => {
              remove(i);
              setAdded(undefined);
            }}
          />
        ))}
      </ol>
      {fields.length < maxLines && (
        <div>
          <Button
            onPress={() => {
              setAdded(fields.length);
              append(newLine('Postage'), { shouldFocus: false });
            }}
          >
            <Plus aria-hidden="true" />
            Add a line
          </Button>
        </div>
      )}
      {request.hasRules && (
        <BoolField
          control={control}
          name="separateBuildings"
          label={`The pages are in two or more separate buildings, or in remote storage${
            request.pagesWithoutLabor
              ? `: labor may then be charged for ${request.pagesWithoutLabor} pages or fewer`
              : ''
          }`}
        />
      )}
      {request.combinable.length > 0 && <Combined control={control} options={request.combinable} />}
      {kind === 'Estimate' && (
        <FormTextField
          formId={formId}
          name="lessCostlyWay"
          control={control}
          label="A less costly way to see the records"
          help="Printed on the statement letter, such as looking at the records in the office or a copy by e-mail. Left empty, the letter says that the office knows of none."
          placeholder="Looking at them in the office"
          maxLength={500}
        />
      )}
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
          {submitLabel}
        </Button>
        <Button variant="quiet" onPress={onCancel}>
          Cancel
        </Button>
      </div>
    </Form>
  );
}

function FeeLine({
  index,
  control,
  focus,
  onRemove,
}: {
  index: number;
  control: Control<FeeValues>;
  /** The line was just added: its kind is chosen first. */
  focus: boolean;
  onRemove: () => void;
}) {
  const line = useWatch({ control, name: `lines.${index}` as const });
  const kind = feeLineKinds.find((k) => k.id === line.kind);
  const kindField = useController({ control, name: `lines.${index}.kind` as const });
  const purpose = useController({ control, name: `lines.${index}.purpose` as const });
  const labor = line.kind === 'Labor';
  const otherLaw = line.kind === 'OtherLaw';
  const name = `line ${index + 1}`;
  return (
    <li className={fees.line} aria-label={`Line ${index + 1}`}>
      <div className={fees.what}>
        <SelectField
          id={fieldId(formId, `lines.${index}.kind`)}
          label="What"
          options={feeLineKinds}
          selectedKey={line.kind}
          onSelectionChange={(k) => {
            kindField.field.onChange(k);
            purpose.field.onChange(k === 'Labor' ? 'LocateAndCopy' : '');
          }}
        />
      </div>
      <FormTextField
        formId={formId}
        name={`lines.${index}.amount`}
        control={control}
        label={kind?.amount ?? 'How many'}
        inputMode="decimal"
        placeholder={kind?.unit === 'hours' ? '1.25' : kind?.unit === 'cost' ? '0.00' : ''}
        isRequired={!isEmptyLine(line)}
        // A line somebody asked for: they go on typing in it.
        // eslint-disable-next-line jsx-a11y/no-autofocus
        autoFocus={focus}
      />
      <div className={fees.about}>
        {labor && !line.note.trim() ? (
          <SelectField
            id={fieldId(formId, `lines.${index}.purpose`)}
            label="What for"
            options={laborPurposes}
            selectedKey={line.purpose}
            onSelectionChange={purpose.field.onChange}
          />
        ) : (
          <FormTextField
            formId={formId}
            name={`lines.${index}.note`}
            control={control}
            label={otherLaw ? 'The law that sets it' : 'Note'}
            isRequired={otherLaw}
            placeholder={otherLaw ? 'Its citation' : 'Prints with the line'}
            maxLength={200}
          />
        )}
      </div>
      <Button variant="quiet" className={fees.remove} aria-label={`Remove ${name}`} onPress={onRemove}>
        <Trash2 aria-hidden="true" />
      </Button>
    </li>
  );
}

/** The same requester's requests of the same day, which the law lets the agency count with this one (never those of separate people). */
function Combined({ control, options }: { control: Control<FeeValues>; options: ReleaseFees['combinable'] }) {
  const { field } = useController({ control, name: 'combined' });
  const chosen = field.value;
  return (
    <fieldset className={fees.group}>
      <legend>Count with this one: the same requester, the same day</legend>
      {options.map((o) => (
        <CheckboxField
          key={o.id}
          label={o.number}
          isSelected={chosen.includes(o.id)}
          onChange={(on) => field.onChange(on ? [...chosen, o.id] : chosen.filter((id) => id !== o.id))}
        />
      ))}
    </fieldset>
  );
}
