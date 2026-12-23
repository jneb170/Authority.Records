// The shell every small evidence form of PR 10b shares (holds, and the steps of a disposition request): its heading, which takes the
// focus as it opens in place of the button that opened it, the summary of what is wrong, the server's refusal as it words it, and
// the buttons. A refused batch names each item with why (D9).
import { useEffect, useRef, type FormEvent, type ReactNode } from 'react';
import { Button } from '../../components/Button';
import { ErrorSummary, Form } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { batchRefusals } from './api';
import { asFieldErrors } from './formErrors';
import type { useFormSend } from './useFormSend';
import styles from './evidence.module.css';

export function StepForm({
  formId,
  title,
  intro,
  form,
  labels,
  submitLabel,
  failure,
  danger = false,
  onSubmit,
  onCancel,
  children,
}: {
  formId: string;
  title: string;
  intro?: ReactNode;
  form: ReturnType<typeof useFormSend>;
  /** The fields' names in the summary. */
  labels: Record<string, string>;
  submitLabel: string;
  /** What did not happen, when the server refuses it. */
  failure: string;
  danger?: boolean;
  onSubmit: () => void;
  onCancel: () => void;
  children?: ReactNode;
}) {
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => heading.current?.focus(), []);
  const refusals = batchRefusals(form.problem);
  return (
    <Form
      id={formId}
      label={title}
      onSubmit={(e: FormEvent) => {
        e.preventDefault();
        onSubmit();
      }}
      className={`${styles.subform} ${styles.actForm}`}
    >
      <h3 ref={heading} tabIndex={-1} className={styles.subformTitle}>
        {title}
      </h3>
      {intro && <p className={styles.muted}>{intro}</p>}
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(form.errors)}
        labels={labels}
        other={form.other}
        submitCount={form.submitCount}
      />
      {refusals ? (
        <StatusMessage kind="error" title={failure} dismissible onDismiss={form.dismiss}>
          <ul>
            {refusals.map((r) => (
              <li key={`${r.item}|${r.code}`}>
                <span className={styles.mono}>{r.item}</span>: {r.message}
              </li>
            ))}
          </ul>
        </StatusMessage>
      ) : (
        form.problem !== undefined && <ProblemMessage error={form.problem} action={failure} onDismiss={form.dismiss} />
      )}
      {children}
      <div className={styles.formActions}>
        <Button type="submit" variant={danger ? 'danger' : 'primary'} isDisabled={form.busy} isPending={form.busy}>
          {submitLabel}
        </Button>
        <Button variant="quiet" onPress={onCancel} isDisabled={form.busy}>
          Close
        </Button>
      </div>
    </Form>
  );
}
