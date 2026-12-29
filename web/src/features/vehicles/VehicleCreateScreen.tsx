// A new vehicle, with search before create (D10): the same field cards as the vehicle page and an optional first plate,
// the possible matches while the user types a VIN, plate or owner-applied number (POST /vehicles/matches, debounced,
// the body only), the VIN's warnings and the reason that accepts them (D2), and the server's duplicate check on submit
// (409 vehicle.possible-duplicate) with the review panel. The server decides; nothing here adds a vehicle the server
// refuses.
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
import { createVehicle, vehicleKeys } from './api';
import './notice';
import { FirstPlateFields, VehicleFields } from './VehicleFields';
import {
  DuplicateReviewPanel,
  LiveMatches,
  vehicleDuplicateProblem,
  vinWarningProblem,
  type VehicleDuplicateProblem,
} from './VehicleMatches';
import {
  emptyValues,
  matchRequest,
  toCreateRequest,
  vehicleFormSchema,
  vehicleLabels,
  vehicleServerFields,
  vinReasonIssue,
  type DuplicateReview,
  type VehicleFormValues,
} from './vehicleForm';
import { normalizeVin } from './vin';
import styles from './vehicles.module.css';

const formId = 'new-vehicle';

export function VehicleCreateScreen() {
  const user = useCurrentUser();
  useEffect(() => {
    document.title = 'New vehicle — Authority Records';
  }, []);
  if (!hasPermission(user, Permissions.vehicleWrite))
    return (
      <>
        <PageHeader eyebrow="Master Vehicle Index" title="New vehicle" />
        <StatusMessage kind="info">You can search the vehicle index but not add to it.</StatusMessage>
      </>
    );
  return <VehicleCreateForm />;
}

function VehicleCreateForm() {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const loaded = useState(emptyValues)[0];
  const form = useForm<VehicleFormValues>({
    resolver: zodResolver(vehicleFormSchema),
    shouldFocusError: false,
    defaultValues: loaded,
  });
  const { control, handleSubmit, formState, watch, reset, setError } = form;
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [duplicate, setDuplicate] = useState<VehicleDuplicateProblem>();
  // The values the review was for: once the user changes them, the review no longer applies and goes (the server
  // checks again on the next create).
  const [reviewedFor, setReviewedFor] = useState<string>();
  // The warnings the server raised, for the VIN it raised them on.
  const [serverWarnings, setServerWarnings] = useState<{ vin: string | undefined; codes: string[] }>();
  const [created, setCreated] = useState<number>();
  // Set once the vehicle exists, so leaving for it is not blocked as "unsaved".
  const done = useRef(false);

  const values = watch();
  const canSearch = hasPermission(user, Permissions.vehicleRead);
  const request = matchRequest(values);
  const checked = JSON.stringify(request ?? null);
  if (duplicate && reviewedFor !== undefined && reviewedFor !== checked) {
    setDuplicate(undefined);
    setReviewedFor(undefined);
  }
  const vinNow = normalizeVin(values.vin);
  // The add-only role stays here: the message takes focus so it is read out.
  const createdRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (created !== undefined) createdRef.current?.focus();
  }, [created]);

  const send = async (v: VehicleFormValues, review?: DuplicateReview) => {
    setSaveError(undefined);
    setUnplaced([]);
    setCreated(undefined);
    const reasonIssue = vinReasonIssue(v);
    if (reasonIssue) {
      setError('vinOverrideReason', { type: 'required', message: reasonIssue }, { shouldFocus: false });
      setFailedSubmits((n) => n + 1);
      return;
    }
    try {
      const { result, recordNumber } = await createVehicle(toCreateRequest(v, review));
      setDuplicate(undefined);
      await queryClient.invalidateQueries({ queryKey: vehicleKeys.all });
      if (!result) {
        // A role that may add vehicles but not read the index: there is nothing to open.
        reset(emptyValues());
        setCreated(recordNumber);
        return;
      }
      done.current = true;
      await navigate({
        to: '/vehicles/$vehicleId',
        params: { vehicleId: result.id },
        state: { vehicleNotice: { kind: 'created', crossReferences: result.crossReferences } },
      });
    } catch (e) {
      const dup = vehicleDuplicateProblem(e);
      if (dup) {
        setDuplicate(dup);
        setReviewedFor(JSON.stringify(matchRequest(v) ?? null));
        return;
      }
      const warnings = vinWarningProblem(e);
      if (warnings) {
        setServerWarnings({ vin: normalizeVin(v.vin), codes: warnings });
        setError('vinOverrideReason', { type: 'server', message: 'Say why the VIN is right, or correct it.' });
        setFailedSubmits((n) => n + 1);
        return;
      }
      const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => vehicleServerFields[serverFieldKey(n)]);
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

  // Back to the list for a user who may read the index; a role that may add vehicles without reading it (agencies
  // edit their roles) cannot open the list, so it goes to its landing screen, or back.
  const canReadIndex = hasPermission(user, Permissions.vehicleRead);
  const backToList = () => {
    if (canReadIndex) return void navigate({ to: '/vehicles', search: {} });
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
              <Link to="/vehicles" search={{}}>
                Vehicles
              </Link>
            ) : (
              'Vehicles'
            )}
          </li>
          <li aria-current="page">New vehicle</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Master Vehicle Index"
        title="New vehicle"
        meta="Check the possible matches before you add it: the vehicle may already be in the index."
      />

      <div ref={createdRef} tabIndex={-1}>
        {created !== undefined && (
          <StatusMessage kind="success" dismissible onDismiss={() => setCreated(undefined)}>
            Vehicle No. {created} added.
          </StatusMessage>
        )}
      </div>
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not add the vehicle"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={vehicleLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {duplicate && (
        <DuplicateReviewPanel
          problem={duplicate}
          isSending={formState.isSubmitting}
          confirmLabel="Add as a new vehicle anyway"
          onConfirm={(review) =>
            void handleSubmit(
              (v) => send(v, review),
              () => setFailedSubmits((n) => n + 1),
            )()
          }
        />
      )}

      <div className={styles.layout}>
        <Form id={formId} label="New vehicle" onSubmit={(e) => void submit(e)} className={styles.column}>
          <VehicleFields
            formId={formId}
            control={control}
            isReadOnly={false}
            loaded={loaded}
            serverWarnings={serverWarnings && serverWarnings.vin === vinNow ? serverWarnings.codes : []}
          />
          <FirstPlateFields formId={formId} control={control} />
        </Form>
        <aside className={`${styles.side} ${styles.sticky}`} aria-label="Search before create">
          {canSearch ? (
            <LiveMatches request={request} />
          ) : (
            <p className={styles.muted}>The server still checks for duplicates when you add the vehicle.</p>
          )}
        </aside>
      </div>

      <CreateActions label="Add the vehicle">
        <Button variant="primary" type="submit" form={formId} isDisabled={formState.isSubmitting}>
          <Save aria-hidden="true" />
          {formState.isSubmitting ? 'Adding…' : 'Add vehicle'}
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
        What you typed for this new vehicle is lost if you leave.
      </ConfirmDialog>
    </>
  );
}
