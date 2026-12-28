// The windows of the hazard notes (HazardNotes.tsx): one that writes or changes a note, and one that removes it with a reason.
import { useState, type FormEvent } from 'react';
import { queryOptions, useQuery } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import type { components } from '../../api/schema.gen';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { SelectField, TextField } from '../../components/fields';
import { serverFieldKey } from '../../components/form';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { useDebounced } from '../../components/useDebounced';
import {
  LocationPicklists,
  picklistQuery,
  removePremiseNote,
  reviewPremiseNote,
  writePremiseNote,
  type PremiseNote,
} from './api';
import { useIsOpen } from '../../components/useIsOpen';
import styles from './locations.module.css';

/** PremiseNote's column lengths. */
const limits = { remarks: 500, reason: 500 } as const;

type Incident = components['schemas']['IncidentDto'];
type ReportType = 'Incident' | 'Arrest' | 'Citation';
type Field = 'categoryCode' | 'remarks' | 'sourceOwnerId' | 'reason';

const sourceOptions = [
  { id: 'Officer', label: 'An officer saw it or was told' },
  { id: 'Owner', label: 'The owner or manager' },
  { id: 'Report', label: 'A report' },
  { id: 'Other', label: 'Another source' },
];
const reportTypes: { id: ReportType; label: string; permission: string }[] = [
  { id: 'Incident', label: 'Incident', permission: Permissions.incidentRead },
  { id: 'Arrest', label: 'Arrest', permission: Permissions.arrestRead },
  { id: 'Citation', label: 'Citation', permission: Permissions.citationRead },
];

const incidentName = (i: Incident) => i.details.incidentNum || `Incident ${i.recordNumber}`;
const incidentsQuery = (term: string) =>
  queryOptions({
    queryKey: ['incidents', 'search', term, 'hazard-note'],
    queryFn: ({ signal }) =>
      unwrap(() => api.POST('/api/v1/incidents/search', { signal, body: { q: term, pageSize: 10 } })),
    enabled: term.length >= 2,
    staleTime: 30_000,
  });

/** An arrest's or a citation's id by its record number, not the number the agency gave it; undefined where there is none this user may open. */
async function reportByNumber(type: 'Arrest' | 'Citation', recordNumber: number): Promise<string | undefined> {
  const params = { path: { recordNumber } };
  try {
    const report =
      type === 'Arrest'
        ? await unwrap(() => api.GET('/api/v1/arrests/by-number/{recordNumber}', { params }))
        : await unwrap(() => api.GET('/api/v1/citations/by-number/{recordNumber}', { params }));
    return report.id;
  } catch (e) {
    if (e instanceof ApiProblem && e.code === ProblemCodes.notFound) return undefined;
    throw e;
  }
}

/** The server's refusals on the fields of the window; false when one belongs to none of them. */
function placeErrors(e: unknown, place: (errors: Partial<Record<Field, string>>) => void): boolean {
  if (!(e instanceof ApiProblem) || e.code !== ProblemCodes.validation) return false;
  const known: Record<string, Field> = {
    categorycode: 'categoryCode',
    remarks: 'remarks',
    sourceownerid: 'sourceOwnerId',
    sourceownertype: 'sourceOwnerId',
    reason: 'reason',
  };
  const entries = Object.entries(e.problem.errors ?? {});
  const placed: Partial<Record<Field, string>> = {};
  for (const [name, messages] of entries) {
    const field = known[serverFieldKey(name)];
    if (field) placed[field] = messages.join(' ');
  }
  place(placed);
  return entries.length > 0 && entries.every(([name]) => known[serverFieldKey(name)]);
}

