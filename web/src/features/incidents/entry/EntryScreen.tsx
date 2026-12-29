// The entry page of a type (roadmap 4.13, entry by type, E9 and E11): one page that asks what the type needs, with the
// header filling in as the officer types, and one save (E19). Nothing is saved until Save: the people, the charges and
// the narrative are kept on the page, the start key is made when it opens, and a second press, a retry or a lost answer
// never makes a second report (E22). Every duplicate question comes back at once and is asked on one screen (E21); a
// refusal is shown at the part it names. After the save the report is an ordinary draft on the ordinary screen.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useController, useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, Navigate, useNavigate } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../../api/agency';
import { locationQuery, picklistQuery } from '../../../api/lookups';
import { ApiProblem } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ChoiceField } from '../../../components/ChoiceField';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { SelectField, TextField, type TextFieldProps } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import {
  ErrorSummary,
  Form,
  FormTextField,
  applyServerErrors,
  fieldId,
  serverFieldKey,
} from '../../../components/form';
import { LocationPicker, locationLine } from '../../../components/LocationPicker';
import { narrativeLimits } from '../../../components/NarrativesSection';
import { kindIdByValue, useNarrativeKinds } from '../../../components/NarrativeKind';
import { NarrativeTemplatePicker } from '../../../components/NarrativeTemplatePicker';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import type { SummaryCell } from '../../../components/RecordSummary';
import { StatusMessage } from '../../../components/StatusMessage';
import { useUnsavedGuard } from '../../../components/useUnsavedGuard';
import { showBinding, useShortcuts } from '../../../layout/shortcuts';
import { callGotReport, callQuery, type Call } from '../../calls/api';
import { CallBeside } from '../../calls/CallBeside';
import { incidentKeys, incidentQuery, runLifecycle, type Charge, type Incident } from '../api';
import { startingValues } from '../IncidentCreateScreen';
import { incidentFormSchema, incidentLimits, type IncidentFormValues } from '../incidentForm';
import { LossTypes, PropertyPicklists } from '../../property/api';
import { nibrsCodeListsQuery } from '../nibrs/api';
import { OffensesSection } from '../OffensesSection';
import { noStagedCharges, occurredOnDate, stageAdd, stageRemove, type StagedCharges } from '../offenses';
import { personRolePicklist } from '../people';
import { WhenFields, whenLabels, whenServerFields } from '../WhenFields';
import styles from '../incidents.module.css';
import { entryChoicesQuery, sendStartReport, submitForReview, type EntryChoice } from './api';
import { StateBlock, TakenPart, biasQuestionId, holdsTypedItem, itemHoldId, type TypedItem } from './CrimeParts';
import {
  biasUnanswered,
  kindsOfPlace,
  noVehicleBurglaryAnswers,
  vehicleBurglaryState,
  whoDidItChoices,
  type FillContext,
  type KindOfPlace,
  type StagedItem,
  type VehicleBurglaryAnswers,
  type WhoDidIt,
} from './fills';
import { entryPattern, type EntryPattern } from './patterns';
import { sentencesText, vehicleBurglarySentences, writtenTime } from './sentences';
import { Questions } from './Questions';
import {
  holdsTyped,
  notOnDraft,
  personErrors,
  refusedPart,
  startCodes,
  startQuestions,
  toStartRequest,
  typeChargeOf,
  withoutPersonErrors,
  writtenName,
  type EntryPage,
  type EntryPart,
  type StagedPerson,
  type StartQuestions,
  type TypedPerson,
} from './startRequest';
import { WhoPart, typingHoldId } from './WhoPart';
import own from './entry.module.css';

const formId = 'entry';
const narrativeId = `${formId}-narrative`;
const noOffenseCodes: readonly string[] = [];
/** The roles the questions of a crime pattern read, by the value the agency's list holds for each. */
const roleValues = { victim: 'Victim', reportedBy: 'ReportingParty', suspect: 'Suspect' } as const;
/** After this long with nothing saved the page offers "Save as draft", once (E9). */
export const offerDraftAfterMs = 10 * 60_000;

const labels: Record<keyof IncidentFormValues, string> = {
  incidentNum: 'Incident number',
  cfsNum: 'CFS number',
  localNum: 'Local number',
  description: 'Description',
  ...whenLabels,
  locationId: 'Location',
};

/** The validators' property names, by their last segment (`Details.IncidentNum`, `When.OccurredTo`) → the form's fields. */
const serverFields: Record<string, keyof IncidentFormValues> = {
  incidentnum: 'incidentNum',
  cfsnum: 'cfsNum',
  localnum: 'localNum',
  description: 'description',
  ...whenServerFields,
  locationid: 'locationId',
};

