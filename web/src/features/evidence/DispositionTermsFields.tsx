// The fields of what a disposition request asks for (roadmap 1.11, D14, D17 and D18), those its kind takes and no others: shared by the
// form that asks and the step that changes a request. What the law of the agency's state asks for is offered only where it asks for
// anything (evidenceTakesStateTerms), with no citation of the screen's own: the server's refusals carry them.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser, type CurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField, yesNo } from '../../components/ChoiceField';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { SearchComboBox } from '../../components/SearchComboBox';
import { useDebounced } from '../../components/useDebounced';
import { nameLabel } from '../arrests/ArresteePicker';
import { identifierNotSearched, looksLikeIdentifier, safeNameTerm } from '../arrests/searchTerm';
import { tooManyNameWords, tooManyNameWordsText } from '../names/nameDisplay';
import { EvidencePicklists } from './api';
import {
  destructionMethods,
  recipientSearchQuery,
  registerOrdersQuery,
  takesAnOrder,
  type RecipientName,
} from './dispositionApi';
import { ownerNoticesFor, termsFields, termsLabels } from './dispositionTerms';
import type { Errors } from './formErrors';
import { groundLabels, ownerNoticeLabels, type DispositionKind, type ReleaseGround } from './labels';
import type { FormValues } from './useFormValues';
import styles from './evidence.module.css';

/** Which fields the user is shown for the kind (and may send). */
export const fieldsShown = (kind: DispositionKind, form: FormValues, settings: AgencySettings, user: CurrentUser) =>
  termsFields(kind, form.v, {
    stateTerms: settings.evidenceTakesStateTerms,
    register: hasPermission(user, Permissions.courtOrderRead),
  });

export function DispositionTermsFields({
  kind,
  form,
  errors,
  settings,
  id,
}: {
  kind: DispositionKind;
  form: FormValues;
  errors: Errors;
  settings: AgencySettings;
  id: (name: string) => string;
}) {
  const user = useCurrentUser();
  const fields = fieldsShown(kind, form, settings, user);
  const canReadLists = hasPermission(user, Permissions.picklistRead);
  const parties = useQuery({
    ...picklistQuery(EvidencePicklists.party),
    enabled: canReadLists && fields.has('party'),
  });
  const methods = useQuery({ ...picklistQuery(destructionMethods), enabled: canReadLists && fields.has('method') });
  const orders = useQuery({ ...registerOrdersQuery, enabled: fields.has('order') });

  const text = (name: string, props: Partial<React.ComponentProps<typeof TextField>> = {}) =>
    fields.has(name) && (
      <TextField
        id={id(name)}
        label={termsLabels[name] ?? name}
        value={form.v(name)}
        onChange={form.set(name)}
        error={errors[name]}
        {...props}
      />
    );
  const date = (name: string, props: Partial<React.ComponentProps<typeof TextField>> = {}) =>
    text(name, { type: 'date', ...props });
  /** A list's codes; one the request has that is no longer listed stays a choice. */
  const coded = (items: { value: string; label: string }[] | undefined, name: string) => {
    const options = (items ?? []).map((i) => ({ id: i.value, label: i.label }));
    const now = form.v(name);
    return now && !options.some((o) => o.id === now) ? [{ id: now, label: now }, ...options] : options;
  };
  const lawAsks = ['ground', 'ownerNotice', 'value', 'saleOn', 'returnNoticeOn', 'contested', 'requestedOn'].some((f) =>
    fields.has(f),
  );

  return (
    <>
      {parties.error && <ProblemMessage error={parties.error} action="Could not load the outside parties" />}
      {methods.error && <ProblemMessage error={methods.error} action="Could not load the methods" />}
      {orders.error && <ProblemMessage error={orders.error} action="Could not load the court orders" />}
      {fields.has('recipient') && <RecipientField form={form} error={errors.recipient} id={id('recipient')} />}
      {fields.has('party') && (
        <SelectField
          id={id('party')}
          label="Outside party"
          isRequired
          help={kind === 'KeptByParty' ? 'Only a court or a crime laboratory keeps an item it was sent.' : undefined}
          options={coded(parties.data, 'party')}
          selectedKey={form.v('party') || null}
          onSelectionChange={form.set('party')}
          placeholder="Choose the party"
          error={errors.party}
        />
      )}
      {text('partyReference', { isRequired: true, maxLength: 50, spellCheck: false })}
      {fields.has('method') && (
        <SelectField
          id={id('method')}
          label="How it is destroyed"
          isRequired
          options={coded(methods.data, 'method')}
          selectedKey={form.v('method') || null}
          onSelectionChange={form.set('method')}
          placeholder="Choose the method"
          error={errors.method}
        />
      )}
      {date('reviewOn', { description: 'Within 10 years. Leave it blank for a year from now.' })}
      {text('reason', { isRequired: true, multiline: true, rows: 3, maxLength: 500 })}
      {takesAnOrder(kind) && (
        <fieldset className={styles.fieldset}>
          <legend>Court order, if it rests on one</legend>
          <p className={styles.muted}>The order named covers every item of the request.</p>
          {fields.has('order') && (
            <SelectField
              id={id('order')}
              label="Order of the register"
              options={[
                { id: '', label: 'None' },
                ...(orders.data?.items ?? []).map((o) => ({
                  id: o.id,
                  label: `${o.number}, ${o.kindLabel} (${o.statusLabel.toLowerCase()})`,
                })),
                ...(form.v('order') && !orders.data?.items.some((o) => o.id === form.v('order'))
                  ? [{ id: form.v('order'), label: 'The order named now' }]
                  : []),
              ]}
              selectedKey={form.v('order')}
              onSelectionChange={(order) => {
                form.set('order')(order);
                // The answer was about the order named before.
                form.set('directs')('');
              }}
              error={errors.order}
            />
          )}
          {fields.has('directs') && (
            <ChoiceField
              id={id('directs')}
              label="Does the order itself direct this?"
              isRequired
              options={yesNo}
              value={form.v('directs')}
              onChange={form.set('directs')}
              description="If not, the order only lifts its own hold."
              error={errors.directs}
            />
          )}
          {text('orderCourt', {
            maxLength: 200,
            help: 'With the number, for an order that is not in the register, or that you may not open there.',
          })}
          {text('orderNumber', { maxLength: 100, spellCheck: false })}
          {text('condition', {
            multiline: true,
            rows: 2,
            maxLength: 500,
            help: 'What the order makes the return conditional on. It is printed on the receipt.',
          })}
        </fieldset>
      )}
      {lawAsks && (
        <fieldset className={styles.fieldset}>
          <legend>What your state’s law asks for</legend>
          <p className={styles.muted}>Fill in what applies to these items. A refusal says what is missing.</p>
          {fields.has('ground') && (
            <SelectField
              id={id('ground')}
              label={termsLabels.ground ?? ''}
              help="For biological evidence, sexual assault kits, and blood or urine. The prosecutor’s document must say the same."
              options={[
                { id: '', label: 'Not that kind of evidence' },
                ...(Object.keys(groundLabels) as ReleaseGround[]).map((g) => ({ id: g, label: groundLabels[g] })),
              ]}
              selectedKey={form.v('ground')}
              onSelectionChange={form.set('ground')}
              error={errors.ground}
            />
          )}
          {date('defendantOn')}
          {date('attorneyOn')}
          {date('courtOn')}
          {date('retentionOn', { isRequired: true })}
          {fields.has('ownerNotice') && (
            <SelectField
              id={id('ownerNotice')}
              label={termsLabels.ownerNotice ?? ''}
              options={[
                { id: '', label: 'No notice was given' },
                ...ownerNoticesFor(kind).map((n) => ({ id: n, label: ownerNoticeLabels[n] })),
              ]}
              selectedKey={form.v('ownerNotice')}
              onSelectionChange={form.set('ownerNotice')}
              error={errors.ownerNotice}
            />
          )}
          {date('ownerNoticeOn', { isRequired: true })}
          {text('value', { inputMode: 'decimal', help: 'In dollars. Of several items, the one worth the most.' })}
          {date('saleOn')}
          {date('returnNoticeOn', { help: 'For a firearm taken in an emergency detention.' })}
          {fields.has('contested') && (
            <ChoiceField
              id={id('contested')}
              label={termsLabels.contested ?? ''}
              options={yesNo}
              value={form.v('contested')}
              onChange={form.set('contested')}
              description="Must be answered for a stolen item."
              error={errors.contested}
            />
          )}
          {date('requestedOn', {
            help: 'For a firearm taken in an emergency detention: when its owner asked for it back.',
          })}
        </fieldset>
      )}
    </>
  );
}

