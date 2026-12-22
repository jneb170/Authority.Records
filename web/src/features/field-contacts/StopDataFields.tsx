// A motor vehicle stop's questions (roadmap 1.17, A2, A3), in the state's words from GET /field-contacts/options: the
// caller shows this only where the options hold them, so no other state ever sees them. One tap an answer, and a
// question that depends on another shows only once that one asks for it. The driver's race or ethnicity and gender are never filled in
// from a record: `raceNote` says so where the form begins from one.
import { useQuery } from '@tanstack/react-query';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { Button } from '../../components/Button';
import { TextField } from '../../components/fields';
import { fieldId } from '../../components/form';
import { X } from 'lucide-react';
import { asked, stopLabels, stopTextMax, type StopValues } from './stopData';
import { fieldContactOptionsQuery, type StopDataOptions } from './api';
import styles from './field-contacts.module.css';

const choices = (codes: readonly { code: string; label: string }[]) =>
  codes.map((c) => ({ id: c.code, label: c.label }));

export interface StopDataFieldsProps {
  /** The form's id: each question's id is `fieldId(formId, "stop.<answer>")`. */
  formId: string;
  options: StopDataOptions;
  value: StopValues;
  onChange: (change: Partial<StopValues>) => void;
  /** By answer, for the fields. */
  errors?: Partial<Record<keyof StopValues, string | undefined>> | undefined;
  isReadOnly?: boolean;
  /** Which of the two typed answers may name someone the reader is not shown: read only, and sent back as they came. */
  withheld?: { contrabandDescription: boolean; offenseText: boolean };
  /** charge.read: the catalog's search needs it; without it the offense is typed. */
  canReadCharges: boolean;
  /** The day of the stop (yyyy-mm-dd), whose charges are offered. */
  onDay: string | undefined;
  /** The record is an arrest with its own charges, which answer the offense. */
  chargesKnown?: boolean;
  /** Said beside the race or ethnicity where the form begins from a record that has one. */
  raceNote?: string | undefined;
}

export function StopDataFields({
  formId,
  options,
  value,
  onChange,
  errors = {},
  isReadOnly = false,
  withheld = { contrabandDescription: false, offenseText: false },
  canReadCharges,
  onDay,
  chargesKnown = false,
  raceNote,
}: StopDataFieldsProps) {
  const ask = asked(value, options);
  const choice = (
    name: Exclude<keyof typeof stopLabels, 'offenseChargeId'>,
    of: readonly { id: string; label: string }[],
    description?: string,
  ) => (
    <ChoiceField
      id={fieldId(formId, `stop.${name}`)}
      label={stopLabels[name]}
      options={of}
      value={value[name]}
      onChange={(v) => onChange({ [name]: v })}
      description={description}
      error={errors[name]}
      isReadOnly={isReadOnly}
    />
  );
  const withheldNote = 'It names someone who is not shown to you, so it is shown in part and kept as recorded.';

  return (
    <div className={styles.questions}>
      <p className={styles.note}>
        Every question is answered before the stop is submitted.
        {options.authority && <> Asked by {options.authority}.</>}
      </p>
      {choice('reason', choices(options.reasons))}
      {choice('placeKind', choices(options.placeKinds))}
      <fieldset className={styles.group}>
        <legend className={styles.subTitle}>Driver</legend>
        {raceNote && <p className={styles.note}>{raceNote}</p>}
        {choice('raceOrEthnicityKnownBefore', yesNo)}
        {choice('raceOrEthnicity', choices(options.racesOrEthnicities))}
        {choice('raceOrEthnicitySource', choices(options.raceOrEthnicitySources))}
        {choice('gender', choices(options.genders))}
      </fieldset>
      <fieldset className={styles.group}>
        <legend className={styles.subTitle}>Search</legend>
        {choice('searched', yesNo)}
        {ask.search && (
          <>
            {choice('searchReason', choices(options.searchReasons))}
            {ask.consent && choice('searchConsented', yesNo)}
            {choice('contrabandFound', yesNo)}
          </>
        )}
        {ask.contraband && (
          <>
            {choice('contrabandKind', choices(options.contrabandKinds))}
            <TextField
              id={fieldId(formId, 'stop.contrabandDescription')}
              label={stopLabels.contrabandDescription}
              value={value.contrabandDescription}
              onChange={(contrabandDescription) => onChange({ contrabandDescription })}
              maxLength={stopTextMax}
              isReadOnly={isReadOnly || withheld.contrabandDescription}
              description={withheld.contrabandDescription ? withheldNote : 'Optional, in a few words.'}
              {...(errors.contrabandDescription ? { error: errors.contrabandDescription } : {})}
            />
            {ask.ledToArrest && choice('contrabandLedToArrest', yesNo)}
          </>
        )}
      </fieldset>
      <fieldset className={styles.group}>
        <legend className={styles.subTitle}>Result</legend>
        {choice('result', choices(options.results), options.resultHelp)}
        {ask.arrest && (
          <>
            {choice('arrestBasis', choices(options.arrestBases))}
            {chargesKnown ? (
              <p className={styles.note}>The offense charged is the arrest’s charges.</p>
            ) : (
              <Offense
                formId={formId}
                value={value}
                onChange={onChange}
                error={errors.offenseText ?? errors.offenseChargeId}
                isReadOnly={isReadOnly}
                withheld={withheld.offenseText ? withheldNote : undefined}
                canReadCharges={canReadCharges}
                onDay={onDay}
              />
            )}
          </>
        )}
      </fieldset>
      <fieldset className={styles.group}>
        <legend className={styles.subTitle}>Force</legend>
        {choice('forceUsed', yesNo)}
        {ask.injury && choice('injuryTo', choices(options.injuries))}
      </fieldset>
    </div>
  );
}

