// The location form, shared by the record screen and the new-location screen (roadmap 1.12, D1, D2): the kind first, then only what a
// location of that kind has, so where it is stands in one card. What is optional and empty (the point, what the place is called and holds)
// is one line with a button for each while editing (EmptyParts), and a blank field is left out while reading.
import { useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useController, useFormState, useWatch, type Control, type FieldErrors } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { Split } from 'lucide-react';
import { Button } from '../../components/Button';
import { ChoiceField } from '../../components/ChoiceField';
import { EmptyParts } from '../../components/EmptyParts';
import { CheckboxField, SelectField, TextField } from '../../components/fields';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { FormTextField, fieldId } from '../../components/form';
import { StatusMessage } from '../../components/StatusMessage';
import { usePartFolding } from '../../components/usePartFolding';
import { LocationPicklists, picklistQuery, premiseTypesQuery, type Location } from './api';
import { LocationMapSection } from './map/LocationMap';
import { placeFields } from './map/placeFields';
import { PicklistField } from './PicklistField';
import {
  kindHas,
  locationLabels as labels,
  addressGoes,
  notKept,
  unreadCoordinates,
  type LocationField,
  type LocationFormValues,
} from './locationForm';
import { kindHelp, locationKinds, type LocationKind } from './sections/kind';
import { looksSwapped, pastedPair, pointText, sourceText, typedPoint } from './sections/point';
import { unitTypes } from './sections/street';
import { asIntersection } from './twoStreets';
import styles from './locations.module.css';

export interface LocationFieldsProps {
  formId: string;
  control: Control<LocationFormValues>;
  isReadOnly: boolean;
  /** The values the record was loaded with (a retired picklist item stays an option). */
  loaded: LocationFormValues;
  /** The record, for what the form shows and does not edit: where its point came from, and text that is no point. */
  location?: Location;
  /** A named place that came without a name: it is not asked for one (`needsNoName`). */
  isNameOptional?: boolean;
  /** Shown right after the address: the possible matches, seen before Save on any width. */
  afterAddress?: ReactNode;
  /** What the map shows, for its label: the street line, or "the new location". */
  mapTitle: string;
  /** Values that come together (a place picked on the map, a pasted pair), for the form to take, each one marked as edited. */
  onFill: (fields: Partial<LocationFormValues>) => void;
  /** Another kind was chosen: what the form was refused for before may not be asked of it. */
  onKindChange: () => void;
  /** Changes when the form starts over ("Save and new"), so the map closes and forgets the last pick and search. */
  mapResetKey?: number;
}

/** The optional parts of the form and their fields: folded away while every one is blank. */
const parts = [
  { key: 'point', headingId: 'sec-point', first: 'latitude', fields: ['latitude', 'longitude'] },
  {
    key: 'about',
    headingId: 'sec-about',
    first: 'commonPlaceName',
    fields: ['commonPlaceName', 'otherNames', 'placeDescription', 'premiseTypeCode', 'floors', 'address', 'comments'],
  },
] as const satisfies readonly { key: string; headingId: string; first: LocationField; fields: LocationField[] }[];
type PartKey = (typeof parts)[number]['key'];

/** The fields that say what a place of this kind is, shown first and not again among the optional ones. */
const leadFields: Record<LocationKind, readonly LocationField[]> = {
  Address: [],
  Intersection: [],
  NamedPlace: ['commonPlaceName'],
  DescribedPlace: ['placeDescription'],
  CoordinatesOnly: ['latitude', 'longitude'],
};

/** Where typing starts on a new location of this kind. */
export const firstField: Record<LocationKind, LocationField> = {
  Address: 'streetNumber',
  Intersection: 'streetAddress',
  NamedPlace: 'commonPlaceName',
  DescribedPlace: 'placeDescription',
  CoordinatesOnly: 'latitude',
};

