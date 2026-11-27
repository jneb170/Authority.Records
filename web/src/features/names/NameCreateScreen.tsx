// A new name, with search before create (Documents/specs/web-names.md, PR 4): the same field cards as the editor,
// the possible matches while typing, and the server's duplicate check on submit (409 name.possible-duplicate or
// name.duplicate-blocked) with the review panel. The server decides; nothing here creates a name the server refuses.
import { useEffect, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useBlocker, useNavigate } from '@tanstack/react-router';
import { ExternalLink, Save } from 'lucide-react';
import { useAgencySettings, type AgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ErrorSummary, Form, applyServerErrors, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { createName, nameKeys } from './api';
import { DuplicateReviewPanel, duplicateProblem, type DuplicateProblem } from '../../components/DuplicateReview';
import { LiveMatches, matchRequest } from './LiveMatches';
import { NameFields } from './nameCards';
import { formId } from './nameFields';
import { todayIn } from './nameDisplay';
import {
  emptyValues,
  nameFormLabels,
  nameFormResolver,
  serverFields,
  toCreateRequest,
  type DuplicateReview,
  type NameFormValues,
} from './nameForm';
import type { NameNotice } from './notice';
import styles from './names.module.css';

/** What the search carries into a new name (routes.tsx): never an identifier. */
export interface NewNameSeed {
  last?: string | undefined;
  type?: 'Person' | 'Business' | undefined;
  sex?: string | undefined;
  race?: string | undefined;
  dob?: string | undefined;
}

/** The classic create page, which still has the driver's license scan (spec, gap 6). */
const classicCreate = '/names/create';

export function NameCreateScreen({ seed }: { seed: NewNameSeed }) {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  useEffect(() => {
    document.title = 'New name — Authority Records';
  }, []);
  if (!hasPermission(user, Permissions.nameWrite))
    return (
      <>
        <PageHeader eyebrow="Master name index" title="New name" />
        <StatusMessage kind="info">You can search names but not add them.</StatusMessage>
      </>
    );
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  if (!settings) return <p aria-busy="true">Loading…</p>;
  return <NameCreateForm seed={seed} settings={settings} />;
}

function NameCreateForm({ seed, settings }: { seed: NewNameSeed; settings: AgencySettings }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const today = todayIn(settings.timeZoneId);
  const form = useForm<NameFormValues>({
    // A business ignores the person-only fields it does not send (nameFormResolver).
    resolver: nameFormResolver(today),
    shouldFocusError: false,
    defaultValues: {
      ...emptyValues(),
      nameType: seed.type ?? 'Person',
      lastOrBusinessName: seed.last ?? '',
      sexId: seed.sex ?? '',
      raceId: seed.race ?? '',
      dateOfBirth: seed.dob && seed.dob <= today ? seed.dob : '',
    },
  });
  const { control, handleSubmit, formState, watch, reset } = form;
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [duplicate, setDuplicate] = useState<DuplicateProblem>();
  // The values the review was for: once the user changes them, the review no longer applies and goes (the server
  // checks again on the next create).
  const [reviewedFor, setReviewedFor] = useState<string>();
  const [confirmBusiness, setConfirmBusiness] = useState(false);
  const [created, setCreated] = useState<{ recordNumber: number; linked: boolean }>();
  // Set once the name exists, so leaving for it is not blocked as "unsaved".
  const done = useRef(false);

  const values = watch();
  const isPerson = values.nameType !== 'Business';
  const canSearch = hasPermission(user, Permissions.nameRead);
  const checked = JSON.stringify(matchRequest(values) ?? null);
  if (duplicate && reviewedFor !== undefined && reviewedFor !== checked) {
    setDuplicate(undefined);
    setReviewedFor(undefined);
  }
  // The create-only role stays here: the message takes focus so it is read out.
  const createdRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (created) createdRef.current?.focus();
  }, [created]);

  const send = async (v: NameFormValues, review?: DuplicateReview) => {
    setSaveError(undefined);
    setUnplaced([]);
    setCreated(undefined);
    try {
      const result = await createName(toCreateRequest(v, review));
      setDuplicate(undefined);
      await queryClient.invalidateQueries({ queryKey: nameKeys.all });
      if (!result.name) {
        // A role that may create names but not read them: there is nothing to open.
        reset(emptyValues());
        setCreated({ recordNumber: result.recordNumber, linked: result.linkedToExisting });
        return;
      }
      done.current = true;
      const notice: NameNotice = result.linkedToExisting
        ? { kind: 'linked', detailsProposed: result.detailsProposed }
        : { kind: 'created' };
      await navigate({ to: '/names/$nameId', params: { nameId: result.name.id }, state: { nameNotice: notice } });
    } catch (e) {
      const dup = duplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        setReviewedFor(JSON.stringify(matchRequest(v) ?? null));
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => serverFields[serverFieldKey(n)]);
      if (handled) {
        setUnplaced(rest);
        setFailedSubmits((n) => n + 1);
      } else {
        setSaveError(e);
      }
    }
  };
  const submit = handleSubmit(
    (v) => send(v),
    () => setFailedSubmits((n) => n + 1),
  );

  const backToSearch = () => void navigate({ to: '/names', search: {} });
  const bindings = useShortcuts({
    save: !formState.isSubmitting ? () => void submit() : undefined,
    release: backToSearch,
  });

  const unsaved = formState.isDirty && !done.current;
  const blocker = useBlocker({
    shouldBlockFn: () => formState.isDirty && !done.current,
    enableBeforeUnload: () => unsaved,
    withResolver: true,
  });
  const open = (nameId: string) => void navigate({ to: '/names/$nameId', params: { nameId } });

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/names" search={{}}>
              Names
            </Link>
          </li>
          <li aria-current="page">New name</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Master name index"
        title="New name"
        meta="Check the possible matches before you create: the person may already be in the index."
        actions={
          <a className={styles.secondaryLink} href={classicCreate}>
            <ExternalLink aria-hidden="true" />
            Scan a driver’s license in the classic view
          </a>
        }
      />

      <div ref={createdRef} tabIndex={-1}>
        {created !== undefined && (
          <StatusMessage kind="success" dismissible onDismiss={() => setCreated(undefined)}>
            {created.linked
              ? `Name No. ${created.recordNumber} was already in the index and was used instead of a new one.`
              : `Name No. ${created.recordNumber} created.`}
          </StatusMessage>
        )}
      </div>
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not create the name"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={nameFormLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {duplicate && (
        <DuplicateReviewPanel
          problem={duplicate}
          mode="create"
          isSending={formState.isSubmitting}
          onOpen={canSearch ? open : undefined}
          onConfirm={(review) =>
            void handleSubmit(
              (v) => send(v, review),
              () => setFailedSubmits((n) => n + 1),
            )()
          }
        />
      )}

      <div className={styles.layout}>
        <Form id={formId} label="New name" onSubmit={(e) => void submit(e)} className={styles.column}>
          <NameFields
            control={control}
            isReadOnly={false}
            isPerson={isPerson}
            labelOf={() => undefined}
            nameType={values.nameType}
            onNameType={(t: string) => {
              // Only a person has the person-only details; with some typed, ask before they are dropped.
              if (t === 'Business' && values.nameType === 'Person' && hasPersonDetails(values))
                setConfirmBusiness(true);
              else form.setValue('nameType', t === 'Business' ? 'Business' : 'Person', { shouldDirty: true });
            }}
          />
          <div className={styles.formActions}>
            <Button variant="primary" type="submit" isDisabled={formState.isSubmitting}>
              <Save aria-hidden="true" />
              {formState.isSubmitting ? 'Creating…' : 'Create name'}
              {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
            </Button>
            <Button variant="quiet" onPress={backToSearch}>
              Cancel
              {bindings?.release && <kbd aria-hidden="true">{showBinding(bindings.release)}</kbd>}
            </Button>
          </div>
        </Form>
        <aside className={`${styles.side} ${styles.sticky}`} aria-label="Search before create">
          {canSearch ? (
            <LiveMatches values={values} onUse={open} />
          ) : (
            <p className={styles.muted}>The server still checks for duplicates when you create the name.</p>
          )}
        </aside>
      </div>

      <ConfirmDialog
        isOpen={confirmBusiness}
        title="Make this a business?"
        confirmLabel="Make it a business"
        onCancel={() => setConfirmBusiness(false)}
        onConfirm={() => {
          setConfirmBusiness(false);
          form.setValue('nameType', 'Business', { shouldDirty: true });
        }}
      >
        A business has no person-only details: what you typed in them is not sent.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without creating?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you typed for this new name is lost if you leave.
      </ConfirmDialog>
    </>
  );
}

function hasPersonDetails(v: NameFormValues) {
  return Boolean(
    v.firstName ||
    v.middleName ||
    v.suffixId ||
    v.placeOfBirth ||
    v.dateOfBirth ||
    v.deceasedDate ||
    v.isCitizen ||
    v.isUnidentified ||
    v.sexId ||
    v.raceId ||
    v.ethnicityId ||
    v.heightFeet ||
    v.heightInches ||
    v.weightLbs ||
    v.hairColorId ||
    v.eyeColorId ||
    v.skinToneId ||
    v.ssn ||
    v.fbiNumber ||
    v.localNumber ||
    v.fingerprintClassification ||
    v.driversLicenseNumber ||
    v.driversLicenseStateId ||
    v.modusOperandi,
  );
}