/** The offense charged: a charge of the catalog, or typed where the catalog has none (never both). */
function Offense({
  formId,
  value,
  onChange,
  error,
  isReadOnly,
  withheld,
  canReadCharges,
  onDay,
}: {
  formId: string;
  value: StopValues;
  onChange: (change: Partial<StopValues>) => void;
  error: string | undefined;
  isReadOnly: boolean;
  withheld: string | undefined;
  canReadCharges: boolean;
  onDay: string | undefined;
}) {
  const typed = (
    <TextField
      id={fieldId(formId, 'stop.offenseText')}
      label={canReadCharges ? 'Or type the offense' : stopLabels.offenseChargeId}
      value={value.offenseText}
      onChange={(offenseText) => onChange({ offenseText })}
      maxLength={stopTextMax}
      isReadOnly={isReadOnly || withheld !== undefined}
      description={withheld ?? 'Only where the charge list has none.'}
      {...(error ? { error } : {})}
    />
  );
  if (value.offenseChargeId)
    return (
      <p className={styles.chosen}>
        <span>
          {stopLabels.offenseChargeId}: <strong>{value.offenseCharge || 'A charge of the list'}</strong>
        </span>
        {!isReadOnly && (
          <Button variant="quiet" onPress={() => onChange({ offenseChargeId: '', offenseCharge: '' })}>
            <X aria-hidden="true" />
            Remove the offense
          </Button>
        )}
      </p>
    );
  return (
    <>
      {canReadCharges && !isReadOnly && !withheld && (
        <ChargePicker
          id={fieldId(formId, 'stop.offenseChargeId')}
          label={stopLabels.offenseChargeId}
          effectiveOn={onDay}
          description="Search the charge list. An arrest linked to the stop with its charges answers this too."
          onChoose={(c) => onChange({ offenseChargeId: c.id, offenseCharge: chargeSummary(c), offenseText: '' })}
        />
      )}
      {typed}
    </>
  );
}

/** The state's questions, or null where it asks none, once the options are read. */
export function useStopQuestions(mayRead: boolean): StopDataOptions | null | undefined {
  const { data } = useQuery({ ...fieldContactOptionsQuery(), enabled: mayRead });
  return data && (data.stopData ?? null);
}