export function LocationFields({
  formId,
  control,
  isReadOnly,
  loaded,
  location,
  isNameOptional = false,
  afterAddress,
  mapTitle,
  onFill,
  onKindChange,
  mapResetKey,
}: LocationFieldsProps) {
  // The agency's picklists, for matching a place picked on the map, or a street typed whole, to their items.
  const directions = useQuery(picklistQuery(LocationPicklists.direction)).data ?? [];
  const streetTypes = useQuery(picklistQuery(LocationPicklists.streetType)).data ?? [];
  const states = useQuery(picklistQuery(LocationPicklists.state)).data ?? [];
  const countries = useQuery(picklistQuery(LocationPicklists.country)).data ?? [];
  const values = useWatch({ control }) as LocationFormValues;
  const { errors } = useFormState({ control });
  const kind = values.kind;
  const lead = leadFields[kind];
  const unread = unreadCoordinates(location);

  // A description shown stays for the visit: emptied to be typed again, it must not go from under the cursor.
  const [hasDescription, setHasDescription] = useState(false);
  if (!hasDescription && values.placeDescription.trim()) setHasDescription(true);

  // What a reader sees: the fields that hold something. Whoever edits sees every field of the kind.
  const shows = (field: LocationField) => kindHas(kind, field) && (!isReadOnly || Boolean(values[field].trim()));
  const ownFields = (key: PartKey) =>
    (parts.find((p) => p.key === key)?.fields ?? []).filter(
      (f: LocationField) =>
        !lead.includes(f) &&
        kindHas(kind, f) &&
        (f !== 'address' || !addressGoes(values)) &&
        // Any kind can have a description, but only one is asked for it: elsewhere it is shown where there is one.
        (f !== 'placeDescription' || hasDescription || Boolean(loaded.placeDescription)),
    );
  const isFilled = (key: PartKey) =>
    (key === 'point' && unread !== undefined) || ownFields(key).some((f) => values[f].trim() || errors[f]);
  const folding = usePartFolding(parts, isFilled);
  const isOpen = (key: PartKey) => ownFields(key).length > 0 && (isReadOnly ? isFilled(key) : folding.kept.has(key));
  const open = (key: PartKey) => {
    folding.open(key);
    const first = ownFields(key)[0];
    if (first) focusWhenPresent(() => document.getElementById(fieldId(formId, first)));
  };

  // A "33.0198, -96.6989" in one box goes into both: at once when it is pasted, and on leaving the box when it is typed, since what is
  // typed so far ("33.0198, -9") reads as a pair before it is whole.
  const fill = useRef(onFill);
  useEffect(() => {
    fill.current = onFill;
  });
  const { latitude, longitude } = values;
  const before = useRef({ latitude, longitude });
  useEffect(() => {
    const was = before.current;
    before.current = { latitude, longitude };
    const pasted = (text: string, old: string) => (Math.abs(text.length - old.length) > 1 ? pastedPair(text) : null);
    const pair = pasted(latitude, was.latitude) ?? pasted(longitude, was.longitude);
    if (pair) fill.current(pair);
  }, [latitude, longitude]);
  const splitPair = () => {
    const pair = isReadOnly ? null : (pastedPair(latitude) ?? pastedPair(longitude));
    if (pair) onFill(pair);
  };

  const lost = isReadOnly ? [] : notKept(values);
  const intersection =
    isReadOnly ||
    (kind === 'Address' && values.streetNumber.trim()) ||
    values.crossStreetName.trim() ||
    !(kind === 'Address' || kind === 'Intersection')
      ? null
      : asIntersection(values, { directions, streetTypes });
  const common = { formId, control, isReadOnly };
  const point = typedPoint(values);
  const pointFields = (
    <PointFields
      {...common}
      values={values}
      location={location}
      unread={unread}
      errors={errors}
      isLead={kind === 'CoordinatesOnly'}
      onLeave={splitPair}
    />
  );

  return (
    <>
      <section className={styles.card} aria-labelledby={`${formId}-sec-where`}>
        <h2 id={`${formId}-sec-where`} className={styles.cardTitle}>
          Where it is
        </h2>
        {/* While reading, the page's heading says the kind. */}
        {!isReadOnly && (
          <KindField
            formId={formId}
            control={control}
            onLeaveIntersection={() => {
              // Its one-line address was written from the two streets, so it is not the address of anything else.
              if (loaded.kind === 'Intersection' && values.address === loaded.address) onFill({ address: '' });
            }}
            onChanged={onKindChange}
          />
        )}
        {!isReadOnly && (
          <p className={styles.formNote} role="status">
            {lost.length > 0 && `Not kept with this kind of location: ${lost.join(', ')}.`}
          </p>
        )}
        {kind === 'NamedPlace' && shows('commonPlaceName') && (
          <FormTextField
            {...common}
            name="commonPlaceName"
            label={labels.commonPlaceName}
            isRequired={!isReadOnly && !isNameOptional}
            maxLength={250}
            autoCapitalize="words"
            spellCheck={false}
            help={isReadOnly ? undefined : 'What people call it: a park, school, business or landmark.'}
          />
        )}
        {kind === 'DescribedPlace' && shows('placeDescription') && (
          <DescriptionField {...common} isRequired={!isReadOnly} />
        )}
        {kind === 'CoordinatesOnly' && pointFields}
        {kindHas(kind, 'streetAddress') && (
          <StreetFields
            {...common}
            loaded={loaded}
            kind={kind}
            shows={shows}
            isRequired={!isReadOnly && (kind === 'Address' || kind === 'Intersection')}
          />
        )}
        {intersection && (
          <StatusMessage
            kind="info"
            actions={
              <Button
                variant="secondary"
                onPress={() => {
                  onFill(intersection);
                  onKindChange();
                  focusWhenPresent(() => document.getElementById(fieldId(formId, 'crossStreetName')));
                }}
              >
                <Split aria-hidden="true" />
                Record both streets
              </Button>
            }
          >
            This reads as two streets. As an intersection, it is found by either one.
          </StatusMessage>
        )}
        <div className={styles.cityGrid}>
          {shows('city') && (
            <FormTextField
              {...common}
              name="city"
              label={labels.city}
              isRequired={!isReadOnly && (kind === 'Address' || kind === 'Intersection')}
              maxLength={100}
              className={styles.cityName}
              autoCapitalize="words"
            />
          )}
          {shows('stateId') && (
            <PicklistField
              {...common}
              name="stateId"
              label={labels.stateId}
              picklist={LocationPicklists.state}
              loadedId={loaded.stateId}
            />
          )}
          {shows('zip') && (
            <FormTextField {...common} name="zip" label={labels.zip} maxLength={10} mono inputMode="numeric" />
          )}
          {shows('county') && (
            <FormTextField {...common} name="county" label={labels.county} maxLength={100} autoCapitalize="words" />
          )}
          {shows('countryId') && (
            <PicklistField
              {...common}
              name="countryId"
              label={labels.countryId}
              picklist={LocationPicklists.country}
              loadedId={loaded.countryId}
            />
          )}
        </div>
      </section>

      {afterAddress}

      <LocationMapSection
        key={mapResetKey}
        formId={formId}
        isReadOnly={isReadOnly}
        point={point}
        title={mapTitle}
        fillsAddress={kind === 'Address' || kind === 'NamedPlace'}
        onPlace={(place) => onFill(placeFields(place, { directions, streetTypes, states, countries }, kind))}
      />

      {isOpen('point') && (
        <section className={styles.card} aria-labelledby="sec-point">
          <h2 id="sec-point" tabIndex={-1} className={styles.cardTitle}>
            Coordinates
          </h2>
          {pointFields}
        </section>
      )}

      {isOpen('about') && (
        <section className={styles.card} aria-labelledby="sec-about">
          <h2 id="sec-about" tabIndex={-1} className={styles.cardTitle}>
            About the place
          </h2>
          <AboutFields {...common} shows={(f) => ownFields('about').includes(f as never) && shows(f)} loaded={loaded} />
        </section>
      )}

      {!isReadOnly && (
        <EmptyParts
          id={`${formId}-not-entered`}
          title="Not entered yet"
          parts={parts
            .filter((p) => !isOpen(p.key) && ownFields(p.key).length > 0)
            .map((p) => ({
              headingId: p.headingId,
              label: p.key === 'point' ? 'Coordinates' : 'About the place',
              add: [
                {
                  label:
                    p.key === 'point'
                      ? 'Add coordinates'
                      : kind === 'NamedPlace'
                        ? 'Add premises or comments'
                        : 'Add name, premises, comments',
                  onPress: () => open(p.key),
                },
              ],
              onOpen: () => folding.keep(p.key),
            }))}
        />
      )}
    </>
  );
}

