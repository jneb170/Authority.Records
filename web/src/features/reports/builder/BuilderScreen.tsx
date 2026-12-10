// The custom report builder (roadmap 1.28; spec "UI (React)": /app/reports/builder, ?from= a report to copy, and
// /app/reports/saved/{id}): the source, dimensions, measures, filters, sort and output, the period, Run, Save, Save as
// and Share (D22 to D26). It runs only when the user presses Run, never on each change, so every audited run is one the
// user asked for.
//
// Who may do what is the server's (D25, Review "PR 7", items 2, 13 and 14), and the screen offers only what it would
// take: a definition one is composing runs on reports.build (a saved report as saved runs on reports.run alone, so a
// sharee runs it without the builder); the owner edits, shares and deletes while the report says `mayChange`; any
// reports.build holder may Save as a copy of a report they read whole; an administrator (admin.config) may make any
// report private or delete it (`mayUnshareOrDelete`); a filter whose values the reader may not see comes with none and
// is named in `notIncluded`, and such a definition is neither edited nor copied. A save sends the version its edit
// began from, and a newer one is refused (409) with the edits kept on screen.
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useRouterState } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../../components/useUnsavedGuard';
import { Copy, Play, Save, Share2, Trash2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { displayNamesQuery } from '../../../api/users';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { DownloadPdfButton, ExportCsvButton } from '../../../components/DownloadButtons';
import { SelectField, TextField } from '../../../components/fields';
import { PageHeader } from '../../../components/PageHeader';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { reportCatalogQuery, type ReportParameters, type ReportComparison, type ReportRelativePeriod } from '../api';
import { formatDate } from '../format';
import './notice';
import { comparisonLabels, comparisons, relativeLabels, relativePeriods } from '../reportSearch';
import { utcInstant } from '../../../time/zonedTime';
import { unitsQuery } from '../StandardReportScreen';
import {
  builderKeys,
  chargeLabelsQuery,
  codeGroupsQuery,
  createSavedReport,
  deleteSavedReport,
  exportBuilderReport,
  peopleListNeeds,
  reportInvestigatorNamesQuery,
  reportInvestigatorsQuery,
  reportOfficerNamesQuery,
  reportOfficersQuery,
  savedReportQuery,
  type ReportPerson,
  shareSavedReport,
  updateSavedReport,
  type BuilderReference,
  type ReportSource,
  type SavedReport,
} from './api';
import { FiguresResult, RecordsResult } from './BuilderResult';
import { DefinitionForm } from './DefinitionForm';
import { DefinitionSummary } from './DefinitionSummary';
import {
  canUse,
  chargeIdsOf,
  definitionProblems,
  fieldOf,
  fieldsOutside,
  newDefinition,
  normalize,
  peopleKeysOf,
  rowsLabel,
  sameDefinition,
  toRequest,
  type Definition,
  type DefinitionSection,
} from './definition';
import { SaveDialog, ShareDialog } from './dialogs';
import type { Option, PeopleChoices } from './FilterList';
import styles from './builder.module.css';
import reportStyles from '../reports.module.css';
import { OtherAgencyHint } from '../../../layout/NotFoundScreen';

const custom = 'custom';

/** The period and comparison a run takes (D24; Review "PR 7", item 1): a definition holds no period. */
interface RunChoice {
  period: ReportRelativePeriod | typeof custom;
  from: string;
  to: string;
  comparison: ReportComparison;
}

/** What Run sent: the report it named and the parameters, so the result shows that run until Run is pressed again. */
interface Submitted {
  reference: BuilderReference;
  parameters: ReportParameters;
  definition: Definition;
  title: string;
  /** Which Run this is: a list starts again at its first page on each. */
  serial: number;
}

export interface BuilderScreenProps {
  /** A saved report (/reports/saved/{id}). */
  savedId?: string;
  /** A report to start from as a copy (/reports/builder?from=). */
  fromId?: string;
}

export function BuilderScreen({ savedId, fromId }: BuilderScreenProps) {
  const user = useCurrentUser();
  const canBuild = hasPermission(user, Permissions.reportsBuild);
  const catalog = useQuery(reportCatalogQuery);
  const readId = savedId ?? fromId;
  const saved = useQuery({ ...savedReportQuery(readId ?? ''), enabled: !!readId });
  // When this visit began: a copy read before it is the cache's, not this visit's.
  const [visitStart] = useState(() => Date.now());
  const readThisVisit = !!saved.data && saved.dataUpdatedAt >= visitStart;

  if (catalog.error && !catalog.data)
    return <ProblemMessage error={catalog.error} action="Could not load the reports you may run" />;
  // The visit's read failed (deleted, or no longer shared): the report is not found, whatever an older copy in the cache
  // says. A later failed read (Show the newest version) keeps the screen and its edits.
  if (readId && saved.error && !readThisVisit) {
    return (
      <>
        <PageHeader
          eyebrow="Reports"
          title="Report not found"
          meta="There is no saved report you may run at this address."
        />
        <OtherAgencyHint />
        <ProblemMessage error={saved.error} action="Could not read the saved report" />
        <Link to="/reports" search={{}}>
          Go to the reports
        </Link>
      </>
    );
  }
  // A saved report is shown from a read made for this visit, never from an older copy in the cache: the owner may have
  // changed it since, and a run by its id runs it as it is now.
  if (!catalog.data || (readId && !readThisVisit)) return <p role="status">Loading the report…</p>;
  if (!savedId && (!canBuild || catalog.data.sources.length === 0)) {
    return (
      <>
        <PageHeader eyebrow="Reports" title="Custom reports" meta="Building a report needs reports.build." />
        <p className={reportStyles.note}>
          {canBuild
            ? 'There are no records you may open to build a report from.'
            : 'You may run the reports shared with you from the reports list.'}
        </p>
        <Link to="/reports" search={{}}>
          Go to the reports
        </Link>
      </>
    );
  }
  return (
    <Builder
      // A new read of another report, or a copy, starts the screen afresh.
      key={`${savedId ?? ''}:${fromId ?? ''}`}
      sources={catalog.data.sources}
      measures={catalog.data.measures}
      saved={savedId ? saved.data : undefined}
      copyOf={fromId ? saved.data : undefined}
    />
  );
}

function Builder({
  sources,
  measures,
  saved,
  copyOf,
}: {
  sources: ReportSource[];
  measures: Parameters<typeof DefinitionForm>[0]['measures'];
  saved: SavedReport | undefined;
  copyOf: SavedReport | undefined;
}) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const { data: settings } = useAgencySettings();
  const canBuild = hasPermission(user, Permissions.reportsBuild);
  const canReadUnits = hasPermission(user, Permissions.configRead);
  const { data: unitList } = useQuery({ ...unitsQuery, enabled: canReadUnits && canBuild });
  const units = unitList?.map((u) => ({ id: u.id, label: u.name }));
  const { data: groups } = useQuery({ ...codeGroupsQuery, enabled: canBuild });
  const codeGroups = useMemo(() => [...(groups?.mine ?? []), ...(groups?.sharedWithMe ?? [])], [groups]);
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const { data: names } = useQuery({
    ...displayNamesQuery([saved?.ownerUserId]),
    enabled: canReadNames && !!saved && !saved.isMine,
  });

  // The definition being edited, and the one it began from (the saved report's, or the first of a new report).
  const start = useMemo<Definition | undefined>(() => {
    const from = saved ?? copyOf;
    if (from) return normalize(from.definition);
    return sources[0] ? newDefinition(sources[0]) : undefined;
  }, [saved, copyOf, sources]);
  const [definition, setDefinition] = useState<Definition | undefined>(start);
  const [base, setBase] = useState<Definition | undefined>(saved ? start : undefined);
  // The version a save sends: the one the edit began from, never a later read's (frontend-conventions, "A save sends
  // the version its edit began with").
  const [baseVersion, setBaseVersion] = useState(saved?.version);
  const [report, setReport] = useState<SavedReport | undefined>(saved);
  const [chosenCharges, setChosenCharges] = useState(new Map<string, string>());
  // A saved report's charge filter holds ids: their names are read (charge.read), the picker names the ones chosen here.
  const canReadCharges = hasPermission(user, Permissions.chargeRead);
  const unnamedCharges = useMemo(
    () => chargeIdsOf(definition).filter((id) => !chosenCharges.has(id)),
    [definition, chosenCharges],
  );
  const { data: chargeNames } = useQuery({
    ...chargeLabelsQuery(unnamedCharges),
    enabled: canReadCharges && unnamedCharges.length > 0,
    placeholderData: keepPreviousData,
  });
  const chargeLabels = useMemo(
    () => new Map([...Object.entries(chargeNames ?? {}), ...chosenCharges]),
    [chargeNames, chosenCharges],
  );
  const source = sources.find((s) => s.key === definition?.source);
  // The officers and investigators a filter may choose (reports.officer; spec Review "PR 8", item 4). Each list is
  // audited as a List naming every value, so each is read only once a filter on it is shown, and only where the server
  // would answer: reports.build and reports.officer, and the field in the reader's catalog (its source's reads, its
  // module on).
  const canPickPeople = canBuild && hasPermission(user, Permissions.reportsOfficer);
  const listable = (field: string) =>
    canPickPeople && canUse(fieldOf(source, field), 'Filter') && !!definition?.filters.some((f) => f.field === field);
  const officersRead = useQuery({ ...reportOfficersQuery, enabled: listable('officer') });
  const investigatorsRead = useQuery({ ...reportInvestigatorsQuery, enabled: listable('investigator') });
  // A reader who runs a saved report without building (no reports.build, so no lists) has its filter's own values named
  // instead (the owner's ruling of 6 December 2026 on #496): only where the server would answer (reports.officer and the
  // list's source reads), and only the values the filter holds, so the audit row names no one the screen does not show.
  const canNamePeople = !canBuild && hasPermission(user, Permissions.reportsOfficer);
  const nameable = (field: 'officer' | 'investigator') =>
    canNamePeople && peopleListNeeds[field].every((p) => hasPermission(user, p)) ? peopleKeysOf(definition, field) : [];
  const officerKeys = nameable('officer');
  const investigatorKeys = nameable('investigator');
  const officersNamed = useQuery({ ...reportOfficerNamesQuery(officerKeys), enabled: officerKeys.length > 0 });
  const investigatorsNamed = useQuery({
    ...reportInvestigatorNamesQuery(investigatorKeys),
    enabled: investigatorKeys.length > 0,
  });
  const officers = canBuild ? officersRead : officersNamed;
  const investigators = canBuild ? investigatorsRead : investigatorsNamed;
  const people = useMemo<PeopleChoices>(() => {
    const choices = (read: { isError: boolean; data: ReportPerson[] | undefined }): Option[] | 'loading' | 'error' =>
      read.isError ? 'error' : read.data ? read.data.map((o) => ({ id: o.key, label: o.label })) : 'loading';
    return {
      officer: choices({ isError: officers.isError, data: officers.data }),
      investigator: choices({ isError: investigators.isError, data: investigators.data }),
    };
  }, [officers.isError, officers.data, investigators.isError, investigators.data]);
  const withheld = (report ?? copyOf)?.notIncluded ?? [];
  // A definition read with withheld values cannot be sent back (a filter with no values is a 400): it is not edited.
  // A definition this reader's catalog cannot hold (a field that needs a permission they lack, a Texas field outside
  // Texas) is neither edited nor copied: the server refuses a save of it (each field's permission is checked as a run).
  const unusable = definition && source ? fieldsOutside(definition, source) : [];
  const editable = canBuild && !!source && withheld.length === 0 && unusable.length === 0;
  const changedFromSaved = !!report && !!definition && !!base && !sameDefinition(definition, base);

  const [choice, setChoice] = useState<RunChoice>({ period: 'YearToDate', from: '', to: '', comparison: 'None' });
  const [missingDates, setMissingDates] = useState(false);
  const [submitted, setSubmitted] = useState<Submitted>();
  const [shown, setShown] = useState<DefinitionSection[] | null>(null);
  const [serverProblem, setServerProblem] = useState<unknown>();
  // A notice the screen before left in the history entry's state (a report just saved), said once.
  // Read on this report's own address only: while the screen leaves (a deletion's notice for the catalog), the next
  // address's state is not this screen's to clear.
  const noticeInState = useRouterState({
    select: (s) =>
      saved && s.location.pathname.endsWith(`/reports/saved/${saved.id}`) ? s.location.state.reportNotice : undefined,
  });
  const [notice, setNotice] = useState<string | undefined>(noticeInState);
  useEffect(() => {
    // The notice's state goes, so Back or a reload does not say it again.
    if (noticeInState !== undefined && saved)
      void navigate({ to: '/reports/saved/$id', params: { id: saved.id }, state: {}, replace: true });
  }, [noticeInState, navigate, saved]);
  const [saving, setSaving] = useState<'save' | 'saveAs' | null>(null);
  const [sharing, setSharing] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [actionProblem, setActionProblem] = useState<unknown>();
  const [confirmNewest, setConfirmNewest] = useState(false);
  const resultRef = useRef<HTMLDivElement>(null);

  const title = report?.name ?? (copyOf ? `Copy of ${copyOf.name}` : 'New custom report');
  useEffect(() => {
    document.title = `${title} — Authority Records`;
  }, [title]);

  // Unsaved changes to a saved report, or a new report not yet saved, are guarded on leaving (frontend-conventions,
  // "Unsaved changes"); a new report with nothing changed is not.
  const unsaved =
    editable && !!definition && (report ? changedFromSaved : !!start && !sameDefinition(definition, start));
  const leaving = useRef(false);
  const blocker = useUnsavedGuard(unsaved, { shouldBlock: () => unsaved && !leaving.current });

  const problems = definition ? definitionProblems(definition, source) : [];
  const shownProblems = shown ? problems : [];
  const validation =
    serverProblem instanceof ApiProblem && serverProblem.problem.code === ProblemCodes.validation
      ? serverProblem.problem.errors
      : undefined;
  const serverBySection = (section: DefinitionSection | 'period') =>
    Object.entries(validation ?? {})
      .filter(([key]) => sectionOf(key) === section)
      .flatMap(([, messages]) => messages);
  const formProblems = [
    ...shownProblems,
    ...(['dimensions', 'measures', 'filters', 'columns', 'output', 'sort', 'date'] as const).flatMap((section) =>
      serverBySection(section).map((message) => ({ section, message })),
    ),
  ];

  const parameters = (): ReportParameters | undefined => {
    const isCustom = choice.period === custom;
    if (isCustom && (!choice.from || !choice.to)) return undefined;
    return {
      from: isCustom ? choice.from : null,
      to: isCustom ? choice.to : null,
      relative: choice.period === custom ? null : choice.period,
      comparison: definition?.output === 'Rows' ? 'None' : choice.comparison,
    };
  };

  const run = () => {
    if (!definition) return;
    setServerProblem(undefined);
    setNotice(undefined);
    const p = parameters();
    setMissingDates(!p);
    if (editable && problems.length > 0) {
      setShown(problems.map((x) => x.section));
      return;
    }
    if (!p) return;
    setShown(null);
    // A saved report as saved runs as itself (reports.run); a definition being composed or changed runs as one.
    const reference: BuilderReference =
      report && !changedFromSaved ? { savedReportId: report.id } : { definition: toRequest(definition) };
    const next: Submitted = { reference, parameters: p, definition, title, serial: (submitted?.serial ?? 0) + 1 };
    const runKey = ['reports', 'builder-run', reference, p];
    const rowsKey = ['reports', 'builder-rows', reference, p];
    // A result cached from an earlier run of the same reference (a saved report before its save, a definition changed
    // and changed back) is not this run: it goes, so Run runs and shows the report as it is now.
    queryClient.removeQueries({ queryKey: runKey, exact: true, type: 'inactive' });
    queryClient.removeQueries({ queryKey: rowsKey, type: 'inactive' });
    const sameRun =
      !!submitted && JSON.stringify([submitted.reference, submitted.parameters]) === JSON.stringify([reference, p]);
    const sameKind = !!submitted && (submitted.definition.output === 'Rows') === (definition.output === 'Rows');
    if (sameRun && sameKind && definition.output !== 'Rows') {
      // The same request as the one on screen (Run with nothing changed, or a saved report Run again after its save,
      // which runs by the same id): it runs again, a new audited run the user asked for.
      void queryClient.refetchQueries({ queryKey: runKey, exact: true, type: 'active' });
    } else if (sameRun && sameKind) {
      // A list starts again at its first page (the list is keyed on the Run): no page cached from before is kept, and
      // only the first page is read, never one the user is not shown.
      queryClient.removeQueries({ queryKey: rowsKey });
    }
    // The screen follows this run's definition (its output, title and rows), whatever was run before.
    setSubmitted(next);
    resultRef.current?.scrollIntoView?.({ block: 'start' });
  };

  const saveAs = async (name: string, description: string) => {
    if (!definition) return;
    const created = await createSavedReport({
      name,
      description,
      definition: toRequest(definition),
      expectedVersion: null,
    });
    void queryClient.invalidateQueries({ queryKey: builderKeys.saved, exact: true });
    queryClient.setQueryData(builderKeys.savedReport(created.id), created);
    setSaving(null);
    leaving.current = true;
    await navigate({
      to: '/reports/saved/$id',
      params: { id: created.id },
      state: { reportNotice: `Saved as "${name}". It is private until you share it.` },
    });
  };

  const save = async (name: string, description: string) => {
    if (!definition || !report) return;
    const updated = await updateSavedReport(report.id, {
      name,
      description,
      definition: toRequest(definition),
      expectedVersion: baseVersion ?? null,
    });
    void queryClient.invalidateQueries({ queryKey: builderKeys.saved, exact: true });
    queryClient.setQueryData(builderKeys.savedReport(updated.id), updated);
    const next = normalize(updated.definition);
    setReport(updated);
    setBase(next);
    setDefinition(next);
    setBaseVersion(updated.version);
    setSaving(null);
    setNotice('Saved.');
  };

  const share = async (choice: SavedReport['sharing'], unitIds: string[]) => {
    if (!report) return;
    const updated = await shareSavedReport(report.id, {
      sharing: choice,
      unitIds: choice === 'Units' ? unitIds : null,
      expectedVersion: baseVersion ?? null,
    });
    void queryClient.invalidateQueries({ queryKey: builderKeys.saved, exact: true });
    queryClient.setQueryData(builderKeys.savedReport(updated.id), updated);
    setReport(updated);
    setBaseVersion(updated.version);
    setSharing(false);
    setNotice(choice === 'Private' ? 'The report is private.' : 'The sharing is saved.');
  };

  const remove = async () => {
    if (!report) return;
    setDeleting(false);
    setActionProblem(undefined);
    try {
      await deleteSavedReport(report.id, baseVersion ?? report.version);
      leaving.current = true;
      // Away first: the report's own read would answer 404 now.
      await navigate({ to: '/reports', state: { reportNotice: `"${report.name}" was deleted.` } });
      queryClient.removeQueries({ queryKey: builderKeys.savedReport(report.id), exact: true });
      void queryClient.invalidateQueries({ queryKey: builderKeys.saved, exact: true });
    } catch (e) {
      setActionProblem(e);
    }
  };

  // A run the server refuses as a 400 puts its messages beside their sections, as a save's do.
  const refused = useCallback(
    (error: unknown) => {
      if (error instanceof ApiProblem && error.problem.code === ProblemCodes.validation) setServerProblem(error);
    },
    [setServerProblem],
  );

  // After a 409, the newest version replaces the screen's (once the user agrees to lose their changes).
  const showNewest = async () => {
    if (!report) return;
    setConfirmNewest(false);
    try {
      const newest = await queryClient.fetchQuery({ ...savedReportQuery(report.id), staleTime: 0 });
      const next = normalize(newest.definition);
      setReport(newest);
      setBase(next);
      setDefinition(next);
      setBaseVersion(newest.version);
      setActionProblem(undefined);
      setNotice('This is the newest saved version.');
    } catch (e) {
      // Deleted meanwhile, or the read failed: said on the page, with the edits kept.
      setActionProblem(e);
    }
  };

  if (!definition) return null;
  const isOwner = !!report?.isMine;
  const canChange = !!report && report.mayChange && editable;
  const canCopy = editable;
  // Share while `mayChange` (Review "PR 7", item 14); otherwise the owner who lost a permission, or an administrator,
  // may only make it private.
  const canShare = !!report && report.mayChange && editable;
  const adminOnly = !!report && !canShare && report.mayUnshareOrDelete;
  const owner = report ? (report.isMine ? 'You' : (names?.[report.ownerUserId] ?? 'Another user')) : undefined;
  const sharingWords = report ? describeSharing(report, units) : undefined;
  const concurrency = actionProblem instanceof ApiProblem && actionProblem.problem.code === ProblemCodes.concurrency;

  const canPrint = hasPermission(user, Permissions.recordsPrint);
  const canExport = hasPermission(user, Permissions.recordsExport);
  const isList = submitted?.definition.output === 'Rows';
  const slug =
    (submitted?.title ?? 'custom-report')
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, '-')
      .replace(/^-|-$/g, '') || 'custom-report';

  return (
    <>
      <PageHeader
        eyebrow={report ? 'Custom report' : 'Reports'}
        title={title}
        meta={
          report
            ? [
                report.description,
                `${owner} · ${sharingWords} · changed ${changedOn(report.lastChangedUtc, settings?.timeZoneId)}`,
              ]
                .filter(Boolean)
                .join(' — ')
            : 'Choose what to count and how to show it, then press Run.'
        }
        actions={
          <>
            {editable && !report && (
              <Button variant="primary" onPress={() => setSaving('saveAs')}>
                <Save aria-hidden="true" />
                Save
              </Button>
            )}
            {canChange && (
              <Button variant="primary" onPress={() => setSaving('save')}>
                <Save aria-hidden="true" />
                Save
              </Button>
            )}
            {report && canCopy && (
              <Button onPress={() => setSaving('saveAs')}>
                <Copy aria-hidden="true" />
                Save as
              </Button>
            )}
            {canShare && (
              <Button onPress={() => setSharing(true)}>
                <Share2 aria-hidden="true" />
                Share
              </Button>
            )}
            {adminOnly && report.sharing !== 'Private' && (
              <Button onPress={() => setSharing(true)}>
                <Share2 aria-hidden="true" />
                Make private
              </Button>
            )}
            {report?.mayUnshareOrDelete && (
              <Button variant="danger" onPress={() => setDeleting(true)}>
                <Trash2 aria-hidden="true" />
                Delete
              </Button>
            )}
          </>
        }
      />
      <p className={reportStyles.note}>
        Counts include only the records you may open. Sharing a report shares how it counts, never its figures.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {actionProblem !== undefined && (
        <ProblemMessage
          error={actionProblem}
          action="Could not change the report"
          onDismiss={() => setActionProblem(undefined)}
          actions={
            concurrency ? <Button onPress={() => setConfirmNewest(true)}>Show the newest version</Button> : undefined
          }
        />
      )}
      {withheld.length > 0 && (
        <StatusMessage kind="warning" title="Not shown to you">
          <ul className={reportStyles.plainList}>
            {withheld.map((n) => (
              <li key={n.what}>
                {n.what}: {n.reason}
              </li>
            ))}
          </ul>
          <p>Running this report needs the same permission, and it cannot be changed or copied from here.</p>
        </StatusMessage>
      )}
      {unusable.length > 0 && withheld.length === 0 && !(report && !report.mayChange && isOwner) && (
        <StatusMessage kind="info" title="You cannot change or copy this report">
          It uses {unusable.length === 1 ? 'a field' : 'fields'} you may not build with ({unusable.join(', ')}). A run
          of it that needs one is refused, saying what it needs.
        </StatusMessage>
      )}
      {report && !report.mayChange && isOwner && withheld.length === 0 && (
        <StatusMessage kind="info" title="You cannot change this report now">
          It needs a permission you no longer hold. You may still make it private or delete it.
        </StatusMessage>
      )}

      {formProblems.length > 0 && (
        <StatusMessage kind="error" title="The report cannot run yet">
          <ul className={reportStyles.plainList}>
            {formProblems.map((p) => (
              <li key={`${p.section}:${p.message}`}>
                {editable ? (
                  <a href={`#builder-${p.section === 'date' ? 'output' : p.section}`}>{p.message}</a>
                ) : (
                  p.message
                )}
              </li>
            ))}
          </ul>
        </StatusMessage>
      )}
      {editable && source ? (
        <>
          <DefinitionForm
            definition={definition}
            sources={sources}
            measures={measures}
            onChange={(next) => {
              setDefinition(next);
              setServerProblem(undefined);
              if (shown)
                setShown(
                  definitionProblems(
                    next,
                    sources.find((s) => s.key === next.source),
                  ).map((x) => x.section),
                );
            }}
            problems={formProblems}
            units={units}
            codeGroups={codeGroups}
            canPickCharges={hasPermission(user, Permissions.chargeRead)}
            chargeLabels={chargeLabels}
            onChargeChosen={(id, label) => setChosenCharges((m) => new Map(m).set(id, label))}
            canPickPeople={canPickPeople}
            people={people}
          />
        </>
      ) : (
        <DefinitionSummary
          definition={definition}
          source={source}
          measures={measures}
          units={units}
          codeGroups={codeGroups}
          chargeLabels={chargeLabels}
          people={people}
        />
      )}

      <form
        className={styles.runForm}
        aria-label="Run the report"
        onSubmit={(e) => {
          e.preventDefault();
          run();
        }}
      >
        <div className={styles.grid}>
          <SelectField
            label="Period"
            options={[
              ...relativePeriods.map((p) => ({ id: p, label: relativeLabels[p] })),
              { id: custom, label: 'Dates I choose' },
            ]}
            selectedKey={choice.period}
            onSelectionChange={(p) => setChoice((c) => ({ ...c, period: p as RunChoice['period'] }))}
          />
          {choice.period === custom && (
            <>
              <TextField
                label="From"
                type="date"
                isRequired
                description="The first day, included, on the agency's calendar."
                error={missingDates && !choice.from ? 'Enter the first day.' : serverBySection('period')[0]}
                value={choice.from}
                onChange={(from) => setChoice((c) => ({ ...c, from }))}
              />
              <TextField
                label="To"
                type="date"
                isRequired
                description="The last day, included."
                error={missingDates && !choice.to ? 'Enter the last day.' : undefined}
                value={choice.to}
                onChange={(to) => setChoice((c) => ({ ...c, to }))}
              />
            </>
          )}
          {definition.output !== 'Rows' && (
            <SelectField
              label="Compare with"
              options={comparisons.map((c) => ({ id: c, label: comparisonLabels[c] }))}
              selectedKey={choice.comparison}
              onSelectionChange={(c) => setChoice((x) => ({ ...x, comparison: c as ReportComparison }))}
            />
          )}
        </div>
        <div className={styles.runActions}>
          {changedFromSaved && <p className={styles.help}>Runs your changes, which are not saved yet.</p>}
          <Button type="submit" variant="primary">
            <Play aria-hidden="true" />
            Run
          </Button>
        </div>
      </form>

      <div ref={resultRef} className={styles.result}>
        {submitted && (
          <>
            <div className={styles.resultHead}>
              <h2 className={reportStyles.sectionTitle}>Result</h2>
              <div className={styles.downloads}>
                {canPrint && !isList && (
                  <DownloadPdfButton
                    label="Print"
                    busyLabel="Preparing the PDF…"
                    failure="Could not print the report"
                    send={exportBuilderReport(submitted.reference, 'Pdf', submitted.parameters)}
                    fallbackName={`${slug}.pdf`}
                  />
                )}
                {canExport && isList && (
                  <DownloadPdfButton
                    label="Print the list"
                    busyLabel="Preparing the PDF…"
                    failure="Could not print the list"
                    send={exportBuilderReport(submitted.reference, 'Pdf', submitted.parameters)}
                    fallbackName={`${slug}.pdf`}
                  />
                )}
                <ExportCsvButton
                  user={user}
                  readPermission={Permissions.reportsRun}
                  exportList={exportBuilderReport(submitted.reference, 'Csv', submitted.parameters)}
                  fallbackName={`${slug}.csv`}
                  failure="Could not export the report"
                  note={
                    isList
                      ? "The file leaves out every row of a juvenile's record and of a child victim, and says how many."
                      : undefined
                  }
                />
              </div>
            </div>
            {isList ? (
              <RecordsResult
                key={submitted.serial}
                reference={submitted.reference}
                parameters={submitted.parameters}
                title={submitted.title}
                onRefused={refused}
              />
            ) : (
              <FiguresResult
                reference={submitted.reference}
                parameters={submitted.parameters}
                rowsLabel={rowsLabel(
                  submitted.definition,
                  sources.find((s) => s.key === submitted.definition.source),
                )}
                title={submitted.title}
                output={submitted.definition.output as 'Table' | 'BarChart' | 'LineChart'}
                measures={measures}
                onRefused={refused}
              />
            )}
          </>
        )}
      </div>

      <SaveDialog
        isOpen={saving !== null}
        title={saving === 'save' ? 'Save the report' : report ? 'Save as a new report' : 'Save the report'}
        confirmLabel={saving === 'save' ? 'Save' : 'Save new report'}
        initialName={
          saving === 'saveAs' && report
            ? `Copy of ${report.name}`.slice(0, 100)
            : (report?.name ?? (copyOf ? title.slice(0, 100) : ''))
        }
        initialDescription={report?.description ?? copyOf?.description ?? ''}
        onCancel={() => setSaving(null)}
        onSave={async (name, description) => {
          try {
            await (saving === 'save' ? save(name, description) : saveAs(name, description));
          } catch (e) {
            // A definition the server refuses is shown beside its sections; a stale save on the page, with its way out.
            if (e instanceof ApiProblem && e.problem.code === ProblemCodes.validation) {
              const errors = e.problem.errors ?? {};
              if (Object.keys(errors).some((k) => k.startsWith('Definition'))) {
                setServerProblem(e);
                setSaving(null);
                return;
              }
            }
            if (e instanceof ApiProblem && e.problem.code === ProblemCodes.concurrency) {
              setActionProblem(e);
              setSaving(null);
              return;
            }
            throw e;
          }
        }}
      />
      {report && (
        <ShareDialog
          isOpen={sharing}
          title={adminOnly ? `Make "${report.name}" private` : `Share "${report.name}"`}
          sharing={report.sharing}
          unitIds={report.sharedUnitIds}
          units={units}
          privateOnly={adminOnly}
          onCancel={() => setSharing(false)}
          onShare={async (s, ids) => {
            try {
              await share(s, ids);
            } catch (e) {
              if (e instanceof ApiProblem && e.problem.code === ProblemCodes.concurrency) {
                setActionProblem(e);
                setSharing(false);
                return;
              }
              throw e;
            }
          }}
        />
      )}
      <ConfirmDialog
        isOpen={deleting}
        title="Delete this report?"
        confirmLabel="Delete the report"
        onCancel={() => setDeleting(false)}
        onConfirm={() => void remove()}
      >
        {report?.sharing !== 'Private'
          ? 'It no longer lists or runs for anyone it is shared with. Files already made from it are kept in the output log.'
          : 'It no longer lists or runs. Files already made from it are kept in the output log.'}
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={confirmNewest}
        title="Discard your changes?"
        confirmLabel="Discard and show the newest version"
        onCancel={() => setConfirmNewest(false)}
        onConfirm={() => void showNewest()}
      >
        Someone saved this report meanwhile. Your changes were not saved: copy anything you need first.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        cancelLabel="Stay"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The report's changes are not saved.
      </ConfirmDialog>
    </>
  );
}

