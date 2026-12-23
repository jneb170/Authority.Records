// What became of the arrested person (post-MVP item 5, arrest to court PR 4): where they went, the jail, the magistrate, the
// release and the consulate, with the clocks that run from the arrest. Most of it is known hours after the report and from
// the jail, so the section saves by itself, without the arrest's lock, also on a closed or approved arrest and while the
// arrest is being edited (Documents/specs/arrest-to-court.md, D12), as the numbers beside it do (ArrestTracking.tsx).
// Which questions an answer has, the limits and their law come with the read, so no state's rule is here. What only a
// juvenile's record has (post-MVP item 6) is in JuvenileCustody.tsx.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Clock, Pencil } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DateTimeField } from '../../components/DateTimeField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { useContainHotkeys } from '../../layout/containHotkeys';
import {
  ArrestPicklists,
  arrestCustodyQuery,
  arrestKeys,
  picklistLabelsQuery,
  saveArrestCustody,
  unlessDeleted,
  type ArrestCustodyRecord,
} from './api';
import { arrestedAtChoices } from './arrestForm';
import { anyRuns, clockLines, type ArrestClock, type ClockContext, type ClockLine } from './custodyClocks';
import {
  asksWhich,
  askedOf,
  checkCustody,
  choiceKey,
  clearedBy,
  custodyLabels,
  custodyLimits,
  happenedTwice,
  juvenileAnswersHelp,
  noJails,
  recordedTime,
  refusedFields,
  saysMore,
  standingKeys,
  timeKeys,
  toRequest,
  typedFrom,
  withAnswer,
  withTime,
  type FieldKey,
  type TimeKey,
  type TypedCustody,
  type UnsavedCustody,
  type WhichTime,
} from './custodyForm';
import { JuvenileFacts, JuvenileField, JuvenileFields, StandingFacts, officeFrom, readParts } from './JuvenileCustody';
import { PicklistSelect, unlistedLabel } from './PicklistField';
import { formatWallClock } from './wallClock';
import styles from './arrests.module.css';

const formId = 'arrest-custody';
const headingId = 'arrest-sec-custody';

export interface ArrestCustodyProps {
  arrestId: string;
  /** arrest.write, on an arrest that is not archived. */
  mayChange: boolean;
  settings: AgencySettings;
  unsaved?: UnsavedCustody | undefined;
  /** Told of each save that went through, so the page stops saying that `unsaved` is not saved. */
  onSaved?: (() => void) | undefined;
}

export function ArrestCustody({ arrestId, mayChange, settings, unsaved, onSaved }: ArrestCustodyProps) {
  const queryClient = useQueryClient();
  const { data, error, dataUpdatedAt } = useQuery({
    ...arrestCustodyQuery(arrestId),
    enabled: unlessDeleted(queryClient, arrestId),
  });
  const [open, setOpen] = useState(unsaved !== undefined);
  const [startWith, setStartWith] = useState(unsaved);
  const [saved, setSaved] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);
  // What had the keyboard focus goes with the form: the focus stays in the section, not on the page.
  const close = () => {
    setOpen(false);
    setStartWith(undefined);
    focusAfterDialog(() => heading.current);
  };

  return (
    <section className={styles.card} aria-labelledby={headingId}>
      <h2 ref={heading} id={headingId} className={styles.cardTitle} tabIndex={-1}>
        Custody
      </h2>
      {error && <ProblemMessage error={error} action="Could not load the custody record" />}
      {!data && !error && <p aria-busy="true">Loading the custody record…</p>}
      {saved && (
        <StatusMessage kind="success" dismissible onDismiss={() => setSaved(false)}>
          The custody record is saved.
        </StatusMessage>
      )}
      {data && (
        <Clocks
          clocks={[...data.clocks, ...(data.juvenile?.clocks ?? [])]}
          context={{ officeFrom: officeFrom(data) }}
          readAt={dataUpdatedAt}
          timeDisplayFormat={settings.timeDisplayFormat}
        />
      )}
      {data && !open && (
        <>
          {data.warning && <StatusMessage kind="warning">{data.warning}</StatusMessage>}
          {releaseStillRuns(data, Boolean(data.magistrateAt), Boolean(data.probableCauseAt)) && (
            <StatusMessage kind="warning">{noFinding}</StatusMessage>
          )}
          {data.foreignNational && !(data.consularRightsAt && data.consulateToldAt) && (
            <ConsularNotice notice={data.consularNotice} personTold={Boolean(data.consularRightsAt)} />
          )}
          <CustodyFacts record={data} timeDisplayFormat={settings.timeDisplayFormat} />
          {mayChange && (
            <div className={styles.linkRow}>
              <Button
                onPress={() => {
                  setSaved(false);
                  setOpen(true);
                }}
              >
                <Pencil aria-hidden="true" />
                Edit the custody record
              </Button>
            </div>
          )}
        </>
      )}
      {data && open && (
        <CustodyForm
          arrestId={arrestId}
          newest={data}
          startWith={startWith}
          settings={settings}
          onCancel={close}
          onSaved={() => {
            close();
            setSaved(true);
            onSaved?.();
          }}
        />
      )}
    </section>
  );
}