export function HazardNoteDialog({
  locationId,
  note,
  name,
  onCancel,
  onReread,
  onDone,
}: {
  locationId: string;
  /** The note to change; none to write one. */
  note?: PremiseNote | undefined;
  /** What the page calls the note to change. */
  name?: string | undefined;
  onCancel: () => void;
  /** The page reads the notes again: the server refused, or answered after the window was cancelled. */
  onReread: () => void;
  onDone: (category: string) => Promise<void>;
}) {
  const user = useCurrentUser();
  const { data: kinds, error: kindsError } = useQuery(picklistQuery(LocationPicklists.premiseHazard));
  const readable = reportTypes.filter((t) => hasPermission(user, t.permission));
  const [category, setCategory] = useState(note?.categoryCode ?? '');
  const [remarks, setRemarks] = useState(note?.remarks ?? '');
  const [source, setSource] = useState('Officer');
  const [reportType, setReportType] = useState<ReportType>(readable[0]?.id ?? 'Incident');
  const [incident, setIncident] = useState<Incident>();
  const [text, setText] = useState('');
  const [number, setNumber] = useState('');
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const isOpen = useIsOpen();
  const term = useDebounced(text.trim(), 250);
  const needsReport = !note && source === 'Report';
  const search = useQuery({
    ...incidentsQuery(term),
    enabled: needsReport && reportType === 'Incident' && term.length >= 2,
  });

  const options = (kinds ?? []).map((k) => ({ id: k.value, label: k.label }));
  // A note keeps a kind that the agency has since retired from its list, until somebody gives it another.
  if (note && kinds && !options.some((o) => o.id === note.categoryCode))
    options.push({ id: note.categoryCode, label: `${note.category} (no longer in your list)` });

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found: typeof errors = {};
    if (!category) found.categoryCode = 'Choose the kind of hazard.';
    if (needsReport && reportType === 'Incident' && !incident) found.sourceOwnerId = 'Choose the incident.';
    if (needsReport && reportType !== 'Incident' && !/^\d{1,15}$/.test(number.trim()))
      found.sourceOwnerId = `Enter the ${reportType.toLowerCase()}'s record number, digits only.`;
    setErrors(found);
    setProblem(undefined);
    if (Object.keys(found).length > 0) return;
    setSending(true);
    try {
      const said = remarks.trim() || null;
      if (note) await reviewPremiseNote(locationId, note, { categoryCode: category, remarks: said });
      else {
        const reportId = !needsReport
          ? null
          : reportType === 'Incident'
            ? incident?.id
            : await reportByNumber(reportType, Number(number.trim()));
        if (reportId === undefined) {
          setErrors({
            sourceOwnerId: `There is no ${reportType.toLowerCase()} with record number ${number.trim()} that you can open.`,
          });
          return;
        }
        await writePremiseNote(locationId, {
          categoryCode: category,
          remarks: said,
          sourceType: source,
          sourceOwnerType: needsReport ? reportType : null,
          sourceOwnerId: reportId,
        });
      }
      if (isOpen.current) await onDone(options.find((o) => o.id === category)?.label ?? 'Hazard');
      else onReread();
    } catch (e) {
      if (!placeErrors(e, setErrors)) setProblem(e);
      onReread();
    } finally {
      setSending(false);
    }
  };

  return (
    <FormDialog
      isOpen
      title={note ? `Change the ${name ?? `${note.category} note`}` : 'Add a hazard note'}
      onCancel={onCancel}
    >
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && (
          <ProblemMessage error={problem} action={note ? 'Could not change the note' : 'Could not add the note'} />
        )}
        {kindsError && <ProblemMessage error={kindsError} action="Could not load the kinds of hazard" />}
        <SelectField
          label="Kind of hazard"
          isRequired
          placeholder="Choose…"
          options={options}
          selectedKey={category}
          onSelectionChange={setCategory}
          error={errors.categoryCode}
        />
        <TextField
          label="What to know"
          multiline
          rows={3}
          maxLength={limits.remarks}
          value={remarks}
          onChange={setRemarks}
          description="About the place only: name no person and no report here."
          error={errors.remarks}
        />
        {!note && (
          <SelectField
            label="Learned from"
            options={readable.length > 0 ? sourceOptions : sourceOptions.filter((o) => o.id !== 'Report')}
            selectedKey={source}
            onSelectionChange={setSource}
          />
        )}
        {needsReport && readable.length > 1 && (
          <SelectField
            label="Type of report"
            options={readable}
            selectedKey={reportType}
            onSelectionChange={(type) => {
              setReportType(type as ReportType);
              setErrors({});
            }}
          />
        )}
        {needsReport && reportType === 'Incident' && (
          <SearchComboBox<Incident>
            id="hazard-note-incident"
            label={incident ? 'Change the incident' : 'Incident'}
            isRequired={!incident}
            description={incident ? `Chosen: ${incidentName(incident)}` : undefined}
            placeholder="Incident number or words from it"
            inputValue={text}
            onInputChange={setText}
            items={term === text.trim() ? (search.data?.page.items ?? []) : []}
            isLoading={search.isFetching || term !== text.trim()}
            getKey={(i) => i.id}
            textValue={incidentName}
            renderItem={(i) => (
              <span>
                <strong>{incidentName(i)}</strong>
                {i.details.description ? ` — ${i.details.description}` : ''}
              </span>
            )}
            onChoose={(i) => {
              setIncident(i);
              setText('');
              setErrors({});
            }}
            emptyText={search.isError ? 'Could not search the incidents. Try again.' : 'No incident matches.'}
            error={errors.sourceOwnerId}
          />
        )}
        {needsReport && reportType !== 'Incident' && (
          <TextField
            label={`${reportType} record #`}
            isRequired
            description={`The Record # on the ${reportType.toLowerCase()}'s page, not its own ${reportType.toLowerCase()} number.`}
            inputMode="numeric"
            mono
            maxLength={15}
            value={number}
            onChange={setNumber}
            error={errors.sourceOwnerId}
          />
        )}
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending}>
            {note ? 'Save note' : 'Add note'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}

export function RemoveHazardNoteDialog({
  locationId,
  note,
  name,
  onCancel,
  onReread,
  onDone,
}: {
  locationId: string;
  note: PremiseNote;
  name: string;
  onCancel: () => void;
  onReread: () => void;
  onDone: () => Promise<void>;
}) {
  const [reason, setReason] = useState('');
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const isOpen = useIsOpen();
  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    setProblem(undefined);
    if (!reason.trim()) {
      setErrors({ reason: 'Say why the note no longer holds.' });
      return;
    }
    setErrors({});
    setSending(true);
    try {
      await removePremiseNote(locationId, note, reason.trim());
      if (isOpen.current) await onDone();
      else onReread();
    } catch (e) {
      if (!placeErrors(e, setErrors)) setProblem(e);
      onReread();
    } finally {
      setSending(false);
    }
  };
  return (
    <FormDialog isOpen title={`Remove the ${name}?`} onCancel={onCancel}>
      <form onSubmit={(e) => void submit(e)} noValidate className={styles.dialogForm}>
        {problem !== undefined && <ProblemMessage error={problem} action="Could not remove the note" />}
        <p>Officers no longer see it on this place. It is kept with who removed it, when and why.</p>
        <TextField
          label="Why it no longer holds"
          isRequired
          multiline
          rows={2}
          // The dialog opens to ask for the reason (the dialog pattern), so the field takes the focus.
          // eslint-disable-next-line jsx-a11y/no-autofocus
          autoFocus
          maxLength={limits.reason}
          value={reason}
          onChange={setReason}
          error={errors.reason}
        />
        <div className={styles.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="danger" type="submit" isDisabled={sending}>
            Remove note
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
