// The family violence section of the incident screen (post-MVP item 7, PR 2, Documents/specs/family-violence.md): whether
// this is family violence, the victims with the written notice each was given, and what is still owed. It is part of what
// the report says, so it changes while the report is edited under the user's lock, saved at once by itself as the NIBRS
// entries are (D11). It names nobody of its own: a victim is their entry on the report, whose name comes from the report's
// people, so a reader who may not see a name sees the role and number (D10). The answers, the points, the law beside each
// question and who can be listed come with the read: no state's rule is here.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertTriangle, Info, Pencil } from 'lucide-react';
import type { AgencySettings } from '../../api/agency';
import { unlessDeleted } from '../../api/deletedRecords';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { yesNo, yesNoText } from '../../components/ChoiceField';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField } from '../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../components/focusAfterDialog';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useContainHotkeys } from '../../layout/containHotkeys';
import { useNow } from '../../time/useNow';
import { formatWallClock } from '../../time/wallClock';
import { incidentKeys, type Incident } from './api';
import { FamilyViolenceAnswer, FamilyViolenceFields } from './FamilyViolenceFields';
import {
  asksStateLaw,
  checkSection,
  choiceLabel,
  clearRequest,
  errorLabels,
  errorsLeft,
  familyViolenceFormId as formId,
  familyViolenceHeadingId as headingId,
  familyViolenceQuery,
  isConcern,
  isInjury,
  noTakesAway,
  personLabel,
  pointLabel,
  pointState,
  refusedFields,
  saveFamilyViolence,
  saysMore,
  sectionLabels,
  stillOnReport,
  toRequest,
  typedFrom,
  victimLabels,
  type FamilyViolence,
  type RecordedTime,
  type SaveFamilyViolence,
  type TypedSection,
} from './familyViolence';
import { incidentPersonsQuery, personName } from './people';
import { nibrsKey } from './nibrs/api';
import cards from './incidents.module.css';
import styles from './familyViolence.module.css';
import { Dd } from '../../components/Value';

export interface FamilyViolenceSectionProps {
  incident: Incident;
  user: CurrentUser;
  settings: AgencySettings;
  /** The report is being edited, under this user's lock. */
  editing: boolean;
  /** The user may change the report as it stands, once they edit it. */
  canChange: boolean;
  /** Input here renews the lock, as the report's own fields do. */
  onActivity: () => void;
  /** Told whether the form holds input that is not saved. */
  onDraft: (hasInput: boolean) => void;
}

