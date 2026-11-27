// The filing forms (Documents/specs/web-cases.md, "Filings"; CaseFilingsSection.razor): start a filing or edit a
// draft (defendant, arrest, custody, office, charges from the catalog, the packet checklist), file it with the
// certification, disclose what the prosecutor has not received, record the prosecutor's decision and number, discard a
// draft and refile a returned filing. The server decides each (who may, what the agency's checklist mode requires, the
// statutory statement printed on the packet) and its refusal is shown as it words it.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useFieldArray, useForm, useWatch, type Control, type FieldPath } from 'react-hook-form';
import { z } from 'zod';
import { Button } from '../../components/Button';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { CheckboxField, SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { claimFocus } from '../../layout/focusHeading';
import { toLocalInput, utcInstant } from '../../time/zonedTime';
import { activityTypesQuery, caseKeys, filingRoutes, type CaseDetail, type CaseFiling, type CaseFilings } from './api';
import {
  checklistAnswers,
  custodyStatuses,
  filingDeclineReasons,
  filingDecisions,
  filingLimits,
  filingMethods,
  type CodeLabel,
} from './caseCodes';
import { afterCaseChange, type StepContext } from './CaseSteps';
import { addDays } from './performedAt';
import { useQuery } from '@tanstack/react-query';
import styles from './caseScreen.module.css';

export type FilingFormKind = 'start' | 'edit' | 'refile' | 'file' | 'disclose' | 'decide' | 'caseNumber';

/**
 * The certification each filing and disclosure carries. It cites no statute: which law requires the statement, and
 * which defines the disclosure duty, depend on the agency's state, and the screen does not know them yet (API gap 2).
 * The packet the server prints carries the statement with the state's citations.
 */
export const certificationText =
  "I have knowledge of this case and acknowledge that everything in the agency's possession that is required to be disclosed is being given to the prosecutor.";

/** The offense's date in the agency's calendar, for the charges in effect then (as the classic form converts it). */
export function offenseDate(detail: CaseDetail, zone: string): string | undefined {
  const occurred = detail.summary.incidentOccurredOn;
  return occurred ? toLocalInput(utcInstant(occurred), zone).slice(0, 10) : undefined;
}

const required = (message: string) => z.string().refine((v) => v.trim().length > 0, message);
const counts = z
  .string()
  .refine(
    (v) => /^\d{1,2}$/.test(v) && Number(v) >= 1 && Number(v) <= filingLimits.counts,
    `Counts from 1 to ${filingLimits.counts}.`,
  );

/** The details of a filing (start, edit, refile): StartCaseFilingValidator and UpdateCaseFilingValidator. */
export const detailsSchema = z.object({
  defendant: required('Choose the defendant.'),
  arrest: z.string(),
  custody: required('Say whether the defendant is in custody.'),
  office: required("Choose the prosecutor's office."),
  charges: z
    .array(z.object({ chargeId: z.string(), label: z.string(), counts }))
    .min(1, 'Add at least one charge from the charge catalog.')
    .max(filingLimits.charges, `A filing has at most ${filingLimits.charges} charges.`),
  checklist: z.array(
    z.object({
      itemCode: z.string(),
      label: z.string(),
      answer: z.string(),
      note: z.string().max(filingLimits.checklistNote, `At most ${filingLimits.checklistNote} characters.`),
    }),
  ),
});
export type DetailsValues = z.infer<typeof detailsSchema>;

/** Sending, deciding, numbering: FileCaseValidator, DiscloseToProsecutor, RecordFilingDecisionValidator. */
export const actSchema = (kind: FilingFormKind) =>
  z
    .object({
      method: kind === 'file' ? required('Say how the case was sent to the prosecutor.') : z.string(),
      caseNumber: z.string().max(filingLimits.caseNumber, `At most ${filingLimits.caseNumber} characters.`),
      certified: z.boolean(),
      decision: kind === 'decide' ? required('Choose what the prosecutor decided.') : z.string(),
      declineReason: z.string(),
      note: z.string().max(filingLimits.note, `At most ${filingLimits.note} characters.`),
      accepted: z.array(z.object({ chargeId: z.string(), label: z.string(), counts: z.number(), keep: z.boolean() })),
      taskType: z.string(),
      taskDue: z.string(),
    })
    .superRefine((v, ctx) => {
      if ((kind === 'file' || kind === 'disclose') && !v.certified)
        ctx.addIssue({ code: 'custom', path: ['certified'], message: 'Certify the disclosure first.' });
      if (kind !== 'decide') return;
      if (v.decision === 'Declined' && !v.declineReason)
        ctx.addIssue({ code: 'custom', path: ['declineReason'], message: 'Choose why the prosecutor declined.' });
      if (v.decision === 'Returned' && !v.note.trim())
        ctx.addIssue({ code: 'custom', path: ['note'], message: 'Say what the prosecutor asked for.' });
      if (v.decision === 'Accepted' && !v.accepted.some((c) => c.keep))
        ctx.addIssue({ code: 'custom', path: ['accepted'], message: 'Keep at least one charge, as accepted.' });
    });
export type ActValues = z.infer<ReturnType<typeof actSchema>>;

/** The validators' property names, on the forms' fields. */
const detailsFields: Record<string, FieldPath<DetailsValues>> = {
  defendantnameid: 'defendant',
  arrestid: 'arrest',
  custodystatus: 'custody',
  prosecutorofficeid: 'office',
  charges: 'charges',
};
const actFields: Record<string, FieldPath<ActValues>> = {
  method: 'method',
  prosecutorcasenumber: 'caseNumber',
  certified: 'certified',
  decision: 'decision',
  declinereason: 'declineReason',
  note: 'note',
  acceptedcharges: 'accepted',
  tasktypecode: 'taskType',
  taskdueon: 'taskDue',
};

const chargeLabel = (c: {
  offenseName: string;
  statute?: string | null;
  level?: string | null;
  dpsOffenseCode?: string | null;
}) =>
  [c.offenseName, c.statute, c.level, c.dpsOffenseCode ? `DPS ${c.dpsOffenseCode}` : null].filter(Boolean).join(' · ');

/** The values a details form opens with: a draft as it is, a refile as the returned filing was, a new one empty. */
export function detailsValues(data: CaseFilings, filing: CaseFiling | undefined, kind: FilingFormKind): DetailsValues {
  const likely = data.defendants?.find((d) => d.isLikelyDefendant);
  if (!filing)
    return { defendant: likely?.nameId ?? '', arrest: '', custody: '', office: '', charges: [], checklist: [] };
  return {
    defendant: filing.defendantNameId,
    arrest: filing.arrestId ?? '',
    custody: filing.custodyStatus,
    office: filing.prosecutorOfficeId,
    charges: filing.charges.map((c) => ({ chargeId: c.chargeId, label: chargeLabel(c), counts: String(c.counts) })),
    checklist:
      kind === 'edit'
        ? filing.checklist.map((c) => ({ itemCode: c.itemCode, label: c.label, answer: c.answer, note: c.note ?? '' }))
        : [],
  };
}

interface FilingFormProps {
  kind: FilingFormKind;
  caseId: string;
  detail: CaseDetail;
  data: CaseFilings;
  /** The filing acted on; the returned one, for a refile. */
  filing?: CaseFiling | undefined;
  ctx: StepContext;
  onCancel: () => void;
  onDone: (message: string) => void;
}

/** One filing form, by kind. */
export function FilingForm(props: FilingFormProps) {
  return props.kind === 'start' || props.kind === 'edit' || props.kind === 'refile' ? (
    <DetailsForm {...props} />
  ) : (
    <ActForm {...props} />
  );
}

function useFocusFirst(formId: string, first: string) {
  useEffect(() => {
    claimFocus(document.getElementById(fieldId(formId, first)));
  }, [formId, first]);
}

function FormFrame({
  formId,
  title,
  lead,
  children,
}: {
  formId: string;
  title: string;
  lead: ReactNode;
  children: ReactNode;
}) {
  return (
    <section id={formId} className={styles.card} aria-labelledby={`${formId}-title`}>
      <h3 id={`${formId}-title`} className={styles.cardTitle}>
        {title}
      </h3>
      <p className={styles.cardLead}>{lead}</p>
      {children}
    </section>
  );
}

function DetailsForm({ kind, caseId, detail, data, filing, ctx, onCancel, onDone }: FilingFormProps) {
  const formId = `case-filing-${kind}-${filing?.id ?? 'new'}`;
  const queryClient = useQueryClient();
  const form = useForm<DetailsValues>({
    defaultValues: detailsValues(data, filing, kind),
    resolver: zodResolver(detailsSchema),
    shouldFocusError: false,
  });
  const { control, handleSubmit, formState, setValue } = form;
  const charges = useFieldArray({ control, name: 'charges' });
  const checklist = useFieldArray({ control, name: 'checklist' });
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [sending, setSending] = useState(false);
  useFocusFirst(formId, 'defendant');
  const chosen = useWatch({ control, name: 'charges' });

  const chooseArrest = (arrestId: string) => {
    setValue('arrest', arrestId, { shouldDirty: true });
    // Choosing an arrest names its arrestee and starts from its charges (the classic form).
    const arrest = data.arrests?.find((a) => a.arrestId === arrestId);
    if (!arrest) return;
    if (arrest.nameId) setValue('defendant', arrest.nameId, { shouldDirty: true });
    if (arrest.charges.length > 0)
      setValue(
        'charges',
        arrest.charges.map((c) => ({ chargeId: c.chargeId, label: chargeLabel(c), counts: '1' })),
        { shouldDirty: true },
      );
  };

  const submit = handleSubmit(async (v) => {
    setProblem(undefined);
    setUnplaced([]);
    setSending(true);
    const body = {
      defendantNameId: v.defendant,
      arrestId: v.arrest || null,
      prosecutorOfficeId: v.office,
      custodyStatus: v.custody,
      charges: v.charges.map((c) => ({ chargeId: c.chargeId, counts: Number(c.counts) })),
    };
    try {
      if (kind === 'edit' && filing)
        await filingRoutes.update(filing.id, {
          ...body,
          checklist: v.checklist.map((c) => ({ itemCode: c.itemCode, answer: c.answer, note: c.note.trim() || null })),
        });
      else
        await filingRoutes.start(caseId, { ...body, refilesFilingId: kind === 'refile' ? (filing?.id ?? null) : null });
      await afterFilingChange(queryClient, caseId);
      onDone(kind === 'edit' ? 'Draft saved.' : 'Filing started as a draft. Answer its checklist, then file it.');
    } catch (e) {
      setSending(false);
      const placed = applyServerErrors(e, form, (name) => detailsFields[serverFieldKey(name)]);
      if (placed.handled) setUnplaced(placed.unplaced);
      else setProblem(e);
    }
  });

  const title =
    kind === 'edit'
      ? `Edit filing ${filing?.number ?? ''}`
      : kind === 'refile'
        ? `Refile filing ${filing?.number ?? ''}`
        : 'Start a filing';
  return (
    <FormFrame
      formId={formId}
      title={title}
      lead="The defendant, their custody now, the prosecutor's office and the charges. The packet is built from the case when it is filed."
    >
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={{ defendant: 'Defendant', custody: 'Custody now', office: "Prosecutor's office", charges: 'Charges' }}
        other={unplaced}
        submitCount={formState.submitCount}
      />
      <Form id={`${formId}-form`} label={title} onSubmit={(e) => void submit(e)} className={styles.stepForm}>
        <Choice
          formId={formId}
          control={control}
          name="defendant"
          label="Defendant"
          isRequired
          options={(data.defendants ?? []).map((d) => ({
            id: d.nameId,
            label: `${d.name}${d.dateOfBirth ? ` (${d.dateOfBirth})` : ''} – ${d.roles}`,
          }))}
        />
        {/* Null for a reader who cannot read arrests: no field, never an empty one. */}
        {data.arrests && (
          <SelectField
            id={fieldId(formId, 'arrest')}
            label="Arrest (optional)"
            options={[
              { id: '', label: 'None' },
              ...data.arrests.map((a) => ({
                id: a.arrestId,
                label: `${a.arrestNum || `#${a.recordNumber}`}${a.name ? ` – ${a.name}` : ''}`,
              })),
            ]}
            selectedKey={form.getValues('arrest')}
            onSelectionChange={chooseArrest}
            description="Choosing one names its arrestee and starts from its charges."
          />
        )}
        <Choice
          formId={formId}
          control={control}
          name="custody"
          label="Custody now"
          isRequired
          options={custodyStatuses.map(toOption)}
        />
        <Choice
          formId={formId}
          control={control}
          name="office"
          label="Prosecutor's office"
          isRequired
          options={data.offices.map((o) => ({ id: o.id, label: o.label }))}
        />
        <fieldset className={styles.chargeFieldset} aria-describedby={`${formId}-charges-error`}>
          <legend>Charges (required)</legend>
          {charges.fields.length === 0 ? (
            <p className={styles.muted}>No charge yet.</p>
          ) : (
            <ul className={styles.items}>
              {charges.fields.map((c, i) => (
                <li key={c.id} className={styles.chargeRow}>
                  <span>{c.label}</span>
                  <FormTextField
                    formId={formId}
                    control={control}
                    name={`charges.${i}.counts`}
                    label={`Counts, ${c.label.split(' · ')[0]}`}
                    maxLength={2}
                  />
                  <Button aria-label={`Remove ${c.label.split(' · ')[0]}`} onPress={() => charges.remove(i)}>
                    Remove
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <ChargePicker
            id={fieldId(formId, 'charges')}
            label="Add a charge"
            effectiveOn={offenseDate(detail, ctx.zone)}
            isChosen={(id) => chosen.some((c) => c.chargeId === id)}
            onChoose={(c) => {
              if (chosen.some((x) => x.chargeId === c.id)) return;
              charges.append({
                chargeId: c.id,
                label: [c.offenseName, chargeSummary(c)].filter(Boolean).join(' · '),
                counts: '1',
              });
            }}
          />
          {formState.errors.charges?.message && (
            <p id={`${formId}-charges-error`} className={styles.warn}>
              {formState.errors.charges.message}
            </p>
          )}
        </fieldset>
        {kind === 'edit' && checklist.fields.length > 0 && (
          <fieldset className={styles.chargeFieldset}>
            <legend>Packet checklist</legend>
            {checklist.fields.map((c, i) => (
              <div key={c.id} className={styles.checklistRow}>
                <Choice
                  formId={formId}
                  control={control}
                  name={`checklist.${i}.answer`}
                  label={c.label}
                  options={checklistAnswers.map(toOption)}
                />
                <FormTextField
                  formId={formId}
                  control={control}
                  name={`checklist.${i}.note`}
                  label={`Note, ${c.label}`}
                  maxLength={filingLimits.checklistNote}
                />
              </div>
            ))}
          </fieldset>
        )}
        {problem !== undefined && <ProblemMessage error={problem} action="Could not save the filing" />}
        <div className={styles.stepButtons}>
          <Button id={`${formId}-submit`} type="submit" variant="primary" isPending={sending}>
            {kind === 'edit' ? 'Save draft' : 'Start filing'}
          </Button>
          <Button onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
        </div>
      </Form>
    </FormFrame>
  );
}

function ActForm({ kind, caseId, detail, data, filing, onCancel, onDone }: FilingFormProps) {
  const formId = `case-filing-${kind}-${filing?.id ?? ''}`;
  const queryClient = useQueryClient();
  const form = useForm<ActValues>({
    defaultValues: {
      method: '',
      caseNumber: filing?.prosecutorCaseNumber ?? '',
      certified: false,
      decision: '',
      declineReason: '',
      note: '',
      accepted: (filing?.charges ?? []).map((c) => ({
        chargeId: c.chargeId,
        label: chargeLabel(c),
        counts: c.counts,
        keep: true,
      })),
      taskType: 'ProsecutorConference',
      taskDue: addDays(detail.today, 7),
    },
    resolver: zodResolver(actSchema(kind)),
    shouldFocusError: false,
  });
  const { control, handleSubmit, formState } = form;
  const decision = useWatch({ control, name: 'decision' });
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [sending, setSending] = useState(false);
  const types = useQuery({ ...activityTypesQuery, enabled: kind === 'decide' });
  useFocusFirst(
    formId,
    kind === 'file' ? 'method' : kind === 'decide' ? 'decision' : kind === 'caseNumber' ? 'caseNumber' : 'certified',
  );
  if (!filing) return null;
  const unansweredItems = filing.checklist.filter((c) => c.answer === 'Missing').length;
  const blocked = kind === 'file' && unansweredItems > 0 && data.checklistBlocks;

  const submit = handleSubmit(async (v) => {
    setProblem(undefined);
    setUnplaced([]);
    setSending(true);
    try {
      let message = '';
      if (kind === 'file') {
        const sent = await filingRoutes.file(filing.id, {
          method: v.method,
          certified: v.certified,
          prosecutorCaseNumber: v.caseNumber.trim() || null,
        });
        message = `Filed with the ${filing.prosecutorOffice}: disclosure ${sent.disclosureNumber}. The case is pending prosecution.`;
      } else if (kind === 'disclose') {
        const sent = await filingRoutes.disclose(filing.id, { certified: v.certified });
        message = `Disclosure ${sent.disclosureNumber} sent to the ${filing.prosecutorOffice}.`;
      } else if (kind === 'decide') {
        const kept = v.accepted.filter((c) => c.keep);
        await filingRoutes.decide(filing.id, {
          decision: v.decision,
          declineReason: v.decision === 'Declined' ? v.declineReason : null,
          note: v.note.trim() || null,
          prosecutorCaseNumber: v.decision === 'Accepted' ? v.caseNumber.trim() || null : null,
          // All charges kept is the filing accepted as filed: sent as none, as the classic form does.
          acceptedCharges:
            v.decision === 'Accepted' && kept.length !== v.accepted.length
              ? kept.map((c) => ({ chargeId: c.chargeId, counts: c.counts }))
              : null,
          taskTypeCode: v.decision === 'Returned' && v.taskType ? v.taskType : null,
          taskDueOn: v.decision === 'Returned' && v.taskType ? v.taskDue : null,
        });
        message = `Decision recorded: ${filingDecisions.find((d) => d.code === v.decision)?.label ?? v.decision}.`;
      } else {
        await filingRoutes.caseNumber(filing.id, { prosecutorCaseNumber: v.caseNumber.trim() || null });
        message = v.caseNumber.trim() ? "Prosecutor's number recorded." : "Prosecutor's number cleared.";
      }
      await afterFilingChange(queryClient, caseId);
      onDone(message);
    } catch (e) {
      setSending(false);
      const placed = applyServerErrors(e, form, (name) => actFields[serverFieldKey(name)]);
      if (placed.handled) setUnplaced(placed.unplaced);
      else setProblem(e);
    }
  });

  const title = {
    file: `File filing ${filing.number} with the prosecutor`,
    disclose: `Disclose to the ${filing.prosecutorOffice}`,
    decide: `Record the decision on filing ${filing.number}`,
    caseNumber: `Prosecutor's number, filing ${filing.number}`,
  }[kind as 'file' | 'disclose' | 'decide' | 'caseNumber'];
  const lead = {
    file: `Sends the packet: the cover sheet, the charges, the people on the report, ${data.disclosableCount} ${data.disclosableCount === 1 ? 'narrative or log entry' : 'narratives and log entries'} (struck entries included), the checklist and your disclosure statement. The case moves to Pending: prosecution.`,
    disclose: `Sends the ${filing.undisclosed.length} ${filing.undisclosed.length === 1 ? 'item' : 'items'} not yet disclosed as disclosure ${filing.disclosures.length + 1}. Everything not yet disclosed goes; nothing is held back.`,
    decide: 'What the prosecutor decided. A return can become a task for the investigator.',
    caseNumber: "The prosecutor's own case or cause number for this filing. Leave it empty to clear it.",
  }[kind as 'file' | 'disclose' | 'decide' | 'caseNumber'];
  const submitLabel = {
    file: 'File with prosecutor',
    disclose: 'Send disclosure',
    decide: 'Record decision',
    caseNumber: 'Save number',
  }[kind as 'file' | 'disclose' | 'decide' | 'caseNumber'];

  return (
    <FormFrame formId={formId} title={title} lead={lead}>
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={{
          method: 'Sent by',
          caseNumber: "Prosecutor's number",
          certified: 'Certification',
          decision: 'Decision',
          declineReason: 'Why declined',
          note: 'Note',
          accepted: 'Charges as accepted',
          taskDue: 'Task due by',
        }}
        other={unplaced}
        submitCount={formState.submitCount}
      />
      {kind === 'file' && unansweredItems > 0 && (
        <StatusMessage kind={blocked ? 'error' : 'warning'} title="The checklist is not finished">
          {unansweredItems} checklist {unansweredItems === 1 ? 'item is' : 'items are'} not answered.{' '}
          {blocked
            ? 'Your agency requires every item to be answered first: edit the draft.'
            : 'The packet will list them as not answered.'}
        </StatusMessage>
      )}
      <Form id={`${formId}-form`} label={title} onSubmit={(e) => void submit(e)} className={styles.stepForm}>
        {kind === 'file' && (
          <Choice
            formId={formId}
            control={control}
            name="method"
            label="Sent by"
            isRequired
            options={filingMethods.map(toOption)}
          />
        )}
        {(kind === 'file' || kind === 'caseNumber' || (kind === 'decide' && decision === 'Accepted')) && (
          <FormTextField
            formId={formId}
            control={control}
            name="caseNumber"
            label={kind === 'file' ? "Prosecutor's intake number (optional)" : "Prosecutor's case or cause number"}
            maxLength={filingLimits.caseNumber}
          />
        )}
        {kind === 'decide' && (
          <>
            <Choice
              formId={formId}
              control={control}
              name="decision"
              label="Decision"
              isRequired
              options={filingDecisions.map(toOption)}
            />
            {decision === 'Declined' && (
              <Choice
                formId={formId}
                control={control}
                name="declineReason"
                label="Why declined"
                isRequired
                options={filingDeclineReasons.map(toOption)}
              />
            )}
            {decision === 'Accepted' && <AcceptedCharges control={control} formId={formId} />}
            {decision && (
              <FormTextField
                formId={formId}
                control={control}
                name="note"
                label={decision === 'Returned' ? 'What the prosecutor asked for' : 'Note (optional)'}
                isRequired={decision === 'Returned'}
                multiline
                rows={3}
                maxLength={filingLimits.note}
              />
            )}
            {decision === 'Returned' && (
              <>
                <Choice
                  formId={formId}
                  control={control}
                  name="taskType"
                  label="Make it a task for the investigator (optional)"
                  options={[
                    { id: '', label: 'No task' },
                    ...(types.data ?? []).map((t) => ({ id: t.value, label: t.label })),
                  ]}
                />
                <FormTextField formId={formId} control={control} name="taskDue" type="date" label="Task due by" />
              </>
            )}
          </>
        )}
        {(kind === 'file' || kind === 'disclose') && <Certification formId={formId} control={control} />}
        {problem !== undefined && <ProblemMessage error={problem} action={`Could not ${submitLabel.toLowerCase()}`} />}
        <div className={styles.stepButtons}>
          <Button id={`${formId}-submit`} type="submit" variant="primary" isPending={sending} isDisabled={blocked}>
            {submitLabel}
          </Button>
          <Button onPress={onCancel} isDisabled={sending}>
            Cancel
          </Button>
        </div>
      </Form>
    </FormFrame>
  );
}

/** After a filing changes: its list, and the case (its status, the To file queue, the counts). */
async function afterFilingChange(queryClient: ReturnType<typeof useQueryClient>, caseId: string) {
  await queryClient.invalidateQueries({ queryKey: caseKeys.filings(caseId) });
  await afterCaseChange(queryClient, caseId, true);
}

const toOption = (c: CodeLabel) => ({ id: c.code, label: c.label });

function Choice<T extends Record<string, unknown>>({
  formId,
  control,
  name,
  label,
  isRequired,
  options,
}: {
  formId: string;
  control: Control<T>;
  name: FieldPath<T>;
  label: string;
  isRequired?: boolean;
  options: { id: string; label: string }[];
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      isRequired={isRequired}
      options={options}
      selectedKey={field.value as string}
      onSelectionChange={(key) => field.onChange(key)}
      error={fieldState.error?.message}
    />
  );
}

function Certification({ formId, control }: { formId: string; control: Control<ActValues> }) {
  const { field, fieldState } = useController({ name: 'certified', control });
  const ref = useRef<HTMLLabelElement>(null);
  return (
    <div className={styles.certification}>
      <CheckboxField
        id={fieldId(formId, 'certified')}
        inputRef={ref}
        isSelected={field.value}
        onChange={field.onChange}
        isRequired
        isInvalid={Boolean(fieldState.error)}
        label={certificationText}
      />
      {fieldState.error && <p className={styles.warn}>{fieldState.error.message}</p>}
    </div>
  );
}

function AcceptedCharges({ control, formId }: { control: Control<ActValues>; formId: string }) {
  const { fields, update } = useFieldArray({ control, name: 'accepted' });
  const values = useWatch({ control, name: 'accepted' });
  return (
    <fieldset className={styles.chargeFieldset} id={fieldId(formId, 'accepted')}>
      <legend>Charges as accepted</legend>
      {fields.map((c, i) => (
        <CheckboxField
          key={c.id}
          isSelected={values[i]?.keep ?? true}
          onChange={(keep: boolean) => update(i, { ...c, keep })}
          label={`${c.label}${c.counts === 1 ? '' : ` (${c.counts} counts)`}`}
        />
      ))}
    </fieldset>
  );
}