const magistrateKeys = ['magistrateAt', 'magistrateName', 'probableCauseAt'] as const;

const noFinding =
  'A magistrate saw the person, but no finding of probable cause is recorded, so the limit to release them still runs.';

/** A magistrate who only saw the person does not stop the release limit (D19): said where there is such a limit, still open. */
const releaseStillRuns = (record: ArrestCustodyRecord, seen: boolean, found: boolean) =>
  seen && !found && record.clocks.some((c) => c.kind === 'release' && !c.endedAt);

function ConsularNotice({
  notice,
  personTold,
}: {
  notice: ArrestCustodyRecord['consularNotice'];
  personTold: boolean;
}) {
  // Whether the consulate must be told too depends on the country and the person: said, not warned of.
  return (
    <StatusMessage kind={personTold ? 'info' : 'warning'} title="Foreign national">
      {notice.text}{' '}
      <a href={notice.url} target="_blank" rel="noreferrer">
        The State Department&rsquo;s consular notification page<span className="sr-only"> (opens in a new tab)</span>
      </a>
    </StatusMessage>
  );
}

/** The clocks, counted on by the minute with the browser's own clock (custodyClocks.ts says why the server is not asked). */
function Clocks({
  clocks,
  context,
  readAt,
  timeDisplayFormat,
}: {
  clocks: ArrestClock[];
  context: ClockContext;
  /** When the clocks were read, by the browser's clock. */
  readAt: number;
  timeDisplayFormat: string;
}) {
  const [ticked, setNow] = useState(() => Date.now());
  // No tick comes while nothing runs, so a clock that a save starts counts from its read, not from when the page opened.
  const now = Math.max(ticked, readAt);
  const runs = anyRuns(clocks);
  useEffect(() => {
    if (!runs) return;
    const timer = window.setInterval(() => setNow(Date.now()), 20_000);
    return () => window.clearInterval(timer);
  }, [runs]);
  const lines = clockLines(clocks, now, timeDisplayFormat, context);
  if (lines.length === 0) return null;
  return (
    <ul className={styles.clocks} aria-label="Time limits">
      {lines.map((line) => (
        <li key={line.kind} className={`${styles.clock} ${tone[line.state] ?? ''}`} data-state={line.state}>
          {line.flag ? <AlertTriangle aria-hidden="true" /> : <Clock aria-hidden="true" />}
          <div>
            <p>
              {line.flag && <strong>{line.flag}: </strong>}
              {line.text}
            </p>
            {(line.law ?? line.note) && (
              <p className={styles.clockLaw}>{[line.note, line.law].filter(Boolean).join(' ')}</p>
            )}
          </div>
        </li>
      ))}
    </ul>
  );
}
const tone: Partial<Record<ClockLine['state'], string | undefined>> = { due: styles.clockDue, past: styles.clockPast };

