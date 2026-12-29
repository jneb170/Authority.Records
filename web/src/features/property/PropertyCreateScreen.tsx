// A new property item, with search before create (D9): the same field cards as the item page, the possible matches
// while the user types a serial or owner-applied number (POST /property/matches, debounced, the body only), and the
// server's duplicate check on submit (409 property.possible-duplicate) with the review panel. The server decides;
// nothing here adds an item the server refuses. The form always sends isIdentifiable: the API requires it.
import { useEffect, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { Save } from 'lucide-react';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CreateActions } from '../../components/CreateActions';
import { ErrorSummary, Form, applyServerErrors, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { landingEntry } from '../../layout/areas';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import { createProperty, propertyKeys } from './api';
import './notice';
import { PropertyFields } from './PropertyFields';
import {
  DuplicateReviewPanel,
  LiveMatches,
  propertyDuplicateProblem,
  type PropertyDuplicateProblem,
} from './PropertyMatches';
import {
  emptyValues,
  matchRequest,
  propertyFormSchema,
  propertyLabels,
  propertyServerFields,
  toCreateRequest,
  type DuplicateReview,
  type PropertyFormValues,
} from './propertyForm';
import styles from './property.module.css';

const formId = 'new-property';

export function PropertyCreateScreen() {
  const user = useCurrentUser();
  useEffect(() => {
    document.title = 'New property item — Authority Records';
  }, []);
  if (!hasPermission(user, Permissions.propertyWrite))
    return (
      <>
        <PageHeader eyebrow="Master Property Index" title="New property item" />
        <StatusMessage kind="info">You can search the property index but not add to it.</StatusMessage>
      </>
    );
  // The property description, which every item needs, is chosen from the agency's picklist (picklist.read).
  if (!hasPermission(user, Permissions.picklistRead))
    return (
      <>
        <PageHeader eyebrow="Master Property Index" title="New property item" />
        <StatusMessage kind="info">
          Your role cannot read the agency's picklists, so an item's property description cannot be chosen and no item
          can be added here.
        </StatusMessage>
      </>
    );
  return <PropertyCreateForm />;
}

function PropertyCreateForm() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const loaded = useState(emptyValues)[0];
  const form = useForm<PropertyFormValues>({
    resolver: zodResolver(propertyFormSchema),
    shouldFocusError: false,
    defaultValues: loaded,
  });
  const { control, handleSubmit, formState, watch, reset } = form;
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [duplicate, setDuplicate] = useState<PropertyDuplicateProblem>();
  // The values the review was for: once the user changes them, the review no longer applies and goes (the server
  // checks again on the next create).
  const [reviewedFor, setReviewedFor] = useState<string>();
  const [created, setCreated] = useState<number>();
  // Set once the item exists, so leaving for it is not blocked as "unsaved".
  const done = useRef(false);

  const values = watch();
  const canSearch = hasPermission(user, Permissions.propertyRead);
  const request = matchRequest(values);
  const checked = JSON.stringify(request ?? null);
  if (duplicate && reviewedFor !== undefined && reviewedFor !== checked) {
    setDuplicate(undefined);
    setReviewedFor(undefined);
  }
  // The add-only role stays here: the message takes focus so it is read out.
  const createdRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (created !== undefined) createdRef.current?.focus();
  }, [created]);

  const send = async (v: PropertyFormValues, review?: DuplicateReview) => {
    setSaveError(undefined);
    setUnplaced([]);
    setCreated(undefined);
    try {
      const { result, recordNumber } = await createProperty(toCreateRequest(v, review));
      setDuplicate(undefined);
      await queryClient.invalidateQueries({ queryKey: propertyKeys.all });
      if (!result) {
        // A role that may add property but not read the index: there is nothing to open.
        reset(emptyValues());
        setCreated(recordNumber);
        return;
      }
      done.current = true;
      await navigate({
        to: '/property/$propertyId',
        params: { propertyId: result.id },
        state: { propertyNotice: { kind: 'created', crossReferences: result.crossReferences } },
      });
    } catch (e) {
      const dup = propertyDuplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        setReviewedFor(JSON.stringify(matchRequest(v) ?? null));
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => propertyServerFields[serverFieldKey(n)]);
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

  // Back to the list for a user who may read the index; a role that may add property without reading it (agencies
  // edit their roles) cannot open the list, so it goes to its landing screen, or back.
  const canReadIndex = hasPermission(user, Permissions.propertyRead);
  const backToList = () => {
    if (canReadIndex) return void navigate({ to: '/property', search: {} });
    const landing = landingEntry(user);
    if (landing) void navigate({ to: landing.to, search: {} });
    else window.history.back();
  };
  const bindings = useShortcuts({
    save: !formState.isSubmitting ? () => void submit() : undefined,
    release: backToList,
  });

  const unsaved = formState.isDirty && !done.current;
  const blocker = useUnsavedGuard(unsaved, { shouldBlock: () => formState.isDirty && !done.current });

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            {canReadIndex ? (
              <Link to="/property" search={{}}>
                Property
              </Link>
            ) : (
              'Property'
            )}
          </li>
          <li aria-current="page">New item</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Master Property Index"
        title="New property item"
        meta="Check the possible matches before you add it: the item may already be in the index."
      />

      <div ref={createdRef} tabIndex={-1}>
        {created !== undefined && (
          <StatusMessage kind="success" dismissible onDismiss={() => setCreated(undefined)}>
            Property item No. {created} added.
          </StatusMessage>
        )}
      </div>
      {saveError !== undefined && (
        <ProblemMessage error={saveError} action="Could not add the item" onDismiss={() => setSaveError(undefined)} />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={propertyLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {duplicate && (
        <DuplicateReviewPanel
          problem={duplicate}
          isSending={formState.isSubmitting}
          onConfirm={(review) =>
            void handleSubmit(
              (v) => send(v, review),
              () => setFailedSubmits((n) => n + 1),
            )()
          }
        />
      )}

      <div className={styles.layout}>
        <Form id={formId} label="New property item" onSubmit={(e) => void submit(e)} className={styles.column}>
          <PropertyFields formId={formId} control={control} isReadOnly={false} loaded={loaded} />
        </Form>
        <aside className={`${styles.side} ${styles.sticky}`} aria-label="Search before create">
          {canSearch ? (
            <LiveMatches request={request} />
          ) : (
            <p className={styles.muted}>The server still checks for duplicates when you add the item.</p>
          )}
        </aside>
      </div>

      <CreateActions label="Add the item">
        <Button variant="primary" type="submit" form={formId} isDisabled={formState.isSubmitting}>
          <Save aria-hidden="true" />
          {formState.isSubmitting ? 'Adding…' : 'Add item'}
          {bindings?.save && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
        </Button>
        <Button variant="quiet" onPress={backToList}>
          Cancel
          {bindings?.release && <kbd aria-hidden="true">{showBinding(bindings.release)}</kbd>}
        </Button>
      </CreateActions>

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without adding?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        What you typed for this new item is lost if you leave.
      </ConfirmDialog>
    </>
  );
}