interface FieldProps {
  formId: string;
  control: Control<LocationFormValues>;
  isReadOnly: boolean;
}

/** The kind, one tap. */
function KindField({
  formId,
  control,
  onLeaveIntersection,
  onChanged,
}: Omit<FieldProps, 'isReadOnly'> & { onLeaveIntersection: () => void; onChanged: () => void }) {
  const { field, fieldState } = useController({ name: 'kind', control });
  const id = fieldId(formId, 'kind');
  return (
    <ChoiceField
      id={id}
      label={labels.kind}
      options={locationKinds}
      value={field.value}
      onChange={(next) => {
        if (field.value === 'Intersection' && next !== 'Intersection') onLeaveIntersection();
        field.onChange(next);
        onChanged();
      }}
      help={kindHelp}
      error={fieldState.error?.message}
    />
  );
}

function StreetFields({
  loaded,
  kind,
  shows,
  isRequired,
  ...common
}: FieldProps & {
  loaded: LocationFormValues;
  kind: LocationKind;
  shows: (field: LocationField) => boolean;
  isRequired: boolean;
}) {
  const isIntersection = kind === 'Intersection';
  return (
    <>
      <div className={isIntersection ? styles.cornerGrid : styles.streetGrid}>
        {shows('streetNumber') && (
          <FormTextField {...common} name="streetNumber" label={labels.streetNumber} maxLength={20} mono />
        )}
        {shows('preDirectionId') && (
          <PicklistField
            {...common}
            name="preDirectionId"
            label={labels.preDirectionId}
            picklist={LocationPicklists.direction}
            loadedId={loaded.preDirectionId}
          />
        )}
        {shows('streetAddress') && (
          <FormTextField
            {...common}
            name="streetAddress"
            label={labels.streetAddress}
            isRequired={isRequired}
            maxLength={200}
            className={styles.streetName}
            autoCapitalize="words"
          />
        )}
        {shows('streetTypeId') && (
          <PicklistField
            {...common}
            name="streetTypeId"
            label={labels.streetTypeId}
            picklist={LocationPicklists.streetType}
            loadedId={loaded.streetTypeId}
          />
        )}
        {shows('postDirectionId') && (
          <PicklistField
            {...common}
            name="postDirectionId"
            label={labels.postDirectionId}
            picklist={LocationPicklists.direction}
            loadedId={loaded.postDirectionId}
          />
        )}
        {shows('unitType') && (
          <CodeField {...common} name="unitType" options={unitTypes} loadedCode={loaded.unitType} />
        )}
        {shows('aptSuite') && <FormTextField {...common} name="aptSuite" label={labels.aptSuite} maxLength={50} />}
      </div>
      {isIntersection && (
        <div className={styles.cornerGrid} role="group" aria-label="Cross street">
          {shows('crossPreDirectionId') && (
            <PicklistField
              {...common}
              name="crossPreDirectionId"
              label={labels.crossPreDirectionId}
              picklist={LocationPicklists.direction}
              loadedId={loaded.crossPreDirectionId}
            />
          )}
          {shows('crossStreetName') && (
            <FormTextField
              {...common}
              name="crossStreetName"
              label={labels.crossStreetName}
              isRequired={isRequired}
              maxLength={200}
              className={styles.streetName}
              autoCapitalize="words"
            />
          )}
          {shows('crossStreetTypeId') && (
            <PicklistField
              {...common}
              name="crossStreetTypeId"
              label={labels.crossStreetTypeId}
              picklist={LocationPicklists.streetType}
              loadedId={loaded.crossStreetTypeId}
            />
          )}
          {shows('crossPostDirectionId') && (
            <PicklistField
              {...common}
              name="crossPostDirectionId"
              label={labels.crossPostDirectionId}
              picklist={LocationPicklists.direction}
              loadedId={loaded.crossPostDirectionId}
            />
          )}
        </div>
      )}
    </>
  );
}

