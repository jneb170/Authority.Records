// Asking to end the custody of evidence, or to keep it (roadmap 1.11, D14 and D16; PR 10b): the items, by scanning their tags, what
// should become of them, and what that kind asks for. Nothing happens to the items yet: the request is signed off and approved by
// others first. Whom a return goes back to is always chosen here, so it is said before the request is sent.
import { useEffect, useId, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField } from '../../components/fields';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { todayIn } from './actTime';
import { batchRefusals, evidenceKeys } from './api';
import { requestDisposition } from './dispositionApi';
import { checkTerms, termsBody, termsCodeFields, termsFieldFor, termsLabels } from './dispositionTerms';
import { DispositionTermsFields, fieldsShown } from './DispositionTermsFields';
import { EvidencePrintPointer } from './EvidenceParts';
import { asFieldErrors } from './formErrors';
import { dispositionKindLabels, type DispositionKind } from './labels';
import { TagList, textLeftIn } from './TagList';
import { useFormSend } from './useFormSend';
import { useFormValues } from './useFormValues';
import styles from './evidence.module.css';

/** What each kind does, said once it is chosen. */
const kindHelp: Record<DispositionKind, string> = {
  ReturnToOwner: 'The items go back to a person or an organization, who shows identification.',
  Destroy: 'The items are destroyed. Your agency may ask for a second person who watches it.',
  Sale: 'The items are sold, as the law lets the agency sell them.',
  DeliverForDisposition: 'The items go to the officer of the city or county who disposes of them.',
  ConvertToAgencyUse: 'The agency keeps the items for its own use.',
  TransferPermanently: 'The items go to another agency, a court, a laboratory or a prosecutor, for good.',
  KeptByParty: 'A court or a crime laboratory that has the items keeps them.',
  WriteOff: 'The items were confirmed missing and are not expected back. One that turns up can still be found.',
  Retain: 'The items stay, and are looked at again on the day you give.',
};

export function NewDispositionScreen({ tag }: { tag?: string | undefined }) {
  const { data: settings, error } = useAgencySettings();
  useEffect(() => {
    document.title = 'New disposition request — Authority Records';
  }, []);
  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="New disposition request"
        meta="Nothing happens to the items until others have signed it off and approved it"
        actions={
          <Link className={styles.secondaryLink} to="/evidence/dispositions" search={{}}>
            All requests
          </Link>
        }
      />
      {error ? (
        <ProblemMessage error={error} action="Could not load your agency's settings" />
      ) : settings ? (
        <RequestForm settings={settings} tag={tag} />
      ) : (
        <p aria-busy="true">Loading your agency’s settings…</p>
      )}
    </>
  );
}

function RequestForm({ settings, tag }: { settings: AgencySettings; tag: string | undefined }) {
  const formId = `request-${useId().replace(/:/g, '')}`;
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const form = useFormSend(termsFieldFor, termsCodeFields);
  const values = useFormValues({}, form.clear);
  const [tags, setTags] = useState<string[]>(tag ? [tag.toUpperCase()] : []);
  const sent = useRef(false);
  const unsaved = values.changed || tags.length > (tag ? 1 : 0);
  const blocker = useUnsavedGuard(unsaved, { shouldBlock: () => unsaved && !sent.current });
  const kind = values.v('kind') as DispositionKind | '';
  const id = (name: string) => fieldId(formId, name);
  const refusals = batchRefusals(form.problem);

  const submit = async () => {
    const fields = kind ? fieldsShown(kind, values, settings, user) : new Set<string>();
    const found = kind
      ? checkTerms(kind, fields, values.v, todayIn(settings.timeZoneId))
      : { kind: 'Choose what should become of the items.' };
    const left = textLeftIn(id('tags'));
    if (left) found.tags = left;
    else if (tags.length === 0) found.tags = 'Scan or type at least one tag.';
    const took = await form.send(found, async () => {
      const made = await requestDisposition(kind as DispositionKind, tags, termsBody(fields, values.v));
      sent.current = true;
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
      void navigate({ to: '/evidence/dispositions/$dispositionId', params: { dispositionId: made.id } });
    });
    if (!took) sent.current = false;
  };

  return (
    <section className={styles.card} aria-label="The request">
      <Form
        id={formId}
        label="New disposition request"
        className={styles.actForm}
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <ErrorSummary
          formId={formId}
          errors={asFieldErrors(form.errors)}
          labels={termsLabels}
          other={form.other}
          submitCount={form.submitCount}
        />
        {refusals ? (
          <StatusMessage kind="error" title="The request was not made" dismissible onDismiss={form.dismiss}>
            <ul>
              {refusals.map((r) => (
                <li key={`${r.item}|${r.code}`}>
                  <span className={styles.mono}>{r.item}</span>: {r.message}
                </li>
              ))}
            </ul>
          </StatusMessage>
        ) : (
          form.problem !== undefined && (
            <ProblemMessage error={form.problem} action="The request was not made" onDismiss={form.dismiss} />
          )
        )}
        <TagList
          id={id('tags')}
          label="Tags"
          tags={tags}
          onChange={(next) => {
            setTags(next);
            form.clear('tags');
          }}
          error={form.errors.tags}
        />
        <SelectField
          id={id('kind')}
          label="What should become of it"
          isRequired
          description={kind ? kindHelp[kind] : undefined}
          options={Object.entries(dispositionKindLabels).map(([key, label]) => ({ id: key, label }))}
          selectedKey={kind || null}
          onSelectionChange={(next) => {
            values.set('kind')(next);
            // Each kind has its own ways to tell the owner, and that an order directs one thing does not say that it directs another.
            values.set('ownerNotice')('');
            values.set('directs')('');
          }}
          placeholder="Choose one"
          error={form.errors.kind}
        />
        {kind && (
          <DispositionTermsFields
            key={kind}
            kind={kind}
            form={values}
            errors={form.errors}
            settings={settings}
            id={id}
          />
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isDisabled={form.busy} isPending={form.busy}>
            Send the request
          </Button>
          <Link className={styles.secondaryLink} to="/evidence/dispositions" search={{}}>
            Cancel
          </Link>
        </div>
      </Form>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without sending the request?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you entered is lost.
      </ConfirmDialog>
    </section>
  );
}
