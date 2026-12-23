// The motor vehicle stop a citation or an arrest came from, on its page (roadmap 1.17, A5): the stop linked to it, a
// warning while its data is missing, and one form that records the stop from what the record already says, asking only for
// the state's questions and what the record lacks. Shown only where the agency's state asks for a stop's data, so nothing
// here, or in what it asks, reaches an agency of another state.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ClipboardList, Link2 } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DateTimeField } from '../../components/DateTimeField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { LocationPicker } from '../../components/LocationPicker';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusBadge } from '../../components/StatusBadge';
import { StatusMessage } from '../../components/StatusMessage';
import { useContainHotkeys } from '../../layout/containHotkeys';
import { SelectField, TextField } from '../../components/fields';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { formatInstant, resolveLocal, utcInstant } from '../../time/zonedTime';
import { instantIso, occurredOnChoices } from '../incidents/incidentForm';
import { VehiclePicker } from '../vehicles/VehiclePicker';
import {
  contactsOnRecordQuery,
  contactsChanged,
  recordStopContact,
  type StopDataOptions,
  type StopRecordType,
} from './api';
import { limits } from './fieldContactForm';
import { kindLabel, standing } from './labels';
import {
  anyAnswer,
  asked,
  noStopAnswers,
  stopErrors,
  stopSummary,
  toAnswers,
  unansweredCount,
  type StopValues,
} from './stopData';
import { StopDataFields, useStopQuestions } from './StopDataFields';
import styles from './field-contacts.module.css';

export interface StopOnRecordProps {
  record: {
    type: StopRecordType;
    id: string;
    fromMotorVehicleStop: boolean | null;
    stopDataMissing: boolean;
    /** What the record does not say, so the form asks for it. */
    needs: { time: boolean; place: boolean; vehicle: boolean };
    /** When it was written, for the charges in force that day (yyyy-mm-dd). */
    day: string | undefined;
    /** An arrest with charges answers the offense by them. */
    hasCharges: boolean;
    /** The officer the record names: typed on a citation, a user on an arrest. */
    officer: string | undefined;
    /** Why no stop can be recorded from it (no driver yet), when that is so. */
    blocked?: string | undefined;
  };
  settings: AgencySettings;
  /** The record is being changed on this page: recording the stop would move its version under the edit. */
  isEditing: boolean;
}

