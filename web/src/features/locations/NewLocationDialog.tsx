// A new location from what was typed in a picker on another screen (components/LocationPicker.tsx): the location form in a window, by
// kind, with the same look in the index and the same question before a place is entered twice (roadmap 1.12, D12). A location found there
// is put on the report instead with "Use this one".
import { useEffect, useMemo, useState } from 'react';
import { useForm } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { Button } from '../../components/Button';
import dialogStyles from '../../components/dialog.module.css';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { ErrorSummary, Form, applyServerErrors, fieldId, serverFieldKey } from '../../components/form';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { ModalOverlay } from '../../layout/actionSlot';
import {
  LocationPicklists,
  createLocation,
  picklistQuery,
  refreshLocations,
  type FindLocationMatchesRequest,
  type LocationMatch,
  type PicklistItem,
} from './api';
import { LocationFields } from './LocationFields';
import { LocationDuplicateReview, LocationMatches, locationDuplicates } from './LocationMatches';
import {
  locationFormSchemaFor,
  locationLabels,
  locationServerFields,
  locationValues,
  toLocationRequest,
  type LocationFormValues,
} from './locationForm';
import { parseStreet } from './parseStreet';
import { asksTheSame, useMatchRequest } from './useMatchRequest';
import { useIsOpen } from '../../components/useIsOpen';
import styles from './locations.module.css';

const formId = 'new-location-dialog';
const schema = locationFormSchemaFor({ needsNoName: false });

/** "1200 Main St" → number 1200 and street "Main St"; anything else is the street. */
export function splitTyped(typed: string): { streetNumber: string; streetAddress: string } {
  const m = /^(\d+[A-Za-z]?(?:-\d+)?)\s+(.+)$/.exec(typed.trim());
  const [, streetNumber, streetAddress] = m ?? [];
  return streetNumber && streetAddress
    ? { streetNumber, streetAddress }
    : { streetNumber: '', streetAddress: typed.trim() };
}

/** What was typed, on the fields: the number, and the street's direction and type where the agency's lists have them. */
export function typedValues(
  typed: string,
  lists: { directions: readonly PicklistItem[]; streetTypes: readonly PicklistItem[] },
): Partial<LocationFormValues> {
  const { streetNumber, streetAddress } = splitTyped(typed);
  // Two streets typed as one are the form's to offer as an intersection (twoStreets.ts).
  if (!streetNumber) return { streetAddress };
  const parsed = parseStreet(streetAddress, lists.directions, lists.streetTypes);
  // A street named only "East" or "Circle": that word is its name, not a direction or type beside it.
  if (!parsed.streetName) return { streetNumber, streetAddress };
  return {
    streetNumber,
    preDirectionId: parsed.preDirectionId ?? '',
    streetAddress: parsed.streetName,
    streetTypeId: parsed.streetTypeId ?? '',
    postDirectionId: parsed.postDirectionId ?? '',
  };
}

export interface NewLocationDialogProps {
  typed: string;
  agencyState: string;
  /** picklist.read: without it no list is offered and the state is left blank. */
  canReadPicklists: boolean;
  onCancel: () => void;
  onChosen: (locationId: string) => void;
}

export function NewLocationDialog({
  typed,
  agencyState,
  canReadPicklists,
  onCancel,
  onChosen,
}: NewLocationDialogProps) {
  // Open only while shown: its fields count as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(true);
  const states = useQuery({ ...picklistQuery(LocationPicklists.state), enabled: canReadPicklists });
  const directions = useQuery({ ...picklistQuery(LocationPicklists.direction), enabled: canReadPicklists });
  const streetTypes = useQuery({ ...picklistQuery(LocationPicklists.streetType), enabled: canReadPicklists });
  // The form starts from the lists: the agency's own state, and the typed street's type.
  const isReady = !canReadPicklists || [states, directions, streetTypes].every((q) => !q.isPending);
  const blank = useMemo(
    () => ({
      ...locationValues(),
      stateId: states.data?.find((s) => s.value.toLowerCase() === agencyState.toLowerCase())?.id ?? '',
    }),
    [states.data, agencyState],
  );

  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onCancel()} isDismissable className={dialogStyles.overlay}>
      <Modal className={`${dialogStyles.modal} ${styles.formModal}`}>
        <Dialog className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            New location
          </Heading>
          {isReady ? (
            <NewLocationForm
              blank={blank}
              typed={typedValues(typed, { directions: directions.data ?? [], streetTypes: streetTypes.data ?? [] })}
              onCancel={onCancel}
              onChosen={onChosen}
            />
          ) : (
            <p aria-busy="true">Loading the form…</p>
          )}
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}