export function FamilyViolenceSection({
  incident,
  user,
  settings,
  editing,
  canChange,
  onActivity,
  onDraft,
}: FamilyViolenceSectionProps) {
  const queryClient = useQueryClient();
  const enabled = unlessDeleted(queryClient, incidentKeys.detail(incident.id));
  const { data, error, dataUpdatedAt } = useQuery({ ...familyViolenceQuery(incident.id), enabled });
  const names = useNames(incident.id, hasPermission(user, Permissions.recordsRead));
  const [open, setOpen] = useState(false);
  const [draft, setDraft] = useState(false);
  const [done, setDone] = useState<string>();
  const heading = useRef<HTMLHeadingElement>(null);

  const canWrite = editing && canChange;
  // Editing ended with nothing typed: the form goes with it. What was typed stays, to be saved after Modify or cancelled.
  if (open && !canWrite && !draft) setOpen(false);

  const noteDraft = (hasInput: boolean) => {
    setDraft(hasInput);
    onDraft(hasInput);
  };
  // What had the keyboard focus goes with the form: the focus stays in the section, not on the page.
  const close = () => {
    setOpen(false);
    noteDraft(false);
    focusAfterDialog(() => heading.current);
  };
  /** What a save may change elsewhere on the screen: the readiness (this read under it), the NIBRS indicator, the review. */
  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: incidentKeys.readiness(incident.id) }),
      queryClient.invalidateQueries({ queryKey: nibrsKey(incident.id) }),
      queryClient.invalidateQueries({ queryKey: incidentKeys.review(incident.id) }),
      // An amendment's first change moves the report itself, whose version its own save sends back.
      ...(incident.reviewStatus === 'Approved'
        ? [queryClient.invalidateQueries({ queryKey: incidentKeys.detail(incident.id), exact: true })]
        : []),
    ]);

  return (
    <>
      <h2 ref={heading} id={headingId} className={`${cards.cardTitle} ${cards.anchorTarget}`} tabIndex={-1}>
        Family violence
      </h2>
      <div className={styles.stack}>
        {error && <ProblemMessage error={error} action="Could not load the family violence section" />}
        {!data && !error && <p aria-busy="true">Loading the family violence section…</p>}
        {done && !open && (
          <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
            {done}
          </StatusMessage>
        )}
        {data && !open && (
          <>
            <Points record={data} names={names} readAt={dataUpdatedAt} clock={settings.timeDisplayFormat} />
            {data.answer ? (
              <Facts record={data} names={names} clock={settings.timeDisplayFormat} />
            ) : (
              !data.signaled && (
                <p className={styles.muted}>
                  Nothing on this report points to family violence. Answer this section if the call may involve it.
                </p>
              )
            )}
            {canWrite ? (
              <div>
                <Button
                  onPress={() => {
                    setDone(undefined);
                    setOpen(true);
                  }}
                >
                  <Pencil aria-hidden="true" />
                  {data.answer ? 'Change the family violence section' : 'Answer the family violence section'}
                </Button>
              </div>
            ) : (
              canChange &&
              (data.signaled || data.answer) && (
                <p className={styles.muted}>
                  Press Modify to {data.answer ? 'change this section' : 'answer this section'}.
                </p>
              )
            )}
          </>
        )}
        {data && open && (
          <SectionForm
            incidentId={incident.id}
            newest={data}
            names={names}
            settings={settings}
            canWrite={canWrite}
            onActivity={onActivity}
            onDraft={noteDraft}
            onCancel={close}
            refresh={refresh}
            onSaved={(message) => {
              close();
              setDone(message);
            }}
          />
        )}
      </div>
    </>
  );
}

/** The names the report's people give this reader, by entry. The same read as the People card's. */
function useNames(incidentId: string, canRead: boolean): ReadonlyMap<string, string> {
  const queryClient = useQueryClient();
  const enabled = unlessDeleted(queryClient, incidentKeys.detail(incidentId));
  const { data } = useQuery({
    ...incidentPersonsQuery(incidentId),
    enabled: () => canRead && enabled(),
  });
  return new Map((data?.people ?? []).map((p) => [p.involvementId, personName(p)]));
}

/** What is still owed and what follows from the answers. Nothing is refused for one. */
function Points({
  record,
  names,
  readAt,
  clock,
}: {
  record: FamilyViolence;
  names: ReadonlyMap<string, string>;
  readAt: number;
  clock: string;
}) {
  const now = useNow(
    readAt,
    record.points.some((p) => p.state === 'due' && p.dueAt !== null),
  );
  if (record.points.length === 0) return null;
  return (
    <ul className={styles.points} aria-label="What is still owed, and what to know">
      {record.points.map((point) => {
        const state = pointState(point, now, (t) => formatWallClock(t.at, t.zone, clock));
        const person = record.people.find((p) => p.involvementId === point.involvementId);
        return (
          <li
            key={`${point.code}-${point.involvementId ?? ''}`}
            className={[styles.point, state.tone === 'note' ? '' : styles[state.tone]].filter(Boolean).join(' ')}
          >
            {state.tone === 'note' ? <Info aria-hidden="true" /> : <AlertTriangle aria-hidden="true" />}
            <div>
              <p>
                <strong>
                  {pointLabel(point)}
                  {person ? `, ${personLabel(person, names)}` : ''}
                </strong>{' '}
                ({state.text})
              </p>
              <p>{point.text}</p>
              {point.law && <p className={styles.law}>{point.law}</p>}
            </div>
          </li>
        );
      })}
    </ul>
  );
}

