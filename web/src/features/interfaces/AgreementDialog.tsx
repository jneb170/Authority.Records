// Records the agreement a connection runs under (D3), whole: what the form holds replaces what was recorded. A part may be
// left for later while the connection is in set-up or test; what is still missing is listed on the connection's page.
import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch, type Control } from 'react-hook-form';
import { Button } from '../../components/Button';
import { CheckboxField, SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { recordAgreement, type Connection, type DestinationKind } from './api';
import {
  agreementLabels as labels,
  agreementRequest,
  agreementSchema,
  agreementValues,
  textMaxLength,
  type AgreementValues,
} from './agreementForm';
import { destinationLabels } from './labels';
import styles from './interfaces.module.css';

const formId = 'agreement';

const kindOptions = (Object.keys(destinationLabels) as DestinationKind[]).map((id) => ({
  id,
  label: destinationLabels[id],
}));

const fields = Object.keys(labels) as (keyof AgreementValues)[];

export function AgreementDialog({
  connection,
  onSaved,
  onRefused,
  onCancel,
}: {
  connection: Connection;
  onSaved: (connection: Connection) => Promise<void>;
  /** After a refusal other than a field's: the connection may have changed meanwhile. */
  onRefused: () => void;
  onCancel: () => void;
}) {
  // The version the form began from: an agreement changed meanwhile is refused, never overwritten.
  const [base] = useState(connection);
  // Once turned on, the server refuses to leave out what its connector needs (interface.agreement-missing).
  const mustStayComplete =
    base.connector?.needsAgreement === true && (base.status === 'Live' || base.status === 'Paused');
  const form = useForm<AgreementValues>({
    resolver: zodResolver(agreementSchema),
    defaultValues: agreementValues(base.agreement),
    shouldFocusError: false,
  });
  const { control, handleSubmit, formState } = form;
  const vendorCloud = useWatch({ control, name: 'vendorCloud' });
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const kind = useController({ control, name: 'destinationKind' });

  const save = handleSubmit(async (values) => {
    setProblem(undefined);
    setUnplaced([]);
    try {
      await onSaved(await recordAgreement(base.id, agreementRequest(values, base.version)));
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, (name) =>
        fields.find((f) => f.toLowerCase() === serverFieldKey(name)),
      );
      if (handled) setUnplaced(rest);
      else {
        setProblem(e);
        onRefused();
      }
    }
  });

  return (
    <FormDialog isOpen title={`Agreement for ${base.name}`} onCancel={onCancel}>
      <Form id={formId} label="Agreement" onSubmit={(e) => void save(e)} className={styles.dialogForm}>
        <p className={styles.note}>
          The information exchange agreement your agency signed with the other party.{' '}
          {mustStayComplete
            ? 'What its connector needs must stay complete while the connection is on or paused.'
            : 'You can leave a part for later; the connection cannot be turned on until what its connector needs is here.'}
        </p>
        <ErrorSummary
          formId={formId}
          errors={formState.errors}
          labels={labels}
          other={unplaced}
          submitCount={formState.submitCount}
        />
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the agreement" />}
        <FormTextField
          formId={formId}
          name="otherParty"
          control={control}
          label={labels.otherParty}
          maxLength={textMaxLength}
          placeholder="Example County Sheriff’s Office"
        />
        <FormTextField
          formId={formId}
          name="otherPartyOri"
          control={control}
          label={labels.otherPartyOri}
          help="The nine-character identifier the FBI gave the other agency."
          upperCase
          mono
          maxLength={9}
        />
        <SelectField
          id={fieldId(formId, 'destinationKind')}
          label={labels.destinationKind}
          help="It decides what the law lets the other party receive, so a named person of your agency confirms it."
          description={
            base.connector && base.connector.destinationKind !== 'Unspecified'
              ? `This connector is made for: ${destinationLabels[base.connector.destinationKind]}`
              : undefined
          }
          options={kindOptions}
          selectedKey={kind.field.value}
          onSelectionChange={kind.field.onChange}
          error={kind.fieldState.error?.message}
        />
        <FormTextField
          formId={formId}
          name="kindConfirmedBy"
          control={control}
          label={labels.kindConfirmedBy}
          help="The person of your agency who confirmed what the other party is."
          maxLength={textMaxLength}
        />
        <div className={styles.dates}>
          <FormTextField formId={formId} name="signedOn" control={control} label={labels.signedOn} type="date" />
          <FormTextField
            formId={formId}
            name="reviewDue"
            control={control}
            label={labels.reviewDue}
            type="date"
            help="Left blank, it is three years after the date signed. The CJIS Security Policy allows no longer than three years from today."
          />
        </div>
        <Tick control={control} name="vendorCloud" />
        {vendorCloud && (
          <>
            <Tick control={control} name="securityAddendumSigned" />
            <Tick control={control} name="noOtherUseOfData" />
          </>
        )}
        <div className={styles.dialogActions}>
          <Button onPress={onCancel}>Cancel</Button>
          <Button type="submit" variant="primary" isPending={formState.isSubmitting}>
            Save agreement
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}

function Tick({
  control,
  name,
}: {
  control: Control<AgreementValues>;
  name: 'vendorCloud' | 'securityAddendumSigned' | 'noOtherUseOfData';
}) {
  const { field } = useController({ control, name });
  return (
    <CheckboxField
      id={fieldId(formId, name)}
      label={labels[name]}
      isSelected={field.value}
      onChange={field.onChange}
      onBlur={field.onBlur}
    />
  );
}
