// The arrest location in read mode: its address from the location index, linked to its record. Shown only to a user
// who may read locations (ArrestScreen decides); in edit mode the shared LocationPicker takes its place.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { locationQuery } from '../../api/lookups';
import { locationLine, locationSub } from '../../components/LocationPicker';
import { StandIn } from '../../components/Value';
import styles from './arrests.module.css';

export function ArrestLocation({ id }: { id: string | null }) {
  const { data, error } = useQuery({ ...locationQuery(id ?? ''), enabled: Boolean(id) });
  if (!id) return <StandIn>None</StandIn>;
  const line = data ? locationLine(data) : undefined;
  return (
    <>
      <Link to="/locations/$locationId" params={{ locationId: id }}>
        {line || <StandIn>{data || error ? 'The arrest location' : 'Loading the location…'}</StandIn>}
      </Link>
      {data && locationSub(data) && <span className={styles.rowMeta}> · {locationSub(data)}</span>}
    </>
  );
}
