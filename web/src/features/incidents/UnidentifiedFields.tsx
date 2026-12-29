// How somebody not identified looked, with the estimated age and description the report keeps (unidentified.ts): the fields
// of the People part's Add form and of an entry page's Who (roadmap 4.13, entry by type, E8).
import type { ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { picklistQuery } from '../../api/lookups';
import { SelectField, TextField } from '../../components/fields';
import { HeightField } from '../../components/HeightField';
import { fieldId } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { picklistOptions } from '../arrests/PicklistField';
import { NamePicklists } from '../names/api';
import { personLimits } from './people';
import styles from './people.module.css';
import type { UnidentifiedField, UnidentifiedValues } from './unidentified';

export const unidentifiedLabels: Record<UnidentifiedField | 'roleId', string> = {
  roleId: 'Role',
  sexId: 'Sex',
  raceId: 'Race',
  ethnicityId: 'Ethnicity',
  height: 'Height',
  weightLbs: 'Weight (lb)',
  hairColorId: 'Hair',
  eyeColorId: 'Eyes',
  ageLow: 'Estimated age, from',
  ageHigh: 'Estimated age, to',
  description: 'Description and clothing at the time',
};

/**
 * How someone not identified looked (their name record) and what the report says of them (estimated age, description),
 * with the role between them. Once their name record exists its fields are fixed: it is the one put on the report.
 */
export function UnidentifiedFields({
  formId,
  values,
  issues,
  onChange,
  createdNumber,
  isReadOnly,
  roleField,
}: {
  formId: string;
  values: UnidentifiedValues;
  issues: Partial<Record<UnidentifiedField, string>>;
  onChange: (field: UnidentifiedField) => (value: string) => void;
  createdNumber: number | undefined;
  isReadOnly: boolean;
  roleField: ReactNode;
}) {
  const sexes = useQuery(picklistQuery(NamePicklists.sex));
  const races = useQuery(picklistQuery(NamePicklists.race));
  const ethnicities = useQuery(picklistQuery(NamePicklists.ethnicity));
  const hair = useQuery(picklistQuery(NamePicklists.hairColor));
  const eyes = useQuery(picklistQuery(NamePicklists.eyeColor));
  const fixed = createdNumber !== undefined || isReadOnly;
  const select = (field: UnidentifiedField, label: string, items: { id: string; label: string }[] | undefined) => (
    <SelectField
      id={fieldId(formId, field)}
      label={label}
      options={picklistOptions(items, values[field], undefined)}
      selectedKey={values[field]}
      onSelectionChange={(k) => {
        if (!fixed) onChange(field)(String(k ?? ''));
      }}
      isDisabled={createdNumber !== undefined}
      error={issues[field]}
    />
  );
  const failed = [sexes, races, ethnicities, hair, eyes].find((q) => q.error)?.error;
  return (
    <>
      {createdNumber !== undefined && (
        <p className={styles.muted}>
          Their name record (No. {createdNumber}) was created; press Add to the report to put it on the report. Cancel
          leaves it in the name index, on no report.
        </p>
      )}
      <div className={styles.fieldGrid}>
        {roleField}
        <TextField
          id={fieldId(formId, 'ageLow')}
          label="Estimated age, from"
          value={values.ageLow}
          onChange={onChange('ageLow')}
          error={issues.ageLow}
          inputMode="numeric"
          maxLength={3}
          isReadOnly={isReadOnly}
          help="One number for an exact estimate."
        />
        <TextField
          id={fieldId(formId, 'ageHigh')}
          label="Estimated age, to"
          value={values.ageHigh}
          onChange={onChange('ageHigh')}
          error={issues.ageHigh}
          inputMode="numeric"
          maxLength={3}
          isReadOnly={isReadOnly}
        />
        {select('sexId', 'Sex', sexes.data)}
        {select('raceId', 'Race', races.data)}
        {select('ethnicityId', 'Ethnicity', ethnicities.data)}
        <HeightField
          id={fieldId(formId, 'height')}
          value={values.height}
          onChange={onChange('height')}
          error={issues.height}
          isReadOnly={fixed}
        />
        <TextField
          id={fieldId(formId, 'weightLbs')}
          label="Weight (lb)"
          value={values.weightLbs}
          onChange={onChange('weightLbs')}
          error={issues.weightLbs}
          inputMode="numeric"
          maxLength={4}
          isReadOnly={fixed}
        />
        {select('hairColorId', 'Hair', hair.data)}
        {select('eyeColorId', 'Eyes', eyes.data)}
      </div>
      {failed ? <ProblemMessage error={failed} action="Could not load the descriptions to choose from" /> : null}
      <TextField
        id={fieldId(formId, 'description')}
        label="Description and clothing at the time"
        multiline
        rows={3}
        value={values.description}
        onChange={onChange('description')}
        error={issues.description}
        maxLength={personLimits.description}
        isReadOnly={isReadOnly}
        placeholder="For example: red hooded sweatshirt, dark jeans, white sneakers; fled north on foot."
      />
    </>
  );
}
