// Recording the pseudonym a victim chose (D13; Texas: CCP ch. 58). The bases are the agency's state's, as the
// workbench read gives them; the server refuses an offender's role, a pseudonym that is or contains the person's name,
// and a second one in force. Once recorded, every copy shows the pseudonym in place of the name.
import { useState } from 'react';
import { zodResolver } from '@hookform/resolvers/zod';
import { useController, useForm, useWatch } from 'react-hook-form';
import { z } from 'zod';
import { Button } from '../../components/Button';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SelectField } from '../../components/fields';
import { applyServerErrors, ErrorSummary, fieldId, Form, FormTextField, serverFieldKey } from '../../components/form';
import styles from './release.module.css';
import { useReportUnsaved } from '../../components/useUnsavedGuard';

const schema = z
  .object({
    // VictimPseudonyms.PseudonymMaxLength.
    pseudonym: z.string().trim().min(1, 'Enter the pseudonym the victim chose.').max(100, 'At most 100 characters.'),
    basis: z.string().min(1, 'Choose the law it rests on.'),
    // VictimPseudonyms.CitationMaxLength.
    basisCitation: z.string().trim().max(200, 'At most 200 characters.'),
    formReceivedOn: z.string().regex(/^\d{4}-\d{2}-\d{2}$/, 'Enter the day the form arrived.'),
  })
  .refine((v) => v.basis !== 'StateLaw' || v.basisCitation !== '', {
    path: ['basisCitation'],
    message: 'Cite the law.',
  });

type Values = z.infer<typeof schema>;

const labels: Record<keyof Values, string> = {
  pseudonym: 'Pseudonym',
  basis: 'Law it rests on',
  basisCitation: 'Citation',
  formReceivedOn: 'Form received on',
};

export function PseudonymDialog({
  personLabel,
  bases,
  today,
  onSend,
  onClose,
}: {
  personLabel: string;
  bases: { code: string; label: string }[];
  today: string;
  onSend: (body: {
    pseudonym: string;
    basis: string;
    formReceivedOn: string;
    basisCitation?: string;
  }) => Promise<unknown>;
  onClose: () => void;
}) {
  const formId = 'release-pseudonym';
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      pseudonym: '',
      basis: bases.length === 1 ? (bases[0]?.code ?? '') : '',
      basisCitation: '',
      formReceivedOn: today,
    },
    shouldFocusError: false,
  });
  // Typed input counts as unsaved (classic B0, D17), with no prompt on leaving: the dialog never had one.
  useReportUnsaved(form.formState.isDirty);
  const basis = useController({ name: 'basis', control: form.control });
  const chosen = useWatch({ control: form.control, name: 'basis' });
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const submit = form.handleSubmit(async (v) => {
    setProblem(undefined);
    setUnplaced([]);
    try {
      await onSend({
        pseudonym: v.pseudonym,
        basis: v.basis,
        formReceivedOn: v.formReceivedOn,
        basisCitation: v.basis === 'StateLaw' ? v.basisCitation : undefined,
      });
      onClose();
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, (name) =>
        (Object.keys(labels) as (keyof Values)[]).find((k) => k.toLowerCase() === serverFieldKey(name)),
      );
      if (handled) setUnplaced(rest);
      else setProblem(e);
    }
  });
  return (
    <FormDialog isOpen title={`Record a pseudonym for ${personLabel}`} onCancel={onClose}>
      <Form id={formId} label="Record a pseudonym" onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
        <ErrorSummary
          formId={formId}
          errors={form.formState.errors}
          labels={labels}
          other={unplaced}
          submitCount={form.formState.submitCount}
        />
        {problem !== undefined && <ProblemMessage error={problem} action="Could not record the pseudonym" />}
        <p className={styles.note}>
          Only for a person on the report who is not an offender (a victim, reporting party, witness, parent or
          guardian, owner, driver, passenger, deceased or missing person) and who chose one on the form the law
          provides. Every copy that leaves shows the pseudonym in place of the name; screens inside the agency show
          both.
        </p>
        <FormTextField
          formId={formId}
          name="pseudonym"
          control={form.control}
          label="Pseudonym"
          description="Initials or a fictitious name. It may not be or contain any name the person is recorded under."
          isRequired
          maxLength={100}
          autoComplete="off"
        />
        <SelectField
          id={fieldId(formId, 'basis')}
          label="Law it rests on"
          isRequired
          options={bases.map((b) => ({ id: b.code, label: b.label }))}
          selectedKey={basis.field.value || undefined}
          onSelectionChange={basis.field.onChange}
          error={basis.fieldState.error?.message}
          placeholder="Choose…"
        />
        {chosen === 'StateLaw' && (
          <FormTextField
            formId={formId}
            name="basisCitation"
            control={form.control}
            label="Citation"
            isRequired
            maxLength={200}
          />
        )}
        <FormTextField
          formId={formId}
          name="formReceivedOn"
          control={form.control}
          label="Form received on"
          type="date"
          isRequired
        />
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
            Record the pseudonym
          </Button>
          <Button variant="quiet" onPress={onClose}>
            Cancel
          </Button>
        </div>
      </Form>
    </FormDialog>
  );
}
