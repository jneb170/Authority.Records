// A new location for the Master Location Index (Documents/specs/web-locations.md, "New"): the kind first, then what that kind has; the
// index is searched for the place before it is created, and "Save and new" keeps a clerk entering a batch of addresses on the form. No
// lock: nothing exists yet.
import { useEffect, useMemo, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { FilePlus2, Save, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CreateActions } from '../../components/CreateActions';
import { ErrorSummary, Form, applyServerErrors, fieldId, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { showBinding, useShortcuts } from '../../layout/shortcuts';
import {
  LocationPicklists,
  createLocation,
  picklistQuery,
  refreshLocations,
  type FindLocationMatchesRequest,
  type LocationMatch,
} from './api';
import { setCreatedNotice } from './notices';
import { LocationFields, firstField } from './LocationFields';
import { LocationDuplicateReview, LocationMatches, locationDuplicates } from './LocationMatches';
import {
  locationFormSchemaFor,
  locationLabels,
  locationServerFields,
  locationValues,
  toLocationRequest,
  type LocationFormValues,
} from './locationForm';
import { asksTheSame, useMatchRequest } from './useMatchRequest';
import styles from './locations.module.css';

const formId = 'new-location';
const schema = locationFormSchemaFor({ needsNoName: false });

export function LocationNewScreen() {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const states = useQuery(picklistQuery(LocationPicklists.state));
  useEffect(() => {
    document.title = 'New location — Authority Records';
  }, []);

  // Mirrors [RequiresPermission(location.write)] on CreateLocationCommand; the server still decides.
  if (!hasPermission(user, Permissions.locationWrite)) {
    return (
      <>
        <PageHeader eyebrow="Master Location Index" title="New location" />
        <StatusMessage kind="info">Your role can read locations but not create them.</StatusMessage>
        <Link to="/locations" search={{}}>
          Back to locations
        </Link>
      </>
    );
  }
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  // The state defaults to the agency's own, so wait for the states (or their refusal) and the settings.
  if (!settings || states.isPending) return <p aria-busy="true">Loading the form…</p>;
  const agencyState = states.data?.find((s) => s.value.toLowerCase() === settings.state.toLowerCase())?.id ?? '';
  return <NewLocationForm agencyStateId={agencyState} />;
}

function NewLocationForm({ agencyStateId }: { agencyStateId: string }) {
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const blank = useMemo(() => ({ ...locationValues(), stateId: agencyStateId }), [agencyStateId]);
  const form = useForm<LocationFormValues>({
    resolver: zodResolver(schema),
    shouldFocusError: false,
    defaultValues: blank,
  });
  const { control, handleSubmit, reset, formState, getValues } = form;
  const wasSubmitted = formState.isSubmitted;

  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [created, setCreated] = useState<{ recordNumber?: number | undefined; id?: string | undefined }>();
  // The check that stopped the last create, and what the user had pressed.
  const [duplicates, setDuplicates] = useState<{
    matches: LocationMatch[];
    then: 'open' | 'new';
    of: FindLocationMatchesRequest | undefined;
  }>();
  // Counts the forms started with Save and new, so the map starts over with each one.
  const [formRound, setFormRound] = useState(0);
  const leaving = useRef(false);

  const { request, fields, look, clear } = useMatchRequest(getValues, blank);

  const save = (then: 'open' | 'new', confirmedDifferentFrom: string[] = []) =>
    handleSubmit(
      async (values) => {
        setSaveError(undefined);
        setUnplaced([]);
        setCreated(undefined);
        try {
          const { location, recordNumber } = await createLocation({
            ...toLocationRequest(values),
            checkMatches: true,
            confirmedDifferentFrom,
          });
          setDuplicates(undefined);
          clear();
          await refreshLocations(queryClient);
          if (then === 'open' && location) {
            leaving.current = true;
            setCreatedNotice(location.id, location.recordNumber);
            await navigate({ to: '/locations/$locationId', params: { locationId: location.id } });
            return;
          }
          // Save and new, or a create the role may not read back: a fresh form for the next address. A batch is
          // usually one kind in one city, so these carry over, as the new form's defaults (not as edits).
          const { kind, city, stateId, county, countryId } = values;
          reset({ ...locationValues(), kind, city, stateId, county, countryId });
          setFormRound((n) => n + 1);
          setCreated({ recordNumber: location?.recordNumber ?? recordNumber, id: location?.id });
          document.getElementById(fieldId(formId, firstField[kind]))?.focus();
        } catch (e) {
          const matches = locationDuplicates(e);
          setDuplicates(matches && { matches, then, of: look() });
          if (matches) return;
          const { handled, unplaced: rest } = applyServerErrors(
            e,
            form,
            (n) => locationServerFields[serverFieldKey(n)],
          );
          if (handled) {
            setUnplaced(rest);
            setFailedSubmits((n) => n + 1);
          } else {
            setSaveError(e);
          }
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  // The review is of one place: another one typed ends it, and typing the first again must not bring it back over what is being typed.
  const reviewing = duplicates && asksTheSame(duplicates.of, request) ? duplicates : undefined;
  if (duplicates && !reviewing) setDuplicates(undefined);

  const cancel = () => void navigate({ to: '/locations', search: {} });

  const bindings = useShortcuts({
    save: formState.isSubmitting ? undefined : () => void save('open'),
    new: formState.isSubmitting ? undefined : () => void save('new'),
    release: cancel,
  });

  // Read during render: React Hook Form computes isDirty only for a form that reads it.
  const entered = formState.isDirty;
  const blocker = useUnsavedGuard(entered, {
    shouldBlock: () => entered && !leaving.current,
    beforeUnload: () => entered && !leaving.current,
  });

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <Link to="/locations" search={{}}>
              Locations
            </Link>
          </li>
          <li aria-current="page">New location</li>
        </ol>
      </nav>
      <PageHeader eyebrow="Master Location Index" title="New location" />

      {created && (
        <StatusMessage kind="success" dismissible>
          {created.id ? (
            <>
              <Link to="/locations/$locationId" params={{ locationId: created.id }}>
                Location #{created.recordNumber}
              </Link>{' '}
              created. Enter the next one.
            </>
          ) : (
            `Location${created.recordNumber ? ` #${created.recordNumber}` : ''} created.`
          )}
        </StatusMessage>
      )}
      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not create the location"
          onDismiss={() => setSaveError(undefined)}
        />
      )}

      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={locationLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <div className={styles.newLayout}>
        {reviewing && (
          <LocationDuplicateReview
            matches={reviewing.matches}
            mode="create"
            isSending={formState.isSubmitting}
            onConfirm={(ids) => void save(reviewing.then, ids)}
          />
        )}
        <Form
          id={formId}
          label="New location"
          onSubmit={(e) => {
            e.preventDefault();
            void save('open');
          }}
          className={styles.column}
        >
          <div ref={fields} className={styles.column}>
            <LocationFields
              formId={formId}
              control={control}
              isReadOnly={false}
              loaded={blank}
              // Not beside the review, which lists them.
              afterAddress={!reviewing && <LocationMatches request={request} />}
              mapResetKey={formRound}
              mapTitle="the new location"
              // React Hook Form checks again only the field that changed; another kind asks for other fields, so all of them are checked.
              onKindChange={() => {
                if (wasSubmitted) void form.trigger();
                look();
              }}
              onFill={(filled) => {
                for (const [key, value] of Object.entries(filled))
                  form.setValue(key as keyof LocationFormValues, value, { shouldDirty: true, shouldValidate: true });
                look();
              }}
            />
          </div>
        </Form>
      </div>

      <CreateActions label="Save the location">
        <Button type="submit" form={formId} variant="primary" isDisabled={formState.isSubmitting}>
          <Save aria-hidden="true" />
          Save
          {bindings && <kbd aria-hidden="true">{showBinding(bindings.save)}</kbd>}
        </Button>
        <Button variant="secondary" isDisabled={formState.isSubmitting} onPress={() => void save('new')}>
          <FilePlus2 aria-hidden="true" />
          Save and new
          {bindings && <kbd aria-hidden="true">{showBinding(bindings.new)}</kbd>}
        </Button>
        <Button variant="quiet" onPress={cancel}>
          <X aria-hidden="true" />
          Cancel
          {bindings && <kbd aria-hidden="true">{showBinding(bindings.release)}</kbd>}
        </Button>
      </CreateActions>

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The location you have entered is not saved. Leaving discards it.
      </ConfirmDialog>
    </>
  );
}