const answerText = (value: boolean | null) => yesNo.find((a) => a.id === yesNoText(value))?.label ?? null;

/** The section as it stands. Under a "no" only the notice is kept, so nothing else is said to be missing. */
function Facts({
  record,
  names,
  clock,
}: {
  record: FamilyViolence;
  names: ReadonlyMap<string, string>;
  clock: string;
}) {
  const time = (t: RecordedTime | null) => (t ? formatWallClock(t.at, t.zone, clock) : null);
  const concerns = isConcern(record.answer ?? '');
  const c = record.choices;
  return (
    <>
      <dl className={styles.facts}>
        <Fact label={sectionLabels.answer} value={choiceLabel(c.answers, record.answer)} />
        {concerns && (
          <>
            <Fact label={sectionLabels.childrenPresent} value={answerText(record.childrenPresent)} />
            <Fact label={sectionLabels.deadlyWeapon} value={answerText(record.deadlyWeapon)} />
            <Fact
              label={sectionLabels.earlierViolence}
              value={choiceLabel(c.earlierViolence, record.earlierViolence)}
            />
            <Fact
              label={sectionLabels.orderRequestedBy}
              value={choiceLabel(c.orderRequesters, record.orderRequestedBy)}
            />
            {record.asksByStateLaw && (
              <>
                <Fact label={sectionLabels.fosterHome} value={answerText(record.fosterHome)} />
                {record.fosterHome && (
                  <Fact label={sectionLabels.fosterHomeReportedAt} value={time(record.fosterHomeReportedAt)} />
                )}
                <Fact label={sectionLabels.suspectMilitary} value={answerText(record.suspectMilitary)} />
                {record.suspectMilitary && (
                  <Fact label={sectionLabels.militaryNoticeAt} value={time(record.militaryNoticeAt)} />
                )}
              </>
            )}
          </>
        )}
      </dl>
      {record.victims.map((v) => (
        <div key={v.involvementId} className={styles.victim}>
          <h3 className={styles.subTitle}>{personLabel(v, names)}</h3>
          <dl className={styles.facts}>
            {v.noticeNotGiven ? (
              <Fact label={victimLabels.noticeNotGiven} value={choiceLabel(c.noticeReasons, v.noticeNotGiven)} />
            ) : (
              <Fact label={victimLabels.noticeGivenAt} value={time(v.noticeGivenAt)} />
            )}
            {concerns && (
              <>
                <Fact label={victimLabels.breathingImpeded} value={answerText(v.breathingImpeded)} />
                <Fact label={victimLabels.injury} value={choiceLabel(c.injuries, v.injury)} />
                {isInjury(v.injury ?? '') && (
                  <Fact label={victimLabels.injuriesPhotographed} value={answerText(v.injuriesPhotographed)} />
                )}
                {(record.asksLethality || v.lethality) && (
                  <Fact label={victimLabels.lethality} value={choiceLabel(c.lethalityResults, v.lethality)} />
                )}
              </>
            )}
          </dl>
        </div>
      ))}
    </>
  );
}

const Fact = ({ label, value }: { label: string; value: string | null }) => (
  <>
    <dt>{label.replace(/\?$/, '')}</dt>
    <Dd>{value ?? 'Not recorded'}</Dd>
  </>
);