export function StopOnRecord({ record, settings, isEditing }: StopOnRecordProps) {
  const user = useCurrentUser();
  const mayRead = hasPermission(user, Permissions.fieldContactRead);
  const questions = useStopQuestions(mayRead);
  const { data: contacts, error } = useQuery({
    ...contactsOnRecordQuery(record.type, record.id),
    enabled: mayRead && Boolean(questions),
  });
  const [open, setOpen] = useState<'record' | 'link'>();
  const [result, setResult] = useState<{ number: number; missing: string[]; linked: boolean }>();
  const heading = useRef<HTMLHeadingElement>(null);
  if (!mayRead || !questions) return null;

  const noun = record.type.toLowerCase();
  const hasStop = contacts?.some((c) => c.kind === 'MotorVehicleStop') ?? false;
  const mayRecord =
    hasPermission(user, Permissions.fieldContactWrite) &&
    record.fromMotorVehicleStop !== false &&
    contacts !== undefined &&
    !hasStop;
  const when = (at: string) => formatInstant(utcInstant(at), settings.timeZoneId, settings.timeDisplayFormat);
  // What had the keyboard focus goes with the form: the focus stays in the section, not on the page.
  const close = () => {
    setOpen(undefined);
    heading.current?.focus();
  };
  const done = (number: number, missing: string[], linked: boolean) => {
    close();
    setResult({ number, missing, linked });
  };

  return (
    <section className={styles.card} aria-labelledby={`${noun}-stop-title`}>
      <h2 ref={heading} id={`${noun}-stop-title`} className={styles.cardTitle} tabIndex={-1}>
        Motor vehicle stop
      </h2>
      <div className={styles.stack}>
        {error && <ProblemMessage error={error} action="Could not load the stop" />}
        {result && (
          <StatusMessage
            kind={result.missing.length === 0 ? 'success' : 'warning'}
            dismissible
            onDismiss={() => setResult(undefined)}
          >
            Field contact #{result.number}{' '}
            {result.linked
              ? 'is linked.'
              : result.missing.length === 0
                ? 'is recorded and submitted.'
                : 'is recorded as a draft.'}
            {result.missing.length > 0 && ` Still needed: ${result.missing.join(' ')}`}
          </StatusMessage>
        )}
        {record.stopDataMissing && !open && (
          <StatusMessage kind="warning">
            Stop data missing: this {noun} came from a motor vehicle stop whose questions are not all answered.
          </StatusMessage>
        )}
        {contacts && contacts.length > 0 && (
          <ul className={styles.list}>
            {contacts.map((c) => (
              <li key={c.id} className={styles.chosen}>
                <Link className="standaloneLink" to="/field-contacts/$contactId" params={{ contactId: c.id }}>
                  {kindLabel(c.kind)} #{c.recordNumber}
                </Link>
                <span className={styles.muted}>{when(c.contactedAt)}</span>
                <StatusBadge status={standing(c)} />
              </li>
            ))}
          </ul>
        )}
        {record.fromMotorVehicleStop === false && !hasStop && (
          <p className={styles.note}>This {noun} is marked as not from a motor vehicle stop.</p>
        )}
        {record.fromMotorVehicleStop === null && contacts?.length === 0 && !open && (
          <p className={styles.note}>
            Nobody has said yet whether this {noun} came from a motor vehicle stop. If it did, record the stop here.
          </p>
        )}
        {mayRecord && isEditing && <p className={styles.note}>Save or release the {noun} first to record its stop.</p>}
        {mayRecord && !open && (
          <>
            {record.blocked && <p className={styles.note}>{record.blocked}</p>}
            <div className={styles.actions}>
              <Button
                variant={record.fromMotorVehicleStop ? 'primary' : 'secondary'}
                isDisabled={isEditing || record.blocked !== undefined}
                onPress={() => {
                  setResult(undefined);
                  setOpen('record');
                }}
              >
                <ClipboardList aria-hidden="true" />
                Record stop data
              </Button>
              <Button
                isDisabled={isEditing}
                onPress={() => {
                  setResult(undefined);
                  setOpen('link');
                }}
              >
                <Link2 aria-hidden="true" />
                Link a stop already recorded…
              </Button>
            </div>
          </>
        )}
        {open === 'record' && (
          <RecordStop
            record={record}
            settings={settings}
            questions={questions}
            isEditing={isEditing}
            onCancel={close}
            onDone={(n, missing) => done(n, missing, false)}
          />
        )}
        {open === 'link' && (
          <LinkStop
            type={record.type}
            id={record.id}
            onCancel={() => setOpen(undefined)}
            onDone={(n, missing) => done(n, missing, true)}
          />
        )}
      </div>
    </section>
  );
}

const noVehicle = { vehicleId: '', label: '', plate: '', state: '', description: '' };