export function EntryScreen({ typeId, callId }: { typeId: string; callId?: string | undefined }) {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const mayStart = hasPermission(user, Permissions.incidentWrite);
  const choices = useQuery({ ...entryChoicesQuery, enabled: mayStart });
  const call = useQuery({ ...callQuery(callId ?? ''), enabled: callId !== undefined && mayStart });
  const search = callId ? { call: callId } : {};

  if (!mayStart)
    return (
      <>
        <PageHeader title="New incident" />
        <StatusMessage kind="info">
          You can read incident reports but not start one.{' '}
          <Link to="/incidents" search={{}}>
            Back to the incidents
          </Link>
        </StatusMessage>
      </>
    );
  const loadError = settingsError ?? choices.error ?? (callId && !call.data ? call.error : undefined);
  if (loadError)
    return (
      <>
        <PageHeader eyebrow="Incident" title="New incident" />
        <ProblemMessage error={loadError} action="Could not open this report’s page" />
        <Link className="standaloneLink" to="/incidents/new" search={call.error ? {} : search}>
          Start with a blank report{call.error ? ' without the call' : ''}
        </Link>
      </>
    );
  if (!settings || !choices.data || (callId && !call.data)) return <p aria-busy="true">Loading…</p>;

  const type = choices.data.types.find((t) => t.id === typeId);
  // A type switched off since the list was read, or an address typed by hand: back to the list, which is current.
  if (!type) return <Navigate to="/incidents/start" search={search} replace />;
  const pattern = entryPattern(type.pattern);
  // A pattern whose page is not built opens the blank report, as its link on the list does.
  if (!pattern) return <Navigate to="/incidents/new" search={search} replace />;
  return <EntryForm type={type} pattern={pattern} settings={settings} call={callId ? call.data : undefined} />;
}

type Saved =
  | { kind: 'no-report'; recordNumber: number }
  | {
      kind: 'linked';
      incident: Incident;
      linked: { label: string; nameRecordNumber: number; detailsNotKept: string[] }[];
    }
  | { kind: 'earlier'; recordNumber: number; incident: Incident | undefined; missing: string[] };