/** Whom a return goes back to: a person or an organization of the name index, said in words once chosen. */
function RecipientField({ form, error, id }: { form: FormValues; error: string | undefined; id: string }) {
  const [text, setText] = useState('');
  const blocked = looksLikeIdentifier(text);
  const tooMany = !blocked && tooManyNameWords(text);
  const wanted = tooMany ? '' : (safeNameTerm(text)?.trim() ?? '');
  const term = useDebounced(wanted);
  const { data, isFetching, error: failed } = useQuery(recipientSearchQuery(term));
  const chosen = form.v('recipient');
  if (chosen)
    return (
      <div className={styles.actions}>
        <p>
          Goes back to <strong>{form.v('recipientLabel') || 'the person or organization named now'}</strong>
        </p>
        <Button
          variant="quiet"
          onPress={() => {
            form.set('recipient')('');
            form.set('recipientLabel')('');
            requestAnimationFrame(() => document.getElementById(id)?.focus());
          }}
        >
          Choose someone else
        </Button>
        {error && <p role="alert">{error}</p>}
      </div>
    );
  return (
    <>
      <SearchComboBox<RecipientName>
        id={id}
        label="Who it goes back to"
        isRequired
        error={error}
        help="A person or an organization of the name index. Add them there first if they are not in it."
        description={blocked ? identifierNotSearched : tooMany ? tooManyNameWordsText : undefined}
        placeholder="Doe or Doe, J"
        autoCapitalize="words"
        inputValue={text}
        onInputChange={setText}
        items={text.trim() && !blocked && !tooMany ? (data?.items ?? []) : []}
        getKey={(n) => n.id}
        textValue={nameLabel}
        renderItem={(n) => (
          <span>
            <strong>{nameLabel(n)}</strong> <span className={styles.muted}>#{n.recordNumber}</span>
          </span>
        )}
        onChoose={(n) => {
          form.set('recipient')(n.id);
          form.set('recipientLabel')(`${nameLabel(n)} (#${n.recordNumber})`);
          setText('');
        }}
        isLoading={isFetching || term !== wanted}
        emptyText="No names match."
        minLength={blocked || tooMany ? Number.POSITIVE_INFINITY : 2}
      />
      {failed && <ProblemMessage error={failed} action="Could not search names" />}
    </>
  );
}