function RecordStop({
  record,
  settings,
  questions,
  isEditing,
  onCancel,
  onDone,
}: {
  record: StopOnRecordProps['record'];
  settings: AgencySettings;
  questions: StopDataOptions;
  isEditing: boolean;
  onCancel: () => void;
  onDone: (recordNumber: number, missing: string[]) => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const noun = record.type.toLowerCase();
  const formId = `${noun}-stop`;
  const isArrest = record.type === 'Arrest';
  const zone = settings.timeZoneId;

  const [stop, setStop] = useState<StopValues>(noStopAnswers);
  const [time, setTime] = useState('');
  const [timeChoice, setTimeChoice] = useState<'earlier' | 'later'>();
  const [locationId, setLocationId] = useState<string | null>(null);
  const [vehicle, setVehicle] = useState({ ...noVehicle, state: settings.state });
  const [legalBasis, setLegalBasis] = useState('');
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [refused, setRefused] = useState<Partial<Record<keyof StopValues, string>>>({});
  const [other, setOther] = useState<string[]>([]);
  const [failure, setFailure] = useState<unknown>();
  const [failed, setFailed] = useState(0);
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);

  const typed =
    anyAnswer(stop) ||
    time !== '' ||
    locationId !== null ||
    legalBasis !== '' ||
    vehicle.vehicleId !== '' ||
    vehicle.plate !== '' ||
    vehicle.description !== '';
  const saved = useRef(false);
  const blocker = useUnsavedGuard(typed, {
    shouldBlock: () => typed && !saved.current,
    beforeUnload: () => typed && !saved.current,
  });
  const [discarding, setDiscarding] = useState(false);
  // The button that opened the form is gone: the form's own title takes the focus.
  const title = useRef<HTMLHeadingElement>(null);
  useEffect(() => title.current?.focus(), []);

  // Only the results that agree with the record the stop led to (A8): the server refuses the others.
  const offered = {
    ...questions,
    results: questions.results.filter((r) => (isArrest ? r.includesArrest : r.includesCitation)),
  };
  // The page's own hotkeys stop here: Save records the stop, and Modify never takes the citation or arrest under it.
  const section = useRef<HTMLDivElement>(null);
  const ask = asked(stop, questions);
  // A citation says why the vehicle was stopped, so the basis is asked only where the server wants the officer's own
  // words (A7 b); an arrest says what was found, not why.
  const asksBasis = isArrest || ask.typedBasis;
  const missing = unansweredCount(stop, questions, record.hasCharges) + (asksBasis && !legalBasis.trim() ? 1 : 0);
  const resolved = time ? resolveLocal(time, zone) : undefined;

  const submit = async () => {
    if (sendingRef.current || isEditing) return;
    const next: Record<string, string> = {};
    if (record.needs.time) {
      if (!resolved) next.contactedAt = 'Enter the date and time of the stop.';
      else if (resolved.kind === 'nonexistent' && settings.nonexistentLocalTime === 'Reject')
        next.contactedAt = `That time does not exist in ${zone}: the clocks went forward.`;
      else if (resolved.kind === 'ambiguous' && settings.ambiguousLocalTime === 'Ask' && !timeChoice)
        next.contactedAtChoice = 'Choose which of the two times you mean.';
    }
    if (record.needs.place && !locationId) next.locationId = 'Choose where the stop was made.';
    if (record.needs.vehicle && !vehicle.vehicleId && !vehicle.plate.trim() && !vehicle.description.trim())
      next.plateNumber = 'Give the plate, choose the vehicle or describe it.';
    setErrors(next);
    setRefused({});
    setOther([]);
    setFailure(undefined);
    if (Object.keys(next).length > 0) {
      setFailed((n) => n + 1);
      return;
    }
    sendingRef.current = true;
    setSending(true);
    try {
      const plate = vehicle.plate.trim();
      const answer = await recordStopContact(record.type, record.id, {
        stopData: toAnswers(stop, questions),
        ...(record.needs.time ? { contactedAt: instantIso(time, timeChoice, zone, settings) } : {}),
        ...(record.needs.place ? { locationId } : {}),
        ...(record.needs.vehicle
          ? {
              vehicle: {
                vehicleId: vehicle.vehicleId || null,
                plateNumber: plate || null,
                plateStateCode: plate ? vehicle.state.trim().toUpperCase() || null : null,
                vehicleWithheld: false,
                description: vehicle.description.trim() || null,
              },
            }
          : {}),
        legalBasis: asksBasis ? legalBasis.trim() || null : null,
      });
      saved.current = true;
      await contactsChanged(queryClient);
      onDone(answer.contact.recordNumber, answer.missing);
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        const answers = stopErrors(e);
        setRefused(answers.errors);
        setOther(answers.other.length || Object.keys(answers.errors).length ? answers.other : [e.message]);
        setFailed((n) => n + 1);
      } else {
        setFailure(e);
        // Someone else may have recorded it meanwhile: the list above then shows their stop.
        if (e instanceof ApiProblem) await contactsChanged(queryClient);
      }
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };

  useContainHotkeys(section, settings.hotkeys, () => void submit());

  const taken = [
    'the driver',
    ...(record.needs.time ? [] : ['the time']),
    ...(record.needs.place ? [] : ['the place']),
    ...(record.needs.vehicle ? [] : ['the vehicle']),
  ];
  const summary = stopSummary(refused);
  const own = Object.fromEntries(Object.entries(errors).map(([k, message]) => [k, { message }]));
  return (
    <div ref={section}>
      <Form
        id={formId}
        label="Record the stop"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          void submit();
        }}
      >
        <h3 ref={title} tabIndex={-1} className={styles.subTitle}>
          Record the stop
        </h3>
        <ErrorSummary<Record<string, string>>
          formId={formId}
          errors={{ ...own, ...summary.errors } as never}
          labels={{
            contactedAt: 'When the stop was made',
            contactedAtChoice: 'Which of the two times',
            locationId: 'Place of the stop',
            plateNumber: 'Vehicle',
            ...summary.labels,
          }}
          other={other}
          submitCount={failed}
        />
        <p className={styles.note}>
          Taken from the {noun}: {new Intl.ListFormat('en').format(taken)}.{' '}
          {isArrest
            ? `The arresting officer${record.officer ? `, ${record.officer},` : ''} becomes the stop’s reporting officer.`
            : `You become the stop’s reporting officer.${record.officer ? ` The citation names ${record.officer} as its officer.` : ''}`}
        </p>
        {record.needs.time && (
          <div>
            <DateTimeField
              id={fieldId(formId, 'contactedAt')}
              label="When the stop was made"
              description={`In ${zone}. The ${noun} has no time of day.`}
              timeZone={zone}
              isRequired
              value={time}
              onChange={(v) => {
                setTime(v);
                setTimeChoice(undefined);
              }}
              error={errors.contactedAt}
            />
            {resolved?.kind === 'ambiguous' && settings.ambiguousLocalTime === 'Ask' && (
              <SelectField
                id={fieldId(formId, 'contactedAtChoice')}
                label="That time happens twice (the clocks went back). Which one?"
                options={occurredOnChoices}
                selectedKey={timeChoice ?? ''}
                onSelectionChange={(k) => setTimeChoice((k || undefined) as 'earlier' | 'later' | undefined)}
                {...(errors.contactedAtChoice ? { error: errors.contactedAtChoice } : {})}
              />
            )}
          </div>
        )}
        {record.needs.place && (
          <LocationPicker
            id={fieldId(formId, 'locationId')}
            label="Place of the stop"
            isRequired
            value={locationId}
            onChange={setLocationId}
            canRead={hasPermission(user, Permissions.locationRead)}
            canCreate={hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)}
            canReadPicklists={hasPermission(user, Permissions.picklistRead)}
            agencyState={settings.state}
            error={errors.locationId}
          />
        )}
        {record.needs.vehicle && (
          <fieldset className={styles.group}>
            <legend className={styles.subTitle}>Vehicle stopped</legend>
            {vehicle.vehicleId ? (
              <p className={styles.chosen}>
                <strong>{vehicle.label}</strong>
                <Button variant="quiet" onPress={() => setVehicle({ ...noVehicle, state: settings.state })}>
                  Choose another vehicle
                </Button>
              </p>
            ) : (
              <>
                {hasPermission(user, Permissions.vehicleRead) && (
                  <VehiclePicker
                    isRequired={false}
                    id={`${formId}-vehicle-search`}
                    onChoose={(v) =>
                      setVehicle({
                        ...noVehicle,
                        vehicleId: v.id,
                        label: [v.title, v.plate].filter(Boolean).join(' · '),
                      })
                    }
                  />
                )}
                <div className={styles.grid}>
                  <TextField
                    id={fieldId(formId, 'plateNumber')}
                    label="Plate"
                    value={vehicle.plate}
                    onChange={(plate) => setVehicle((v) => ({ ...v, plate }))}
                    maxLength={limits.plateTyped}
                    autoCapitalize="characters"
                    spellCheck={false}
                    mono
                    error={errors.plateNumber}
                  />
                  <TextField
                    label="Plate state"
                    value={vehicle.state}
                    onChange={(state) => setVehicle((v) => ({ ...v, state }))}
                    maxLength={2}
                    autoCapitalize="characters"
                    spellCheck={false}
                  />
                </div>
                <TextField
                  label="Or describe the vehicle"
                  value={vehicle.description}
                  onChange={(description) => setVehicle((v) => ({ ...v, description }))}
                  maxLength={limits.description}
                />
              </>
            )}
          </fieldset>
        )}
        <StopDataFields
          formId={formId}
          options={offered}
          value={stop}
          onChange={(change) => setStop((v) => ({ ...v, ...change }))}
          errors={refused}
          canReadCharges={hasPermission(user, Permissions.chargeRead)}
          onDay={(record.needs.time ? time.slice(0, 10) : undefined) || record.day}
          chargesKnown={record.hasCharges}
          raceNote={`Answer from the stop itself. What the ${noun} says of the person’s race, ethnicity or sex is not filled in here.`}
        />
        {asksBasis && (
          <TextField
            id={fieldId(formId, 'legalBasis')}
            label="Legal basis"
            multiline
            rows={3}
            maxLength={limits.legalBasis}
            value={legalBasis}
            onChange={setLegalBasis}
            description={
              ask.typedBasis
                ? 'In your own words: what justified the search, or the force used.'
                : 'What was seen or known that justified the stop. The arrest says what was found, not why.'
            }
          />
        )}
        {failure !== undefined && (
          <ProblemMessage error={failure} action="Could not record the stop" onDismiss={() => setFailure(undefined)} />
        )}
        <p role="status" className={styles.note}>
          {missing === 0
            ? 'Everything is answered: the stop is submitted when you record it.'
            : `${missing === 1 ? '1 answer is' : `${missing} answers are`} still open. Recorded now, the stop stays a draft until they are given.`}
        </p>
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isDisabled={sending || isEditing}>
            Record the stop
          </Button>
          <Button variant="quiet" isDisabled={sending} onPress={() => (typed ? setDiscarding(true) : onCancel())}>
            Cancel
          </Button>
        </div>
        <ConfirmDialog
          isOpen={discarding || blocker.status === 'blocked'}
          title="Leave without recording the stop?"
          confirmLabel="Discard"
          onCancel={() => {
            setDiscarding(false);
            blocker.reset?.();
          }}
          onConfirm={() => {
            if (blocker.status === 'blocked') blocker.proceed?.();
            else onCancel();
          }}
        >
          The answers you have given are not saved.
        </ConfirmDialog>
      </Form>
    </div>
  );
}

