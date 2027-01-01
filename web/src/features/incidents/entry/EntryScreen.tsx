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
import { ExternalLink } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../../api/agency';
import { locationQuery, picklistQuery } from '../../../api/lookups';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ChoiceField } from '../../../components/ChoiceField';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { CheckboxField, SelectField, TextField, type TextFieldProps } from '../../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../../components/focusAfterDialog';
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
import { StickyActions } from '../../../components/StickyActions';
import { useUnsavedGuard } from '../../../components/useUnsavedGuard';
import { useMediaQuery } from '../../../layout/AppFrame';
import { showBinding, useShortcuts } from '../../../layout/shortcuts';
import { callGotReport, callQuery, type Call } from '../../calls/api';
import { CallBeside } from '../../calls/CallBeside';
import { incidentKeys, incidentQuery, runLifecycle, type Charge, type Incident } from '../api';
import { startingValues } from '../IncidentCreateScreen';
import {
  incidentFormSchema,
  incidentLimits,
  instantIso,
  occurredOnIso,
  type IncidentFormValues,
} from '../incidentForm';
import { whenCell } from '../incidentSummary';
import { LossTypes, PropertyPicklists } from '../../property/api';
import { todayIn } from '../../property/reportFacts';
import { VehiclePicklists } from '../../vehicles/api';
import { vehicleTypeLabel } from '../../vehicles/display';
import { vehicleServerFields } from '../../vehicles/vehicleForm';
import { candidateTitle } from '../../vehicles/VehicleMatches';
import { VehicleInvolvementRoles } from '../../vehicles/reportRules';
import { nibrsCodeListsQuery } from '../nibrs/api';
import { OffensesSection } from '../OffensesSection';
import {
  noStagedCharges,
  occurredOnDate,
  stageAdd,
  stageRemove,
  type StagedCharge,
  type StagedCharges,
} from '../offenses';
import { personRolePicklist } from '../people';
import { WhenFields, whenLabels, whenServerFields } from '../WhenFields';
import styles from '../incidents.module.css';
import { holdsAssault, joinedAssault } from './assault';
import { holdsBurglary } from './burglary';
import {
  foundRoleValues,
  foundTitleId,
  holdsFound,
  holdsTypedFound,
  isChargeOfNothingFound,
  missingFoundRole,
  type FoundRoleIds,
  type TypedFound,
} from './found';
import { FoundPart, foundHoldId } from './FoundPart';
import { asksIdentityLaw, fraudOf, lostFirst } from './fraud';
import {
  hasVehicle,
  holdsVehicle,
  isChargeOfAnother,
  isFound,
  missingVehicleRole,
  onFileOf,
  refusedVehicle,
  vehicleFieldId,
  vehicleParts,
  vehicleProblems,
  vehicleClass,
  vehicleSearchId,
  vehicleTheft,
  vehicleWords,
  type VehicleField,
  type VehicleProblems,
} from './stolenVehicle';
import { PermissionQuestion, VehiclePart, foundPlaceId, vehicleName } from './VehiclePart';
import { MissingPersonReminder } from './MissingPersonReminder';
import {
  checkedOnRole,
  foundFirst,
  foundItemRole,
  missingRoleValues,
  noCrimeRoles,
  type MissingPersonEntryLaw,
} from './noCrime';
import { DonePart, HowTheyKnow, asksWhatWasDone } from './AssaultParts';
import { EntryPart as BurglaryEntry, PremisesPart } from './BurglaryParts';
import { entryChoicesQuery, sendStartReport, submitForReview, type EntryChoice } from './api';
import { ChangeTypeOnPage } from './ChangeTypeDialog';
import {
  ForceQuestion,
  FraudKind,
  StateBlock,
  TakenPart,
  TheftPart,
  holdsTypedItem,
  itemLabels,
  itemHoldId,
  openQuestionId,
  whoLabels,
  type TypedItem,
} from './CrimeParts';
import {
  answersAfterChange,
  asksForce,
  asksPermission,
  asksPremises,
  asksTaken,
  chargeIsOutside,
  codes,
  crimeOffenses,
  crimeState,
  holdsCrime,
  holdsTheft,
  isStructure,
  itemGoesWith,
  itemOffenses,
  itemsHeld,
  isMotorVehicle,
  itemsSaved,
  listsItems,
  noCrimeAnswers,
  openQuestions,
  placesOffered,
  savesItems,
  takesPlace,
  whoDidItChoices,
  withItems,
  type CrimeAnswers,
  type FillContext,
  type ItemsOf,
  type KindOfPlace,
  type OpenQuestion,
  type StagedItem,
  type WhoDidIt,
} from './fills';
import { entryPattern, type EntryPattern } from './patterns';
import { crimeSentences, noCrimeSentences, sentencesText, writtenDate, writtenPlace, writtenTime } from './sentences';
import { Questions, type VehicleAnswer } from './Questions';
import {
  answerLost,
  answeredReports,
  changedSince,
  holdsTyped,
  joinedVictimTypes,
  personErrors,
  refusedPart,
  startCodes,
  startQuestions,
  toStartRequest,
  typeChargeOf,
  withoutPersonErrors,
  writtenName,
  type Change,
  type EntryPage,
  type EntryPart,
  type StagedPerson,
  type StartQuestions,
  type TypedPerson,
} from './startRequest';
import { ViolenceQuestion, ViolenceRest, asksMore, useViolenceSection, violenceTitleId } from './ViolencePart';
import {
  breathingBesideSimple,
  holdsSection,
  militaryToSay,
  namesSection,
  signsOfViolence,
  withoutSectionErrors,
} from './violence';
import { WhoPart, personEntryId, searchLabel, typingHoldId } from './WhoPart';
import { UnpickedTextDialog, useUnpickedText } from '../../../components/unpickedText';
import own from './entry.module.css';

const formId = 'entry';
const narrativeId = `${formId}-narrative`;
const searchId = `${formId}-person`;
const noOffenseCodes: readonly string[] = [];
const askedText = 'Answer this before the report is submitted.';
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

/** The fields as the page names them: a pattern has its own words for the two occurred times. */
const labelsOf = ({ whenLabels: names }: EntryPattern) =>
  names
    ? {
        ...labels,
        ...names,
        occurredOnChoice: `Which occurrence (${names.occurredOn.toLowerCase()})`,
        occurredToChoice: `Which occurrence (${names.occurredTo.toLowerCase()})`,
      }
    : labels;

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
  // The type as the page opened with it. The list is read again when the window takes the focus back: a read that fails
  // then, or that no longer has the type, never takes the page and what is typed on it away. The save says if it is off.
  const listed = choices.data?.types.find((t) => t.id === typeId);
  const [opened, setOpened] = useState<EntryChoice>();
  if (!opened && listed && entryPattern(listed.pattern)) setOpened(listed);
  const type = opened ?? listed;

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
  const loadError =
    (settings ? undefined : settingsError) ??
    (type ? undefined : choices.error) ??
    (callId && !call.data ? call.error : undefined);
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
  if (!settings || (!type && !choices.data) || (callId && !call.data)) return <p aria-busy="true">Loading…</p>;

  // A type switched off since the list was read, or an address typed by hand: back to the list, which is current.
  if (!type) return <Navigate to="/incidents/start" search={search} replace />;
  const pattern = entryPattern(type.pattern);
  // A pattern whose page is not built opens the blank report, as its link on the list does.
  if (!pattern) return <Navigate to="/incidents/new" search={search} replace />;
  return (
    <EntryForm
      type={type}
      pattern={pattern}
      identityTheftLaw={choices.data?.identityTheftReportLaw ?? undefined}
      missingPersonLaw={choices.data?.missingPersonEntryLaw ?? undefined}
      types={(choices.data?.types ?? []).filter((t) => entryPattern(t.pattern))}
      // The address keeps the type the page was opened with: another one there would open the page anew, with nothing on it.
      onChangeType={setOpened}
      settings={settings}
      call={callId ? call.data : undefined}
    />
  );
}

/** Somebody typed in who turned out to be on file: their record was used, and what it lacked waits on it. */
interface LinkedName {
  label: string;
  nameRecordNumber: number;
  detailsNotKept: string[];
}

/** What the arrest and the evidence are to a report of drugs or a weapon, and taking it in to one of found property: made from the saved report. */
type NextStep = 'arrest' | 'evidence' | 'found';

/** A save that has something to say before the officer goes on to the report. */
type Saved =
  | {
      kind: 'no-report';
      recordNumber: number;
      mayRead: boolean;
      linked: LinkedName[];
      /** "Save and submit" or "Save and open" was pressed, and only the save was done. */
      notSentOn: boolean;
    }
  | {
      kind: 'saved';
      incident: Incident;
      linked: LinkedName[];
      /** What became of "Save and submit" or "Save and open"; left out where a draft was asked for. */
      sentOn?: { done: boolean; error?: unknown } | undefined;
      /** What comes next for this kind of report, each only where this officer may do it. */
      next: NextStep[];
    }
  /** An earlier try whose answer was lost had saved the report, before what was changed on the page since. */
  | {
      kind: 'earlier';
      recordNumber: number;
      /** Left out where the report is not open to this officer. */
      incidentId?: string | undefined;
      mayRead: boolean;
      changes: Change[];
      notSentOn: boolean;
    };

/** Where the focus goes when a save ends in a message: they stand above fields that may be out of sight. */
const problemId = `${formId}-problem`;
const savedId = `${formId}-saved`;
/** The line that says that nobody on the page is missing yet, or that nothing is listed as found. */
const subjectHoldId = `${formId}-no-subject`;
/** The line that says why the items hold the save. */
const itemRoleHoldId = `${formId}-stolen-role`;
/** And why the vehicle does. */
const vehicleRoleHoldId = `${formId}-vehicle-role`;
/** Submit and open refuse a report that lacks what the agency requires; its draft lists that itself. */
const incompleteCode = 'incident.incomplete';
const typeOffCode = 'incident.entry-type.off';
/**
 * Puts the focus on something of the page once its fields are open again after a save, and the question about leaving is
 * closed: neither a closed field nor the page behind a dialog would take it.
 */
const focusOpened = (id: string) =>
  focusWhenPresent(() => {
    const element = document.getElementById(id);
    return element?.closest('[inert]') || document.querySelector('[role="alertdialog"]') ? null : element;
  });

/** What is given with a save that goes again. */
interface Answered {
  people?: StagedPerson[];
  notTheSame?: string[];
  /** The items under "What was taken", where the page has any. */
  items?: StagedItem[];
  /** The whole of the page's crime answers, with what was answered about the vehicle in them. */
  vehicle?: CrimeAnswers;
  withoutType?: boolean;
}

