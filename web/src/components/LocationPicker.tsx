// The report's location: search the location index as you type, choose with Enter, or create one from what was
// typed (search before create; Documents/specs/web-incidents.md, "Location picker"), in the location form's own window.
import { useEffect, useEffectEvent, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { MapPin, X } from 'lucide-react';
import { Button } from './Button';
import { RequiredMarker } from './fields';
import { SearchComboBox } from './SearchComboBox';
import { locationQuery, locationSearchQuery, type Location } from '../api/lookups';
import { NewLocationDialog } from '../features/locations/NewLocationDialog';
import type { RecentRecord } from '../features/recent/api';
import { recentLabel } from '../features/recent/recentList';
import { useNoteUsed, useRecordField } from '../features/recent/recordFields';
import { useDebounced } from './useDebounced';
import { useReportTyping } from './useReportTyping';
import styles from './pickers.module.css';

/** The address as the lists show it: the street line, then city and ZIP. */
export const locationLine = (l: Pick<Location, 'streetLine' | 'streetAddress' | 'address'>) =>
  l.streetLine || l.streetAddress || l.address || '';
export const locationSub = (l: Pick<Location, 'city' | 'zip'>) => [l.city, l.zip].filter(Boolean).join(' ');

export interface LocationPickerProps {
  /** The input's id, for links to it. */
  id: string;
  value: string | null;
  onChange: (locationId: string | null) => void;
  /** location.read: the search and the chosen location's read need it. */
  canRead: boolean;
  /** Whether "New location…" is offered (location.write and location.read: its duplicate search runs first). */
  canCreate: boolean;
  /** picklist.read: the new location's State list needs it. */
  canReadPicklists: boolean;
  /** The agency's state code (settings.state), the new location's default state. */
  agencyState: string;
  error?: string | undefined;
  /** What the location is, when a screen has two ("Appearance location"); "Location" by default. */
  label?: string | undefined;
  /** What the box starts with, such as the address another system sent: searched for at once, chosen by nobody yet. */
  initialText?: string | undefined;
  /** Marked required (the box, while none is chosen), as the other fields mark it; the form still checks it. */
  isRequired?: boolean | undefined;
  /**
   * Whether a place can be dragged here from the Recent panel, or put here with its "Use" (roadmap 5.1), while the picker
   * is on the page: on a form that is being edited, not in a dialog, which the panel stands behind.
   */
  takesRecent?: boolean | undefined;
  /** The location the record has as saved, where this one is staged until then: Undo of a place from the panel goes with the save. */
  saved?: string | null | undefined;
  /** Opens with this place, dropped on the closed part it stands in from the Recent panel, or put there with "Use". */
  startWith?: RecentRecord | undefined;
  /** Told whether the box holds text of which nothing is chosen: the part it stands in stays open meanwhile. */
  onTyping?: ((typing: boolean) => void) | undefined;
  /** How many places were chosen for this field beside the picker: with each, what was typed goes, as after a choice here. */
  given?: number | undefined;
}

export function LocationPicker(props: LocationPickerProps) {
  if (!props.canRead)
    return (
      <div>
        <p className={styles.fakeLabel}>
          {props.label ?? 'Location'}
          <RequiredMarker isRequired={props.isRequired} />
        </p>
        <p className={styles.locationSub}>Your role cannot search or read locations, so one cannot be chosen here.</p>
      </div>
    );
  return <LocationSearch {...props} />;
}

function LocationSearch({
  id,
  value,
  onChange,
  canCreate,
  canReadPicklists,
  agencyState,
  error,
  label = 'Location',
  initialText = '',
  isRequired,
  takesRecent = false,
  saved,
  startWith,
  onTyping,
  given = 0,
}: LocationPickerProps) {
  const [text, setText] = useState(initialText);
  const [givenBefore, setGivenBefore] = useState(given);
  if (given !== givenBefore) {
    setGivenBefore(given);
    setText('');
  }
  useReportTyping(text, onTyping);
  const [creating, setCreating] = useState(false);
  const term = useDebounced(text.trim());
  const search = useQuery({ ...locationSearchQuery(term), enabled: term.length >= 2 });
  // Only results for what is typed now: an earlier term's answer is never listed, so Enter cannot choose it.
  const results =
    term.length >= 2 && term === text.trim() && !search.isPlaceholderData ? (search.data?.items ?? []) : [];

  const noteUsed = useNoteUsed();
  /** Chosen in the search, or just created. */
  const choose = (locationId: string) => {
    if (takesRecent) noteUsed('Location', locationId);
    onChange(locationId);
    setText('');
  };
  const recent = useRecordField({
    kind: 'place',
    label,
    hint: `Drop here to make this the ${label.toLowerCase()}.`,
    enabled: takesRecent,
    value,
    saved,
    take: (record) => {
      setText('');
      const place = recentLabel(record);
      if (value === record.recordId) return { text: `${label} is already ${place}.` };
      onChange(record.recordId);
      return { text: `${label} set to ${place}.`, undo: () => onChange(value) };
    },
  });
  const startWithPlace = useEffectEvent(() => startWith && recent.put(startWith));
  useEffect(() => startWithPlace(), []);

  return (
    <div {...recent.fieldProps} className={`${styles.picker} ${recent.fieldProps.className}`}>
      <ChosenLocation id={value} onClear={() => onChange(null)} label={label} />
      {recent.taken}
      <SearchComboBox<Location>
        id={id}
        label={value ? `Change the ${label.toLowerCase()}` : label}
        isRequired={Boolean(isRequired) && !value}
        placeholder="Part of the address or the place's name"
        autoCapitalize="words"
        description={search.isError ? 'Could not search the locations. Try again.' : undefined}
        error={error}
        inputValue={text}
        onInputChange={setText}
        items={results}
        isLoading={search.isFetching || term !== text.trim()}
        emptyText={search.isError ? 'Could not search the locations. Try again.' : 'No location matches.'}
        getKey={(l) => l.id}
        textValue={(l) => `${locationLine(l)}, ${locationSub(l)}, location ${l.recordNumber}`}
        renderItem={(l) => (
          <span className={styles.option}>
            <span>{locationLine(l)}</span>
            <span className={styles.optionSub}>
              {locationSub(l)} · {l.commonPlaceName ? `${l.commonPlaceName} · ` : ''}ID {l.recordNumber}
            </span>
          </span>
        )}
        onChoose={(l) => choose(l.id)}
        action={
          canCreate && term.length >= 2
            ? { label: `New location from “${text.trim()}”…`, onAction: () => setCreating(true) }
            : undefined
        }
      />
      {creating && (
        <NewLocationDialog
          typed={text.trim()}
          agencyState={agencyState}
          canReadPicklists={canReadPicklists}
          onCancel={() => setCreating(false)}
          onChosen={(locationId) => {
            setCreating(false);
            choose(locationId);
          }}
        />
      )}
      {recent.note}
    </div>
  );
}

function ChosenLocation({ id, onClear, label }: { id: string | null; onClear: () => void; label: string }) {
  const { data, error } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) });
  if (!id) return null;
  return (
    <div className={styles.locationValue}>
      <MapPin aria-hidden="true" />
      <div className={styles.grow}>
        <p className={styles.locationLine}>
          {data ? locationLine(data) : error ? 'The chosen location could not be read.' : 'Loading…'}
        </p>
        {data && <p className={styles.locationSub}>{locationSub(data)}</p>}
      </div>
      <Button variant="quiet" onPress={onClear} aria-label={`Clear the ${label.toLowerCase()}`}>
        <X aria-hidden="true" />
      </Button>
    </div>
  );
}
