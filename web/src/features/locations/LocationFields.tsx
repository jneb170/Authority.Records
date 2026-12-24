// The location form's sections, shared by the record screen and the new-location screen. One <section> with its own
// heading per part of the address, in the order of locationSections (locationForm.ts), so the location index upgrade
// (roadmap 1.12) adds a section here and in locationForm.ts without touching the others.
import type { ReactNode } from 'react';
import { useWatch, type Control } from 'react-hook-form';
import { FormTextField } from '../../components/form';
import { useQuery } from '@tanstack/react-query';
import { LocationPicklists, picklistQuery } from './api';
import { LocationMapSection } from './map/LocationMap';
import { placeFields } from './map/placeFields';
import { PicklistField } from './PicklistField';
import { parseCoordinates, type LocationFormValues } from './locationForm';
import { citySection } from './sections/city';
import { placeSection } from './sections/place';
import { streetSection } from './sections/street';
import styles from './locations.module.css';

export interface LocationFieldsProps {
  formId: string;
  control: Control<LocationFormValues>;
  isReadOnly: boolean;
  /** The values the record was loaded with (a retired picklist item stays an option). */
  loaded: LocationFormValues;
  /** Shown right after the city section: the new form's possible matches, seen before Save on any width. */
  afterCity?: ReactNode;
  /** What the map shows, for its label: the street line, or "the new location". */
  mapTitle: string;
  /** Values picked on the map, for the form to take (each one marked as edited). */
  onPlace?: (fields: Partial<LocationFormValues>) => void;
  /** Changes when the form starts over ("Save and new"), so the map closes and forgets the last pick and search. */
  mapResetKey?: number;
}

export function LocationFields({
  formId,
  control,
  isReadOnly,
  loaded,
  afterCity,
  mapTitle,
  onPlace,
  mapResetKey,
}: LocationFieldsProps) {
  // The agency's picklists, for matching a place picked on the map to its items.
  const lists = {
    directions: useQuery(picklistQuery(LocationPicklists.direction)).data ?? [],
    streetTypes: useQuery(picklistQuery(LocationPicklists.streetType)).data ?? [],
    states: useQuery(picklistQuery(LocationPicklists.state)).data ?? [],
    countries: useQuery(picklistQuery(LocationPicklists.country)).data ?? [],
  };
  const common = { formId, control, isReadOnly };
  const street = streetSection.labels;
  const city = citySection.labels;
  const place = placeSection.labels;
  const coordinates = useWatch({ control, name: 'coordinates' });
  const coordinatesWarning =
    !isReadOnly && coordinates.trim() && !parseCoordinates(coordinates)
      ? 'This does not read as latitude, longitude (for example 33.0198, -96.6989). Correct or clear it: new coordinates are saved only when they can be read.'
      : undefined;

  return (
    <>
      <section className={styles.card} aria-labelledby={`${formId}-sec-street`}>
        <h2 id={`${formId}-sec-street`} className={styles.cardTitle}>
          {streetSection.title}
        </h2>
        <div className={styles.streetGrid}>
          <FormTextField {...common} name="streetNumber" label={street.streetNumber} maxLength={20} mono />
          <PicklistField
            {...common}
            name="preDirectionId"
            label={street.preDirectionId}
            picklist={LocationPicklists.direction}
            loadedId={loaded.preDirectionId}
          />
          <FormTextField
            {...common}
            name="streetAddress"
            label={street.streetAddress}
            isRequired
            maxLength={200}
            className={styles.streetName}
          />
          <PicklistField
            {...common}
            name="streetTypeId"
            label={street.streetTypeId}
            picklist={LocationPicklists.streetType}
            loadedId={loaded.streetTypeId}
          />
          <PicklistField
            {...common}
            name="postDirectionId"
            label={street.postDirectionId}
            picklist={LocationPicklists.direction}
            loadedId={loaded.postDirectionId}
          />
          <FormTextField {...common} name="aptSuite" label={street.aptSuite} maxLength={50} />
        </div>
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-sec-city`}>
        <h2 id={`${formId}-sec-city`} className={styles.cardTitle}>
          {citySection.title}
        </h2>
        <div className={styles.cityGrid}>
          <FormTextField
            {...common}
            name="city"
            label={city.city}
            isRequired
            maxLength={100}
            className={styles.cityName}
          />
          <PicklistField
            {...common}
            name="stateId"
            label={city.stateId}
            picklist={LocationPicklists.state}
            loadedId={loaded.stateId}
          />
          <FormTextField {...common} name="zip" label={city.zip} maxLength={10} mono />
          <PicklistField
            {...common}
            name="countryId"
            label={city.countryId}
            picklist={LocationPicklists.country}
            loadedId={loaded.countryId}
          />
        </div>
      </section>

      {afterCity}

      <section className={styles.card} aria-labelledby={`${formId}-sec-place`}>
        <h2 id={`${formId}-sec-place`} className={styles.cardTitle}>
          {placeSection.title}
        </h2>
        <div className={styles.grid2}>
          <FormTextField
            {...common}
            name="commonPlaceName"
            label={place.commonPlaceName}
            maxLength={250}
            help="A park, school, business or landmark people know the place by."
          />
          <FormTextField
            {...common}
            name="coordinates"
            label={place.coordinates}
            maxLength={100}
            mono
            description={coordinatesWarning}
            help={isReadOnly ? undefined : 'Latitude, longitude, for example 33.0198, -96.6989.'}
          />
        </div>
        <FormTextField
          {...common}
          name="address"
          label={place.address}
          maxLength={500}
          help={isReadOnly ? undefined : 'The whole address on one line, as a geocoder or the map writes it.'}
        />
        <FormTextField {...common} name="comments" label={place.comments} maxLength={500} multiline rows={3} />
      </section>

      <LocationMapSection
        key={mapResetKey}
        formId={formId}
        isReadOnly={isReadOnly}
        coordinates={coordinates}
        title={mapTitle}
        onPlace={onPlace && ((place) => onPlace(placeFields(place, lists)))}
      />
    </>
  );
}