function DescriptionField({ isRequired = false, ...common }: FieldProps & { isRequired?: boolean }) {
  return (
    <FormTextField
      {...common}
      name="placeDescription"
      label={labels.placeDescription}
      isRequired={isRequired}
      multiline
      rows={2}
      help={common.isReadOnly ? undefined : 'Where it is, in words somebody else could find it by.'}
    />
  );
}

/** Latitude and longitude, where the point came from, and recorded text that is no point (roadmap 1.12, D4, D11). */
function PointFields({
  values,
  location,
  unread,
  errors,
  isLead,
  onLeave,
  ...common
}: FieldProps & {
  values: LocationFormValues;
  location: Location | undefined;
  unread: string | undefined;
  errors: FieldErrors<LocationFormValues>;
  isLead: boolean;
  /** Either box was left. */
  onLeave: () => void;
}) {
  // A listener on the boxes' container, which takes no input of its own; the container is there whenever they can be edited.
  const boxes = useRef<HTMLDivElement>(null);
  const leave = useRef(onLeave);
  useEffect(() => {
    leave.current = onLeave;
  });
  useEffect(() => {
    const container = boxes.current;
    if (!container || common.isReadOnly) return;
    const onFocusOut = () => leave.current();
    container.addEventListener('focusout', onFocusOut);
    return () => container.removeEventListener('focusout', onFocusOut);
  }, [common.isReadOnly]);
  const { field: dismiss } = useController({ name: 'dismissCoordinates', control: common.control });
  const point = typedPoint(values);
  const isRecorded =
    location?.latitude != null &&
    location.longitude != null &&
    point !== undefined &&
    pointText(point) === pointText({ lat: location.latitude, lng: location.longitude });
  const source = !point
    ? ''
    : isRecorded
      ? sourceText(location.coordinateSource, location.geocodeQuality, location.coordinateAccuracyMeters)
      : values.pointFrom === pointText(point)
        ? sourceText(values.pointSource, values.pointQuality)
        : sourceText('Typed');
  const blank = !values.latitude.trim() && !values.longitude.trim();
  const box = { mono: true, maxLength: 60, spellCheck: false } as const;
  return (
    <>
      {unread !== undefined && blank && (
        <div className={styles.unread}>
          <p>
            Recorded as text that is not a point: <q>{unread}</q>.{' '}
            {!common.isReadOnly && 'Enter the latitude and longitude it stands for.'}
          </p>
          {/* Whoever is not shown all of the text cannot take it away: the server keeps it. */}
          {!common.isReadOnly && !unread.includes('[Withheld]') && (
            <CheckboxField
              label="Take this text away: nobody can tell what point it was"
              isSelected={dismiss.value === 'yes'}
              onChange={(yes) => dismiss.onChange(yes ? 'yes' : '')}
              error={errors.dismissCoordinates?.message}
            />
          )}
        </div>
      )}
      {(!common.isReadOnly || !blank) && (
        <div ref={boxes} className={styles.pointGrid}>
          <FormTextField
            {...common}
            {...box}
            name="latitude"
            label={labels.latitude}
            isRequired={isLead && !common.isReadOnly}
            help={common.isReadOnly ? undefined : 'Decimal degrees. Paste "33.0198, -96.6989" here to fill both boxes.'}
          />
          <FormTextField
            {...common}
            {...box}
            name="longitude"
            label={labels.longitude}
            help={
              common.isReadOnly ? undefined : 'Decimal degrees, below zero in the mainland United States: -96.6989.'
            }
            isRequired={isLead && !common.isReadOnly}
          />
          {source && <p className={styles.pointSource}>{source}.</p>}
        </div>
      )}
      {!common.isReadOnly && (
        <p className={styles.formNote} role="status">
          {looksSwapped(values) && 'These look swapped: a place in the United States has a longitude below zero.'}
        </p>
      )}
    </>
  );
}