function EntryForm({
  type,
  pattern,
  types,
  identityTheftLaw,
  missingPersonLaw,
  onChangeType,
  settings,
  call,
}: {
  type: EntryChoice;
  pattern: EntryPattern;
  /** The types the page can be changed to: those of a pattern that has a page, this one among them. */
  types: readonly EntryChoice[];
  /** The article of the agency's state on what a report of identity theft says, where one is on file. */
  identityTheftLaw: string | undefined;
  /** And its articles on a missing person's name being entered in the state and national files. */
  missingPersonLaw: MissingPersonEntryLaw | undefined;
  onChangeType: (type: EntryChoice) => void;
  settings: AgencySettings;
  call: Call | undefined;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const zone = settings.timeZoneId;
  // The server asks it for each person and for the narrative, as their own screens do (E24).
  const writesParts = hasPermission(user, Permissions.recordsWrite);
  // And these for an item: the property index's own two beside it (StartReportHandler.Parts.cs, EnsureMayParts).
  const writesItems =
    writesParts && hasPermission(user, Permissions.propertyRead) && hasPermission(user, Permissions.propertyWrite);
  useEffect(() => {
    document.title = `${type.name} — New incident — Authority Records`;
  }, [type.name]);

  // Once, when the page opens: the key every try carries (E22), and Reported on, which a re-render must not move.
  const [startKey] = useState(() => crypto.randomUUID());
  const [initialValues] = useState(() => startingValues(zone, call));
  const form = useForm<IncidentFormValues>({
    resolver: zodResolver(incidentFormSchema(zone, settings, { mode: 'create', whenLabels: pattern.whenLabels })),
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
  // The charges a type put on that the officer took off: one stays off when the type is changed and changed back.
  const [takenOff, setTakenOff] = useState<readonly string[]>([]);
  const [narrative, setNarrative] = useState('');
  const narrativeBox = useRef<HTMLTextAreaElement>(null);
  // The kind a template that was inserted names (post-MVP item 12), kept by its value until the agency's list is here.
  const [templateKind, setTemplateKind] = useState<string>();
  const kinds = useNarrativeKinds(user);
  const narrativeKind = kinds?.find((k) => k.id === kindIdByValue(kinds, templateKind));
  const [notTheSameReportAs, setNotTheSameReportAs] = useState<string[]>([]);

  // A crime pattern's own entries (fills.ts): asked on this page, and sent with the one save.
  const { crime, noCrime } = pattern;
  const isCrime = crime !== undefined;
  const isMissing = noCrime === 'MissingPerson';
  const isProperty = noCrime === 'FoundProperty';
  /** Whose items the page lists, if it lists any: a crime's, or those of found property. */
  const itemsOf: ItemsOf | undefined = isProperty ? noCrime : crime;
  const hasRoles = isCrime || noCrime !== undefined;
  const [crimeAnswers, setCrimeAnswers] = useState<CrimeAnswers>(noCrimeAnswers);
  // One item half typed on each list: what somebody took is never what was damaged after a change of type.
  const [typingItems, setTypingItems] = useState<Partial<Record<'taken' | 'damaged' | 'found', TypedItem | undefined>>>(
    {},
  );
  const [itemHeld, setItemHeld] = useState(false);
  // One thing half typed under "What was found", on the page of drugs or a weapon.
  const [typingFound, setTypingFound] = useState<TypedFound>();
  // The items hold the save: the agency's list gives this page no role to put them on the report in.
  const [itemRoleHeld, setItemRoleHeld] = useState(false);
  const isAssault = crime === 'Assault';
  const isVandalism = crime === 'Vandalism';
  const isFoundPage = crime === 'DrugsOrWeapon';
  const itemList = isVandalism ? 'damaged' : isProperty ? 'found' : 'taken';
  const typingItem = typingItems[itemList];
  const [heldQuestions, setHeldQuestions] = useState<readonly OpenQuestion[]>([]);
  const [narrativeError, setNarrativeError] = useState<string>();
  const personRoles = useQuery({ ...picklistQuery(personRolePicklist), enabled: hasRoles });
  const itemKinds = useQuery({
    ...picklistQuery(PropertyPicklists.description),
    enabled: itemsOf !== undefined && writesItems,
  });
  const itemRoles = useQuery({
    ...picklistQuery(PropertyPicklists.role),
    enabled: itemsOf !== undefined && writesItems,
  });
  const drugTypes = useQuery({
    ...picklistQuery(PropertyPicklists.drugType),
    enabled: isFoundPage && writesItems,
  });
  const drugMeasures = useQuery({
    ...picklistQuery(PropertyPicklists.drugMeasurement),
    enabled: isFoundPage && writesItems,
  });
  const isVehicle = crime === 'StolenVehicle';
  const vehicleRoles = useQuery({
    ...picklistQuery(VehiclePicklists.involvementRole),
    enabled: isVehicle && writesItems,
  });
  const vehicleTypeNames = useQuery({ ...picklistQuery(VehiclePicklists.type), enabled: isVehicle });
  // Its own item and its place in the vehicle index: the one save checks both, for the vehicle as a whole.
  const putsVehicle =
    writesItems && hasPermission(user, Permissions.vehicleRead) && hasPermission(user, Permissions.picklistRead);
  // What is wrong with the vehicle is said once a save was pressed, and follows what is typed from then on; a refusal of the
  // server's stands until the vehicle is changed.
  const [vehicleChecked, setVehicleChecked] = useState(false);
  const [vehicleRefused, setVehicleRefused] = useState<VehicleProblems>({});
  const [vehicleRoleHeld, setVehicleRoleHeld] = useState(false);
  const codeLists = useQuery({ ...nibrsCodeListsQuery(), enabled: isCrime });
  const roleId = (value: string) => personRoles.data?.find((r) => r.isActive && r.value === value)?.id;
  const inRole = (value: string, of: readonly StagedPerson[]) => {
    const id = roleId(value);
    return id ? of.filter((p) => p.roleIds.includes(id)) : [];
  };
  const missingRoleIds = missingRoleValues.map(roleId).filter((id): id is string => id !== undefined);
  const missingPeople = people.filter((p) => p.roleIds.some((id) => missingRoleIds.includes(id)));
  // "Save and submit" was pressed with nobody on the page as missing, or with nothing listed as found.
  const [subjectHeld, setSubjectHeld] = useState(false);
  // The family violence section (E15): asked first on an assault, one press away on the other crimes' pages and on a welfare check.
  const mayAskViolence = isCrime || pattern.offersViolence === true;
  const violence = useViolenceSection({ isAsked: mayAskViolence, people, roles: personRoles.data ?? [], settings });
  const [violenceOpened, setViolenceOpened] = useState(false);
  const itemRoleId = (value: string) => itemRoles.data?.find((r) => r.isActive && r.value === value)?.id;
  const lossRoleId = itemRoleId(isProperty ? foundItemRole : isVandalism ? LossTypes.damaged : LossTypes.stolen);
  const recoveredRoleId = itemRoleId(LossTypes.recovered);
  const foundRoles: FoundRoleIds = {
    seized: itemRoleId(foundRoleValues.seized),
    evidence: itemRoleId(foundRoleValues.evidence),
  };
  const vehicleRoleIds = {
    stolen: itemRoleId(LossTypes.stolen),
    recovered: recoveredRoleId,
    victimVehicle: vehicleRoles.data?.find((r) => r.isActive && r.value === VehicleInvolvementRoles.victimVehicle)?.id,
  };
  // The type's own charge. One the officer added is theirs, also where the type would put it on: it is never listed as filled in.
  const putOn = typeChargeOf(type);
  // A stolen trailer is no motor vehicle, whose charge the type puts on, and a handgun is no drug.
  const isOfAnother = (a: CrimeAnswers) =>
    putOn !== undefined &&
    ((isVehicle && isChargeOfAnother(putOn, a)) || (isFoundPage && isChargeOfNothingFound(putOn, a)));
  const chargeOfAnother = isOfAnother(crimeAnswers);
  const keepsChargeWith = (a: CrimeAnswers) =>
    putOn === undefined ||
    (!isOfAnother(a) && !takenOff.includes(putOn.id) && !staged.add.some((c) => c.id === putOn.id));
  const keepsTypeCharge = keepsChargeWith(crimeAnswers);
  const typeCharge = keepsTypeCharge ? putOn : undefined;
  // Parts the type leaves closed, each one press away under "Not on this report" (E9).
  const [numbersOpen, setNumbersOpen] = useState(false);
  const [chargesOpen, setChargesOpen] = useState(type.charges.length > 0);

  // While a save runs the page's fields are closed (`inert`), so the report holds all that is on the page.
  const [busy, setBusy] = useState<'draft' | 'finish'>();
  const inFlight = useRef(false);
  // A place taken from the call beside the page empties the location box.
  const [placesFromCall, setPlacesFromCall] = useState(0);
  const unpicked = useUnpickedText<{ then: 'draft' | 'finish'; answered: Answered }>();
  const [problem, setProblem] = useState<{ error: unknown; part?: EntryPart | undefined }>();
  const [peopleErrors, setPeopleErrors] = useState<ReadonlyMap<string, string[]>>(new Map());
  // An entry that was changed or taken off is not the one that was refused.
  const setPeople = (next: StagedPerson[]) => {
    setPeopleErrors(
      (errors) => new Map([...errors].filter(([ref]) => next.some((p) => p.ref === ref && people.includes(p)))),
    );
    setPeopleList(next);
  };
  // Who can be changed while questions stand under it. One about an entry typed again or taken off asks of somebody the
  // page no longer holds, so the questions close, and the next save asks what is left to ask.
  const changePeople = (next: StagedPerson[]) => {
    const same = (ref: string) => {
      const [was, is] = [people, next].map((all) => all.find((p) => p.ref === ref));
      return was?.fresh === is?.fresh && was?.unidentified === is?.unidentified && Boolean(was) === Boolean(is);
    };
    if (questions?.people.some((q) => [q.ref, ...q.sameAs.map((s) => s.ref)].some((ref) => !same(ref))))
      setQuestions(undefined);
    setPeople(next);
  };
  // And so with a question about an item taken off, or of a page where nothing was taken after all.
  const changeCrime = (next: CrimeAnswers) => {
    const held = (ref: string) => itemsOf !== undefined && itemsSaved(itemsOf, next).some((i) => i.ref === ref);
    if (questions?.items.some((q) => [q.ref, ...q.sameAs.map((s) => s.ref)].some((ref) => !held(ref))))
      setQuestions(undefined);
    setCrimeAnswers(next);
  };
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSaves, setFailedSaves] = useState(0);
  // The questions of the last refused save, counted: each time they are asked nothing is answered yet.
  const [questions, setQuestions] = useState<StartQuestions>();
  const [timesAsked, setTimesAsked] = useState(0);
  // The type was switched off since the page opened, and the officer saves the report without one.
  const [withoutType, setWithoutType] = useState(false);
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
  // The charges on the page that are of another offense for the state report (E3). With no other charge, none is filled in. Of the
  // type's charge as it goes on: a vehicle answered at a save may be of another kind than the one typed, and take it or not.
  const outsideWith = (ofType: typeof putOn) =>
    !crime
      ? []
      : [
          ...(ofType?.outsidePattern ? [ofType.name] : []),
          ...staged.add.filter((c) => chargeIsOutside(c, crime)).map((c) => c.readableName ?? c.offenseName),
        ];
  const noOffenseWith = (ofType: typeof putOn) => {
    const outside = outsideWith(ofType).length;
    return outside > 0 && outside === staged.add.length + (ofType === undefined ? 0 : 1);
  };
  const outsideCharges = outsideWith(typeCharge);
  const noOffense = noOffenseWith(typeCharge);
  const contextOf = (
    all: readonly StagedPerson[],
    premiseType = location.value ? place.data?.premiseTypeCode : undefined,
    noneFilled = noOffense,
  ): FillContext => ({
    placePremiseType: premiseType || undefined,
    noOffense: noneFilled,
    reportsCargoTheft: settings.nibrsReportsCargoTheft === true,
    typeKind: type.kind,
    victimRefs: inRole(roleValues.victim, all).map((p) => p.ref),
    organizationRefs: inRole(roleValues.victim, all)
      .filter((p) => p.organization)
      .map((p) => p.ref),
    // An offender is a person (data elements 36 to 39): an organization is none, whatever role it was given.
    suspectRefs: inRole(roleValues.suspect, all)
      .filter((p) => !p.organization)
      .map((p) => p.ref),
  });
  const fillContext = contextOf(people);
  const state = crime ? crimeState(crime, crimeAnswers, fillContext) : undefined;
  const offenseCodes = crime ? crimeOffenses(crime, crimeAnswers, fillContext) : noOffenseCodes;
  const isOnline = crimeAnswers.kindOfPlace === 'online';
  /** Whether the state takes "Online" here: before the kind of fraud is said, as of any fraud. */
  const takesOnline = crime !== undefined && takesPlace(codes.cyberspace, itemOffenses(crime, offenseCodes));
  const named = (refs: readonly string[]) =>
    people.filter((p) => refs.includes(p.ref) && !p.organization).map((p) => ({ ref: p.ref, label: p.label }));
  const offenderRefs = crimeAnswers.whoDidIt === 'nobody' ? [] : fillContext.suspectRefs;
  // On an assault the question itself stands first, so the card is there for what follows from it. On another page it opens
  // when it is asked for, when a relationship on the page is a sign of it, and while it holds an answer, also where the type
  // was changed to one that asks nothing of the kind: what is answered is saved.
  const violenceShown = isAssault
    ? asksMore(violence)
    : violence.held.answer !== '' ||
      (mayAskViolence && violenceOpened) ||
      (isCrime && signsOfViolence(crimeAnswers, violence.asks, fillContext.victimRefs, offenderRefs));
  // An assault and a stolen vehicle ask nothing of what else was taken or damaged: what another type was told of it stays on the page, and is not saved.
  const listing = isProperty ? 'FoundProperty' : listsItems(crime) ? crime : undefined;
  const foundAt = useQuery({
    ...locationQuery(crimeAnswers.foundLocationId ?? ''),
    enabled: isVehicle && isFound(crimeAnswers) && Boolean(crimeAnswers.foundLocationId),
  });
  const vehicleKindLabel = crimeAnswers.vehicleKind
    ? vehicleTypeLabel(
        crimeAnswers.vehicleKind,
        vehicleTypeNames.data?.find((t) => t.value === crimeAnswers.vehicleKind)?.label,
      )
    : '';
  const savedItems = itemsOf ? itemsSaved(itemsOf, crimeAnswers) : [];
  /** Whether the agency's list gives no role to put one of them on the report in, as stolen or as recovered, or as found. */
  const lacksRole = (items: readonly StagedItem[]) =>
    isFoundPage
      ? missingFoundRole(items, foundRoles) !== undefined
      : (items.length > 0 && !lossRoleId) || (items.some((i) => i.recoveredOn) && !recoveredRoleId);

  // The sentences that start the narrative (E17): made again from the entries while the box holds only what was made, and
  // never after the officer's first keystroke (E18, rule 6).
  const sentences = useMemo(() => {
    // Somebody who may not write the narrative is not shown it, so nothing is made for them either.
    const sentencesOf = crime ? crimeSentences[crime] : noCrime && noCrimeSentences[noCrime];
    if (!sentencesOf || !type.sentencesStartNarrative || !writesParts) return '';
    const of = (value: string) => {
      const id = personRoles.data?.find((r) => r.isActive && r.value === value)?.id;
      return id ? people.filter((p) => p.roleIds.includes(id)) : [];
    };
    const named = (all: readonly StagedPerson[]) =>
      all.map((p) => ({ label: writtenName(p), unidentified: p.unidentified !== undefined }));
    return sentencesText(
      sentencesOf({
        missing: named(people.filter((p) => missingRoleValues.some((value) => of(value).includes(p)))),
        involved: named(of(checkedOnRole)),
        reportedBy: of(roleValues.reportedBy).map((p) => ({ label: writtenName(p) }))[0],
        victims: named(of(roleValues.victim)),
        suspects: named(of(roleValues.suspect)),
        place: location.value && place.data ? writtenPlace(place.data) : undefined,
        from: writtenTime(values.occurredOn, settings.timeDisplayFormat),
        to: writtenTime(values.occurredTo, settings.timeDisplayFormat),
        anythingTaken: crimeAnswers.anythingTaken,
        // Field by field: an item's serial number is on the page and never in a sentence (E18, rule 5).
        items: (itemsOf ? itemsHeld(itemsOf, crimeAnswers) : []).map((i) => ({
          kind: i.descriptionLabel,
          code: i.descriptionCode,
          make: i.make,
          model: i.model,
          color: i.color,
          value: i.value,
        })),
        whoDidIt: crimeAnswers.whoDidIt,
        gotIn: crimeAnswers.gotIn,
        found: crimeAnswers.found.map((i) =>
          i.drug
            ? {
                kind: 'drug',
                typeCode: i.drug.typeCode,
                measurementCode: i.drug.measurementCode,
                amount: i.drug.amount,
              }
            : i.weapon
              ? { kind: 'weapon', code: i.weapon, make: i.make, model: i.model }
              : { kind: 'equipment' },
        ),
        kindOfFraud: fraudOf(crimeAnswers, type.kind)?.id ?? '',
        vehicle: vehicleWords(crimeAnswers, vehicleKindLabel),
        tookVehicle: crimeAnswers.tookVehicle,
        foundOn: isFound(crimeAnswers) ? writtenDate(crimeAnswers.foundOn) : '',
        foundAt: crimeAnswers.foundLocationId && foundAt.data ? writtenPlace(foundAt.data) : undefined,
        methodOfEntry: crimeAnswers.methodOfEntry,
      }),
    );
  }, [
    crime,
    noCrime,
    itemsOf,
    type.kind,
    type.sentencesStartNarrative,
    writesParts,
    personRoles.data,
    people,
    location.value,
    place.data,
    values.occurredOn,
    values.occurredTo,
    settings.timeDisplayFormat,
    crimeAnswers,
    vehicleKindLabel,
    foundAt.data,
  ]);
  const lastMade = useRef('');
  // The sentences the box held at the officer's first keystroke. From then on it is theirs, also emptied: no later entry
  // changes it (E18, rule 6), and the page says when an entry those sentences used has changed since.
  const [startedFrom, setStartedFrom] = useState<string>();
  useEffect(() => {
    if (sentences === lastMade.current) return;
    lastMade.current = sentences;
    if (startedFrom === undefined) setNarrative(sentences);
  }, [sentences, startedFrom]);
  /** The officer's own words, typed or from a template: from here on the box follows nothing. */
  const typeNarrative = (text: string) => {
    if (startedFrom === undefined) setStartedFrom(lastMade.current);
    setNarrative(text);
    setNarrativeError(undefined);
  };
  // Those of now, or those the officer's own words were typed after and then taken out again: neither is a narrative.
  const madeInBox = [sentences, startedFrom ?? ''].find((made) => made !== '' && narrative.trim() === made.trim());
  const onlySentences = madeInBox !== undefined;

  const entered =
    formState.isDirty ||
    people.length > 0 ||
    holdsTyped(typing) ||
    holdsTypedItem(typingItems.taken) ||
    holdsTypedItem(typingItems.damaged) ||
    holdsTypedItem(typingItems.found) ||
    holdsTypedFound(typingFound) ||
    crimeAnswers !== noCrimeAnswers ||
    holdsSection(violence.held) ||
    staged.add.length > 0 ||
    (narrative !== '' && !onlySentences) ||
    takenOff.length > 0;
  const blocker = useUnsavedGuard(entered && !leaving);
  // Asked about leaving while a save ran, the officer stays to see how it ended: that takes the place of the question.
  const wasBusy = useRef(false);
  useEffect(() => {
    if (wasBusy.current && !busy && !destination && blocker.status === 'blocked') blocker.reset();
    wasBusy.current = busy !== undefined;
  }, [busy, destination, blocker]);
  const done = saved !== undefined || leaving;
  // Saved, with something to say first: nothing more is saved from here, so the fields go. An earlier save's stay to copy.
  const over = saved !== undefined && saved.kind !== 'earlier';
  useEffect(() => {
    if (saved) focusOpened(savedId);
  }, [saved]);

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

  const page = (with_: Answered, premiseType: string | undefined): EntryPage => {
    const answers = with_.vehicle ?? crimeAnswers;
    return {
      startKey,
      type,
      withoutType: with_.withoutType ?? withoutType,
      // The vehicle on file may be of another kind than the one that was typed.
      keepsTypeCharge: keepsChargeWith(answers),
      callId: call?.id,
      values: form.getValues(),
      reportedOnTouched:
        // The reminder counted from the time on the page, so the report says that one and not the later minute of the save.
        (isMissing && missingPersonLaw !== undefined && !call) ||
        form.getValues('reportedOn') !== initialValues.reportedOn ||
        form.getValues('reportedOnChoice') !== initialValues.reportedOnChoice,
      people: with_.people ?? people,
      charges: staged.add,
      narrative,
      narrativeKindId: narrativeKind?.id,
      notTheSameReportAs: with_.notTheSame ?? notTheSameReportAs,
      sentences: madeInBox ?? sentences,
      // Of the people and the items as a duplicate question's answers left them: one taken as a record already on the page
      // is gone, and the state report's answers follow those that remain.
      crime: crime
        ? {
            items: with_.items ?? savedItems,
            lossRoleId,
            recoveredRoleId,
            ...(isFoundPage && { foundRoles }),
            ...(isVehicle && putsVehicle && { vehicle: vehicleParts(answers, vehicleRoleIds) }),
            state: crimeState(
              crime,
              {
                ...withItems(
                  crime,
                  // It hands back all it is given: of the answers with the vehicle in them, and before the items are put in.
                  { ...answers, ...joinedAssault(answers, with_.people ?? people) },
                  with_.items ?? itemsHeld(crime, crimeAnswers),
                ),
                victimTypes: joinedVictimTypes(crimeAnswers.victimTypes, with_.people ?? people),
              },
              contextOf(
                with_.people ?? people,
                premiseType,
                noOffenseWith(keepsChargeWith(answers) ? putOn : undefined),
              ),
            ),
          }
        : undefined,
      foundProperty: isProperty ? { items: with_.items ?? savedItems, roleId: lossRoleId } : undefined,
      missingRoleIds,
      familyViolence: violence.partOf(with_.people ?? people),
    };
  };
  /** The tries that ended with no answer from the server: one of them may have saved the report (E22). */
  const lostTries = useRef<EntryPage[]>([]);
  const [mayBeSaved, setMayBeSaved] = useState(false);

  const showProblem = (shown: { error: unknown; part?: EntryPart | undefined }) => {
    setProblem(shown);
    focusOpened(problemId);
  };
  const showPeopleErrors = (wrong: ReadonlyMap<string, string[]>) => {
    setPeopleErrors(wrong);
    const [first] = wrong.keys();
    if (first !== undefined) focusOpened(personEntryId(first));
  };

  /** The first field of the vehicle that something is wrong with, in the page's order. */
  const focusVehicle = (wrong: VehicleProblems) => {
    const fields = Object.keys(wrong) as VehicleField[];
    const [first] = fields;
    if (first)
      focusOpened(fields.map(vehicleFieldId).find((id) => document.getElementById(id)) ?? vehicleFieldId(first));
  };

  const fail = (error: unknown, sent: EntryPage) => {
    const asked = startQuestions(error);
    if (asked) {
      setQuestions(asked);
      setTimesAsked((n) => n + 1);
      return;
    }
    setQuestions(undefined);
    // A lost answer: the same press again is answered with the report if it was saved (E22).
    if (!(error instanceof ApiProblem) || error.status >= 500) {
      lostTries.current.push(sent);
      setMayBeSaved(true);
      showProblem({ error });
      return;
    }
    const wrongVehicle = refusedVehicle(error.problem.errors, vehicleServerFields);
    if (Object.keys(wrongVehicle).length > 0) {
      setVehicleRefused(wrongVehicle);
      focusVehicle(wrongVehicle);
      return;
    }
    const wrongPeople = personErrors(error.problem, sent.people);
    if (wrongPeople.size > 0) showPeopleErrors(wrongPeople);
    let rest = withoutPersonErrors(error);
    if (sent.familyViolence && namesSection(rest)) {
      const id = violence.refuse(rest, sent.familyViolence);
      if (wrongPeople.size === 0) focusOpened(id);
      rest = withoutSectionErrors(rest);
      if (Object.keys(rest.problem.errors ?? {}).length === 0) return;
    }
    // Nothing but people was refused: the page has no summary to add to what their entries say.
    if (wrongPeople.size > 0 && Object.keys(rest.problem.errors ?? {}).length === 0) return;
    const { handled, unplaced: other } = applyServerErrors(rest, form, (name) => serverFields[serverFieldKey(name)]);
    if (handled) {
      setUnplaced(other);
      setFailedSaves((n) => n + 1);
      return;
    }
    const refused = refusedPart(error.problem);
    // One person of the list: said on their entry.
    const who = refused?.part === 'people' && refused.index !== undefined ? sent.people[refused.index]?.ref : undefined;
    if (who !== undefined) {
      showPeopleErrors(new Map([[who, [error.problem.detail ?? error.problem.title ?? 'This person was refused.']]]));
      return;
    }
    showProblem({ error, part: refused?.part });
  };

  /** A report this key saved on an earlier try, which the page has since moved on from (E22): never dropped in silence. */
  const savedEarlier = async (error: ApiProblem, sent: EntryPage, notSentOn: boolean) => {
    const body = error.problem as Record<string, unknown>;
    let id = typeof body.incidentId === 'string' ? body.incidentId : undefined;
    // Read before it is linked to: it may have been deleted, restricted or sealed since. Any other failure says neither.
    if (id)
      await queryClient.fetchQuery({ ...incidentQuery(id), staleTime: 0 }).catch((e: unknown) => {
        if (e instanceof ApiProblem && (e.status === 403 || e.status === 404)) id = undefined;
      });
    // What was changed is not saved, so leaving still asks: the page stays to copy from.
    setSaved({
      kind: 'earlier',
      recordNumber: typeof body.recordNumber === 'number' ? body.recordNumber : 0,
      incidentId: id,
      mayRead: hasPermission(user, Permissions.incidentRead),
      changes: changedSince(lostTries.current, sent),
      notSentOn,
    });
  };

  /**
   * The chosen place's own kind, waited for where it is still being read: it is one of the answers filled in, so a save
   * that went without it would differ from the next one with nothing on the page touched (E22).
   */
  const premiseTypeOfPlace = async () => {
    if (!isCrime || !location.value) return undefined;
    const read = place.data ?? (await queryClient.fetchQuery(locationQuery(location.value)).catch(() => undefined));
    return read?.premiseTypeCode ?? undefined;
  };

  /**
   * "Add the arrest" where somebody is known to have had it, and "Take the evidence in" where the save put something on the report.
   * `inReview`: a report waiting for review takes no arrest until it is decided (LinkedRecordsSections.tsx, `linkRefusal`).
   */
  const nextSteps = (sent: EntryPage, inReview: boolean): NextStep[] => {
    const takesIn = hasPermission(user, Permissions.evidenceIntake) && hasPermission(user, Permissions.picklistRead);
    if (isProperty) return takesIn && (sent.foundProperty?.items.length ?? 0) > 0 ? ['found'] : [];
    if (!isFoundPage) return [];
    const arrest = !inReview && crimeAnswers.whoDidIt === 'known' && hasPermission(user, Permissions.arrestWrite);
    const evidence = takesIn && (sent.crime?.items.length ?? 0) > 0;
    return [...(arrest ? (['arrest'] as const) : []), ...(evidence ? (['evidence'] as const) : [])];
  };

  const send = async (then: 'draft' | 'finish', answered: Answered) => {
    if (inFlight.current || done) return;
    inFlight.current = true;
    setBusy(then);
    setProblem(undefined);
    setUnplaced([]);
    setPeopleErrors(new Map());
    let left = false;
    const sent = page(answered, await premiseTypeOfPlace());
    try {
      const answer = await sendStartReport(toStartRequest(sent, zone, settings));
      left = true;
      if (call) void callGotReport(queryClient);
      else void queryClient.invalidateQueries({ queryKey: incidentKeys.all });
      setQuestions(undefined);
      const incident = answer.incident;
      const linked = answer.linked.map((l) => ({
        label: sent.people.find((p) => p.ref === l.ref)?.label ?? 'A person',
        nameRecordNumber: l.nameRecordNumber,
        detailsNotKept: l.detailsNotKept,
      }));
      if (!incident) {
        // Saved, and not this user's to open: say so, with its number, and stop.
        const mayRead = hasPermission(user, Permissions.incidentRead);
        const notSentOn = then === 'finish';
        setSaved({ kind: 'no-report', recordNumber: answer.recordNumber, mayRead, linked, notSentOn });
        setLeaving(true);
        return;
      }
      let sentOn: { done: boolean; error?: unknown } | undefined;
      if (then === 'finish') {
        // The second request (E23). Refused, the report is still saved, as a draft.
        try {
          if (settings.incidentReviewOn === false) await runLifecycle(incident.id, 'open');
          else await submitForReview(incident.id);
          sentOn = { done: true };
        } catch (error) {
          sentOn = { done: false, error };
        }
      }
      // What the report lacks is listed on the draft itself; any other reason is said here, before the officer goes on.
      const { done: wasSent, error: refusal } = sentOn ?? {};
      const saysWhy = wasSent === false && !(refusal instanceof ApiProblem && refusal.code === incompleteCode);
      // Submitted, or it may have been: the answer to that step was lost.
      const inReview =
        settings.incidentReviewOn !== false && (wasSent === true || (wasSent === false && answerLost(refusal)));
      const next = nextSteps(sent, inReview);
      if (linked.length > 0 || saysWhy || next.length > 0) setSaved({ kind: 'saved', incident, linked, sentOn, next });
      else setDestination({ id: incident.id, edit: wasSent !== true });
      setLeaving(true);
    } catch (e) {
      if (e instanceof ApiProblem && e.status === 409 && e.code === startCodes.alreadyStarted) {
        left = true;
        await savedEarlier(e, sent, then === 'finish');
      } else {
        // An answer that could not be read is a lost one: the same press again finds the report.
        left = false;
        fail(e, sent);
      }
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

  /** What was answered of the family violence section and still lacks something holds any save, as it does on a report. */
  const heldByViolence = () => {
    const id = violence.check();
    if (id !== undefined) focusWhenPresent(() => document.getElementById(id));
    return id !== undefined;
  };

  const vehicleDates = { today: todayIn(zone), occurredOn: occurredOnDate(values.occurredOn) };
  const wrongOf = (a: CrimeAnswers) => (isVehicle && putsVehicle ? vehicleProblems(a, vehicleDates) : {});
  const lacksRoleFor = (a: CrimeAnswers) =>
    isVehicle && putsVehicle ? missingVehicleRole(a, vehicleRoleIds) : undefined;
  const vehicleWrong = wrongOf(crimeAnswers);
  const vehicleRole = lacksRoleFor(crimeAnswers);
  /**
   * The vehicle holds any save while something of it is wrong, as an item does, and while the agency has no role for it: the one on
   * file that a question was answered with, too, which may be of another kind than the one typed.
   */
  const heldByVehicle = (a: CrimeAnswers) => {
    const wrong = wrongOf(a);
    const role = lacksRoleFor(a);
    setVehicleChecked(isVehicle);
    setVehicleRefused({});
    if (Object.keys(wrong).length > 0) {
      focusVehicle(wrong);
      return true;
    }
    setVehicleRoleHeld(role !== undefined);
    if (role) focusWhenPresent(() => document.getElementById(vehicleRoleHoldId));
    return role !== undefined;
  };

  /** What a page of no crime is about has to be on it before it is submitted: who is missing, or what was found. A draft waits for neither. */
  const heldByNoCrime = () => {
    // Somebody whose roles put no people, or no property, on a report cannot say it here: their report is not held for it. Both the
    // search of the names on file and the fields of a new person need the names to be readable.
    const lacks =
      (isMissing && writesParts && hasPermission(user, Permissions.nameRead) && missingPeople.length === 0) ||
      (isProperty && writesItems && savedItems.length === 0);
    setSubjectHeld(lacks);
    if (lacks) focusWhenPresent(() => document.getElementById(subjectHoldId));
    return lacks;
  };

  /** What the page of a crime, or of one of the patterns of no crime, holds the save for: an item typed in and not added, and items with no role to take. */
  const heldByPattern = (then: 'draft' | 'finish', items: readonly StagedItem[], context: FillContext) => {
    if (!crime && !noCrime) return false;
    // Not one left from before "nothing was taken": the page says that it is not saved.
    const held = isFoundPage
      ? holdsTypedFound(typingFound)
      : itemsOf !== undefined && savesItems(itemsOf, crimeAnswers) && holdsTypedItem(typingItem);
    setItemHeld(held);
    if (held) {
      focusWhenPresent(() => document.getElementById(isFoundPage ? foundHoldId : itemHoldId));
      return true;
    }
    // Not a refusal of the server: nothing was sent, so it is said where the items are, beside what to do.
    const noRole = lacksRole(items);
    setItemRoleHeld(noRole);
    if (noRole) {
      focusWhenPresent(() => document.getElementById(itemRoleHoldId));
      return true;
    }
    if (then === 'draft') return false;
    if (heldByNoCrime()) return true;
    // Asked and never filled in (E15): the submit waits for the answer, a draft does not.
    const unanswered: OpenQuestion[] = [
      // Not where the question could not be read: the report asks it once it is saved.
      ...(isAssault && violence.held.answer === '' && !violence.loadError ? [{ ask: 'familyViolence' } as const] : []),
      // Somebody whose roles put no property on a report cannot say what was found here: their report is not held for it.
      ...(crime ? openQuestions(crime, crimeAnswers, context) : []).filter(
        (q) => !(isFoundPage && !writesItems && q.ask === 'kind'),
      ),
    ];
    setHeldQuestions(unanswered);
    const [first] = unanswered;
    if (first && crime) {
      focusWhenPresent(() => document.getElementById(openQuestionId(first, crime, crimeAnswers)));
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

  /** What the questions were answered with goes on the page. */
  const take = (answered: Answered) => {
    const { people: joined, items, vehicle } = answered;
    if (joined) {
      setPeople(joined);
      setCrimeAnswers((a) => ({
        ...a,
        ...joinedAssault(a, joined),
        victimTypes: joinedVictimTypes(a.victimTypes, joined),
      }));
      violence.join(joined);
    }
    if (answered.notTheSame) setNotTheSameReportAs(answered.notTheSame);
    if (items && itemsOf) setCrimeAnswers((a) => withItems(itemsOf, a, items));
    if (vehicle)
      setCrimeAnswers((a) => ({
        ...a,
        vehicleOnFile: vehicle.vehicleOnFile,
        newVehicle: vehicle.newVehicle,
        vehicleKind: vehicle.vehicleKind,
      }));
    if (answered.withoutType) setWithoutType(true);
  };

  /** `answered`: what the questions of a refused save, or its refusal, were answered with, not on the page before this. */
  const save = (then: 'draft' | 'finish', answered: Answered = {}) =>
    handleSubmit(
      async () => {
        if (heldByTyping()) return;
        if (heldByViolence()) return;
        // A place still being read may be a hotel, whose rooms are asked before the submit; a draft waits for no question.
        let context = fillContext;
        if (then === 'finish' && crime === 'Burglary' && location.value && !place.data) {
          // As while it is being sent: what is typed meanwhile would not be in this save.
          if (inFlight.current) return;
          inFlight.current = true;
          setBusy(then);
          context = contextOf(people, await premiseTypeOfPlace());
          inFlight.current = false;
          setBusy(undefined);
        }
        if (heldByVehicle(answered.vehicle ?? crimeAnswers)) {
          // What holds it is said of the vehicle on the page, so the one answered is there first, and nothing is asked again.
          if (answered.vehicle) {
            take(answered);
            setQuestions(undefined);
          }
          return;
        }
        if (heldByPattern(then, answered.items ?? savedItems, context)) return;
        const noRole = (answered.people ?? people).filter((p) => p.roleIds.length === 0);
        if (noRole.length > 0) {
          const what = (p: StagedPerson) => (p.organization ? 'business' : 'person');
          setPeopleErrors(new Map(noRole.map((p) => [p.ref, [`Choose a role, or take this ${what(p)} off.`]])));
          setFailedSaves((n) => n + 1);
          focusWhenPresent(() => document.getElementById(`${searchId}-role-${noRole[0]?.ref}`));
          return;
        }
        // Last: nothing else is left to hold the save, and the report would go without what is typed in these.
        const boxes = [
          { id: fieldId(formId, 'locationId'), label: location.value ? 'Change the location' : 'Location' },
          { id: searchId, label: searchLabel(people.length, takesBusinesses) },
          { id: fieldId(formId, 'charge'), label: 'Add an offense' },
          ...(isVehicle
            ? [
                { id: vehicleSearchId, label: 'The vehicle' },
                { id: foundPlaceId, label: 'Where it was found' },
              ]
            : []),
        ];
        if (unpicked.hold(boxes, { then, answered })) return;
        take(answered);
        await send(then, answered);
      },
      () => setFailedSaves((n) => n + 1),
    )();

  /**
   * Nothing is saved yet, so only the type changes (E10): what the page filled in is worked out from the new one, and
   * everything the officer entered or answered stays, also what the new type does not ask.
   */
  const changeType = (next: EntryChoice) => {
    setCrimeAnswers((a) => answersAfterChange(a, entryPattern(next.pattern)?.crime));
    if (next.charges.length > 0) setChargesOpen(true);
    setQuestions(undefined);
    setProblem(undefined);
    setWithoutType(false);
    setHeldQuestions([]);
    // They speak of the item typed on the list of the type before, and of nobody being missing.
    setItemHeld(false);
    setSubjectHeld(false);
    setVehicleChecked(false);
    setVehicleRefused({});
    // It speaks of the sentences of the type before.
    setNarrativeError(undefined);
    setTypeSaid(`This report is now: ${next.name}. What you entered is kept.`);
    onChangeType(next);
  };
  const [changingType, setChangingType] = useState(false);
  // Read out: nothing else on the page says it in words, and the headline that does is not where the focus is.
  const [typeSaid, setTypeSaid] = useState('');
  const vehicleBurglary = types.find((t) => t.pattern === 'VehicleBurglary');
  const toVehicleBurglary = vehicleBurglary && {
    name: vehicleBurglary.name,
    onChoose: () => {
      changeType(vehicleBurglary);
      // The question the button stood under is not asked on that page: the part it was in takes the focus.
      focusWhenPresent(() => document.getElementById('entry-what-title'));
    },
  };

  const bindings = useShortcuts({ save: !busy && !done && !questions ? () => void save('draft') : undefined });
  const phone = useMediaQuery('(max-width: 40rem)');
  const finishLabel = settings.incidentReviewOn === false ? 'Save and open' : 'Save and submit';
  // Only a person is the victim of an assault, and nobody is the victim of drugs or a weapon: society is.
  const takesBusinesses = isCrime && !isAssault && !isFoundPage;
  const quickRoles = noCrime
    ? // Every role of one, or none of it: a list without one of them does not offer it.
      noCrimeRoles[noCrime]
        .map((q) => ({ ...q, personOnly: true, roleIds: q.values.map(roleId).filter((id) => id !== undefined) }))
        .filter((q) => q.roleIds.length === q.values.length)
    : [
        { label: 'Victim, and reported it', values: [roleValues.victim, roleValues.reportedBy], personOnly: true },
        { label: 'Victim', values: [roleValues.victim], personOnly: false },
        { label: 'Reported it', values: [roleValues.reportedBy], personOnly: true },
        { label: 'Suspect', values: [roleValues.suspect], personOnly: true },
      ]
        .map((q) => ({ ...q, roleIds: q.values.map(roleId).filter((id): id is string => id !== undefined) }))
        .filter((q, at) => q.roleIds.length === [2, 1, 1, 1][at])
        .filter((q) => !isFoundPage || !q.values.some((v) => v === roleValues.victim))
        // Who had it comes first there.
        .sort((a, b) => (isFoundPage ? Number(b.label === 'Suspect') - Number(a.label === 'Suspect') : 0));
  const cells: SummaryCell[] = [
    values.description.trim()
      ? { label: 'What', lines: [values.description.trim()] }
      : { label: 'What', lines: ['Not described yet'], muted: true },
    whenCell(
      {
        occurredOn: occurredOnIso(values, zone, settings),
        occurredTo: instantIso(values.occurredTo, values.occurredToChoice, zone, settings),
        reportedOn: null,
      },
      zone,
      settings.timeDisplayFormat,
    ),
    location.value && place.data
      ? { label: 'Where', lines: [locationLine(place.data)] }
      : { label: 'Where', lines: [location.value ? 'Chosen' : 'No location yet'], muted: true },
    people.length > 0
      ? { label: 'Who', lines: people.map((p) => p.label) }
      : { label: 'Who', lines: ['Nobody yet'], muted: true },
  ];
  const problemMessage = problem && (
    <div id={problemId} tabIndex={-1}>
      {answerLost(problem.error) ? (
        <LostAnswer error={problem.error} onDismiss={() => setProblem(undefined)} />
      ) : (
        <ProblemMessage
          error={untitled(problem.error)}
          action="Not saved"
          actions={
            problem.error instanceof ApiProblem &&
            problem.error.code === typeOffCode && (
              <Button isDisabled={busy !== undefined} onPress={() => void save('draft', { withoutType: true })}>
                Save as a draft without the type
              </Button>
            )
          }
          onDismiss={() => setProblem(undefined)}
        />
      )}
    </div>
  );
  // A refusal of a part this page does not show is the page's own message, at the top.
  const shown = (part: EntryPart | undefined) =>
    part !== undefined &&
    (isCrime || part !== 'state') &&
    // A stolen vehicle's item is the vehicle's: a refusal of it is said there.
    (part !== 'property' || listing !== undefined || isVehicle || isFoundPage) &&
    (part !== 'vehicles' || isVehicle) &&
    (part !== 'familyViolence' || violenceShown);
  // The section has the only field for it, and a "no" does not ask it: the article then has it in the narrative (E8).
  const militaryLaw = isAssault ? militaryToSay(violence.asks, violence.held.answer) : undefined;
  // And no field holds what a state asks of a report of identity theft: the type of information, never the number itself.
  const identityLaw = crime === 'Fraud' && asksIdentityLaw(offenseCodes) ? identityTheftLaw : undefined;
  const narrativeHint = militaryLaw
    ? `${pattern.narrativeHint} Say also whether the suspect is in the military (${militaryLaw}).`
    : identityLaw
      ? `${pattern.narrativeHint} Say also what type of identifying or card information was used, and what the investigation found (${identityLaw}).`
      : pattern.narrativeHint;
  const partProblem = (part: EntryPart) => problem?.part === part && problemMessage;
  const listSearch = call ? { call: call.id } : {};

  // At the bottom of the window with the frame's other bars, which keep a field that takes the focus clear of them; on a
  // phone it wraps to two rows, so there it ends the page and takes no room from the fields.
  const bar = !done && !questions && (
    <div className={styles.formActions}>
      <Button variant="primary" isDisabled={busy !== undefined} onPress={() => void save('finish')}>
        {busy === 'finish' ? 'Saving…' : finishLabel}
      </Button>
      <Button type="submit" form={formId} isDisabled={busy !== undefined}>
        {busy === 'draft' ? 'Saving…' : 'Save as draft'}
        {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
      </Button>
      <Link to="/incidents" search={{}} className={styles.secondaryLink}>
        Cancel
      </Link>
    </div>
  );

  const offersViolence = mayAskViolence && !isAssault && !violenceShown;
  // The parts in the order each page asks them. Keyed in one list, so that a change of type moves them and what is typed in
  // one stays, a person half typed in under Who among it.
  const whatPart = (
    <section key="what" className={styles.card} aria-labelledby="entry-what-title">
      <h2 id="entry-what-title" className={styles.cardTitle} tabIndex={-1}>
        What happened
      </h2>
      {partProblem('report')}
      {isAssault && (
        <div className={own.first}>
          <ViolenceQuestion
            violence={violence}
            error={heldQuestions.some((q) => q.ask === 'familyViolence') ? askedText : undefined}
          />
        </div>
      )}
      <FormTextField
        formId={formId}
        control={control}
        name="description"
        label={labels.description}
        multiline
        rows={2}
        maxLength={incidentLimits.createDescription}
      />
      {crime === 'Theft' && (
        <div className={own.whatAsks}>
          <TheftPart
            answers={crimeAnswers}
            onChange={changeCrime}
            ctx={fillContext}
            held={heldQuestions}
            vehicleBurglary={toVehicleBurglary}
          />
        </div>
      )}
      {crime === 'Burglary' && (
        <div className={own.whatAsks}>
          <BurglaryEntry answers={crimeAnswers} onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })} />
        </div>
      )}
      {crime === 'Fraud' && !type.kind && (
        <div className={own.whatAsks}>
          <FraudKind
            value={crimeAnswers.kindOfFraud}
            onChange={(kindOfFraud) => changeCrime({ ...crimeAnswers, kindOfFraud })}
            error={heldQuestions.some((q) => q.ask === 'kind') ? askedText : undefined}
          />
        </div>
      )}
      {crime !== 'Theft' && asksTaken(crime) && asksForce(crime, offenseCodes, crimeAnswers.force) && (
        <div className={own.whatAsks}>
          <ForceQuestion crime={crime} answers={crimeAnswers} onChange={changeCrime} />
        </div>
      )}
      {crime && !asksTaken(crime) && (holdsTheft(crimeAnswers, crime) || holdsTypedItem(typingItems.taken)) && (
        <p className={own.quiet}>
          What you answered about a theft, and what was taken, is kept on this page, and is not saved with this type of
          report.
        </p>
      )}
      {crime && !isVandalism && (crimeAnswers.damaged.length > 0 || holdsTypedItem(typingItems.damaged)) && (
        <p className={own.quiet}>What was damaged is kept on this page, and is not saved with this type of report.</p>
      )}
      {crime && crime !== 'Burglary' && holdsBurglary(crimeAnswers) && (
        <p className={own.quiet}>
          What you answered about how they got in is kept on this page, and is not saved with this type of report.
        </p>
      )}
      {crime === 'Fraud' && crimeAnswers.kindOfTheft !== '' && (
        <p className={own.quiet}>
          What kind of theft it was is kept on this page, and is not saved with this type of report.
        </p>
      )}
      {crime && crime !== 'Fraud' && crimeAnswers.kindOfFraud !== '' && (
        <p className={own.quiet}>
          What kind of fraud it was is kept on this page, and is not saved with this type of report.
        </p>
      )}
      {crime && !isVehicle && holdsVehicle(crimeAnswers) && (
        <p className={own.quiet}>
          The stolen vehicle, and what you answered about it, is kept on this page, and is not saved with this type of
          report.{asksTaken(crime) && crime !== 'Theft' && ' List it under what was taken if it belongs there.'}
        </p>
      )}
      {!isFoundPage && (holdsFound(crimeAnswers) || holdsTypedFound(typingFound)) && (
        <p className={own.quiet}>
          The drugs or weapon found, and what they were doing with it, are kept on this page, and are not saved with
          this type of report.
        </p>
      )}
      {crime && !isAssault && holdsAssault(crimeAnswers) && (
        <p className={own.quiet}>
          What you answered about an assault is kept on this page, and is not saved with this type of report.
        </p>
      )}
      {!isProperty && (crimeAnswers.foundProperty.length > 0 || holdsTypedItem(typingItems.found)) && (
        <p className={own.quiet}>The found property is kept on this page, and is not saved with this type of report.</p>
      )}
      {!crime &&
        (holdsCrime(crimeAnswers) ||
          holdsTypedItem(typingItems.taken) ||
          holdsTypedItem(typingItems.damaged) ||
          holdsTypedFound(typingFound)) && (
          <p className={own.quiet}>
            What was taken or damaged and your answers for the state report are kept on this page, and are not saved
            with this type of report.{holdsVehicle(crimeAnswers) && ' Neither is the stolen vehicle.'}
          </p>
        )}
    </section>
  );
  const whenPart = (
    <section key="when" className={styles.card} aria-labelledby="entry-when-title">
      <h2 id="entry-when-title" className={styles.cardTitle} tabIndex={-1}>
        {pattern.whenTitle ?? 'When and where'}
      </h2>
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
            helps={pattern.whenHelps}
          />
        </div>
        <LocationPicker
          id={fieldId(formId, 'locationId')}
          given={placesFromCall}
          value={location.value}
          onChange={location.onChange}
          canRead={hasPermission(user, Permissions.locationRead)}
          canCreate={hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead)}
          canReadPicklists={hasPermission(user, Permissions.picklistRead)}
          agencyState={settings.state}
          error={formState.errors.locationId?.message}
          // The Recent panel stands beside the page, not in it: closed fields take nothing from it either.
          takesRecent={!busy && !done}
        />
      </div>
      {isOnline && !takesOnline && (
        <p className={own.quiet}>
          “Online” is kept on this page, and is not saved with this type of report: the state report takes it for a
          fraud or a drug offense.
        </p>
      )}
      {crime && fillContext.placePremiseType && takesOnline && (crime === 'Fraud' || isOnline) && (
        <CheckboxField
          label="It happened online"
          isSelected={isOnline}
          onChange={(on) => setCrimeAnswers((a) => ({ ...a, kindOfPlace: on ? 'online' : '' }))}
        />
      )}
      {crime &&
        !(fillContext.placePremiseType && isOnline && takesOnline) &&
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
          <div className={own.asked}>
            <ChoiceField
              id="entry-kind-of-place"
              label="Kind of place"
              description={
                crime === 'Fraud'
                  ? '“Online” where it could not have been done without the internet. Otherwise, where the victim was.'
                  : undefined
              }
              options={placesOffered(crime, offenseCodes, crimeAnswers.kindOfPlace)}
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
          </div>
        ))}
      {asksPremises(crime, crimeAnswers, fillContext) && (
        <div className={own.asked}>
          <PremisesPart
            answers={crimeAnswers}
            onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })}
            error={
              heldQuestions.some((q) => q.ask === 'premises') && crimeAnswers.premisesEntered === ''
                ? askedText
                : undefined
            }
          />
        </div>
      )}
    </section>
  );
  const whoPart = [
    !writesParts && (
      <StatusMessage key="cannot" kind="info">
        Your roles don’t let you put people or a narrative on a report. Somebody who may can add them once it is saved.
      </StatusMessage>
    ),
    <section key="who" className={styles.card} aria-labelledby="entry-who-title" hidden={!writesParts && !isCrime}>
      <h2 id="entry-who-title" className={styles.cardTitle} tabIndex={-1}>
        {pattern.whoTitle ?? 'Who'}
      </h2>
      {partProblem('people')}
      {isMissing && subjectHeld && missingPeople.length === 0 && (
        <p id={subjectHoldId} tabIndex={-1} className={own.entryError}>
          {missingRoleIds.length > 0
            ? 'Not submitted yet: say who is missing. Add them here and press “Missing” or “Runaway”.'
            : 'Not submitted yet: the agency’s list of roles has none for a missing person, or it could not be read. Save as draft, and say who is missing on the report.'}
        </p>
      )}
      {writesParts && (
        <WhoPart
          people={people}
          onChange={changePeople}
          canSearch={hasPermission(user, Permissions.nameRead)}
          canAdd={hasPermission(user, Permissions.nameWrite) && hasPermission(user, Permissions.nameRead)}
          errors={peopleErrors}
          searchId={searchId}
          typing={typing}
          onTyping={(next) => {
            setTyping(next);
            if (!next) setTypingHeld(false);
          }}
          typingHeld={typingHeld}
          quickRoles={hasRoles ? quickRoles : undefined}
          describedRoleIds={isMissing ? missingRoleIds : undefined}
          takesBusinesses={takesBusinesses}
        />
      )}
      {crime && (
        <div className={own.asked}>
          <ChoiceField
            id="entry-who-did-it"
            label={whoLabels(crime).asks}
            description={
              !writesParts
                ? undefined
                : crimeAnswers.whoDidIt === 'known'
                  ? 'Add them above, with the role Suspect.'
                  : crimeAnswers.whoDidIt === 'seen'
                    ? 'Describe them with “Add somebody not identified” above, with the role Suspect.'
                    : undefined
            }
            options={whoDidItChoices.map((c) => (c.id === 'nobody' ? { ...c, label: whoLabels(crime).nobody } : c))}
            value={crimeAnswers.whoDidIt}
            onChange={(who) => setCrimeAnswers((a) => ({ ...a, whoDidIt: who as WhoDidIt }))}
          />
        </div>
      )}
      {asksPermission(crime, crimeAnswers) && (
        <div className={own.asked}>
          <PermissionQuestion
            answers={crimeAnswers}
            onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })}
            error={heldQuestions.some((q) => q.ask === 'permission') ? askedText : undefined}
          />
        </div>
      )}
      {crime && isVehicle && asksForce(crime, offenseCodes, crimeAnswers.force, crimeAnswers.whoDidIt) && (
        <div className={own.asked}>
          <ForceQuestion
            crime={crime}
            answers={crimeAnswers}
            onChange={changeCrime}
            error={heldQuestions.some((q) => q.ask === 'force') ? askedText : undefined}
          />
        </div>
      )}
      {isAssault && writesParts && (
        <HowTheyKnow
          answers={crimeAnswers}
          onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })}
          lists={codeLists.data}
          victims={named(fillContext.victimRefs)}
          suspects={named(offenderRefs)}
        />
      )}
    </section>,
  ];
  const itemsPart = listing && (
    <section key="taken" className={styles.card} aria-labelledby="entry-taken-title">
      <h2 id="entry-taken-title" className={styles.cardTitle} tabIndex={-1}>
        {itemLabels(listing).title}
      </h2>
      {partProblem('property')}
      {itemRoleHeld && lacksRole(savedItems) && (
        <p id={itemRoleHoldId} tabIndex={-1} className={own.entryError}>
          Nothing is saved yet: the agency’s list of property roles has none for{' '}
          {isProperty ? 'a found' : lossRoleId ? 'a recovered' : isVandalism ? 'a damaged' : 'a stolen'} item, or it
          could not be read. Take the items off, {isProperty ? 'save as draft' : 'save'}, and add them on the report.
        </p>
      )}
      {(itemKinds.error ?? itemRoles.error) && (
        <ProblemMessage error={itemKinds.error ?? itemRoles.error} action="Could not load the lists for an item" />
      )}
      {isProperty &&
        !(hasPermission(user, Permissions.evidenceIntake) && hasPermission(user, Permissions.picklistRead)) && (
          <p className={own.quiet}>
            Your roles don’t let you take property in. Somebody who may takes it in from the saved report.
          </p>
        )}
      {isProperty && subjectHeld && savedItems.length === 0 && (
        <p id={subjectHoldId} tabIndex={-1} className={own.entryError}>
          {lossRoleId && !itemKinds.error
            ? 'Not submitted yet: add what was found.'
            : 'Not submitted yet: nothing can be listed as found here, since a list it needs is missing or could not be read. Save as draft, and add what was found on the report.'}
        </p>
      )}
      <TakenPart
        // What is wrong with an item typed on one list is never said of the other's.
        key={itemList}
        crime={listing}
        canAdd={writesItems}
        answers={crimeAnswers}
        onChange={changeCrime}
        descriptions={itemsOffered(itemKinds.data ?? [], listing, offenseCodes)}
        offenseCodes={offenseCodes}
        // Nothing damaged is got back.
        recovery={
          recoveredRoleId && !isVandalism && !isProperty
            ? { today: todayIn(zone), occurredOn: occurredOnDate(values.occurredOn) }
            : undefined
        }
        typing={typingItem}
        onTyping={(next) => {
          setTypingItems((all) => ({ ...all, [itemList]: next }));
          if (!next) setItemHeld(false);
        }}
        typingHeld={itemHeld}
      />
    </section>
  );
  const lackedRole = missingFoundRole(savedItems, foundRoles);
  const foundPart = isFoundPage && (
    <section key="found" className={styles.card} aria-labelledby={foundTitleId}>
      <h2 id={foundTitleId} className={styles.cardTitle} tabIndex={-1}>
        What was found
      </h2>
      {partProblem('property')}
      {itemRoleHeld && lackedRole && (
        <p id={itemRoleHoldId} tabIndex={-1} className={own.entryError}>
          Nothing is saved yet: the agency’s list of property roles has none for {lackedRole}, or it could not be read.
          Take what needs it off, save, and add it on the report.
        </p>
      )}
      {(drugTypes.error ?? drugMeasures.error ?? itemRoles.error) && (
        <ProblemMessage
          error={drugTypes.error ?? drugMeasures.error ?? itemRoles.error}
          action="Could not load the lists for what was found"
        />
      )}
      <FoundPart
        answers={crimeAnswers}
        onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })}
        canAdd={writesItems}
        drugTypes={drugTypes.data ?? []}
        measures={drugMeasures.data ?? []}
        typing={typingFound}
        onTyping={(next) => {
          setTypingFound(next);
          if (!next) setItemHeld(false);
        }}
        typingHeld={itemHeld}
        heldActivities={heldQuestions.flatMap((q) => (q.ask === 'activity' ? [q.offenseCode] : []))}
        nothingHeld={heldQuestions.some((q) => q.ask === 'kind')}
      />
    </section>
  );
  const vehiclePart = isVehicle && (
    <section key="vehicle" className={styles.card} aria-labelledby="entry-vehicle-title">
      <h2 id="entry-vehicle-title" className={styles.cardTitle} tabIndex={-1}>
        The vehicle
      </h2>
      {partProblem('vehicles')}
      {partProblem('property')}
      {vehicleRoleHeld && vehicleRole && (
        <p id={vehicleRoleHoldId} tabIndex={-1} className={own.entryError}>
          Nothing is saved yet: the agency’s list of {vehicleRole}, or it could not be read. Take the vehicle off with “
          {crimeAnswers.newVehicle ? 'Don’t enter this one: look it up' : 'Choose another vehicle'}”, save, and add it
          on the report.
        </p>
      )}
      {(vehicleRoles.error ?? itemRoles.error) && (
        <ProblemMessage error={vehicleRoles.error ?? itemRoles.error} action="Could not load the roles of a vehicle" />
      )}
      {!hasVehicle(crimeAnswers) && crimeAnswers.items.some((i) => isMotorVehicle(i.descriptionCode)) && (
        <p className={own.quiet}>
          The vehicle you listed as an item is not this report’s vehicle by itself: look it up or enter it here.
        </p>
      )}
      <VehiclePart
        answers={crimeAnswers}
        onChange={(changed) => {
          setVehicleRefused({});
          // A question about the vehicle asks of what it said then.
          if (questions?.vehicle) setQuestions(undefined);
          changeCrime({ ...crimeAnswers, ...changed });
        }}
        canPut={putsVehicle}
        canAdd={hasPermission(user, Permissions.vehicleWrite)}
        problems={{ ...(vehicleChecked && vehicleWrong), ...vehicleRefused }}
        motorError={heldQuestions.some((q) => q.ask === 'kind') ? askedText : undefined}
        asksFound={recoveredRoleId !== undefined}
        places={{
          canRead: hasPermission(user, Permissions.locationRead),
          canCreate: hasPermission(user, Permissions.locationWrite) && hasPermission(user, Permissions.locationRead),
          canReadPicklists: hasPermission(user, Permissions.picklistRead),
          agencyState: settings.state,
        }}
      />
    </section>
  );
  const donePart = isAssault && asksWhatWasDone(type.kind, offenseCodes) && (
    <section key="done" className={styles.card} aria-labelledby="entry-done-title">
      <h2 id="entry-done-title" className={styles.cardTitle} tabIndex={-1}>
        What they did
      </h2>
      <DonePart
        answers={crimeAnswers}
        onChange={(changed) => changeCrime({ ...crimeAnswers, ...changed })}
        lists={codeLists.data}
        victims={named(fillContext.victimRefs)}
        typeKind={type.kind}
        offenseCodes={offenseCodes}
        error={heldQuestions.some((q) => q.ask === 'kind') ? 'Answer this before the report is submitted.' : undefined}
        breathingNote={breathingBesideSimple(violence.typed, offenseCodes)}
      />
    </section>
  );
  const violenceCard = violenceShown && (
    <section key="violence" className={styles.card} aria-labelledby={violenceTitleId}>
      <h2 id={violenceTitleId} className={styles.cardTitle} tabIndex={-1}>
        Family violence
      </h2>
      {partProblem('familyViolence')}
      <ViolenceRest violence={violence} settings={settings} hasQuestion={!isAssault} />
    </section>
  );
  const reminder = isMissing && missingPersonLaw && (
    <MissingPersonReminder
      key="reminder"
      law={missingPersonLaw}
      missing={missingPeople}
      receivedLocal={values.reportedOn}
      receivedIso={instantIso(values.reportedOn, values.reportedOnChoice, zone, settings)}
      zone={zone}
      clock={settings.timeDisplayFormat}
    />
  );
  const parts = isAssault
    ? [whatPart, ...whoPart, donePart, whenPart, violenceCard]
    : isFoundPage
      ? [whatPart, foundPart, ...whoPart, whenPart, violenceCard]
      : isProperty
        ? [whatPart, itemsPart, whenPart, ...whoPart, violenceCard]
        : noCrime
          ? [reminder, whatPart, ...whoPart, whenPart, violenceCard]
          : [vehiclePart, whatPart, whenPart, ...whoPart, itemsPart, violenceCard];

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
            {call && `From call ${call.callNumber}. `}
            {!done && (
              <>
                Nothing is saved until you press Save.{' '}
                <Button variant="quiet" isDisabled={busy !== undefined} onPress={() => setChangingType(true)}>
                  Change type
                </Button>
              </>
            )}
          </span>
        }
        summary={{ headline: type.name, cells }}
      />

      {saved && (
        <div id={savedId} tabIndex={-1}>
          <SavedMessage
            saved={saved}
            finish={settings.incidentReviewOn === false ? 'opened' : 'submitted for review'}
          />
        </div>
      )}
      {problem && !shown(problem.part) && problemMessage}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={labelsOf(pattern)}
        other={unplaced}
        submitCount={failedSaves}
      />

      <p role="status" className="sr-only">
        {busy && 'Saving…'}
      </p>
      <p role="status" className="sr-only">
        {typeSaid}
      </p>
      <div
        className={call && !over ? styles.besideCall : undefined}
        inert={busy !== undefined || leaving}
        hidden={over}
      >
        {call && (
          <CallBeside
            call={call}
            settings={settings}
            canSearchPlaces={hasPermission(user, Permissions.locationRead)}
            chosenPlace={location.value}
            onUsePlace={(id) => {
              location.onChange(id);
              setPlacesFromCall((n) => n + 1);
            }}
          />
        )}
        <Form
          id={formId}
          label={type.name}
          onSubmit={(e) => (e.preventDefault(), void save('draft'))}
          className={styles.column}
        >
          {parts}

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
                  <Button
                    variant="quiet"
                    onPress={() => {
                      setTakenOff((ids) => [...ids, typeCharge.id]);
                      focusWhenPresent(() => document.getElementById('entry-charges-title'));
                    }}
                  >
                    Take off<span className="sr-only"> {typeCharge.name}</span>
                  </Button>
                </p>
              )}
              {putOn && chargeOfAnother && !staged.add.some((c) => c.id === putOn.id) && (
                <p className={own.quiet}>
                  <strong>{putOn.name}</strong>{' '}
                  {isFoundPage
                    ? 'is not a charge for what was found, so it is not put on'
                    : vehicleClass(crimeAnswers)?.offense === vehicleTheft
                      ? 'is not a charge for a stolen motor vehicle, so it is not put on for this one'
                      : 'goes with a motor vehicle, so it is not put on for this one'}
                  . Add the charge that fits.
                </p>
              )}
              {!type.putsChargeOn && (
                <TypeCharges
                  type={type}
                  chosen={staged.add}
                  onChoose={(c, last) => {
                    setStaged((s) => stageAdd(s, c, []));
                    // The list goes with its last charge, and the focus was on it.
                    if (last) focusAfterDialog(() => document.getElementById('entry-charges-title'));
                  }}
                />
              )}
              <OffensesSection
                linked={[]}
                staged={staged}
                othersShown={typeCharge !== undefined}
                onAdd={(c: Charge) => setStaged((s) => stageAdd(s, c, []))}
                onRemove={(id) => {
                  // Taken off by the officer, the type does not put it on again.
                  if (id === putOn?.id) setTakenOff((ids) => [...ids, id]);
                  setStaged((s) => stageRemove(s, id));
                }}
                onUndoRemove={() => undefined}
                isEditing
                canSearch={hasPermission(user, Permissions.chargeRead)}
                occurredOnDate={occurredOnDate(values.occurredOn)}
                pickerId={fieldId(formId, 'charge')}
              />
              {outsideCharges.map((name) => (
                <p key={name} className={own.quiet}>
                  <strong>{name}</strong> is not {pattern.crimeName} for the state report.{' '}
                  {noOffense
                    ? 'No offense is filled in: choose it in the report’s NIBRS part once it is saved.'
                    : 'Add its offense in the report’s NIBRS part once it is saved.'}
                </p>
              ))}
            </section>
          )}

          <section className={styles.card} aria-labelledby="entry-narrative-title" hidden={!writesParts}>
            <h2 id="entry-narrative-title" className={styles.cardTitle}>
              Narrative
            </h2>
            {partProblem('narrative')}
            {/* The templates of the offenses this page files, and those for every report. */}
            <NarrativeTemplatePicker
              user={user}
              offenseCodes={state ? state.offenses.map((o) => o.offenseCode) : noOffenseCodes}
              contentRef={narrativeBox}
              content={narrative}
              onInsert={(content, caret, kind) => {
                typeNarrative(content);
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
                  ? `Started from what you entered. Not saved until you add what you saw and did. ${narrativeHint}`
                  : narrativeHint
              }
              error={narrativeError}
              value={narrative}
              onChange={typeNarrative}
              multiline
              rows={narrative ? 8 : 2}
              maxLength={narrativeLimits.content}
            />
            {startedFrom && narrative.trim() !== '' && madeInBox !== sentences && startedFrom !== sentences && (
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

          {(!chargesOpen || !numbersOpen || offersViolence) && (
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
              {offersViolence && (
                <Button
                  variant="quiet"
                  onPress={() => {
                    setViolenceOpened(true);
                    focusWhenPresent(() => document.getElementById(violenceTitleId));
                  }}
                >
                  Family violence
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
                {pattern.addedAfter ?? 'Vehicles, property, files and evidence are added after the first save.'}
              </span>
            </p>
          )}

          {crime && state && (
            <section className={styles.card} aria-labelledby="entry-state-title">
              <h2 id="entry-state-title" className={styles.cardTitle} tabIndex={-1}>
                For the state report
              </h2>
              {partProblem('state')}
              {codeLists.error && (
                <ProblemMessage error={codeLists.error} action="Could not load the state report’s lists" />
              )}
              <StateBlock
                crime={crime}
                addsPeople={writesParts}
                listsItems={writesItems}
                answers={crimeAnswers}
                onChange={changeCrime}
                state={state}
                ctx={fillContext}
                lists={codeLists.data}
                patternName={pattern.crimeName}
                victimLabels={new Map(people.map((p) => [p.ref, p.label]))}
                suspectsNoPerson={inRole(roleValues.suspect, people).some((p) => p.organization)}
                held={heldQuestions}
                checkedBy={finishLabel}
              />
            </section>
          )}

          {questions && !done && (
            <Questions
              key={timesAsked}
              questions={questions}
              people={people}
              items={savedItems}
              vehicleName={vehicleName(crimeAnswers)}
              isSending={busy !== undefined}
              zone={zone}
              clock={settings.timeDisplayFormat}
              onBack={() => {
                setQuestions(undefined);
                // Who is not shown to somebody who may not put people on a report: they are asked about reports alone.
                const asked =
                  questions.people.length > 0
                    ? 'entry-who-title'
                    : questions.items.length > 0
                      ? isFoundPage
                        ? foundTitleId
                        : 'entry-taken-title'
                      : questions.vehicle
                        ? 'entry-vehicle-title'
                        : 'entry-when-title';
                focusWhenPresent(() => document.getElementById(asked));
              }}
              onAnswered={(answered, otherEvents, items, vehicle) =>
                void save('draft', {
                  people: answered,
                  notTheSame: answeredReports(notTheSameReportAs, otherEvents),
                  // Only where the page has items: those listed before "nothing was taken" are kept, and not answered.
                  ...(savedItems.length > 0 && { items }),
                  ...(vehicle && { vehicle: withVehicleAnswer(crimeAnswers, vehicle) }),
                })
              }
            />
          )}

          {offerDraft && !done && !questions && (
            <StatusMessage kind="info" dismissible onDismiss={() => setOfferDraft(false)}>
              {mayBeSaved ? 'It is not known whether this report was saved.' : 'Nothing on this page is saved yet.'}{' '}
              <Button variant="quiet" isDisabled={busy !== undefined} onPress={() => void save('draft')}>
                Save as draft
              </Button>
            </StatusMessage>
          )}
          {phone && bar}
        </Form>
      </div>

      {!phone && bar && <StickyActions>{bar}</StickyActions>}

      <ChangeTypeOnPage
        isOpen={changingType}
        types={types}
        current={type}
        onCancel={() => setChangingType(false)}
        onChoose={(next) => {
          setChangingType(false);
          if (next.id !== type.id) changeType(next);
        }}
        list={
          <Link to="/incidents/start" search={listSearch}>
            See the whole list
          </Link>
        }
      />

      <UnpickedTextDialog
        unpicked={unpicked}
        confirmLabel="Save without it"
        onProceed={({ then, answered }) => void save(then, answered)}
      />

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title={saved || busy || mayBeSaved ? 'Leave this page?' : 'Leave without saving the report?'}
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        {saved
          ? 'The report is saved without what you changed on this page since. That is kept nowhere else.'
          : busy
            ? 'The report is being saved now. Stay to see that it was.'
            : mayBeSaved
              ? 'The report may have been saved: no answer came back. Stay and press Save again to be sure, which never saves it twice. If you leave, look for it among the incidents before you start it again.'
              : 'What you entered here is not saved anywhere.'}
      </ConfirmDialog>
    </>
  );
}

/** The page's answers with what was answered about the new vehicle: the one on file in its place, or the review that it is another. */
function withVehicleAnswer(a: CrimeAnswers, answer: VehicleAnswer): CrimeAnswers {
  if ('use' in answer)
    return {
      ...a,
      newVehicle: undefined,
      vehicleOnFile: onFileOf(answer.use, candidateTitle(answer.use), answer.use.vehicleTypeCode ?? ''),
      // Its own kind where its record has one: that says what it is, and the officer's answer does where it does not.
      vehicleKind: answer.use.vehicleTypeCode || a.vehicleKind,
    };
  if (!a.newVehicle) return a;
  const { reviewed, reason } = answer.different;
  return {
    ...a,
    newVehicle: {
      ...a.newVehicle,
      values: { ...a.newVehicle.values, ...(answer.vinReason && { vinOverrideReason: answer.vinReason }) },
      review: { reviewedMatchVehicleIds: reviewed, notDuplicateReason: reason },
    },
  };
}

/** The kinds of item a page offers, a fraud's commonest first. */
function itemsOffered<T extends { value: string; isActive: boolean }>(
  kinds: readonly T[],
  crime: Exclude<ItemsOf, 'Assault'>,
  offenseCodes: readonly string[],
): T[] {
  if (crime === 'FoundProperty') {
    // A car goes on the report under Vehicles, nobody hands in a building, and an identity with no paper is nothing that is found.
    const found = kinds.filter(
      (d) => d.isActive && !isMotorVehicle(d.value) && !isStructure(d.value) && d.value !== '66',
    );
    const first = foundFirst.flatMap((code) => found.filter((d) => d.value === code));
    return [...first, ...found.filter((d) => !first.includes(d))];
  }
  const offered = kinds.filter((d) => d.isActive && itemGoesWith(d.value, itemOffenses(crime, offenseCodes)));
  if (crime !== 'Fraud') return offered;
  const first = lostFirst.flatMap((code) => offered.filter((d) => d.value === code));
  return [...first, ...offered.filter((d) => !first.includes(d))];
}

/** A charge of the type's own list, as the page holds one the officer chose. */
const stagedCharge = (c: EntryChoice['charges'][number]): StagedCharge => ({
  id: c.id,
  offenseName: c.name,
  levelLabel: c.level ?? '',
  statuteLabel: c.statute ?? '',
  statuteCitation: null,
  dpsOffenseCode: null,
  nibrsLabel: c.nibrsCodes.join(', ') || null,
  isActive: true,
  readableName: null,
  nibrsCandidateCodes: c.nibrsCodes.join(','),
  ucrCode: '',
});

/** The charges a type names where it puts none on by itself (E3): the officer chooses, or none. */
function TypeCharges({
  type,
  chosen,
  onChoose,
}: {
  type: EntryChoice;
  chosen: readonly { id: string }[];
  /** `last`: none is left to choose, so the list goes. */
  onChoose: (charge: StagedCharge, last: boolean) => void;
}) {
  const left = type.charges.filter((c) => !chosen.some((s) => s.id === c.id));
  if (left.length === 0) return null;
  return (
    <SelectField
      id="entry-type-charge"
      label={`Usual charges for ${type.name}`}
      options={left.map((c) => ({ id: c.id, label: [c.name, c.level, c.statute].filter(Boolean).join(' · ') }))}
      selectedKey={null}
      placeholder="Choose, or search for another below"
      onSelectionChange={(id) => {
        const charge = left.find((c) => c.id === id);
        if (charge) onChoose(stagedCharge(charge), left.length === 1);
      }}
    />
  );
}

/** A save with no answer that says how it ended (E22): never told as "not saved", which would have the officer start again. */
function LostAnswer({ error, onDismiss }: { error: unknown; onDismiss: () => void }) {
  const reference = error instanceof ApiProblem ? error.problem.traceId : undefined;
  return (
    <StatusMessage kind="warning" title="The report may have been saved" dismissible onDismiss={onDismiss}>
      <p>
        {error instanceof ApiProblem
          ? 'Something went wrong on the server before it answered.'
          : 'The server could not be reached, or its answer was lost. Check the connection.'}{' '}
        Press Save again on this page to be sure: a report that was saved is found, never saved twice.
      </p>
      {reference && <p>Reference: {reference}</p>}
    </StatusMessage>
  );
}

/** The refusal of a clash in the save, without the title it has on a record's screen: nobody else saved a report that is new. */
const untitled = (error: unknown) =>
  error instanceof ApiProblem && error.code === ProblemCodes.concurrency
    ? new ApiProblem(error.status, { ...error.problem, code: undefined })
    : error;

/** How a save ended, where the officer has something to know before the report: with its number, always. */
function SavedMessage({ saved, finish }: { saved: Saved; finish: string }) {
  if (saved.kind === 'earlier') return <SavedEarlier saved={saved} finish={finish} />;
  const linked = saved.linked.length > 0 && (
    <ul>
      {saved.linked.map((l) => (
        <li key={l.nameRecordNumber}>
          <strong>{l.label}</strong> is on file as name No. {l.nameRecordNumber}, and that record was used.
          {l.detailsNotKept.length > 0 &&
            ` Not kept from what you typed: ${l.detailsNotKept.join(', ')}. They wait on the name record as a proposed update.`}
        </li>
      ))}
    </ul>
  );
  if (saved.kind === 'no-report')
    return (
      <StatusMessage kind="warning" title={`Saved as ID ${saved.recordNumber}`}>
        <p>
          {saved.mayRead
            ? 'The report was saved, and it is not open to you: it may have been deleted or restricted since.'
            : 'The report was saved as a draft. Your roles don’t let you open reports.'}{' '}
          {saved.notSentOn && `It was not ${finish} from here. `}
          Nothing more can be done from this page.
        </p>
        {linked}
      </StatusMessage>
    );
  const { incident, sentOn } = saved;
  // The second request's answer was lost: the report may be a draft still, or not.
  const unknown = sentOn?.done === false && answerLost(sentOn.error);
  const became = !sentOn
    ? ''
    : sentOn.done
      ? ` and ${finish}`
      : unknown
        ? `, and it may have been ${finish}`
        : `, but not ${finish}`;
  return (
    <StatusMessage
      kind={sentOn?.done === false ? 'warning' : 'success'}
      title={`Saved as incident ${incident.details.incidentNum || incident.recordNumber}${became}`}
    >
      {unknown && (
        <p>No answer came back to that step. Open the report to see, and do it there if the report is still a draft.</p>
      )}
      {!unknown && sentOn?.error instanceof ApiProblem && (
        <p>It is a draft. {sentOn.error.problem.detail ?? sentOn.error.problem.title}</p>
      )}
      {linked}
      <p className={own.nextSteps}>
        <Link
          to="/incidents/$incidentId"
          params={{ incidentId: incident.id }}
          search={sentOn?.done || unknown ? {} : { edit: true }}
        >
          Open the report
        </Link>
        {saved.next.includes('arrest') && (
          <Link to="/arrests/new" search={{ incident: incident.id }}>
            Add the arrest
          </Link>
        )}
        {saved.next.includes('evidence') && (
          <Link to="/incidents/$incidentId" params={{ incidentId: incident.id }} search={{}} hash="sec-property">
            Take the evidence in
          </Link>
        )}
        {saved.next.includes('found') && (
          <Link to="/incidents/$incidentId" params={{ incidentId: incident.id }} search={{}} hash="sec-property">
            Take it in
          </Link>
        )}
      </p>
    </StatusMessage>
  );
}

/** The report is there, as an earlier press sent it: what was changed since is on this page alone, so it stays. */
function SavedEarlier({ saved, finish }: { saved: Extract<Saved, { kind: 'earlier' }>; finish: string }) {
  const { incidentId, changes } = saved;
  return (
    <StatusMessage kind="warning" title={`Saved earlier as ID ${saved.recordNumber}`}>
      <p>
        An earlier press of Save did save this report, before what you changed since. Nothing was saved twice, and
        nothing more is saved from this page.
        {saved.notSentOn && ` It was not ${finish} from here.`}
        {!incidentId &&
          (saved.mayRead ? ' The report is no longer open to you.' : ' Your roles don’t let you open reports.')}
      </p>
      <p>
        {incidentId
          ? 'Make these changes on the report too. This page stays open to copy from.'
          : 'Give these changes, with the number above, to somebody who can open it.'}
      </p>
      {changes.length > 0 ? (
        <ul>
          {changes.map((change) => (
            <li key={change.key}>{change.says}</li>
          ))}
        </ul>
      ) : (
        <p>Compare the report with this page: it may lack something.</p>
      )}
      {incidentId && (
        <Link
          to="/incidents/$incidentId"
          params={{ incidentId }}
          search={{ edit: true }}
          target="_blank"
          rel="noopener noreferrer"
        >
          Open the report
          <ExternalLink aria-hidden="true" width="0.9em" height="0.9em" />
          <span className="sr-only"> (opens in a new tab)</span>
        </Link>
      )}
    </StatusMessage>
  );
}
