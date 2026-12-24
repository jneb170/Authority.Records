// A change of why an item is held, its category or its retention class (roadmap 1.11, D2): a custodian asks for it with the reason,
// and nothing changes until someone else who may approve dispositions confirms it, or declines it with why. The class decides how
// long the item is kept, so the server raises it by the item's own facts (a firearm stays a firearm). Entering or leaving currency
// or drugs carries the counted amount or the weight that class records; the rest changes only by a recount or a reseal.
import { useId, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import {
  EvidencePicklists,
  answerReclassification,
  evidenceKeys,
  requestReclassification,
  type CustodyEvent,
  type EvidenceItem,
} from './api';
import { checkValues, valuesBody, valuesOf } from './CustodyActForm';
import { personText, valuesText } from './display';
import { useEvidenceLabels } from './EvidenceParts';
import { asFieldErrors, type Errors } from './formErrors';
import {
  classLabel,
  reasonLabels,
  reasons,
  retentionClasses,
  seizureBasisLabels,
  weightUnits,
  type CustodyReason,
  type SeizureBasis,
} from './labels';
import { useFormSend } from './useFormSend';
import styles from './evidence.module.css';

/** Asks to reclassify the item, starting from what it is now. */
export function ReclassifyForm({
  item,
  settings,
  onAsked,
  onCancel,
}: {
  item: EvidenceItem;
  settings: AgencySettings;
  onAsked: () => void;
  onCancel: () => void;
}) {
  const formId = `reclassify-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const categories = useQuery({
    ...picklistQuery(EvidencePicklists.category),
    enabled: hasPermission(user, Permissions.picklistRead),
  });
  const bases = settings.evidenceSeizureBases as SeizureBasis[];
  const values = valuesOf(item);
  const [start] = useState<Record<string, string>>(() => ({
    heldAs: item.custodyReason,
    category: item.categoryCode,
    class: item.retentionClass,
    basis: item.seizureBasis ?? '',
    pawnshop: item.isFromPawnshop === null ? '' : item.isFromPawnshop ? 'yes' : 'no',
    amount: values.amount,
    weight: values.weight,
    unit: values.unit,
    reason: '',
  }));
  const [v, setV] = useState(start);
  const form = useFormSend(
    (key) =>
      ({
        custodyreason: 'heldAs',
        categorycode: 'category',
        retentionclass: 'class',
        seizurebasis: 'basis',
        isfrompawnshop: 'pawnshop',
        currencyamount: 'amount',
        grossweight: 'weight',
        weightunit: 'unit',
        reason: 'reason',
      })[key],
    {
      'evidence.category': 'category',
      'evidence.seizure-basis': 'basis',
      'evidence.pawnshop': 'pawnshop',
      'evidence.reason-required': 'reason',
    },
  );
  const { errors } = form;
  const set = (name: string, value: string) => {
    // Another category starts from the class the agency gives it, which the user may still change.
    setV((prev) => ({ ...prev, [name]: value, ...(name === 'category' ? { class: '' } : {}) }));
    form.clear(name);
  };
  useReportUnsaved(Object.keys(v).some((k) => v[k] !== start[k]));

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const found: Errors = {};
    checkValues({ ...values, ...v }, found);
    if (Object.keys(v).every((k) => k === 'reason' || v[k] === start[k]))
      found.category = 'Nothing is changed yet: choose what should be different.';
    if (!v.reason?.trim()) found.reason = 'Say why it should be reclassified.';
    const asked = valuesBody({ ...values, ...v });
    const changesValues = JSON.stringify(asked) !== JSON.stringify(valuesBody(values));
    const taken = await form.send(found, async () => {
      await requestReclassification(item.id, {
        custodyReason: v.heldAs as CustodyReason,
        categoryCode: v.category ?? '',
        retentionClass: v.class || null,
        seizureBasis: bases.length > 0 && v.basis ? (v.basis as SeizureBasis) : null,
        isFromPawnshop: settings.evidenceRecordsPawnshop && v.pawnshop ? v.pawnshop === 'yes' : null,
        values: changesValues ? asked : null,
        reason: (v.reason ?? '').trim(),
      });
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    });
    if (taken) onAsked();
  };

  const id = (name: string) => fieldId(formId, name);
  const categoryOptions = (categories.data ?? []).map((c) => ({ id: c.value, label: c.label }));
  return (
    <Form id={formId} label="Ask to reclassify" onSubmit={(e) => void submit(e)} className={styles.actForm}>
      <p className={styles.muted}>Nothing changes until someone else, who may approve dispositions, confirms it.</p>
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={{
          heldAs: 'Held as',
          category: 'Category',
          class: 'Retention class',
          basis: 'Seized under',
          pawnshop: 'From a pawnshop',
          amount: 'Amount counted',
          weight: 'Gross weight',
          unit: 'Weight unit',
          reason: 'Reason',
        }}
        other={form.other}
        submitCount={form.submitCount}
      />
      {form.problem !== undefined && (
        <ProblemMessage error={form.problem} action="Nothing was asked for" onDismiss={form.dismiss} />
      )}
      <SelectField
        id={id('heldAs')}
        label="Held as"
        isRequired
        options={reasons.map((r) => ({ id: r, label: reasonLabels[r] }))}
        selectedKey={v.heldAs}
        onSelectionChange={(key) => set('heldAs', key)}
        error={errors.heldAs}
      />
      <SelectField
        id={id('category')}
        label="Category"
        isRequired
        options={
          // The item's own category stays a choice when the agency no longer lists it.
          categoryOptions.some((c) => c.id === item.categoryCode)
            ? categoryOptions
            : [{ id: item.categoryCode, label: item.categoryCode }, ...categoryOptions]
        }
        selectedKey={v.category}
        onSelectionChange={(key) => set('category', key)}
        error={errors.category}
      />
      <SelectField
        id={id('class')}
        label="Retention class"
        help="Decides how long it is kept. A firearm or drugs stay at least in that class, whatever is asked."
        options={[{ id: '', label: 'The category’s own' }, ...retentionClasses]}
        selectedKey={v.class ?? ''}
        onSelectionChange={(key) => set('class', key)}
        error={errors.class}
      />
      {bases.length > 0 && (
        <SelectField
          id={id('basis')}
          label="Seized under"
          help="For a firearm or other weapon: the lawful basis it was seized under."
          options={[
            { id: '', label: 'Not a firearm or other weapon' },
            ...bases.map((b) => ({ id: b, label: seizureBasisLabels[b] ?? b })),
          ]}
          selectedKey={v.basis ?? ''}
          onSelectionChange={(key) => set('basis', key)}
          error={errors.basis}
        />
      )}
      {settings.evidenceRecordsPawnshop && (
        <SelectField
          id={id('pawnshop')}
          label="From a pawnshop"
          help="For an item your agency has recorded as stolen or recovered: whether it came from a pawnshop."
          options={[
            { id: '', label: 'Not recorded as stolen or recovered' },
            { id: 'yes', label: 'Yes, from a pawnshop' },
            { id: 'no', label: 'No' },
          ]}
          selectedKey={v.pawnshop ?? ''}
          onSelectionChange={(key) => set('pawnshop', key)}
          error={errors.pawnshop}
        />
      )}
      <TextField
        id={id('amount')}
        label="Amount counted"
        help="Currency only: enter it when the item becomes currency, and clear it when it stops being currency."
        inputMode="decimal"
        value={v.amount ?? ''}
        onChange={(x) => set('amount', x)}
        maxLength={20}
        error={errors.amount}
      />
      <TextField
        id={id('weight')}
        label="Gross weight"
        help="Drugs only: enter it, with the packaging, when the item becomes drugs, and clear it when it stops being drugs."
        inputMode="decimal"
        value={v.weight ?? ''}
        onChange={(x) => set('weight', x)}
        maxLength={20}
        error={errors.weight}
      />
      {(v.weight ?? '').trim() !== '' && (
        <SelectField
          id={id('unit')}
          label="Weight unit"
          isRequired
          options={weightUnits}
          selectedKey={v.unit || undefined}
          onSelectionChange={(key) => set('unit', key)}
          placeholder="Choose the unit"
          error={errors.unit}
        />
      )}
      <TextField
        id={id('reason')}
        label="Reason"
        isRequired
        multiline
        rows={2}
        value={v.reason ?? ''}
        onChange={(x) => set('reason', x)}
        maxLength={500}
        error={errors.reason}
      />
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={form.busy} isPending={form.busy}>
          Ask to reclassify it
        </Button>
        <Button variant="quiet" onPress={onCancel} isDisabled={form.busy}>
          Cancel
        </Button>
      </div>
    </Form>
  );
}

/** What a reclassification would change, in words: each part that differs, before and after. */
export function useChangeText() {
  const labels = useEvidenceLabels();
  return (request: CustodyEvent): string[] => {
    const before = request.oldClassification;
    const after = request.newClassification;
    if (!before || !after) return [];
    const yesNo = (x: boolean | null) => (x === null ? 'not recorded' : x ? 'yes' : 'no');
    const basis = (b: SeizureBasis | null) => (b ? seizureBasisLabels[b] : 'none');
    const parts: [string, string, string][] = [
      [
        'Held as',
        reasonLabels[before.custodyReason as CustodyReason],
        reasonLabels[after.custodyReason as CustodyReason],
      ],
      ['Category', labels.category(before.categoryCode), labels.category(after.categoryCode)],
      ['Retention class', classLabel(before.retentionClass), classLabel(after.retentionClass)],
      ['Seized under', basis(before.seizureBasis), basis(after.seizureBasis)],
      ['From a pawnshop', yesNo(before.isFromPawnshop), yesNo(after.isFromPawnshop)],
      ...(request.oldValues && request.newValues
        ? ([
            [
              'Values',
              valuesText(request.oldValues, labels.packaging),
              valuesText(request.newValues, labels.packaging),
            ],
          ] as [string, string, string][])
        : []),
    ];
    return parts.filter(([, was, is]) => was !== is).map(([name, was, is]) => `${name}: ${was}, to become ${is}`);
  };
}

/** Someone other than whoever asked confirms the reclassification, or declines it with the reason. */
export function AnswerReclassification({
  item,
  request,
  onAnswered,
}: {
  item: EvidenceItem;
  request: CustodyEvent;
  onAnswered: (confirmed: boolean) => void;
}) {
  const formId = `answer-reclassify-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const changeText = useChangeText();
  const [reason, setReason] = useState('');
  const form = useFormSend((key) => (key === 'reason' ? 'reason' : undefined), {
    'evidence.reason-required': 'reason',
  });
  useReportUnsaved(reason.trim() !== '');
  const answer = async (confirm: boolean) => {
    const found: Errors = !confirm && !reason.trim() ? { reason: 'Say why the reclassification is declined.' } : {};
    const taken = await form.send(found, async () => {
      await answerReclassification(item.id, request.id, confirm, reason.trim() || null);
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    });
    if (taken) onAnswered(confirm);
  };
  return (
    <Form
      id={formId}
      label="Answer the reclassification"
      onSubmit={(e) => {
        e.preventDefault();
        void answer(true);
      }}
      className={styles.actForm}
    >
      <h3 className={styles.subformTitle}>Reclassification asked for</h3>
      <p>
        {personText(request.recordedByName, request.recordedByNumber)} asked for this change. It decides how long the
        item is kept and what may be done with it.
      </p>
      <ul>
        {changeText(request).map((line) => (
          <li key={line}>{line}</li>
        ))}
      </ul>
      {request.reason && <p className={styles.prewrap}>Reason: {request.reason}</p>}
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(form.errors)}
        labels={{ reason: 'Reason' }}
        other={form.other}
        submitCount={form.submitCount}
      />
      {form.problem !== undefined && (
        <ProblemMessage error={form.problem} action="Nothing was recorded" onDismiss={form.dismiss} />
      )}
      <TextField
        id={fieldId(formId, 'reason')}
        label="Reason"
        description="Needed to decline it."
        multiline
        rows={2}
        value={reason}
        onChange={(x) => {
          setReason(x);
          form.clear('reason');
        }}
        maxLength={500}
        error={form.errors.reason}
      />
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={form.busy} isPending={form.busy}>
          Confirm the change
        </Button>
        <Button onPress={() => void answer(false)} isDisabled={form.busy}>
          Decline it
        </Button>
      </div>
    </Form>
  );
}
