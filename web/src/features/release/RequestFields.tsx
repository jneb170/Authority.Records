// The fields of a records request, for logging and for a correction (requestForm.ts). The incidents are chosen by
// number from the incident search (sent in a POST body, never a URL), and only by a reader of incidents: without
// incident.read the request names none from this screen, and a correction keeps those it names as they are.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useController, useWatch, type Control } from 'react-hook-form';
import { X } from 'lucide-react';
import { Button } from '../../components/Button';
import { SearchComboBox } from '../../components/SearchComboBox';
import { SelectField } from '../../components/fields';
import { fieldId, FormDateTimeField, FormTextField } from '../../components/form';
import { useDebounced } from '../../components/useDebounced';
import { incidentSearchQuery, type IncidentResult } from './api';
import { receivedVia, requesterKinds, type Choice } from './labels';
import type { NamedIncident, RequestFormValues } from './requestForm';
import styles from './release.module.css';

interface Props {
  formId: string;
  control: Control<RequestFormValues>;
  /** The agency's zone, named beside the received time. */
  timeZone: string;
  /** May pick incidents (incident.read). */
  canPickIncidents: boolean;
}

function FormSelect({
  formId,
  name,
  control,
  label,
  options,
  isRequired,
}: {
  formId: string;
  name: 'requesterKind' | 'receivedVia';
  control: Control<RequestFormValues>;
  label: string;
  options: Choice[];
  isRequired?: boolean;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      options={options}
      isRequired={isRequired}
      selectedKey={field.value || undefined}
      onSelectionChange={field.onChange}
      error={fieldState.error?.message}
      placeholder="Choose…"
    />
  );
}

const incidentName = (i: IncidentResult) =>
  i.details.incidentNum ? `Incident ${i.details.incidentNum}` : `Incident record ${i.recordNumber}`;

function IncidentPicker({ formId, control }: { formId: string; control: Control<RequestFormValues> }) {
  const { field, fieldState } = useController({ name: 'incidents', control });
  const named = field.value;
  const [text, setText] = useState('');
  const term = useDebounced(text.trim(), 250);
  const { data, isFetching } = useQuery(incidentSearchQuery(term));
  const items = (data?.page.items ?? []).filter((i) => !named.some((n) => n.id === i.id));
  const add = (i: IncidentResult) => {
    field.onChange([...named, { id: i.id, label: incidentName(i) } satisfies NamedIncident]);
    setText('');
  };
  const remove = (id: string) => field.onChange(named.filter((n) => n.id !== id));
  return (
    <div className={styles.wide}>
      <SearchComboBox<IncidentResult>
        id={fieldId(formId, 'incidents')}
        label="Incidents the request names"
        description="A copy can be prepared only of an incident the request names."
        help="Search by incident number, description, CFS or local number."
        inputValue={text}
        onInputChange={setText}
        items={items}
        getKey={(i) => i.id}
        textValue={incidentName}
        renderItem={(i) => (
          <span>
            <strong>{incidentName(i)}</strong>
            {i.details.description ? ` — ${i.details.description}` : ''}
          </span>
        )}
        onChoose={add}
        isLoading={isFetching}
        minLength={2}
        emptyText="No incident matches."
        error={fieldState.error?.message}
      />
      {named.length > 0 && (
        <ul className={styles.list} aria-label="Incidents named">
          {named.map((n) => (
            <li key={n.id} className={styles.actions}>
              <span>{n.label}</span>
              <Button variant="quiet" onPress={() => remove(n.id)} aria-label={`Remove ${n.label}`}>
                <X aria-hidden="true" />
                Remove
              </Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

export function RequestFields({ formId, control, timeZone, canPickIncidents }: Props) {
  const via = useWatch({ control, name: 'receivedVia' });
  return (
    <div className={styles.stack}>
      <fieldset className={styles.card}>
        <legend className={styles.cardTitle}>Requester</legend>
        <p className={styles.note}>
          Anyone may ask, and nobody is asked why. These details stay on the request: they are never printed on a copy
          and the audit trail leaves them out.
        </p>
        <div className={styles.grid}>
          <FormTextField
            formId={formId}
            name="requesterName"
            control={control}
            label="Requester"
            isRequired
            maxLength={200}
            autoComplete="off"
          />
          <FormSelect
            formId={formId}
            name="requesterKind"
            control={control}
            label="Kind of requester"
            options={requesterKinds}
            isRequired
          />
          <FormTextField
            formId={formId}
            name="requesterOrganization"
            control={control}
            label="Organization"
            maxLength={200}
            autoComplete="off"
          />
          <FormTextField
            formId={formId}
            name="requesterContact"
            control={control}
            label="Contact details"
            help="The address, e-mail or phone to answer to."
            multiline
            rows={2}
            maxLength={500}
            className={styles.wide}
          />
        </div>
      </fieldset>
      <fieldset className={styles.card}>
        <legend className={styles.cardTitle}>Receipt</legend>
        <div className={styles.grid}>
          <FormSelect
            formId={formId}
            name="receivedVia"
            control={control}
            label="How it arrived"
            options={receivedVia}
            isRequired
          />
          <FormDateTimeField
            formId={formId}
            name="receivedAt"
            control={control}
            label="Received at"
            timeZone={timeZone}
            isRequired
            description={`On the agency's clock (${timeZone}).`}
            help="Its date is the day the deadlines count from."
          />
          {via === 'Mail' && (
            <FormTextField
              formId={formId}
              name="postmarkedOn"
              control={control}
              label="Postmark date"
              type="date"
              description="Only when the day it was received cannot be established. The law then deems it received later, and the system counts each deadline from the safe date."
            />
          )}
          <FormTextField
            formId={formId}
            name="dueOn"
            control={control}
            label="Due date set by hand"
            type="date"
            description="Optional. Never later than the law's date: the earlier of the two applies."
          />
        </div>
      </fieldset>
      <fieldset className={styles.card}>
        <legend className={styles.cardTitle}>What was asked for</legend>
        <div className={styles.grid}>
          <FormTextField
            formId={formId}
            name="description"
            control={control}
            label="What was asked for"
            isRequired
            multiline
            rows={4}
            maxLength={4000}
            className={styles.wide}
          />
          {canPickIncidents && <IncidentPicker formId={formId} control={control} />}
        </div>
      </fieldset>
    </div>
  );
}