/** Links a stop recorded before: a second citation of the same stop, or one the officer entered first. */
function LinkStop({
  type,
  id,
  onCancel,
  onDone,
}: {
  type: StopRecordType;
  id: string;
  onCancel: () => void;
  onDone: (recordNumber: number, missing: string[]) => void;
}) {
  const queryClient = useQueryClient();
  const [number, setNumber] = useState('');
  const [reason, setReason] = useState('');
  const [error, setError] = useState<string>();
  const [failure, setFailure] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const submit = async () => {
    const digits = number.trim().replace(/^#/, '');
    setFailure(undefined);
    if (!/^\d{1,15}$/.test(digits)) {
      setError('Enter the stop’s record number.');
      return;
    }
    setError(undefined);
    setSending(true);
    try {
      const answer = await recordStopContact(type, id, { stopNumber: Number(digits), reason: reason.trim() || null });
      await contactsChanged(queryClient);
      onDone(answer.contact.recordNumber, answer.missing);
    } catch (e) {
      // A number that is not there is a record the request names (422, FieldContactApiEndpoints.StopContactAsync); a 404 is
      // the citation or the arrest itself.
      if (e instanceof ApiProblem && e.status === 422 && e.problem.detail?.startsWith('Field contact not found'))
        setError('There is no field contact with that number that you can see.');
      else setFailure(e);
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title="Link a stop already recorded" onCancel={onCancel}>
      <form
        noValidate
        aria-label="Link a stop"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          if (!sending) void submit();
        }}
      >
        <TextField
          label="Field contact number"
          description="The stop’s record number, such as 1042."
          isRequired
          inputMode="numeric"
          maxLength={16}
          value={number}
          onChange={setNumber}
          error={error}
        />
        <TextField
          label="Reason"
          description="Needed when the stop is another officer’s or already reviewed."
          maxLength={limits.reason}
          value={reason}
          onChange={setReason}
        />
        {failure !== undefined && <ProblemMessage error={failure} action="Could not link the stop" />}
        <div className={styles.actions}>
          <Button onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
          <Button type="submit" variant="primary" isDisabled={sending}>
            Link the stop
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
