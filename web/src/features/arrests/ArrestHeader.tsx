// The arrest's header (roadmap 4.13 PR 2): what it is, who, what, when and where, over the reads its parts already make, by
// the same keys and under the same conditions, so the server is asked nothing twice. A component of its own because the
// custody clock in it ticks: the arrest's form is not drawn again with it.
import type { ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import type { AgencySettings } from '../../api/agency';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { sourceOf, type Source } from '../../components/sourceState';
import { arrestChargesQuery, arrestCustodyQuery, picklistLabelsQuery, unlessDeleted, type Arrest } from './api';
import { arrestSummary } from './arrestSummary';
import { unlistedLabel } from './PicklistField';
import { useCustodyClocks } from './useCustodyClocks';

export interface ArrestHeaderProps {
  arrest: Arrest;
  user: CurrentUser;
  settings: AgencySettings;
  /** The arrested person and the time of the arrest, as the page words them. */
  name: string | undefined;
  arrestedAt: string;
  meta: ReactNode;
  actions: ReactNode;
  notices: ReactNode;
}

export function ArrestHeader({ arrest, user, settings, name, arrestedAt, ...slots }: ArrestHeaderProps) {
  const enabled = unlessDeleted(useQueryClient(), arrest.id);
  const may = {
    charges: hasPermission(user, Permissions.chargeRead),
    locations: hasPermission(user, Permissions.locationRead),
    picklists: hasPermission(user, Permissions.picklistRead),
  };
  const charges = useQuery({ ...arrestChargesQuery(arrest.id), enabled: may.charges ? enabled : false });
  const custody = useQuery({ ...arrestCustodyQuery(arrest.id), enabled });
  const location = useQuery({
    ...locationQuery(arrest.locationId ?? ''),
    enabled: Boolean(arrest.locationId) && may.locations,
  });
  const sexId = arrest.atTimeOfName?.sexId;
  const labels = useQuery({ ...picklistLabelsQuery(sexId ? [sexId] : []), enabled: Boolean(sexId) && may.picklists });
  const labelled = sourceOf(labels, may.picklists);
  const sex: Source<string> =
    labelled.status === 'read' ? { status: 'read', data: labelled.data[sexId ?? ''] ?? unlistedLabel } : labelled;
  const clock = useCustodyClocks(custody.data, custody.dataUpdatedAt, settings.timeDisplayFormat).mostPressing;

  return (
    <PageHeader
      eyebrow="Arrest"
      title={`#${arrest.recordNumber}`}
      pin={{ recordType: 'Arrest', recordId: arrest.id }}
      summary={arrestSummary(
        arrest,
        {
          charges: sourceOf(charges, may.charges),
          custody: sourceOf(custody),
          sex: sexId ? sex : undefined,
          location: arrest.locationId ? sourceOf(location, may.locations) : undefined,
        },
        { name, arrestedAt, clock, timeDisplayFormat: settings.timeDisplayFormat },
      )}
      {...slots}
    />
  );
}
