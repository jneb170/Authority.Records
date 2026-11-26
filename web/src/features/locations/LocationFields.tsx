// The location form's sections, shared by the record screen and the new-location screen. One <section> with its own
// heading per part of the address, in the order of locationSections (locationForm.ts), so the location index upgrade
// (roadmap 1.12) adds a section here and in locationForm.ts without touching the others.
import type { ReactNode } from 'react';
import { useWatch, type Control } from 'react-hook-form';
import { FormTextField } from '../../components/form';
import { StatusMessage } from '../../components/StatusMessage';
import { LocationPicklists } from './api';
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
}

export function LocationFields({ formId, control, isReadOnly, loaded, afterCity }: LocationFieldsProps) {
  const common = { formId, control, isReadOnly };
  const street = streetSection.labels;
  const city = citySection.labels;
  const place = placeSection.labels;
  const coordinates = useWatch({ control, name: 'coordinates' });
  const coordinatesHint =
    !isReadOnly && coordinates.trim() && !parseCoordinates(coordinates)
      ? 'This does not read as latitude, longitude (for example 33.0198, -96.6989). It can still be saved.'
      : 'Latitude, longitude, for example 33.0198, -96.6989';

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
            description="A park, school, business or landmark people know the place by"
          />
          <FormTextField
            {...common}
            name="coordinates"
            label={place.coordinates}
            maxLength={100}
            mono
            description={isReadOnly ? undefined : coordinatesHint}
          />
        </div>
        <FormTextField
          {...common}
          name="address"
          label={place.address}
          maxLength={500}
          description={isReadOnly ? undefined : 'The whole address on one line, as a geocoder or the map writes it'}
        />
        <FormTextField {...common} name="comments" label={place.comments} maxLength={500} multiline rows={3} />
      </section>

      <section className={styles.card} aria-labelledby={`${formId}-sec-map`}>
        <h2 id={`${formId}-sec-map`} className={styles.cardTitle}>
          Map
        </h2>
        {/* GAP (Documents/specs/web-locations.md, "The map" and "API gaps"): the map needs the jurisdiction's Maps
            key and the agency's start point, served to location.read holders on a route of their own (not on
            /agency/settings, which every role reads). The API does not serve them yet. */}
        <StatusMessage kind="info">
          The map is not in the new interface yet. To see this place on a map or pick it from one, open the classic
          view.
        </StatusMessage>
      </section>
    </>
  );
}