function NewLocationForm({
  blank,
  typed,
  onCancel,
  onChosen,
}: {
  blank: LocationFormValues;
  typed: Partial<LocationFormValues>;
  onCancel: () => void;
  onChosen: (locationId: string) => void;
}) {
  const queryClient = useQueryClient();
  const isOpen = useIsOpen();
  const [start] = useState(() => ({ ...blank, ...typed }));
  const form = useForm<LocationFormValues>({
    resolver: zodResolver(schema),
    shouldFocusError: false,
    defaultValues: start,
  });
  const { control, handleSubmit, formState, getValues } = form;
  const wasSubmitted = formState.isSubmitted;
  const { request, fields, look, clear } = useMatchRequest(getValues, blank);
  const [problem, setProblem] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [duplicates, setDuplicates] = useState<{
    matches: LocationMatch[];
    of: FindLocationMatchesRequest | undefined;
  }>();
  /** Set when the location was created but could not be read back: its record number (0 when unknown). */
  const [unreadable, setUnreadable] = useState<number>();

  // The street came from what was typed, so the city is next.
  useEffect(() => {
    const next = start.streetNumber ? 'city' : 'streetAddress';
    focusWhenPresent(() => document.getElementById(fieldId(formId, next)));
  }, [start]);

  const save = (confirmedDifferentFrom: string[] = []) =>
    handleSubmit(
      async (values) => {
        if (unreadable !== undefined) return;
        setProblem(undefined);
        setUnplaced([]);
        try {
          const { location, recordNumber } = await createLocation({
            ...toLocationRequest(values),
            checkMatches: true,
            confirmedDifferentFrom,
          });
          setDuplicates(undefined);
          clear();
          void refreshLocations(queryClient);
          // Cancelled while it was sent: it is in the index, and the report stays as it was.
          if (!isOpen.current) return;
          if (location) onChosen(location.id);
          else setUnreadable(recordNumber ?? 0);
        } catch (e) {
          const matches = locationDuplicates(e);
          setDuplicates(matches && { matches, of: look() });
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
            setProblem(e);
          }
        }
      },
      () => setFailedSubmits((n) => n + 1),
    )();

  // The review is of one place: another one typed ends it.
  const reviewing = duplicates && asksTheSame(duplicates.of, request) ? duplicates : undefined;
  if (duplicates && !reviewing) setDuplicates(undefined);

  return (
    <Form
      id={formId}
      label="New location"
      onSubmit={(e) => {
        // The window is a portal inside the report's form in the React tree: its submit must not reach that form.
        e.preventDefault();
        e.stopPropagation();
        void save();
      }}
      className={styles.dialogForm}
    >
      {problem !== undefined && <ProblemMessage error={problem} action="Could not create the location" />}
      <ErrorSummary
        formId={formId}
        errors={formState.errors}
        labels={locationLabels}
        other={unplaced}
        submitCount={failedSubmits}
      />
      {reviewing && (
        <LocationDuplicateReview
          matches={reviewing.matches}
          mode="create"
          isSending={formState.isSubmitting}
          onConfirm={(ids) => void save(ids)}
          onUse={onChosen}
        />
      )}
      <div ref={fields} className={styles.dialogFields}>
        <LocationFields
          formId={formId}
          control={control}
          isReadOnly={false}
          loaded={blank}
          afterAddress={!reviewing && <LocationMatches request={request} onUse={onChosen} />}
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
      {unreadable !== undefined ? (
        <StatusMessage
          kind="warning"
          title={unreadable > 0 ? `Location ${unreadable} was created` : 'The location was created'}
        >
          It could not be read back, so it was not put on the report. Search for it in the picker, or ask someone who
          can read locations to add it.
        </StatusMessage>
      ) : (
        <p className={styles.muted}>A new location stays in the location index even if the report is not saved.</p>
      )}
      <div className={dialogStyles.actions}>
        <Button onPress={onCancel}>{unreadable !== undefined ? 'Close' : 'Cancel'}</Button>
        <Button type="submit" variant="primary" isDisabled={formState.isSubmitting || unreadable !== undefined}>
          Create location
        </Button>
      </div>
    </Form>
  );
}
