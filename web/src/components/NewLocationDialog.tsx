// A new location record from the picker's typed text (LocationSearchModal's create mode, without the map). The
// server is the authority: CreateLocationCommandValidator's rules are mirrored for quick feedback, and its errors
// land on the fields. Before creating, the index is searched again on the street and city, so a place that exists
// is chosen rather than entered twice (search before create, rms-data-entry).
import { useMemo, useState, type FormEvent } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Dialog, Heading, Modal } from 'react-aria-components';
import { ModalOverlay } from '../layout/actionSlot';
import { ApiProblem, ProblemCodes } from '../api/problems';
import { unwrap, api } from '../api/client';
import { Button } from './Button';
import { ProblemMessage } from './ProblemMessage';
import { StatusMessage } from './StatusMessage';
import { SelectField, TextField } from './fields';
import { serverFieldKey } from './form';
import dialogStyles from './ConfirmDialog.module.css';
import { createLocation, picklistQuery, type Location, type LocationRequest } from '../api/lookups';
import { locationLine, locationSub } from './LocationPicker';
import { matchStreet } from '../features/locations/PossibleMatches';
import styles from './pickers.module.css';
import { useReportUnsaved } from './useUnsavedGuard';

type Field = 'streetNumber' | 'streetAddress' | 'aptSuite' | 'city' | 'zip' | 'commonPlaceName';

/** CreateLocationCommandValidator's column limits. */
const limits: Record<Field, number> = {
  streetNumber: 20,
  streetAddress: 200,
  aptSuite: 50,
  city: 100,
  zip: 10,
  commonPlaceName: 250,
};

const labels: Record<Field, string> = {
  streetNumber: 'Street number',
  streetAddress: 'Street',
  aptSuite: 'Apt or suite',
  city: 'City',
  zip: 'ZIP',
  commonPlaceName: 'Common place name',
};

/** "1200 Main St" → number 1200 and street "Main St"; anything else is the street. */
export function splitTyped(typed: string): { streetNumber: string; streetAddress: string } {
  const m = /^(\d+[A-Za-z]?(?:-\d+)?)\s+(.+)$/.exec(typed.trim());
  const [, streetNumber, streetAddress] = m ?? [];
  return streetNumber && streetAddress
    ? { streetNumber, streetAddress }
    : { streetNumber: '', streetAddress: typed.trim() };
}

export interface NewLocationDialogProps {
  typed: string;
  agencyState: string;
  /** picklist.read: without it the State list is not offered and the state is left blank. */
  canReadPicklists: boolean;
  onCancel: () => void;
  onChosen: (location: Location) => void;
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
  const queryClient = useQueryClient();
  const states = useQuery({ ...picklistQuery('State'), enabled: canReadPicklists });
  const [values, setValues] = useState<Record<Field, string>>(() => ({
    ...splitTyped(typed),
    aptSuite: '',
    city: '',
    zip: '',
    commonPlaceName: '',
  }));
  const [stateId, setStateId] = useState<string>();
  const [errors, setErrors] = useState<Partial<Record<Field, string>>>({});
  const [problem, setProblem] = useState<unknown>();
  const [matches, setMatches] = useState<Location[]>();
  const [busy, setBusy] = useState(false);
  /** Set when the location was created but could not be read back: its record number (0 when unknown). */
  const [unreadable, setUnreadable] = useState<number>();

  // The agency's state is the default, through the State picklist's values (as the Blazor modal matches them).
  const defaultStateId = useMemo(
    () => states.data?.find((s) => s.value.toLowerCase() === agencyState.toLowerCase())?.id,
    [states.data, agencyState],
  );
  const chosenState = stateId ?? defaultStateId ?? '';

  const set = (field: Field) => (value: string) => {
    setValues((v) => ({ ...v, [field]: value }));
    setErrors((e) => ({ ...e, [field]: undefined }));
    setMatches(undefined);
  };

