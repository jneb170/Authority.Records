// The marker in a name list (Documents/specs/1.16-warrants.md, D29, PR 6): on each row whose person has an active warrant
// the reader can see, or a restricted one (D21), in words, never colour alone. Asked in one batch over the page's names
// (POST /warrants/active-for-names, so the names contract does not change and no id goes in a URL), and only of a user
// who may read warrants and names: anyone else gets no marker and no call.
import { useQuery } from '@tanstack/react-query';
import { warrantMarkersQuery, type WarrantMarker as Marker } from './api';
import { useCanSeeWarrantsOnName } from './WarrantsOnName';
import styles from './warrants.module.css';

/** The markers for these names, by name id; asked only when the user may see them and there are names to ask about. */
export function useWarrantMarkers(nameIds: readonly string[]) {
  const canSee = useCanSeeWarrantsOnName();
  // Sorted and unique, so a sort or a refetch of the same page asks once.
  const ids = [...new Set(nameIds)].sort();
  const enabled = canSee && ids.length > 0;
  const { data, error, isPending } = useQuery({ ...warrantMarkersQuery(ids), enabled });
  const byName = new Map((data ?? []).map((m) => [m.nameId, m] as const));
  // While the markers are read, a row without one says nothing yet: the list says so, so it is not taken for none.
  return { canSee, markers: byName, checking: enabled && isPending, error: canSee ? error : null };
}

/** "Active warrant" (or how many), and "Restricted warrant on file", as text on the alert pair; nothing for no marker. */
export function WarrantMarker({ marker }: { marker: Marker | undefined }) {
  if (!marker || (marker.activeCount === 0 && !marker.restricted)) return null;
  return (
    <span className={styles.marker}>
      {marker.activeCount > 0 && (
        <span className={`${styles.badge} ${styles.alertBadge}`}>
          {marker.activeCount === 1 ? 'Active warrant' : `${marker.activeCount} active warrants`}
        </span>
      )}
      {/* A space between the words for a screen reader; the flex gap spaces them on screen. */}
      {marker.activeCount > 0 && marker.restricted && ' '}
      {marker.restricted && <span className={`${styles.badge} ${styles.alertBadge}`}>Restricted warrant on file</span>}
    </span>
  );
}