function AboutFields({
  shows,
  loaded,
  ...common
}: FieldProps & { shows: (field: LocationField) => boolean; loaded: LocationFormValues }) {
  const premiseTypes = useQuery(premiseTypesQuery);
  const options = useMemo(() => premiseTypes.data?.map((c) => ({ id: c.code, label: c.meaning })), [premiseTypes.data]);
  return (
    <>
      <div className={styles.aboutGrid}>
        {shows('commonPlaceName') && (
          <FormTextField
            {...common}
            name="commonPlaceName"
            label={labels.commonPlaceName}
            maxLength={250}
            autoCapitalize="words"
            spellCheck={false}
            help={common.isReadOnly ? undefined : 'A park, school, business or landmark people know the place by.'}
          />
        )}
        {shows('premiseTypeCode') && (
          <CodeField
            {...common}
            name="premiseTypeCode"
            options={options}
            loadedCode={loaded.premiseTypeCode}
            isUnavailable={premiseTypes.isError}
          />
        )}
        {shows('floors') && (
          <FormTextField {...common} name="floors" label={labels.floors} maxLength={3} mono inputMode="numeric" />
        )}
      </div>
      {shows('placeDescription') && <DescriptionField {...common} />}
      {shows('otherNames') && (
        <FormTextField
          {...common}
          name="otherNames"
          label={labels.otherNames}
          multiline
          rows={2}
          autoCapitalize="words"
          spellCheck={false}
          help={common.isReadOnly ? undefined : 'One name a line. A search finds the place by each of them.'}
        />
      )}
      {shows('address') && (
        <FormTextField
          {...common}
          name="address"
          label={labels.address}
          help={common.isReadOnly ? undefined : 'The whole address on one line, as a geocoder or the map writes it.'}
        />
      )}
      {shows('comments') && <FormTextField {...common} name="comments" label={labels.comments} multiline rows={3} />}
    </>
  );
}

