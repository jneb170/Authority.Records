// The filing forms (Documents/specs/web-cases.md, "Filings"; CaseFilingsSection.razor): start a filing or edit a
// draft (defendant, arrest, custody, office, charges from the catalog, the packet checklist), file it with the
// certification, disclose what the prosecutor has not received, record the prosecutor's decision and number, discard a
// draft and refile a returned filing. The server decides each (who may, what the agency's checklist mode requires, the
// statutory statement printed on the packet) and its refusal is shown as it words it.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { zodResolver } from '@hookform/resolvers/zod';
import {
  useController,
  useFieldArray,
  useForm,
  useWatch,
  type Control,
  type FieldErrors,
  type FieldPath,
  type FieldValues,
} from 'react-hook-form';
import { z } from 'zod';
import { Button } from '../../components/Button';
import { picklistQuery } from '../../api/lookups';
import { ChargePicker, chargeSummary } from '../../components/ChargePicker';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField, SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { claimFocus } from '../../layout/focusHeading';
import { toLocalInput, utcInstant } from '../../time/zonedTime';
import { arrestCustodyQuery, type ArrestCustodyRecord } from '../arrests/api';
import { filingRoutes, type CaseDetail, type CaseFiling, type CaseFilings } from './api';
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
import {
  arrested,
  arrestLabel,
  canGoWith,
  defendantOf,
  defendantOptions,
  defendantSent,
  onlyKnownBy,
  ownDefendant,
  shownName,
} from './filingDefendants';
import { filesText, neverSent, sentence, someoneElseDownloads } from './filingFiles';
import { addDays } from './performedAt';
import styles from './caseScreen.module.css';

export type FilingFormKind = 'start' | 'edit' | 'refile' | 'file' | 'disclose' | 'decide' | 'caseNumber';

/**
 * The certification each filing and disclosure carries. It cites no statute: which law requires the statement, and
 * which defines the disclosure duty, depend on the agency's state, and the screen does not know them yet (API gap 2).
 * The packet the server prints carries the statement with the state's citations, and the same exceptions: what no packet
 * holds, and what of this filing stays behind, in the server's words. A later disclosure's statement is only of what is
 * sent with it, so it has none (CaseDisclosableSet.SinceFiling: the printed one says "discovered or acquired after" the
 * filing alone where that is true of every item).
 */
export const certificationText = (
  kind: 'file' | 'disclose',
  { notSent, number }: Pick<CaseFiling, 'notSent' | 'number'>,
) =>
  kind === 'file'
    ? "I have knowledge of this case and acknowledge that everything in the agency's possession that is required to be disclosed is being given to the prosecutor, " +
      `except the following, which is not in this packet: ${[neverSent, ...notSent].join('; ')}.`
    : 'I have knowledge of this case and acknowledge that what is sent with this disclosure was discovered, acquired or changed by the agency ' +
      `after filing ${number}, or was not in an earlier disclosure, and is being given to the prosecutor.`;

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
      if (v.decision === 'Returned' && v.taskType && !v.taskDue)
        ctx.addIssue({ code: 'custom', path: ['taskDue'], message: 'Choose when the task is due.' });
    });
export type ActValues = z.infer<ReturnType<typeof actSchema>>;