/** The record as it stands. What an answer asks and nobody has filled in is said for the main questions, and left out for the rest. */
function CustodyFacts({ record, timeDisplayFormat }: { record: ArrestCustodyRecord; timeDisplayFormat: string }) {
  const typed = typedFrom(record);
  const asked = askedOf(record, typed);
  const labels = custodyLabels(typed.answer);
  const ids = [
    record.facilityId,
    record.releaseMethodId,
    record.countryId,
    record.juvenile?.facilityId,
    record.juvenile?.processingOfficeId,
  ]
    .filter((x): x is string => Boolean(x))
    .sort();
  const picked = useQuery(picklistLabelsQuery(ids));
  const item = (id: string | null) =>
    id ? (picked.data ? (picked.data[id] ?? unlistedLabel) : picked.isError ? 'Not available' : '…') : null;
  const clockTime = (at: { at: string; zone: string } | null) =>
    at && formatWallClock(at.at, at.zone, timeDisplayFormat);
  const time = (key: TimeKey) => clockTime(recordedTime(record, key));
  const read = readParts(record, item, clockTime);
  const facts: [FieldKey, string | null, always?: boolean][] = [
    ['facilityId', item(record.facilityId), true],
    ['placeName', record.placeName, true],
    ['juvenileFacilityId', read('juvenileFacilityId'), true],
    ['releasedToName', read('releasedToName'), true],
    ['releasedToRelation', read('releasedToRelation'), true],
    ['returnPromised', read('returnPromised'), true],
    ['bookedAt', time('bookedAt'), true],
    ['medicalReleaseAt', time('medicalReleaseAt'), typed.answer === 'Hospital'],
    ['magistrateAt', time('magistrateAt'), true],
    ['probableCauseAt', time('probableCauseAt'), true],
    ['magistrateName', record.magistrateName],
    ['releasedAt', time('releasedAt'), true],
    ['releaseMethodId', item(record.releaseMethodId)],
    ['affidavitWritten', record.affidavitWritten ? 'Yes' : 'No', true],
    ['foreignNational', yesNo.find((a) => a.id === typed.foreignNational)?.label ?? 'Not answered', true],
    ['countryId', item(record.countryId), true],
    ['consularRightsAt', time('consularRightsAt'), true],
    ['consulateToldAt', time('consulateToldAt'), true],
  ];
  return (
    <>
      <dl className={styles.facts}>
        <dt>{labels.answer}</dt>
        <dd>{record.answers.find((a) => a.code === record.answer)?.label ?? 'Not recorded'}</dd>
        {facts
          .filter(([key, value, always]) => asked.has(key) && (value || always))
          .map(([key, value]) => (
            <Fact key={key} label={labels[key].replace(/\?$/, '')} value={value ?? 'Not recorded'} />
          ))}
      </dl>
      {record.answer && <JuvenileFacts record={record} read={read} />}
      <StandingFacts record={record} read={read} />
    </>
  );
}

const Fact = ({ label, value }: { label: string; value: string }) => (
  <>
    <dt>{label}</dt>
    <dd>{value}</dd>
  </>
);

/** Help for the times whose meaning decides a clock, or is easily mistaken. */
const timeHelp = (key: TimeKey, answer: string, juvenile: boolean): string | undefined =>
  (
    ({
      bookedAt: undefined,
      medicalReleaseAt:
        answer === 'Hospital'
          ? `When the hospital let the person go. If they then went to ${juvenile ? 'juvenile detention' : 'jail'}, change where they went and keep this time.`
          : juvenile
            ? 'Only for a juvenile taken to a hospital first: when the hospital let them go.'
            : 'Only for a person taken to a hospital before a magistrate saw them: when the hospital let them go.',
      magistrateAt:
        'When the person was taken before a magistrate. Seeing one does not by itself say that probable cause was found.',
      probableCauseAt:
        'When a magistrate found probable cause: on the papers, or when the person was seen. For a person wanted on a warrant it is when the warrant was given, which is before the arrest. No other time here can be.',
      releasedAt:
        releasedHelp[answer] ??
        'When the person left custody. A move to another jail is not a release: change the jail instead.',
      consularRightsAt: 'When the person was told that their consulate can be told of the arrest.',
      consulateToldAt:
        'When the consulate was told: because the person asked, or because their country is one that always is.',
      processingInAt: 'The hours the juvenile may be kept at the office count from here.',
      processingOutAt: 'Left empty, the time they were released or handed over is taken.',
      parentToldAt:
        'When a parent, a guardian or the adult the juvenile lives with was told. Releasing the juvenile to one of them tells them too.',
      courtOfficeToldAt: 'When the office or official that the juvenile court names was told.',
      statementWarnedAt: 'Only when the juvenile gave a statement: when a magistrate gave them the warnings before it.',
      caseHandledAt: 'When the case was referred, filed or handled as said beside it.',
    }) satisfies Record<TimeKey, string | undefined>
  )[key];