function EntryForm({
  type,
  pattern,
  settings,
  call,
}: {
  type: EntryChoice;
  pattern: EntryPattern;
  settings: AgencySettings;
  call: Call | undefined;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  useEffect(() => {
    document.title = `${type.name} — New incident — Authority Records`;
  }, [type.name]);

  // Once, when the page opens: the key every try carries (E22), and Reported on, which a re-render must not move.
  const [startKey] = useState(() => crypto.randomUUID());
  const [initialValues] = useState(() => startingValues(zone, call));
  const form = useForm<IncidentFormValues>({
    resolver: zodResolver(incidentFormSchema(zone, settings, { mode: 'create' })),
    shouldFocusError: false,
    defaultValues: initialValues,
  });
  const { control, handleSubmit, formState, watch, setValue } = form;
  const { field: location } = useController({ name: 'locationId', control });
  const values = watch();

  const [people, setPeopleList] = useState<StagedPerson[]>([]);
  // A person typed in and not yet added: it holds the save, so it is never lost to one (startRequest.ts, TypedPerson).
  const [typing, setTyping] = useState<TypedPerson>();
  const [typingHeld, setTypingHeld] = useState(false);
  const [staged, setStaged] = useState<StagedCharges>(noStagedCharges);
  const [keepsTypeCharge, setKeepsTypeCharge] = useState(true);
  const [narrative, setNarrative] = useState('');
  const narrativeBox = useRef<HTMLTextAreaElement>(null);
  // The kind a template that was inserted names (post-MVP item 12), kept by its value until the agency's list is here.
  const [templateKind, setTemplateKind] = useState<string>();
  const kinds = useNarrativeKinds(user);
  const narrativeKind = kinds?.find((k) => k.id === kindIdByValue(kinds, templateKind));
  const [notTheSameReportAs, setNotTheSameReportAs] = useState<string[]>([]);

  // A crime pattern's own entries (fills.ts): asked on this page, and sent with the one save.
  const isCrime = pattern.crime !== undefined;
  const [crimeAnswers, setCrimeAnswers] = useState<VehicleBurglaryAnswers>(noVehicleBurglaryAnswers);
  const [typingItem, setTypingItem] = useState<TypedItem>();
  const [itemHeld, setItemHeld] = useState(false);
  const [biasHeld, setBiasHeld] = useState<string[]>([]);
  const [narrativeError, setNarrativeError] = useState<string>();
  const personRoles = useQuery({ ...picklistQuery(personRolePicklist), enabled: isCrime });
  const itemKinds = useQuery({ ...picklistQuery(PropertyPicklists.description), enabled: isCrime });
  const itemRoles = useQuery({ ...picklistQuery(PropertyPicklists.role), enabled: isCrime });
  const codeLists = useQuery({ ...nibrsCodeListsQuery(), enabled: isCrime });
  const roleId = (value: string) => personRoles.data?.find((r) => r.isActive && r.value === value)?.id;
  const inRole = (value: string) => {
    const id = roleId(value);
    return id ? people.filter((p) => p.roleIds.includes(id)) : [];
  };
  const stolenRoleId = itemRoles.data?.find((r) => r.isActive && r.value === LossTypes.stolen)?.id;
  const typeCharge = keepsTypeCharge ? typeChargeOf(type) : undefined;
  // Parts the type leaves closed, each one press away under "Not on this report" (E9).
  const [numbersOpen, setNumbersOpen] = useState(false);
  const [chargesOpen, setChargesOpen] = useState(typeChargeOf(type) !== undefined);

  const [busy, setBusy] = useState<'draft' | 'finish'>();
  const inFlight = useRef(false);
  const [problem, setProblem] = useState<{ error: unknown; part?: EntryPart | undefined }>();
  const [peopleErrors, setPeopleErrors] = useState<ReadonlyMap<string, string[]>>(new Map());
  // An entry that was changed or taken off is not the one that was refused.
  const setPeople = (next: StagedPerson[]) => {
    setPeopleErrors(
      (errors) => new Map([...errors].filter(([ref]) => next.some((p) => p.ref === ref && people.includes(p)))),
    );
    setPeopleList(next);
  };
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSaves, setFailedSaves] = useState(0);
  const [questions, setQuestions] = useState<StartQuestions>();
  const [saved, setSaved] = useState<Saved>();
  const [leaving, setLeaving] = useState(false);
  const [destination, setDestination] = useState<{ id: string; edit: boolean }>();
  useEffect(() => {
    if (leaving && destination)
      void navigate({
        to: '/incidents/$incidentId',
        params: { incidentId: destination.id },
        search: destination.edit ? { edit: true } : {},
      });
  }, [leaving, destination, navigate]);

  const place = useQuery({ ...locationQuery(location.value ?? ''), enabled: Boolean(location.value) });
  const fillContext: FillContext = {
    placePremiseType: (location.value && place.data?.premiseTypeCode) || undefined,
    reportsCargoTheft: settings.nibrsReportsCargoTheft === true,
    victimRefs: inRole(roleValues.victim).map((p) => p.ref),
    suspectRefs: inRole(roleValues.suspect).map((p) => p.ref),
  };
  const crimeState = isCrime ? vehicleBurglaryState(crimeAnswers, fillContext) : undefined;
  const takenItems = crimeAnswers.anythingTaken === 'yes' ? crimeAnswers.items : [];

  // The sentences that start the narrative (E17): made again from the entries while the box holds only what was made, and
  // never after the officer's first keystroke (E18, rule 6).
  const sentences = useMemo(() => {
    if (!isCrime || !type.sentencesStartNarrative) return '';
    const of = (value: string) => {
      const id = personRoles.data?.find((r) => r.isActive && r.value === value)?.id;
      return id ? people.filter((p) => p.roleIds.includes(id)) : [];
    };
    return sentencesText(
      vehicleBurglarySentences({
        reportedBy: of(roleValues.reportedBy).map((p) => ({ label: writtenName(p) }))[0],
        suspects: of(roleValues.suspect).map((p) => ({
          label: writtenName(p),
          unidentified: p.unidentified !== undefined,
        })),
        place: location.value && place.data ? { line: locationLine(place.data) } : undefined,
        from: writtenTime(values.occurredOn, settings.timeDisplayFormat),
        to: writtenTime(values.occurredTo, settings.timeDisplayFormat),
        anythingTaken: crimeAnswers.anythingTaken,
        // Field by field: an item's serial number is on the page and never in a sentence (E18, rule 5).
        items: crimeAnswers.items.map((i) => ({
          kind: i.descriptionLabel,
          make: i.make,
          model: i.model,
          color: i.color,
          value: i.value,
        })),
        whoDidIt: crimeAnswers.whoDidIt,
      }),
    );
  }, [
    isCrime,
    type.sentencesStartNarrative,
    personRoles.data,
    people,
    location.value,
    place.data,
    values.occurredOn,
    values.occurredTo,
    settings.timeDisplayFormat,
    crimeAnswers,
  ]);
  const lastMade = useRef('');
  // The sentences the officer's own text started from, to say when an entry they used has changed since.
  const [startedFrom, setStartedFrom] = useState<string>();
  useEffect(() => {
    if (sentences === lastMade.current) return;
    const follows = narrative === lastMade.current;
    lastMade.current = sentences;
    if (follows) setNarrative(sentences);
  }, [sentences, narrative]);
  const typeNarrative = (text: string) => {
    if (startedFrom === undefined && narrative === lastMade.current && lastMade.current !== '')
      setStartedFrom(lastMade.current);
    setNarrative(text);
    setNarrativeError(undefined);
  };
  const onlySentences = sentences !== '' && narrative.trim() === sentences.trim();

  const entered =
    formState.isDirty ||
    people.length > 0 ||
    holdsTyped(typing) ||
    holdsTypedItem(typingItem) ||
    crimeAnswers !== noVehicleBurglaryAnswers ||
    staged.add.length > 0 ||
    (narrative !== '' && !onlySentences) ||
    !keepsTypeCharge;
  const blocker = useUnsavedGuard(entered && !leaving);
  const done = saved !== undefined || leaving;

  // Ten minutes after the first entry with nothing saved, the page offers the draft once (E9).
  const [offerDraft, setOfferDraft] = useState(false);
  const offered = useRef(false);
  useEffect(() => {
    if (!entered || done || offered.current) return;
    const timer = setTimeout(() => {
      offered.current = true;
      setOfferDraft(true);
    }, offerDraftAfterMs);
    return () => clearTimeout(timer);
  }, [entered, done]);

  const page = (with_: { people?: StagedPerson[]; notTheSame?: string[]; items?: StagedItem[] } = {}): EntryPage => ({
    startKey,
    type,
    keepsTypeCharge,
    callId: call?.id,
    values: form.getValues(),
    reportedOnTouched:
      form.getValues('reportedOn') !== initialValues.reportedOn ||
      form.getValues('reportedOnChoice') !== initialValues.reportedOnChoice,
    people: with_.people ?? people,
    charges: staged.add,
    narrative,
    narrativeKindId: narrativeKind?.id,
    notTheSameReportAs: with_.notTheSame ?? notTheSameReportAs,
    sentences,
    // With the items as a duplicate question's answers left them: one taken as a record already on the page is gone,
    // and the offenses follow the items that remain.
    crime:
      crimeState &&
      (with_.items
        ? {
            items: with_.items,
            stolenRoleId,
            state: vehicleBurglaryState({ ...crimeAnswers, items: with_.items }, fillContext),
          }
        : { items: takenItems, stolenRoleId, state: crimeState }),
  });

  const fail = (error: unknown, sent: EntryPage) => {
    const asked = startQuestions(error);
    if (asked) {
      setQuestions(asked);
      return;
    }
    setQuestions(undefined);
    if (!(error instanceof ApiProblem)) {
      // A lost answer: the same press again is answered with the report if it was saved (E22).
      setProblem({ error });
      return;
    }
    const wrongPeople = personErrors(error.problem, sent.people);
    setPeopleErrors(wrongPeople);
    const rest = withoutPersonErrors(error);
    const { handled, unplaced: other } = applyServerErrors(rest, form, (name) => serverFields[serverFieldKey(name)]);
    if (handled || wrongPeople.size > 0) {
      setUnplaced(handled ? other : []);
      setFailedSaves((n) => n + 1);
      if (wrongPeople.size > 0) focusWhenPresent(() => document.getElementById('entry-who-title'));
      return;
    }
    setProblem({ error, part: refusedPart(error.problem)?.part });
  };

  /** A report this key saved on an earlier try, which the page has since moved on from (E22): never dropped in silence. */
  const savedEarlier = async (error: ApiProblem, sent: EntryPage) => {
    const body = error.problem as Record<string, unknown>;
    const id = typeof body.incidentId === 'string' ? body.incidentId : undefined;
    const recordNumber = typeof body.recordNumber === 'number' ? body.recordNumber : 0;
    // Read before it is linked to: it may have been deleted, restricted or sealed since.
    const incident = id
      ? await queryClient.fetchQuery({ ...incidentQuery(id), staleTime: 0 }).catch(() => undefined)
      : undefined;
    setSaved({ kind: 'earlier', recordNumber, incident, missing: notOnDraft(sent, incident) });
    setLeaving(true);
  };

  const send = async (then: 'draft' | 'finish', sent: EntryPage) => {
    if (inFlight.current || done) return;
    inFlight.current = true;
    setBusy(then);
    setProblem(undefined);
    setUnplaced([]);
    setPeopleErrors(new Map());
    let left = false;
    try {
      const answer = await sendStartReport(toStartRequest(sent, zone, settings));
      left = true;
      if (call) void callGotReport(queryClient);
      else void queryClient.invalidateQueries({ queryKey: incidentKeys.all });
      setQuestions(undefined);
      const incident = answer.incident;
      if (!incident) {
        // Saved, and no longer this user's to open: say so, with its number, and stop.
        setSaved({ kind: 'no-report', recordNumber: answer.recordNumber });
        setLeaving(true);
        return;
      }
      let edit = true;
      if (then === 'finish') {
        // The second request (E23). Refused, the report is still saved: the draft opens with what it lacks listed.
        try {
          if (settings.incidentReviewOn === false) await runLifecycle(incident.id, 'open');
          else await submitForReview(incident.id);
          edit = false;
        } catch {
          edit = true;
        }
      }
      if (answer.linked.length > 0) {
        setSaved({
          kind: 'linked',
          incident,
          linked: answer.linked.map((l) => ({
            label: sent.people.find((p) => p.ref === l.ref)?.label ?? 'A person',
            nameRecordNumber: l.nameRecordNumber,
            detailsNotKept: l.detailsNotKept,
          })),
        });
        setLeaving(true);
        return;
      }
      setDestination({ id: incident.id, edit });
      setLeaving(true);
    } catch (e) {
      if (e instanceof ApiProblem && e.status === 409 && e.code === startCodes.alreadyStarted) {
        left = true;
        await savedEarlier(e, sent);
      } else fail(e, sent);
    } finally {
      if (!left) inFlight.current = false;
      setBusy(undefined);
    }
  };

  /** Somebody typed in and not added holds the save, with the reason above their fields. */
  const heldByTyping = () => {
    const held = holdsTyped(typing);
    setTypingHeld(held);
    if (held) focusWhenPresent(() => document.getElementById(typingHoldId));
    return held;
  };

  /** What a crime pattern's page holds the save for: an item typed in and not added, and items with no role to take. */
  const heldByCrime = (then: 'draft' | 'finish') => {
    if (!isCrime) return false;
    const held = holdsTypedItem(typingItem);
    setItemHeld(held);
    if (held) {
      focusWhenPresent(() => document.getElementById(itemHoldId));
      return true;
    }
    if (takenItems.length > 0 && !stolenRoleId) {
      setProblem({
        error: new Error(
          'The items cannot be saved from this page: the agency’s list of property roles has none for a stolen item, or it could not be read. Take the items off and add them after the first save.',
        ),
        part: 'property',
      });
      return true;
    }
    if (then === 'draft') return false;
    // Asked and never filled in (E15): the submit waits for the answer, a draft does not.
    const unanswered = biasUnanswered(crimeAnswers);
    setBiasHeld(unanswered);
    if (unanswered.length > 0) {
      focusWhenPresent(() => document.getElementById(biasQuestionId(unanswered[0] ?? '')));
      return true;
    }
    // Sentences alone are not a narrative (ruled, E18 rule 7).
    if (onlySentences) {
      setNarrativeError('Add what you saw and did. The sentences above it are not saved by themselves.');
      focusWhenPresent(() => document.getElementById(narrativeId));
      return true;
    }
    return false;
  };

  const save = (then: 'draft' | 'finish') =>
    handleSubmit(
      async () => {
        if (heldByTyping()) return;
        if (heldByCrime(then)) return;
        const noRole = people.filter((p) => p.roleIds.length === 0);
        if (noRole.length > 0) {
          setPeopleErrors(new Map(noRole.map((p) => [p.ref, ['Choose a role, or take this person off.']])));
          setFailedSaves((n) => n + 1);
          focusWhenPresent(() => document.getElementById(`${formId}-person-role-${noRole[0]?.ref}`));
          return;
        }
        await send(then, page());
      },
      () => setFailedSaves((n) => n + 1),
    )();

  const bindings = useShortcuts({ save: !busy && !done && !questions ? () => void save('draft') : undefined });
  const finishLabel = settings.incidentReviewOn === false ? 'Save and open' : 'Save and submit';
  const quickRoles = [
    { label: 'Victim, and reported it', values: [roleValues.victim, roleValues.reportedBy] },
    { label: 'Victim', values: [roleValues.victim] },
    { label: 'Reported it', values: [roleValues.reportedBy] },
    { label: 'Suspect', values: [roleValues.suspect] },
  ]
    .map((q) => ({ label: q.label, roleIds: q.values.map(roleId).filter((id): id is string => id !== undefined) }))
    .filter((q, at) => q.roleIds.length === [2, 1, 1, 1][at]);
  const cells: SummaryCell[] = [
    values.description.trim()
      ? { label: 'What', lines: [values.description.trim()] }
      : { label: 'What', lines: ['Not described yet'], muted: true },
    values.occurredOn
      ? { label: 'When', lines: [values.occurredOn.replace('T', ' ')] }
      : { label: 'When', lines: ['No time yet'], muted: true },
    location.value && place.data
      ? { label: 'Where', lines: [locationLine(place.data)] }
      : { label: 'Where', lines: [location.value ? 'Chosen' : 'No location yet'], muted: true },
    people.length > 0
      ? { label: 'Who', lines: people.map((p) => p.label) }
      : { label: 'Who', lines: ['Nobody yet'], muted: true },
  ];
  // A refusal of a part this page does not show is the page's own message, at the top.
  const shown = (part: EntryPart | undefined) =>
    part !== undefined && (isCrime || (part !== 'property' && part !== 'state'));
  const partProblem = (part: EntryPart) =>
    problem?.part === part && (
      <ProblemMessage error={problem.error} action="Not saved" onDismiss={() => setProblem(undefined)} />
    );
  const listSearch = call ? { call: call.id } : {};

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/incidents" search={{}}>
              Incidents
            </Link>
          </li>
          <li>
            <Link to="/incidents/start" search={listSearch}>
              New incident
            </Link>
          </li>
          <li aria-current="page">{type.name}</li>
        </ol>
      </nav>
      <PageHeader
        title="New incident"
        meta={
          <span>
            {call && `From call ${call.callNumber}. `}Nothing is saved until you press Save.{' '}
            {!done && (
              <Link to="/incidents/start" search={listSearch}>
                Change type
              </Link>
            )}
          </span>
        }
        summary={{ headline: type.name, cells }}
      />

      {saved?.kind === 'no-report' && (
        <StatusMessage kind="warning" title={`Saved as ID ${saved.recordNumber}`}>
          The report was saved, and it is no longer open to you: it may have been deleted or restricted since. Nothing
          more can be done from this page.
        </StatusMessage>
      )}
      {saved?.kind === 'linked' && (
        <StatusMessage
          kind="success"
          title={`Saved as incident ${saved.incident.details.incidentNum || saved.incident.recordNumber}`}
        >
          <ul>
            {saved.linked.map((l) => (
              <li key={l.nameRecordNumber}>
                <strong>{l.label}</strong> is on file as name No. {l.nameRecordNumber}, and that record was used.
                {l.detailsNotKept.length > 0 &&
                  ` Not kept from what you typed: ${l.detailsNotKept.join(', ')}. They wait on the name record as a proposed update.`}
              </li>
            ))}
          </ul>
          <Link to="/incidents/$incidentId" params={{ incidentId: saved.incident.id }} search={{ edit: true }}>
            Open the report
          </Link>
        </StatusMessage>
      )}
      {saved?.kind === 'earlier' && (
        <StatusMessage kind="warning" title={`Saved earlier as ID ${saved.recordNumber}`}>
          <p>
            An earlier press of Save did save this report, before what you entered since. Nothing was saved twice.
            {saved.incident
              ? ' Add the rest on the report:'
              : ' It is no longer open to you, so nothing more can be done from this page.'}
          </p>
          {saved.incident && (
            <>
              <ul>
                {saved.missing.map((m) => (
                  <li key={m}>{m}</li>
                ))}
              </ul>
              <Link to="/incidents/$incidentId" params={{ incidentId: saved.incident.id }} search={{ edit: true }}>
                Open the report
              </Link>
            </>
          )}
        </StatusMessage>
      )}
      {problem && !shown(problem.part) && (
        <ProblemMessage error={problem.error} action="Not saved" onDismiss={() => setProblem(undefined)} />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labels}
        other={unplaced}
        submitCount={failedSaves}
      />

      <div className={call ? styles.besideCall : undefined}>
        {call && (
          <CallBeside
            call={call}
            settings={settings}
            canSearchPlaces={hasPermission(user, Permissions.locationRead)}
            chosenPlace={location.value}
            onUsePlace={location.onChange}
          />
        )}
        <Form
          id={formId}
          label={type.name}
          onSubmit={(e) => (e.preventDefault(), void save('draft'))}
          className={styles.column}
        >
          <section className={styles.card} aria-labelledby="entry-what-title">
            <h2 id="entry-what-title" className={styles.cardTitle}>
              What happened
            </h2>
            {partProblem('report')}
            <FormTextField
              formId={formId}
              control={control}
              name="description"
              label={labels.description}
              multiline
              rows={2}
              maxLength={incidentLimits.createDescription}
            />
          </section>

          <section className={styles.card} aria-labelledby="entry-when-title">
            <h2 id="entry-when-title" className={styles.cardTitle}>
              When and where
            </h2>
            {partProblem('when')}
            {partProblem('place')}
            <div className={styles.grid2}>
              <div className={styles.times}>
                <WhenFields
                  formId={formId}
                  control={control}
                  values={values}
                  errors={formState.errors}
                  setValue={setValue}
                  zone={zone}
                  ambiguousLocalTime={settings.ambiguousLocalTime}
                  labels={pattern.whenLabels}
                />
              </div>
              <LocationPicker
                id={fieldId(formId, 'locationId')}
                value={location.value}
                onChange={location.onChange}
                canRead={hasPermission(user, Permissions.locationRead)}
                canCreate={
                  hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)
                }
                canReadPicklists={hasPermission(user, Permissions.picklistRead)}
                agencyState={settings.state}
                error={formState.errors.locationId?.message}
                takesRecent
              />
            </div>
            {isCrime &&
              (fillContext.placePremiseType ? (
                <p className={own.quiet}>
                  Kind of place:{' '}
                  <strong>
                    {codeLists.data?.locationType.codes.find((c) => c.code === fillContext.placePremiseType)?.meaning ??
                      fillContext.placePremiseType}
                  </strong>
                  , from the place.
                </p>
              ) : (
                <>
                  <ChoiceField
                    id="entry-kind-of-place"
                    label="Kind of place"
                    options={kindsOfPlace}
                    value={crimeAnswers.kindOfPlace}
                    onChange={(kind) => setCrimeAnswers((a) => ({ ...a, kindOfPlace: kind as KindOfPlace }))}
                  />
                  {crimeAnswers.kindOfPlace === 'other' && (
                    <SelectField
                      label="Which kind of place?"
                      options={(codeLists.data?.locationType.codes ?? [])
                        .filter((c) => c.code !== codeLists.data?.rules.cyberspaceLocationType)
                        .map((c) => ({ id: c.code, label: c.meaning }))}
                      selectedKey={crimeAnswers.otherLocationType || null}
                      placeholder="Choose"
                      onSelectionChange={(code) => setCrimeAnswers((a) => ({ ...a, otherLocationType: code }))}
                    />
                  )}
                </>
              ))}
          </section>

          <section className={styles.card} aria-labelledby="entry-who-title">
            <h2 id="entry-who-title" className={styles.cardTitle} tabIndex={-1}>
              Who
            </h2>
            {partProblem('people')}
            <WhoPart
              people={people}
              onChange={setPeople}
              canSearch={hasPermission(user, Permissions.nameRead)}
              canAdd={hasPermission(user, Permissions.nameWrite) && hasPermission(user, Permissions.nameRead)}
              errors={peopleErrors}
              searchId={`${formId}-person`}
              typing={typing}
              onTyping={(next) => {
                setTyping(next);
                if (!next) setTypingHeld(false);
              }}
              typingHeld={typingHeld}
              quickRoles={isCrime ? quickRoles : undefined}
            />
            {isCrime && (
              <ChoiceField
                id="entry-who-did-it"
                label="Do we know who did it?"
                description={
                  crimeAnswers.whoDidIt === 'known'
                    ? 'Add them above, with the role Suspect.'
                    : crimeAnswers.whoDidIt === 'seen'
                      ? 'Describe them with “Add somebody not identified” above, with the role Suspect.'
                      : undefined
                }
                options={whoDidItChoices}
                value={crimeAnswers.whoDidIt}
                onChange={(who) => setCrimeAnswers((a) => ({ ...a, whoDidIt: who as WhoDidIt }))}
              />
            )}
          </section>

          {isCrime && (
            <section className={styles.card} aria-labelledby="entry-taken-title">
              <h2 id="entry-taken-title" className={styles.cardTitle} tabIndex={-1}>
                What was taken
              </h2>
              {partProblem('property')}
              {(itemKinds.error ?? itemRoles.error) && (
                <ProblemMessage
                  error={itemKinds.error ?? itemRoles.error}
                  action="Could not load the lists for an item"
                />
              )}
              <TakenPart
                answers={crimeAnswers}
                onChange={setCrimeAnswers}
                descriptions={(itemKinds.data ?? []).filter((d) => d.isActive)}
                typing={typingItem}
                onTyping={(next) => {
                  setTypingItem(next);
                  if (!next) setItemHeld(false);
                }}
                typingHeld={itemHeld}
              />
            </section>
          )}

          {chargesOpen && (
            <section className={styles.card} aria-labelledby="entry-charges-title">
              <h2 id="entry-charges-title" className={styles.cardTitle} tabIndex={-1}>
                Charges
              </h2>
              {partProblem('charges')}
              {typeCharge && (
                <p className={own.typeCharge}>
                  <span>
                    <strong>{typeCharge.name}</strong>
                    {typeCharge.statute && <span className={own.quiet}> {typeCharge.statute}</span>}
                    <span className={own.quiet}> · put on by the type</span>
                  </span>
                  <Button variant="quiet" onPress={() => setKeepsTypeCharge(false)}>
                    Take off<span className="sr-only"> {typeCharge.name}</span>
                  </Button>
                </p>
              )}
              <OffensesSection
                linked={[]}
                staged={staged}
                onAdd={(c: Charge) => setStaged((s) => stageAdd(s, c, []))}
                onRemove={(id) => setStaged((s) => stageRemove(s, id))}
                onUndoRemove={() => undefined}
                isEditing
                canSearch={hasPermission(user, Permissions.chargeRead)}
                occurredOnDate={occurredOnDate(values.occurredOn)}
                pickerId={fieldId(formId, 'charge')}
              />
            </section>
          )}

          <section className={styles.card} aria-labelledby="entry-narrative-title">
            <h2 id="entry-narrative-title" className={styles.cardTitle}>
              Narrative
            </h2>
            {partProblem('narrative')}
            {/* No offense is on this page yet, so the templates offered are those for every report. */}
            <NarrativeTemplatePicker
              user={user}
              offenseCodes={crimeState ? crimeState.offenses.map((o) => o.offenseCode) : noOffenseCodes}
              contentRef={narrativeBox}
              content={narrative}
              onInsert={(content, caret, kind) => {
                setNarrative(content);
                if (kind) setTemplateKind(kind);
                requestAnimationFrame(() => {
                  narrativeBox.current?.focus();
                  narrativeBox.current?.setSelectionRange(caret, caret);
                });
              }}
            />
            {narrativeKind && narrative.trim() !== '' && (
              <p className={own.quiet}>
                Kind of narrative: <strong>{narrativeKind.label}</strong>, from the template.
              </p>
            )}
            <TextField
              id={narrativeId}
              inputRef={narrativeBox as TextFieldProps['inputRef']}
              label="What you saw and did"
              description={
                onlySentences
                  ? `Started from what you entered. Not saved until you add what you saw and did. ${pattern.narrativeHint}`
                  : pattern.narrativeHint
              }
              error={narrativeError}
              value={narrative}
              onChange={typeNarrative}
              multiline
              rows={narrative ? 8 : 2}
              maxLength={narrativeLimits.content}
            />
            {startedFrom !== undefined && !onlySentences && narrative.trim() !== '' && startedFrom !== sentences && (
              <p className={own.quiet}>
                What you entered changed after these sentences were written. Check that the narrative still says what
                happened.
              </p>
            )}
          </section>

          {numbersOpen && (
            <section className={styles.card} aria-labelledby="entry-numbers-title">
              <h2 id="entry-numbers-title" className={styles.cardTitle} tabIndex={-1}>
                Report numbers
              </h2>
              <div className={styles.grid3}>
                <FormTextField
                  formId={formId}
                  control={control}
                  name="incidentNum"
                  label={labels.incidentNum}
                  placeholder="Next number if blank"
                  mono
                  maxLength={incidentLimits.incidentNum}
                />
                <FormTextField
                  formId={formId}
                  control={control}
                  name="cfsNum"
                  label={labels.cfsNum}
                  mono
                  maxLength={incidentLimits.number}
                />
                <FormTextField
                  formId={formId}
                  control={control}
                  name="localNum"
                  label={labels.localNum}
                  mono
                  maxLength={incidentLimits.number}
                />
              </div>
            </section>
          )}

          {(!chargesOpen || !numbersOpen) && (
            <p className={own.notOn}>
              <span className={own.quiet}>Not on this report:</span>
              {!chargesOpen && (
                <Button
                  variant="quiet"
                  onPress={() => {
                    setChargesOpen(true);
                    focusWhenPresent(() => document.getElementById('entry-charges-title'));
                  }}
                >
                  Charges
                </Button>
              )}
              {!numbersOpen && (
                <Button
                  variant="quiet"
                  onPress={() => {
                    setNumbersOpen(true);
                    focusWhenPresent(() => document.getElementById('entry-numbers-title'));
                  }}
                >
                  Report numbers
                </Button>
              )}
              <span className={own.quiet}>
                {isCrime
                  ? 'The car it was taken from, a suspect’s vehicle, family violence, files and evidence are added after the first save.'
                  : 'Vehicles, property, files and evidence are added after the first save.'}
              </span>
            </p>
          )}

          {crimeState && (
            <section className={styles.card} aria-labelledby="entry-state-title">
              <h2 id="entry-state-title" className={styles.cardTitle} tabIndex={-1}>
                For the state report
              </h2>
              {partProblem('state')}
              {codeLists.error && (
                <ProblemMessage error={codeLists.error} action="Could not load the state report’s lists" />
              )}
              <StateBlock
                answers={crimeAnswers}
                onChange={setCrimeAnswers}
                state={crimeState}
                ctx={fillContext}
                lists={codeLists.data}
                victimLabels={new Map(people.map((p) => [p.ref, p.label]))}
                biasHeld={biasHeld}
                checkedBy={finishLabel}
              />
            </section>
          )}

          {questions && !done && (
            <Questions
              questions={questions}
              people={people}
              items={takenItems}
              isSending={busy !== undefined}
              zone={zone}
              clock={settings.timeDisplayFormat}
              onBack={() => {
                setQuestions(undefined);
                focusWhenPresent(() => document.getElementById('entry-who-title'));
              }}
              onAnswered={(answered, otherEvents, answeredItems) => {
                if (heldByTyping()) return;
                const notTheSame = [...new Set([...notTheSameReportAs, ...otherEvents])];
                setPeople(answered);
                setNotTheSameReportAs(notTheSame);
                // Only where the page has items to answer about: a page without the part sends none of its keys.
                const items = takenItems.length > 0 ? answeredItems : undefined;
                if (items) setCrimeAnswers((a) => ({ ...a, items }));
                void send('draft', page({ people: answered, notTheSame, ...(items && { items }) }));
              }}
            />
          )}

          {offerDraft && !done && !questions && (
            <StatusMessage kind="info" dismissible onDismiss={() => setOfferDraft(false)}>
              Nothing on this page is saved yet.{' '}
              <Button variant="quiet" isDisabled={busy !== undefined} onPress={() => void save('draft')}>
                Save as draft
              </Button>
            </StatusMessage>
          )}
          {!done && !questions && (
            <div className={`${styles.formActions} ${own.bar}`}>
              <Button variant="primary" isDisabled={busy !== undefined} onPress={() => void save('finish')}>
                {busy === 'finish' ? 'Saving…' : finishLabel}
              </Button>
              <Button type="submit" isDisabled={busy !== undefined}>
                {busy === 'draft' ? 'Saving…' : 'Save as draft'}
                {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
              </Button>
              <Link to="/incidents" search={{}} className={styles.secondaryLink}>
                Cancel
              </Link>
            </div>
          )}
        </Form>
      </div>

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving the report?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you entered here is not saved anywhere.
      </ConfirmDialog>
    </>
  );
}