/** The validators' property names, on the forms' fields. */
const detailsFields: Record<string, FieldPath<DetailsValues>> = {
  defendantnameid: 'defendant',
  custodystatus: 'custody',
  prosecutorofficeid: 'office',
  charges: 'charges',
};
/** A checklist note is named by its place in the list sent (`Checklist[2].Note`), which is the form's own order. */
function detailsField(serverName: string): FieldPath<DetailsValues> | undefined {
  const note = /^checklist\[(\d+)\]\.note$/i.exec(serverName);
  return note ? `checklist.${Number(note[1])}.note` : detailsFields[serverFieldKey(serverName)];
}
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
  if (!filing) {
    // A new filing starts from the likely defendant and their arrest, with its charges (CaseFilingsSection.StartNew).
    const likely = data.defendants?.find((d) => d.isLikelyDefendant);
    // With nobody else likely, from an arrestee the user may not see by name, who is offered by their arrest only.
    const arrest = data.arrests?.find((a) => (likely ? a.nameId === likely.nameId : a.nameWithheld));
    return {
      defendant: likely?.nameId ?? (arrest && arrested(arrest)) ?? '',
      arrest: arrest?.arrestId ?? '',
      custody: arrest ? 'InCustody' : 'AtLargeNoWarrant',
      office: data.offices.length === 1 ? (data.offices[0]?.id ?? '') : '',
      charges: (arrest?.charges ?? []).map((c) => ({
        chargeId: c.chargeId,
        label: chargeLabel(c),
        counts: String(c.counts),
      })),
      checklist: [],
    };
  }
  return {
    defendant: defendantOf(filing),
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

/**
 * What the arrest's custody record says of "Custody now" on a new filing (arrest to court PR 4): in custody while the agency
 * holds the person. Released, or never held: the record does not say which of the rest it is (on bond, at large), so the
 * question is left to be answered, with what the record does say. Undefined while nobody has said where they went.
 */
export function custodyFromArrest(
  record: ArrestCustodyRecord,
): { custody: string; says: string | undefined } | undefined {
  if (record.atFiling) return { custody: record.atFiling, says: undefined };
  const answer = record.answers.find((a) => a.code === record.answer);
  if (!answer) return undefined;
  // Only a person the agency held is let go later: for the rest, when it was is part of the answer.
  const letGo = record.releasedAt && answer.fields.includes('release-method');
  return {
    custody: '',
    says: `The arrest's custody record says: ${answer.label}${letGo ? ', then released' : ''}.`,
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
  const defendant = useWatch({ control, name: 'defendant' });
  const arrestId = useWatch({ control, name: 'arrest' });
  // A new filing starts "Custody now" from the arrest's custody record, until the user answers it; a draft and a refile
  // keep what they say. A record that cannot be read leaves the form as it was.
  const custodyRecord = useQuery({ ...arrestCustodyQuery(arrestId), enabled: kind === 'start' && Boolean(arrestId) });
  const recorded =
    kind === 'start' && arrestId && custodyRecord.data ? custodyFromArrest(custodyRecord.data) : undefined;
  const custodyAnswered = useRef(false);
  const [ownStart] = useState(() => form.getValues('custody'));
  const startCustody = recorded?.custody ?? ownStart;
  useEffect(() => {
    if (kind === 'start' && !custodyAnswered.current) setValue('custody', startCustody);
  }, [kind, startCustody, setValue]);
  // Asks before leaving, but not while sending; counts as unsaved until saved, sending included (classic B0, D17).
  const asks = formState.isDirty && !sending;
  const guard = useUnsavedGuard(formState.isDirty, { shouldBlock: () => asks, beforeUnload: () => asks });
  // The arrests of the chosen defendant, and those of no one on the list (CaseFilingsSection.DetailsForm).
  const arrests = data.arrests?.filter((a) => canGoWith(a, defendant, filing, kind === 'edit'));
  const defendants = defendantOptions(data, filing, kind === 'edit');

  const chooseDefendant = (chosenDefendant: string) => {
    const known = onlyKnownBy(chosenDefendant);
    if (known) {
      chooseArrest(known);
      return;
    }
    setValue('defendant', chosenDefendant, { shouldDirty: true, shouldValidate: formState.isSubmitted });
    // An arrest of someone else no longer fits (CaseFilingsSection.DefendantChanged).
    const arrest = data.arrests?.find((a) => a.arrestId === form.getValues('arrest'));
    if (arrest && !canGoWith(arrest, chosenDefendant, filing, kind === 'edit'))
      setValue('arrest', '', { shouldDirty: true });
  };
  const chooseArrest = (id: string) => {
    setValue('arrest', id, { shouldDirty: true });
    // Choosing an arrest names its arrestee and, when no charge is listed yet, starts from its charges.
    const arrest = data.arrests?.find((a) => a.arrestId === id);
    if (!arrest) return;
    const person = arrested(arrest);
    // The filing's own defendant, not shown by name, stays with an arrest that can be theirs.
    const stays =
      form.getValues('defendant') === ownDefendant && canGoWith(arrest, ownDefendant, filing, kind === 'edit');
    if (person && !stays) setValue('defendant', person, { shouldDirty: true, shouldValidate: formState.isSubmitted });
    if (form.getValues('charges').length === 0 && arrest.charges.length > 0)
      setValue(
        'charges',
        arrest.charges.map((c) => ({ chargeId: c.chargeId, label: chargeLabel(c), counts: String(c.counts) })),
        { shouldDirty: true },
      );
  };

  const submit = handleSubmit(async (v) => {
    setProblem(undefined);
    setUnplaced([]);
    setSending(true);
    const body = {
      defendantNameId: defendantSent(v.defendant),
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
      const placed = applyServerErrors(e, form, detailsField);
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
        errors={flatErrors(formState.errors)}
        labels={{
          defendant: 'Defendant',
          custody: 'Custody now',
          office: "Prosecutor's office",
          charges: 'Charges',
          ...Object.fromEntries(chosen.map((c, i) => [`charges.${i}.counts`, `Counts, ${shortName(c.label)}`])),
          ...Object.fromEntries(checklist.fields.map((c, i) => [`checklist.${i}.note`, `Note, ${c.label}`])),
        }}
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
          onChoose={chooseDefendant}
          options={defendants}
          description={
            kind === 'edit' && filing?.nameWithheld
              ? 'This person is a victim who has a pseudonym. Only a user who may see their name can choose another defendant.'
              : data.defendants && defendants.length === 0
                ? "Add the suspect to the incident's people, or link the arrest, to name the defendant."
                : undefined
          }
        />
        {/* Null for a reader who cannot read arrests: no field, never an empty one. */}
        {arrests && (
          <SelectField
            id={fieldId(formId, 'arrest')}
            label="Arrest (optional)"
            options={[
              // Someone known only by their arrest is named by it, so it stays.
              ...(onlyKnownBy(defendant) ? [] : [{ id: '', label: 'None' }]),
              ...arrests.map((a) => ({
                id: a.arrestId,
                label: `${arrestLabel(a)}${a.name ? ` – ${shownName(a.name, a.pseudonym, a.nameWithheld)}` : ''}`,
              })),
            ]}
            selectedKey={arrestId}
            onSelectionChange={chooseArrest}
            description="Choosing one names its arrestee and, with no charge listed yet, starts from its charges."
          />
        )}
        <Choice
          formId={formId}
          control={control}
          name="custody"
          label="Custody now"
          isRequired
          options={custodyStatuses.map(toOption)}
          onChoose={(custody) => {
            custodyAnswered.current = true;
            setValue('custody', custody, { shouldDirty: true, shouldValidate: formState.isSubmitted });
          }}
          description={recorded?.says}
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
                    label={`Counts, ${shortName(c.label)}`}
                    maxLength={2}
                  />
                  <Button aria-label={`Remove ${shortName(c.label)}`} onPress={() => charges.remove(i)}>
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
                label: [c.offenseName, chargeSummary({ ...c, statuteCitation: c.statuteLabel || c.statuteCitation })]
                  .filter(Boolean)
                  .join(' · '),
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
      <UnsavedDialog guard={guard} />
    </FormFrame>
  );
}

function ActForm(props: FilingFormProps) {
  // The decision's task type defaults to one of the agency's own (CaseFilingsSection.StartDecision): wait for them.
  const types = useQuery({ ...picklistQuery('CaseActivityType'), enabled: props.kind === 'decide' });
  if (props.kind === 'decide' && !types.data && !types.error)
    return (
      <p className={styles.muted} aria-busy="true">
        Loading…
      </p>
    );
  const list = types.data ?? [];
  const taskType = list.find((t) => t.value === 'ProsecutorConference')?.value ?? list[0]?.value ?? '';
  return <ActFormBody {...props} types={list} taskType={taskType} typesFailed={Boolean(types.error)} />;
}

function ActFormBody({
  kind,
  caseId,
  detail,
  data,
  filing,
  ctx,
  onCancel,
  onDone,
  types,
  taskType,
  typesFailed,
}: FilingFormProps & { types: { value: string; label: string }[]; taskType: string; typesFailed: boolean }) {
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
      taskType,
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
  // Asks before leaving, but not while sending; counts as unsaved until saved, sending included (classic B0, D17).
  const asks = formState.isDirty && !sending;
  const guard = useUnsavedGuard(formState.isDirty, { shouldBlock: () => asks, beforeUnload: () => asks });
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
          // The charges as accepted, as the classic form sends them: those kept and any added.
          acceptedCharges:
            v.decision === 'Accepted' ? kept.map((c) => ({ chargeId: c.chargeId, counts: c.counts })) : null,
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
    file: `Sends the packet: the cover sheet, the charges, the people on the report, ${filing.disclosableCount} ${filing.disclosableCount === 1 ? 'narrative, log entry or file' : 'narratives, log entries and files'} (struck entries, and the narratives and files of the defendant's arrests, included), the checklist and your disclosure statement. The case moves to Pending: prosecution.`,
    disclose: `Sends the ${filing.undisclosed.length} ${filing.undisclosed.length === 1 ? 'item' : 'items'} not yet disclosed as disclosure ${filing.disclosures.length + 1}. Everything on the case, its report and the defendant's arrests not yet disclosed goes, but for what is named below.`,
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
        errors={flatErrors(formState.errors)}
        labels={{
          method: 'Sent by',
          caseNumber: "Prosecutor's number",
          certified: 'Certification',
          decision: 'Decision',
          declineReason: 'Why declined',
          note: 'Note',
          accepted: 'Charges as accepted',
          taskType: 'Task',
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
      {(kind === 'file' || kind === 'disclose') && filing.withheldFileCount > 0 && (
        <StatusMessage
          kind="warning"
          title={`${filesText(filing.withheldFileCount)} on this case may name a protected victim`}
        >
          {kind === 'file'
            ? `${filing.withheldFileCount === 1 ? 'It goes' : 'They go'} to the prosecutor like the rest`
            : 'What the prosecutor has not had goes like the rest'}
          , and your copy of the packet leaves {filing.withheldFileCount === 1 ? 'it' : 'them'} out.{' '}
          {someoneElseDownloads}
        </StatusMessage>
      )}
      {(kind === 'file' || kind === 'disclose') && (
        <StatusMessage
          kind={filing.notSent.length > 0 ? 'warning' : 'info'}
          title={filing.notSent.length > 0 ? 'Not everything goes with the packet' : 'What the packet does not hold'}
        >
          {sentence(
            [...filing.notSent.map((left) => left.replace('that I cannot', 'that you cannot')), neverSent].join('; '),
          )}
          . The cover tells the prosecutor to ask for it, and you do not certify that it was given. If any of it must be
          disclosed, send it yourself.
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
            {decision === 'Accepted' && (
              <AcceptedCharges control={control} formId={formId} effectiveOn={offenseDate(detail, ctx.zone)} />
            )}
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
                  options={[{ id: '', label: 'No task' }, ...types.map((t) => ({ id: t.value, label: t.label }))]}
                  description={
                    typesFailed
                      ? "Your agency's activity types could not be loaded: the decision can be recorded without a task."
                      : undefined
                  }
                />
                <FormTextField formId={formId} control={control} name="taskDue" type="date" label="Task due by" />
              </>
            )}
          </>
        )}
        {(kind === 'file' || kind === 'disclose') && (
          <Certification formId={formId} control={control} kind={kind} filing={filing} />
        )}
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
      <UnsavedDialog guard={guard} />
    </FormFrame>
  );
}

/** After a filing changes: the case with its filings (afterCaseChange), the To file queue and the counts. */
export async function afterFilingChange(queryClient: ReturnType<typeof useQueryClient>, caseId: string) {
  await afterCaseChange(queryClient, caseId, true);
}

/** "Burglary of a habitation", from a charge's label. */
const shortName = (label: string) => label.split(' · ')[0] ?? label;

/**
 * The form's errors with those inside its lists (a charge's counts, a checklist note) brought up by their paths, so
 * the error summary lists and links them too: it lists only the errors at the top level.
 */
export function flatErrors<T extends FieldValues>(errors: FieldErrors<T>): FieldErrors<T> {
  const flat: Record<string, { message: string }> = {};
  const walk = (value: unknown, path: string) => {
    if (!value || typeof value !== 'object') return;
    const e = value as { message?: unknown; root?: { message?: unknown } };
    if (typeof e.message === 'string' && e.message) {
      flat[path] = { message: e.message };
      return;
    }
    if (typeof e.root?.message === 'string' && e.root.message) flat[path] = { message: e.root.message };
    for (const [key, child] of Object.entries(value))
      if (key !== 'root' && key !== 'ref') walk(child, `${path}.${key}`);
  };
  for (const [key, value] of Object.entries(errors)) walk(value, key);
  return flat as FieldErrors<T>;
}

function UnsavedDialog({ guard }: { guard: ReturnType<typeof useUnsavedGuard> }) {
  if (guard.status !== 'blocked') return null;
  return (
    <ConfirmDialog
      isOpen
      title="Leave without saving?"
      confirmLabel="Leave"
      cancelLabel="Stay"
      onConfirm={() => guard.proceed()}
      onCancel={() => guard.reset()}
    >
      What you entered in the filing form has not been sent.
    </ConfirmDialog>
  );
}

const toOption = (c: CodeLabel) => ({ id: c.code, label: c.label });

function Choice<T extends Record<string, unknown>>({
  formId,
  control,
  name,
  label,
  isRequired,
  options,
  onChoose,
  description,
}: {
  formId: string;
  control: Control<T>;
  name: FieldPath<T>;
  label: string;
  isRequired?: boolean;
  options: { id: string; label: string }[];
  /** In place of setting the field alone, when choosing changes other fields too. */
  onChoose?: (key: string) => void;
  description?: string | undefined;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      isRequired={isRequired}
      options={options}
      selectedKey={field.value as string}
      onSelectionChange={(key) => (onChoose ? onChoose(key) : field.onChange(key))}
      error={fieldState.error?.message}
      description={description}
    />
  );
}

function Certification({
  formId,
  control,
  kind,
  filing,
}: {
  formId: string;
  control: Control<ActValues>;
  kind: 'file' | 'disclose';
  filing: Pick<CaseFiling, 'notSent' | 'number'>;
}) {
  const { field, fieldState } = useController({ name: 'certified', control });
  return (
    <div className={styles.certification}>
      <CheckboxField
        id={fieldId(formId, 'certified')}
        isSelected={field.value}
        onChange={field.onChange}
        isRequired
        error={fieldState.error?.message}
        label={certificationText(kind, filing)}
      />
    </div>
  );
}

function AcceptedCharges({
  control,
  formId,
  effectiveOn,
}: {
  control: Control<ActValues>;
  formId: string;
  effectiveOn: string | undefined;
}) {
  const { fields, append } = useFieldArray({ control, name: 'accepted' });
  const values = useWatch({ control, name: 'accepted' });
  const { fieldState } = useController({ control, name: 'accepted' });
  const error = fieldState.error?.message ?? fieldState.error?.root?.message;
  return (
    <fieldset className={styles.chargeFieldset} aria-describedby={error ? `${formId}-accepted-error` : undefined}>
      <legend>Charges as accepted</legend>
      {fields.map((c, i) => (
        <AcceptedCharge key={c.id} control={control} index={i} label={c.label} counts={c.counts} />
      ))}
      {/* A prosecutor may accept a lesser or other charge (CaseFilingsSection, "Add accepted charge"). */}
      <ChargePicker
        id={fieldId(formId, 'accepted')}
        label="Add an accepted charge"
        effectiveOn={effectiveOn}
        isChosen={(id) => values.some((c) => c.chargeId === id)}
        onChoose={(c) => {
          if (values.some((x) => x.chargeId === c.id)) return;
          append({
            chargeId: c.id,
            label: [c.offenseName, chargeSummary({ ...c, statuteCitation: c.statuteLabel || c.statuteCitation })]
              .filter(Boolean)
              .join(' · '),
            counts: 1,
            keep: true,
          });
        }}
      />
      {error && (
        <p id={`${formId}-accepted-error`} className={styles.warn}>
          {error}
        </p>
      )}
    </fieldset>
  );
}

/** One charge as accepted: its own field, so ticking it keeps the row (and the keyboard focus) in place. */
function AcceptedCharge({
  control,
  index,
  label,
  counts,
}: {
  control: Control<ActValues>;
  index: number;
  label: string;
  counts: number;
}) {
  const { field } = useController({ control, name: `accepted.${index}.keep` });
  return (
    <CheckboxField
      isSelected={field.value}
      onChange={field.onChange}
      label={`${label}${counts === 1 ? '' : ` (${counts} counts)`}`}
    />
  );
}