const releasedHelp: Partial<Record<string, string>> = {
  OtherAgency: 'When the other agency took the person.',
  JuvenileFacility: 'When the facility took the juvenile.',
  ReleasedToAdult: 'When the juvenile left with the adult named here.',
  School: 'When the juvenile was left at the school.',
};

function CustodyForm({
  arrestId,
  newest,
  startWith,
  settings,
  onCancel,
  onSaved,
}: {
  arrestId: string;
  /** The record as last read, which a save by someone else changes under the form. */
  newest: ArrestCustodyRecord;
  startWith: UnsavedCustody | undefined;
  settings: AgencySettings;
  onCancel: () => void;
  onSaved: () => void;
}) {
  const queryClient = useQueryClient();
  // The record the form began from: its version goes with the save, whatever is read meanwhile.
  const [base, setBase] = useState(newest);
  const [typed, setTyped] = useState<TypedCustody>(() => ({
    ...typedFrom(newest),
    // An answer the arrest does not have (a jail, for one who proved to be a juvenile) is not offered again: its refusal says why.
    ...(startWith &&
      newest.answers.some((a) => a.code === startWith.answer) && {
        answer: startWith.answer,
        facilityId: startWith.facilityId,
        processingOfficeId: startWith.processingOfficeId,
        juvenileFacilityId: startWith.juvenileFacilityId,
        placeName: startWith.placeName,
        placeOf: startWith.answer,
      }),
  }));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [other, setOther] = useState<string[]>([]);
  const [failed, setFailed] = useState(0);
  const [failure, setFailure] = useState<unknown>(startWith?.problem);
  const [conflict, setConflict] = useState(false);
  const [sending, setSending] = useState(false);
  // Times the server asked "which one?" for, where this page had read that the agency does not ask.
  const [askTwice, setAskTwice] = useState<TimeKey[]>([]);
  const sendingRef = useRef(false);
  const zone = base.timeZoneId;
  const labels = custodyLabels(typed.answer);
  const asked = askedOf(base, typed);
  const cleared = clearedBy(base, typed);
  const juvenile = base.juvenile?.applies ?? false;
  const changed = saysMore(base, typed, zone);
  const done = useRef(false);
  const blocker = useUnsavedGuard(changed, {
    shouldBlock: () => changed && !done.current,
    beforeUnload: () => changed && !done.current,
  });
  const [discarding, setDiscarding] = useState(false);
  // The button that opened the form is gone: its first field takes the focus. One opened by the page itself takes none.
  const byHand = useRef(startWith === undefined);
  useEffect(() => {
    if (byHand.current) document.getElementById(fieldId(formId, 'answer'))?.focus();
  }, []);

  const drop = (...fields: string[]) =>
    setErrors((e) => Object.fromEntries(Object.entries(e).filter(([name]) => !fields.includes(name))));
  const set =
    <K extends keyof Omit<TypedCustody, 'answer' | 'placeOf' | 'times' | 'choices'>>(field: K) =>
    (value: TypedCustody[K]) => {
      setTyped((t) => ({ ...t, [field]: value }));
      drop(field);
    };
  const setAnswer = (answer: string) => {
    setTyped((t) => withAnswer(base, t, answer));
    drop('answer', 'placeName');
  };
  const setTime = (key: TimeKey, value: string) => {
    setTyped((t) => withTime(base, t, key, value));
    drop(key, choiceKey(key));
  };
  const setChoice = (key: TimeKey, which: WhichTime) => {
    setTyped((t) => ({ ...t, choices: { ...t.choices, [key]: which } }));
    drop(choiceKey(key));
  };

  const submit = async () => {
    if (sendingRef.current || conflict) return;
    const found = checkCustody(base, typed, zone, settings);
    setErrors(found);
    setOther([]);
    setFailure(undefined);
    if (Object.keys(found).length > 0) {
      setFailed((n) => n + 1);
      return;
    }
    sendingRef.current = true;
    setSending(true);
    try {
      await saveArrestCustody(arrestId, toRequest(base, typed, zone));
      done.current = true;
      // The list's custody filters read it too.
      await queryClient.invalidateQueries({ queryKey: arrestKeys.all });
      onSaved();
    } catch (e) {
      const refused = e instanceof ApiProblem ? refusedFields(e, typed, zone) : undefined;
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) {
        setConflict(true);
        void queryClient.invalidateQueries({ queryKey: arrestKeys.all });
      } else if (refused) {
        // A field the answer does not show has no place to link to: its refusal is said without one.
        const shown = askedOf(base, typed);
        const hidden = Object.keys(refused.errors).filter((k) => !shown.has(k.replace(/Choice$/, '') as FieldKey));
        setErrors(Object.fromEntries(Object.entries(refused.errors).filter(([k]) => !hidden.includes(k))));
        setOther([...refused.other, ...hidden.map((k) => refused.errors[k] ?? '')]);
        setAskTwice(refused.twice);
        setFailed((n) => n + 1);
      } else setFailure(e);
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };

  // The page's own hotkeys stop here: Save saves the custody record, never the arrest behind it.
  const section = useRef<HTMLDivElement>(null);
  useContainHotkeys(section, settings.hotkeys, () => void submit());

  const conflictMessage = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (conflict) conflictMessage.current?.focus();
  }, [conflict]);
  const showNewest = async () => {
    // Read again now: the read the refusal started may still be on its way.
    let read: ArrestCustodyRecord;
    try {
      read = await queryClient.fetchQuery({ ...arrestCustodyQuery(arrestId), staleTime: 0 });
    } catch (e) {
      setFailure(e);
      return;
    }
    setBase(read);
    setTyped(typedFrom(read));
    setConflict(false);
    setErrors({});
    setOther([]);
    setAskTwice([]);
    setFailure(undefined);
    // Disabled until the conflict is off the screen, and a disabled field takes no focus.
    focusWhenPresent(() => {
      const first = document.getElementById(fieldId(formId, 'answer'));
      return first?.matches(':disabled') ? null : first;
    });
  };

  const timeField = (key: TimeKey) =>
    asked.has(key) && (
      <div key={key} className={styles.custodyTime}>
        <DateTimeField
          id={fieldId(formId, key)}
          label={labels[key]}
          help={timeHelp(key, typed.answer, juvenile)}
          value={typed.times[key]}
          onChange={(value) => setTime(key, value)}
          timeZone={zone}
          error={errors[key]}
          isReadOnly={conflict}
        />
        {(asksWhich(settings) || askTwice.includes(key)) && happenedTwice(typed, key, zone) && (
          <SelectField
            id={fieldId(formId, choiceKey(key))}
            label={`${labels[key]}: this time happened twice. Which one?`}
            isRequired
            placeholder="Choose"
            options={arrestedAtChoices}
            selectedKey={typed.choices[key] ?? ''}
            onSelectionChange={(which) => setChoice(key, which as WhichTime)}
            error={errors[choiceKey(key)]}
            isDisabled={conflict}
          />
        )}
      </div>
    );

  const own = {
    formId,
    record: base,
    typed,
    asked,
    errors,
    isReadOnly: conflict,
    onChange: (key: Parameters<typeof set>[0], value: string) => set(key)(value),
    timeField,
  };
  const showsConsulate =
    typed.foreignNational === 'yes' &&
    asked.has('foreignNational') &&
    !(typed.times.consularRightsAt && typed.times.consulateToldAt);
  return (
    <div ref={section}>
      <Form
        id={formId}
        label="Custody"
        className={styles.numbersForm}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          void submit();
        }}
      >
        {conflict && (
          <div ref={conflictMessage} tabIndex={-1}>
            <StatusMessage kind="error" title="This custody record changed since you opened it">
              Yours is not saved. It stays below so you can copy it.{' '}
              <Button variant="quiet" onPress={() => void showNewest()}>
                Show the newest record
              </Button>
            </StatusMessage>
          </div>
        )}
        <ErrorSummary<Record<string, string>>
          formId={formId}
          errors={Object.fromEntries(Object.entries(errors).map(([k, message]) => [k, { message }])) as never}
          labels={{
            ...labels,
            ...Object.fromEntries(timeKeys.map((key) => [choiceKey(key), `${labels[key]}, which time`])),
          }}
          other={other}
          submitCount={failed}
        />
        <SelectField
          id={fieldId(formId, 'answer')}
          label={labels.answer}
          isRequired
          options={[{ id: '', label: 'Not recorded' }, ...base.answers.map((a) => ({ id: a.code, label: a.label }))]}
          help={juvenile ? juvenileAnswersHelp : undefined}
          selectedKey={typed.answer}
          onSelectionChange={setAnswer}
          error={errors.answer}
          isDisabled={conflict}
        />
        {cleared.length > 0 && !conflict && (
          <StatusMessage kind="warning">
            {typed.answer
              ? `${typed.clearJuvenile ? 'Saving clears' : 'Saving clears what this answer does not ask for'}: ${cleared.join(', ')}.`
              : `Saving clears the whole custody record: ${[labels.answer, ...cleared].join(', ')}.`}
          </StatusMessage>
        )}
        {asked.has('affidavitWritten') && (
          <>
            <p className={styles.asideNote}>Times are on the clock in {zone}.</p>
            <div className={styles.custodyFields}>
              {asked.has('facilityId') && (
                <PicklistSelect
                  id={fieldId(formId, 'facilityId')}
                  label={labels.facilityId}
                  picklist={ArrestPicklists.bookingFacility}
                  value={typed.facilityId}
                  onChange={set('facilityId')}
                  isReadOnly={conflict}
                  loadedId={base.facilityId ?? ''}
                  whenEmpty={noJails}
                  error={errors.facilityId}
                />
              )}
              {asked.has('placeName') && (
                <TextField
                  id={fieldId(formId, 'placeName')}
                  label={labels.placeName}
                  maxLength={custodyLimits.place}
                  autoCapitalize="words"
                  value={typed.placeName}
                  onChange={set('placeName')}
                  isReadOnly={conflict}
                  error={errors.placeName}
                />
              )}
              <JuvenileField {...own} name="juvenileFacilityId" />
              <JuvenileField {...own} name="releasedToName" />
              <JuvenileField {...own} name="releasedToRelation" />
              <JuvenileField {...own} name="returnPromised" />
              {timeField('bookedAt')}
              {timeField('medicalReleaseAt')}
            </div>
            {magistrateKeys.some((key) => asked.has(key)) && (
              <div className={styles.custodyFields} role="group" aria-label="Magistrate">
                {timeField('magistrateAt')}
                {timeField('probableCauseAt')}
                {asked.has('magistrateName') && (
                  <TextField
                    id={fieldId(formId, 'magistrateName')}
                    label={labels.magistrateName}
                    placeholder="Name"
                    maxLength={custodyLimits.name}
                    autoCapitalize="words"
                    spellCheck={false}
                    value={typed.magistrateName}
                    onChange={set('magistrateName')}
                    isReadOnly={conflict}
                    error={errors.magistrateName}
                  />
                )}
                {asked.has('probableCauseAt') &&
                  typed.times.magistrateAt &&
                  !typed.times.probableCauseAt &&
                  !conflict && (
                    <div className={styles.wide}>
                      {releaseStillRuns(base, true, false) && !typed.times.releasedAt && (
                        <p className={styles.custodyNote}>
                          While no finding of probable cause is recorded, the limit to release the person still runs.
                        </p>
                      )}
                      <Button
                        variant="quiet"
                        onPress={() => {
                          setTyped((t) => {
                            const next = withTime(base, t, 'probableCauseAt', t.times.magistrateAt);
                            const which = t.choices.magistrateAt;
                            return which ? { ...next, choices: { ...next.choices, probableCauseAt: which } } : next;
                          });
                          drop('probableCauseAt', choiceKey('probableCauseAt'));
                          // The button goes with the question it answers.
                          document.getElementById(fieldId(formId, 'probableCauseAt'))?.focus();
                        }}
                      >
                        Probable cause was found then too
                      </Button>
                    </div>
                  )}
              </div>
            )}
            {(asked.has('releasedAt') || asked.has('releaseMethodId')) && (
              <div className={styles.custodyFields} role="group" aria-label="Release">
                {timeField('releasedAt')}
                {asked.has('releaseMethodId') && (
                  <PicklistSelect
                    id={fieldId(formId, 'releaseMethodId')}
                    label={labels.releaseMethodId}
                    picklist={ArrestPicklists.custodyReleaseMethod}
                    value={typed.releaseMethodId}
                    onChange={set('releaseMethodId')}
                    isReadOnly={conflict}
                    loadedId={base.releaseMethodId ?? ''}
                    error={errors.releaseMethodId}
                  />
                )}
              </div>
            )}
            <JuvenileFields {...own} />
            {standingKeys(base).length > 0 &&
              (base.juvenile?.victimWithheldIn.length ? (
                <p className={styles.custodyNote}>
                  What is recorded as a juvenile&rsquo;s names a victim who has a pseudonym, so only a user who may see
                  the victim&rsquo;s name can clear it.
                </p>
              ) : (
                <CheckboxField
                  id={fieldId(formId, 'clearJuvenile')}
                  label="Clear what is recorded as a juvenile’s"
                  isSelected={typed.clearJuvenile}
                  onChange={set('clearJuvenile')}
                  isDisabled={conflict}
                />
              ))}
            <CheckboxField
              id={fieldId(formId, 'affidavitWritten')}
              label={labels.affidavitWritten}
              isSelected={typed.affidavitWritten}
              onChange={set('affidavitWritten')}
              isDisabled={conflict}
            />
            <ChoiceField
              id={fieldId(formId, 'foreignNational')}
              label={labels.foreignNational}
              options={yesNo}
              value={typed.foreignNational}
              onChange={set('foreignNational')}
              isReadOnly={conflict}
              error={errors.foreignNational}
            />
            {asked.has('countryId') && (
              <div className={styles.custodyFields} role="group" aria-label="Consulate">
                <PicklistSelect
                  id={fieldId(formId, 'countryId')}
                  label={labels.countryId}
                  picklist={ArrestPicklists.country}
                  value={typed.countryId}
                  onChange={set('countryId')}
                  isReadOnly={conflict}
                  loadedId={base.countryId ?? ''}
                  help="The countries are your agency’s Country picklist: an administrator can add one that is not there."
                  error={errors.countryId}
                />
                {timeField('consularRightsAt')}
                {timeField('consulateToldAt')}
              </div>
            )}
            {showsConsulate && (
              <ConsularNotice notice={base.consularNotice} personTold={Boolean(typed.times.consularRightsAt)} />
            )}
          </>
        )}
        {failure !== undefined && (
          <ProblemMessage
            error={failure}
            action="Could not save the custody record"
            onDismiss={() => setFailure(undefined)}
          />
        )}
        <p className={styles.asideNote}>Saved by itself, not with the arrest report.</p>
        <div className={styles.linkRow}>
          <Button type="submit" variant="primary" isDisabled={sending || conflict}>
            Save the custody record
          </Button>
          <Button variant="quiet" isDisabled={sending} onPress={() => (changed ? setDiscarding(true) : onCancel())}>
            Cancel
          </Button>
        </div>
        <ConfirmDialog
          isOpen={discarding || blocker.status === 'blocked'}
          title="Leave without saving the custody record?"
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
          What you typed is not saved.
        </ConfirmDialog>
      </Form>
    </div>
  );
}