function SectionForm({
  incidentId,
  newest,
  names,
  settings,
  canWrite,
  onActivity,
  onDraft,
  onCancel,
  onSaved,
  refresh,
}: {
  incidentId: string;
  /** The section as last read, which a save by someone else changes under the form. */
  newest: FamilyViolence;
  names: ReadonlyMap<string, string>;
  settings: AgencySettings;
  /** The report is still being edited by this user; false once the lock lapsed or was taken. */
  canWrite: boolean;
  onActivity: () => void;
  onDraft: (hasInput: boolean) => void;
  onCancel: () => void;
  onSaved: (message: string) => void;
  refresh: () => Promise<unknown>;
}) {
  const queryClient = useQueryClient();
  // The section the form began from: its version goes with the save, whatever is read meanwhile. Who can be listed is the
  // newest read's, so that a person added to the report while the form is open is offered.
  const [begun, setBegun] = useState(newest);
  const base: FamilyViolence = { ...begun, people: newest.people };
  const [entered, setTyped] = useState<TypedSection>(() => typedFrom(newest));
  const typed = stillOnReport(base, entered);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [other, setOther] = useState<string[]>([]);
  const [failed, setFailed] = useState(0);
  const [failure, setFailure] = useState<unknown>();
  const [conflict, setConflict] = useState(false);
  const [sending, setSending] = useState(false);
  const sendingRef = useRef(false);
  const [discarding, setDiscarding] = useState(false);
  const [clearing, setClearing] = useState(false);
  // Times the server asked "which one?" for, where this page had read that the agency does not ask.
  const [askTwice, setAskTwice] = useState<string[]>([]);
  const zone = base.timeZoneId;
  const concerns = isConcern(typed.answer);
  const changed = saysMore(base, typed);

  const tellDraft = useRef(onDraft);
  useEffect(() => {
    tellDraft.current = onDraft;
  });
  useEffect(() => {
    tellDraft.current(changed);
    // The form can go with the whole section (the report deleted elsewhere): what it held on the screen goes too.
    return () => tellDraft.current(false);
  }, [changed]);
  // The button that opened the form is gone: its first question takes the focus.
  useEffect(() => {
    document.getElementById(fieldId(formId, 'answer'))?.focus();
  }, []);

  const change = (next: (t: TypedSection) => TypedSection, ...keys: string[]) => {
    onActivity();
    setTyped(next);
    setErrors((e) => errorsLeft(e, typed, next(typed), keys));
  };
  const fields = { formId, record: base, typed, errors, onChange: change, isReadOnly: conflict };

  const send = async (body: SaveFamilyViolence, message: string) => {
    if (sendingRef.current || conflict || !canWrite) return;
    sendingRef.current = true;
    setSending(true);
    setOther([]);
    setFailure(undefined);
    try {
      await saveFamilyViolence(incidentId, body);
      onDraft(false);
      await refresh().catch(() => undefined);
      onSaved(message);
    } catch (e) {
      const refused = e instanceof ApiProblem ? refusedFields(e, body, zone) : undefined;
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) setConflict(true);
      else if (refused) {
        setErrors(refused.errors);
        setOther(refused.other);
        setAskTwice(refused.twice);
        setFailed((n) => n + 1);
      }
      // A refusal about the lock is the lock banner's to show: it says who took it, and the input stays here.
      else if (!(e instanceof ApiProblem && e.isLockConflict)) setFailure(e);
    } finally {
      sendingRef.current = false;
      setSending(false);
    }
  };
  const submit = async () => {
    if (sendingRef.current || conflict || !canWrite) return;
    const found = checkSection(base, typed, settings);
    setErrors(found);
    if (Object.keys(found).length > 0) {
      setOther([]);
      setFailed((n) => n + 1);
      return;
    }
    await send(toRequest(base, typed), 'The family violence section is saved.');
  };

  // The report's own hotkeys stop here: Save saves this section, never the report around it, whose Save would end the edit.
  const section = useRef<HTMLDivElement>(null);
  useContainHotkeys(section, settings.hotkeys, () => void submit(), !canWrite);

  const conflictMessage = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (conflict) conflictMessage.current?.focus();
  }, [conflict]);
  const showNewest = async () => {
    // Read again now: the one on screen is the read the form began from.
    let read: FamilyViolence;
    try {
      read = await queryClient.fetchQuery({ ...familyViolenceQuery(incidentId), staleTime: 0 });
    } catch (e) {
      setFailure(e);
      return;
    }
    setBegun(read);
    setTyped(typedFrom(read));
    setConflict(false);
    setErrors({});
    setOther([]);
    setAskTwice([]);
    setFailure(undefined);
    focusWhenPresent(() => document.getElementById(fieldId(formId, 'answer')));
  };

  const leftOver = !asksStateLaw(base) && (begun.fosterHome !== null || begun.suspectMilitary !== null);
  return (
    <div ref={section}>
      <Form
        id={formId}
        label="Family violence"
        className={styles.stack}
        onSubmit={(e) => {
          e.preventDefault();
          e.stopPropagation();
          void submit();
        }}
      >
        {conflict && (
          <div ref={conflictMessage} tabIndex={-1}>
            <StatusMessage kind="error" title="This section changed since you opened it">
              Yours is not saved. It stays below so you can copy it.{' '}
              <Button variant="quiet" onPress={() => void showNewest()}>
                Show the newest section
              </Button>
            </StatusMessage>
          </div>
        )}
        <ErrorSummary<Record<string, string>>
          formId={formId}
          errors={Object.fromEntries(Object.entries(errors).map(([k, message]) => [k, { message }])) as never}
          labels={errorLabels(base, typed, names)}
          other={other}
          submitCount={failed}
        />
        <FamilyViolenceAnswer {...fields} isRequired />
        {noTakesAway(typed) && !conflict && (
          <StatusMessage kind="warning">
            Saving clears everything here but the written notice: that is all a &ldquo;no&rdquo; keeps.
          </StatusMessage>
        )}
        {typed.answer && (
          <>
            <FamilyViolenceFields
              {...fields}
              names={names}
              settings={settings}
              askTwice={askTwice}
              peoplePart="People"
            />
            {concerns && leftOver && (
              <CheckboxField
                id={fieldId(formId, 'fosterHome')}
                label="Clear the answers about a foster home and the military"
                description="Your state’s law does not ask them. They were answered before the agency’s state was corrected."
                isSelected={!typed.fosterHome && !typed.suspectMilitary}
                onChange={(clear) => {
                  const kept = typedFrom(begun);
                  change((t) => ({
                    ...t,
                    fosterHome: clear ? '' : kept.fosterHome,
                    suspectMilitary: clear ? '' : kept.suspectMilitary,
                  }));
                }}
                isDisabled={conflict}
              />
            )}
          </>
        )}
        {failure !== undefined && (
          <ProblemMessage
            error={failure}
            action="Could not save the family violence section"
            onDismiss={() => setFailure(undefined)}
          />
        )}
        {!canWrite && (
          <StatusMessage kind="warning">
            You are no longer editing this report, so this is not saved. Press Modify to go on and save it.
          </StatusMessage>
        )}
        <p className={styles.muted}>Saved at once, by itself. You go on editing the report.</p>
        <div className={styles.actions}>
          <Button type="submit" variant="primary" isDisabled={sending || conflict || !canWrite}>
            Save the family violence section
          </Button>
          <Button variant="quiet" isDisabled={sending} onPress={() => (changed ? setDiscarding(true) : onCancel())}>
            Cancel
          </Button>
          {begun.answer && (
            <Button variant="quiet" isDisabled={sending || conflict || !canWrite} onPress={() => setClearing(true)}>
              Clear the section
            </Button>
          )}
        </div>
        <ConfirmDialog
          isOpen={discarding}
          title="Leave without saving the family violence section?"
          confirmLabel="Discard"
          onCancel={() => setDiscarding(false)}
          onConfirm={onCancel}
        >
          What you typed is not saved.
        </ConfirmDialog>
        <ConfirmDialog
          isOpen={clearing}
          title="Clear the family violence section?"
          confirmLabel="Clear the section"
          onCancel={() => setClearing(false)}
          onConfirm={() => {
            setClearing(false);
            void send(clearRequest(base), 'The family violence section is cleared.');
          }}
        >
          Every answer is taken off the report, the victims and their written notices with them. For a section filled in
          on the wrong report. If this is not family violence, answer &ldquo;No&rdquo; instead.
        </ConfirmDialog>
      </Form>
    </div>
  );
}