/** The day, in the agency's zone, of a change the API wrote in UTC; its UTC day until the agency's settings load. */
export function changedOn(utc: string, timeZoneId: string | undefined): string {
  return timeZoneId
    ? new Intl.DateTimeFormat('en-US', {
        timeZone: timeZoneId,
        year: 'numeric',
        month: 'short',
        day: 'numeric',
      }).format(utcInstant(utc))
    : formatDate(utc.slice(0, 10));
}

/** "Private", "Shared with the agency", "Shared with Patrol and CID". */
export function describeSharing(
  report: Pick<SavedReport, 'sharing' | 'sharedUnitIds'>,
  units: { id: string; label: string }[] | undefined,
): string {
  switch (report.sharing) {
    case 'Agency':
      return 'Shared with the agency';
    case 'Units': {
      if (report.sharedUnitIds.length === 0) return 'Shared with units';
      const named = report.sharedUnitIds.map((id) => units?.find((u) => u.id === id)?.label).filter(Boolean);
      return named.length === report.sharedUnitIds.length && named.length > 0
        ? `Shared with ${named.join(', ')}`
        : `Shared with ${report.sharedUnitIds.length} ${report.sharedUnitIds.length === 1 ? 'unit' : 'units'}`;
    }
    default:
      return 'Private';
  }
}

/** Which part of the form a server validation error belongs to, by the request's property name. */
function sectionOf(key: string): DefinitionSection | 'period' | undefined {
  const name = key.replace(/^(Report\.)?Definition\./, '');
  if (/^(Rows|Columns|Grouping)/.test(name)) return 'dimensions';
  if (name.startsWith('Measures')) return 'measures';
  if (name.startsWith('Filters')) return 'filters';
  if (name.startsWith('RowFields')) return 'columns';
  if (name.startsWith('SortBy')) return 'sort';
  if (name.startsWith('DateField')) return 'date';
  if (name.startsWith('Output') || name === 'Source') return 'output';
  if (/^(Parameters\.)?(From|To|Relative|Comparison)/.test(name)) return 'period';
  // Anything else the server says about the request is still said, at the head of the form.
  return 'output';
}