/** A fixed code of the server's (a unit type, a premise type): a select to edit, its label to read. */
function CodeField({
  formId,
  control,
  isReadOnly,
  name,
  options,
  loadedCode,
  isUnavailable = false,
}: FieldProps & {
  name: 'unitType' | 'premiseTypeCode';
  /** Undefined while they load. */
  options: { id: string; label: string }[] | undefined;
  loadedCode: string;
  /** The list cannot be read (a role without its permission): the code stays as it is. */
  isUnavailable?: boolean;
}) {
  const { field, fieldState } = useController({ name, control });
  const id = fieldId(formId, name);
  const labelOf = (code: string) => options?.find((o) => o.id === code)?.label ?? code;
  if (isUnavailable) {
    return <TextField id={id} label={labels[name]} value={field.value ? 'Not available' : '—'} isReadOnly />;
  }
  if (isReadOnly)
    return <TextField id={id} label={labels[name]} value={options ? labelOf(field.value) : '…'} isReadOnly />;
  const listed = [{ id: '', label: 'Not set' }, ...(options ?? [])];
  if (loadedCode && !listed.some((o) => o.id === loadedCode)) listed.push({ id: loadedCode, label: loadedCode });
  return (
    <SelectField
      id={id}
      label={labels[name]}
      options={listed}
      selectedKey={field.value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      error={fieldState.error?.message}
    />
  );
}