  const check = () => {
    const found: Partial<Record<Field, string>> = {};
    if (!values.streetAddress.trim()) found.streetAddress = 'Enter the street.';
    if (!values.city.trim()) found.city = 'Enter the city.';
    for (const f of Object.keys(limits) as Field[])
      if (values[f].length > limits[f]) found[f] = `Must be ${limits[f]} characters or fewer.`;
    setErrors(found);
    return Object.keys(found).length === 0;
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    // The dialog is a portal inside the report's form in the React tree: keep its submit from reaching that form.
    event.preventDefault();
    event.stopPropagation();
    if (!check() || busy || unreadable !== undefined) return;
    setBusy(true);
    setProblem(undefined);
    try {
      if (matches === undefined) {
        const existing = await unwrap(() =>
          // POST /locations/search, so an address never travels in a URL (#342).
          api.POST('/api/v1/locations/search', {
            body: {
              addressContains: matchStreet(values.streetAddress).name || values.streetAddress.trim(),
              city: values.city.trim(),
              pageSize: 10,
            },
          }),
        );
        if (existing.items.length > 0) {
          setMatches(existing.items);
          return;
        }
      }
      const body: LocationRequest = {
        streetNumber: values.streetNumber.trim() || null,
        streetAddress: values.streetAddress.trim(),
        aptSuite: values.aptSuite.trim() || null,
        city: values.city.trim(),
        zip: values.zip.trim() || null,
        commonPlaceName: values.commonPlaceName.trim() || null,
        stateId: chosenState || null,
      };
      // A 201 carries only { recordNumber } when the read-back failed or your roles may create but not read
      // locations (LocationApiEndpoints.CreateAsync): the location exists, but there is no id to put on the report.
      const created: unknown = await createLocation(body);
      void queryClient.invalidateQueries({ queryKey: ['locations'] });
      if (created && typeof created === 'object' && 'id' in created && typeof created.id === 'string') {
        onChosen(created as Location);
      } else {
        const recordNumber = (created as { recordNumber?: unknown } | undefined)?.recordNumber;
        setUnreadable(typeof recordNumber === 'number' ? recordNumber : 0);
      }
    } catch (e) {
      if (e instanceof ApiProblem && e.code === ProblemCodes.validation) {
        const placed: Partial<Record<Field, string>> = {};
        const rest: string[] = [];
        for (const [name, messages] of Object.entries(e.problem.errors ?? {})) {
          const field = (Object.keys(limits) as Field[]).find((f) => f.toLowerCase() === serverFieldKey(name));
          if (field) placed[field] = messages.join(' ');
          else rest.push(messages.join(' '));
        }
        setErrors(placed);
        if (rest.length) setProblem(e);
      } else {
        setProblem(e);
      }
    } finally {
      setBusy(false);
    }
  };

  const field = (f: Field, extra: { isRequired?: boolean; mono?: boolean } = {}) => (
    <TextField
      id={`new-location-${f}`}
      label={labels[f]}
      value={values[f]}
      onChange={set(f)}
      error={errors[f]}
      maxLength={limits[f]}
      {...extra}
    />
  );

  return (
    <ModalOverlay isOpen onOpenChange={(open) => !open && onCancel()} isDismissable className={dialogStyles.overlay}>
      <Modal className={`${dialogStyles.modal} ${styles.wideModal}`}>
        <Dialog className={dialogStyles.dialog}>
          <Heading slot="title" className={dialogStyles.title}>
            New location
          </Heading>
          <form onSubmit={(e) => void submit(e)} noValidate aria-label="New location">
            <div className={styles.grid3}>
              {field('streetNumber', { mono: true })}
              <div className={styles.span2}>{field('streetAddress', { isRequired: true })}</div>
              {field('aptSuite')}
              <div className={styles.span2}>{field('city', { isRequired: true })}</div>
              <SelectField
                id="new-location-state"
                label="State"
                options={(states.data ?? []).map((s) => ({ id: s.id, label: s.label }))}
                selectedKey={chosenState}
                onSelectionChange={setStateId}
              />
              {field('zip', { mono: true })}
              <div className={styles.span2}>{field('commonPlaceName')}</div>
            </div>
            <p className={styles.muted}>A new location stays in the location index even if the report is not saved.</p>
            {matches && matches.length > 0 && (
              <StatusMessage kind="warning" title="These locations may be the same place">
                <ul className={styles.matchList}>
                  {matches.map((m) => (
                    <li key={m.id}>
                      <span>
                        {locationLine(m)}, {locationSub(m)} (ID {m.recordNumber})
                      </span>
                      <Button onPress={() => onChosen(m)}>Use this one</Button>
                    </li>
                  ))}
                </ul>
              </StatusMessage>
            )}
            {problem !== undefined && <ProblemMessage error={problem} action="Could not create the location" />}
            {unreadable !== undefined && (
              <StatusMessage
                kind="warning"
                title={unreadable > 0 ? `Location ${unreadable} was created` : 'The location was created'}
              >
                It could not be read back, so it was not put on the report. Search for it in the picker, or ask someone
                who can read locations to add it.
              </StatusMessage>
            )}
            <div className={dialogStyles.actions}>
              <Button onPress={onCancel}>{unreadable !== undefined ? 'Close' : 'Cancel'}</Button>
              <Button type="submit" variant="primary" isDisabled={busy || unreadable !== undefined}>
                {matches && matches.length > 0 ? 'Create anyway' : 'Create location'}
              </Button>
            </div>
          </form>
        </Dialog>
      </Modal>
    </ModalOverlay>
  );
}
