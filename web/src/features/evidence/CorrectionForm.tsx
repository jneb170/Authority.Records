// A custodian's correction of an earlier event (roadmap 1.11, D6; POST /api/v1/evidence/{id}/custody-events/{eventId}/correction):
// set aside, as though it had not been recorded, or said to have gone somewhere else, with the reason. The event stays in the
// chain and the correction follows it; the server refuses one after which the later events would not hold. What each event offers
// is decided in chainActs.ts.
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { ErrorSummary, Form, fieldId } from '../../components/form';
import { SelectField, TextField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import {
  EvidencePicklists,
  correctEvent,
  evidenceKeys,
  locationsQuery,
  peopleQuery,
  type CustodyEvent,
  type EndpointInput,
} from './api';
import type { CorrectionOffer } from './chainActs';
import { locationLabel } from './display';
import { asFieldErrors, type Errors } from './formErrors';
import { kindLabels } from './labels';
import { useFormSend } from './useFormSend';
import styles from './evidence.module.css';

export function CorrectionForm({
  itemId,
  event,
  offer,
  onCorrected,
  onCancel,
}: {
  itemId: string;
  event: CustodyEvent;
  offer: CorrectionOffer;
  onCorrected: () => void;
  onCancel: () => void;
}) {
  const formId = `correct-${useId().replace(/:/g, '')}`;
  const queryClient = useQueryClient();
  const user = useCurrentUser();
  const heading = useRef<HTMLHeadingElement>(null);
  // The form takes the place of its button: the focus follows.
  useEffect(() => heading.current?.focus(), []);
  const { goesTo } = offer;
  const both = offer.setAside && goesTo !== undefined;
  const [v, setV] = useState<Record<string, string>>({ how: both ? '' : offer.setAside ? 'aside' : 'where' });
  const isWhere = v.how === 'where';
  const form = useFormSend(
    (key) =>
      ({
        locationid: 'location',
        userid: 'person',
        party: 'party',
        partycode: 'party',
        personname: 'personName',
        personnumber: 'personNumber',
        reason: 'reason',
      })[key],
    { 'evidence.reason-required': 'reason', 'evidence.party': 'party', 'evidence.location.inactive': 'location' },
  );
  const { errors } = form;
  const set = (name: string, value: string) => {
    setV((prev) => ({ ...prev, [name]: value }));
    form.clear(name);
  };
  useReportUnsaved(Boolean(v.reason?.trim()));

  const locations = useQuery({ ...locationsQuery, enabled: isWhere && (goesTo === 'dropOff' || goesTo === 'storage') });
  const people = useQuery({ ...peopleQuery, enabled: isWhere && goesTo !== 'storage' });
  const parties = useQuery({
    ...picklistQuery(EvidencePicklists.party),
    enabled: isWhere && goesTo === 'handOff' && hasPermission(user, Permissions.picklistRead),
  });
  // Which kinds of place this act puts an item in; one alone is not asked.
  const places =
    goesTo === 'dropOff'
      ? [
          { id: 'location', label: 'Into a drop locker' },
          { id: 'person', label: 'To a custodian' },
        ]
      : goesTo === 'handOff'
        ? [
            { id: 'person', label: 'To someone in the agency' },
            { id: 'party', label: 'To an outside party' },
          ]
        : goesTo === 'colleague'
          ? [{ id: 'person', label: 'To someone in the agency' }]
          : [{ id: 'location', label: 'Into a storage location' }];
  const place = places.length === 1 ? places[0]?.id : v.place;
  const blank = (s: string | undefined) => !s || s.trim() === '';

  const check = (): Errors => {
    const e: Errors = {};
    if (!v.how) e.how = 'Choose what was wrong.';
    if (isWhere) {
      if (!place) e.place = 'Choose where it really went.';
      if (place === 'location' && !v.location) e.location = 'Choose the location.';
      if (place === 'person' && !v.person) e.person = 'Choose the person.';
      if (place === 'party') {
        if (!v.party) e.party = 'Choose the outside party.';
        if (blank(v.personName)) e.personName = 'Name the person who received it.';
      }
    }
    if (blank(v.reason)) e.reason = 'Say why it is corrected.';
    return e;
  };
  const to = (): EndpointInput | null => {
    if (!isWhere) return null;
    if (place === 'location') return { locationId: v.location ?? null };
    if (place === 'person') return { userId: v.person ?? null };
    return {
      party: {
        partyCode: v.party ?? '',
        personName: (v.personName ?? '').trim(),
        personNumber: (v.personNumber ?? '').trim() || null,
      },
    };
  };
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const taken = await form.send(check(), async () => {
      await correctEvent(itemId, event.id, { from: null, to: to(), reason: (v.reason ?? '').trim() });
      await queryClient.invalidateQueries({ queryKey: evidenceKeys.all });
    });
    if (taken) onCorrected();
  };

  const id = (name: string) => fieldId(formId, name);
  const title = `Correct event ${event.sequence}: ${kindLabels[event.kind].toLowerCase()}`;
  const asideLabel = 'It did not happen: set it aside';
  const custodians = goesTo === 'dropOff';
  return (
    <Form id={formId} label={title} onSubmit={(e) => void submit(e)} className={styles.subform}>
      <h3 ref={heading} tabIndex={-1} className={styles.subformTitle}>
        {title}
      </h3>
      <p className={styles.muted}>
        The event stays in the chain, marked, and your correction follows it. The events after it must still hold:
        correct the latest wrong one first.
      </p>
      <ErrorSummary
        formId={formId}
        errors={asFieldErrors(errors)}
        labels={{
          how: 'What was wrong',
          place: 'Where it really went',
          location: 'Location',
          person: 'Person',
          party: 'Outside party',
          personName: 'Person who received it',
          personNumber: 'Their badge or ID number',
          reason: 'Reason',
        }}
        other={form.other}
        submitCount={form.submitCount}
      />
      {form.problem !== undefined && (
        <ProblemMessage error={form.problem} action="Nothing was corrected" onDismiss={form.dismiss} />
      )}
      {both ? (
        <ChoiceField
          id={id('how')}
          label="What was wrong"
          isRequired
          options={[
            { id: 'aside', label: asideLabel },
            { id: 'where', label: 'It went somewhere else' },
          ]}
          value={v.how ?? ''}
          onChange={(how) => set('how', how)}
          error={errors.how}
        />
      ) : (
        <p>{isWhere ? 'Say where it really went.' : `${asideLabel}.`}</p>
      )}
      {isWhere && places.length > 1 && (
        <SelectField
          id={id('place')}
          label="Where it really went"
          isRequired
          options={places}
          selectedKey={v.place}
          onSelectionChange={(key) => set('place', key)}
          placeholder="Choose where it went"
          error={errors.place}
        />
      )}
      {isWhere && place === 'location' && (
        <SelectField
          id={id('location')}
          label={goesTo === 'dropOff' ? 'Drop locker' : 'Storage location'}
          isRequired
          options={(locations.data ?? [])
            .filter((l) => l.isTemporary === (goesTo === 'dropOff'))
            .map((l) => ({ id: l.id, label: locationLabel(l, locations.data ?? []) }))}
          selectedKey={v.location}
          onSelectionChange={(key) => set('location', key)}
          placeholder={locations.isLoading ? 'Loading the locations…' : 'Choose the location'}
          error={errors.location}
        />
      )}
      {isWhere && place === 'person' && (
        <SelectField
          id={id('person')}
          label={custodians ? 'Custodian' : 'Person'}
          isRequired
          options={[
            // The people list leaves out the user reading it. Whoever recorded the act had it, or took it out: only a checkout
            // may have gone to them.
            ...(event.recordedByUserId !== user.userId || event.kind === 'CheckedOut'
              ? [{ id: user.userId, label: 'Me' }]
              : []),
            ...(people.data ?? [])
              .filter((p) => (!custodians || p.isCustodian) && p.userId !== event.recordedByUserId)
              .map((p) => ({ id: p.userId, label: p.name })),
          ]}
          selectedKey={v.person}
          onSelectionChange={(key) => set('person', key)}
          placeholder={people.isLoading ? 'Loading…' : 'Choose the person'}
          error={errors.person}
        />
      )}
      {isWhere && place === 'party' && (
        <>
          <SelectField
            id={id('party')}
            label="Outside party"
            isRequired
            options={(parties.data ?? []).map((p) => ({ id: p.value, label: p.label }))}
            selectedKey={v.party}
            onSelectionChange={(key) => set('party', key)}
            placeholder="Choose the party"
            error={errors.party}
          />
          <TextField
            id={id('personName')}
            label="Person who received it"
            isRequired
            autoCapitalize="words"
            value={v.personName ?? ''}
            onChange={(x) => set('personName', x)}
            maxLength={150}
            error={errors.personName}
          />
          <TextField
            id={id('personNumber')}
            label="Their badge or ID number"
            value={v.personNumber ?? ''}
            onChange={(x) => set('personNumber', x)}
            maxLength={30}
            spellCheck={false}
            error={errors.personNumber}
          />
        </>
      )}
      <TextField
        id={id('reason')}
        label="Reason"
        isRequired
        description="It is part of the chain of custody, and prints with it."
        multiline
        rows={2}
        value={v.reason ?? ''}
        onChange={(x) => set('reason', x)}
        maxLength={500}
        error={errors.reason}
      />
      <div className={styles.formActions}>
        <Button type="submit" variant="primary" isDisabled={form.busy} isPending={form.busy}>
          Record the correction
        </Button>
        <Button variant="quiet" onPress={onCancel} isDisabled={form.busy}>
          Cancel
        </Button>
      </div>
    </Form>
  );
}
