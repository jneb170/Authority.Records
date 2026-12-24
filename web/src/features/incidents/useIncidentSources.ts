// The reads the incident's header and its folding are composed from (roadmap 4.13). They are the parts' own queries, by
// the same keys and under the same conditions as the parts ask them, so the server is asked nothing twice and a deleted
// report is asked nothing it is not asked today.
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { unlessDeleted } from '../../api/deletedRecords';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { sourceOf, type Source } from '../../components/sourceState';
import { attachmentsQuery } from '../../api/attachments';
import { digitalEvidenceQuery } from '../evidence/DigitalEvidenceCard';
import { incidentPropertyQuery } from '../property/api';
import { incidentVehiclesQuery } from '../vehicles/api';
import {
  incidentArrestsQuery,
  incidentChargesQuery,
  incidentCitationsQuery,
  incidentKeys,
  narrativesQuery,
  type Incident,
} from './api';
import type { PartSources } from './incidentParts';
import type { IncidentSources } from './incidentSummary';
import { incidentNibrsQuery } from './nibrs/api';
import { incidentPersonsQuery } from './people';

export function useIncidentSources(
  incident: Incident,
  user: CurrentUser,
): { header: IncidentSources; parts: PartSources } {
  const { id, locationId, isDeleted } = incident;
  const queryClient = useQueryClient();
  const notDeleted = unlessDeleted(queryClient, incidentKeys.detail(id));
  const may = {
    records: hasPermission(user, Permissions.recordsRead),
    charges: hasPermission(user, Permissions.chargeRead),
    property: hasPermission(user, Permissions.propertyRead),
    vehicles: hasPermission(user, Permissions.vehicleRead),
    arrests: hasPermission(user, Permissions.arrestRead),
    citations: hasPermission(user, Permissions.citationRead),
    locations: hasPermission(user, Permissions.locationRead),
  };
  const whileRecords = () => may.records && notDeleted();
  const charges = useQuery({ ...incidentChargesQuery(id), enabled: may.charges });
  const persons = useQuery({ ...incidentPersonsQuery(id), enabled: whileRecords });
  const nibrs = useQuery({ ...incidentNibrsQuery(id), enabled: notDeleted });
  const property = useQuery({ ...incidentPropertyQuery(id), enabled: may.property });
  const vehicles = useQuery({ ...incidentVehiclesQuery(id), enabled: may.vehicles });
  const location = useQuery({ ...locationQuery(locationId ?? ''), enabled: Boolean(locationId) && may.locations });
  const narratives = useQuery({ ...narrativesQuery(id), enabled: whileRecords });
  const attachments = useQuery({ ...attachmentsQuery('incidents', id, false), enabled: whileRecords });
  const digitalEvidence = useQuery({ ...digitalEvidenceQuery(id, false), enabled: whileRecords });
  const arrests = useQuery({ ...incidentArrestsQuery(id), enabled: () => may.arrests && notDeleted() });
  const citations = useQuery({ ...incidentCitationsQuery(id), enabled: () => may.citations && notDeleted() });

  // A report deleted while it is open keeps the answers from before in the cache. Its people and its NIBRS part leave the
  // screen then, so the header does not go on saying them.
  const unlessGone = <T>(source: Source<T>): Source<T> => (isDeleted ? { status: 'notRead' } : source);
  const people = unlessGone(sourceOf(persons, may.records));
  const itsProperty = sourceOf(property, may.property);
  const itsVehicles = sourceOf(vehicles, may.vehicles);
  return {
    header: {
      charges: sourceOf(charges, may.charges),
      persons: people,
      nibrs: unlessGone(sourceOf(nibrs)),
      property: itsProperty,
      vehicles: itsVehicles,
      location: locationId ? sourceOf(location, may.locations) : undefined,
    },
    parts: {
      narratives: sourceOf(narratives, may.records),
      attachments: sourceOf(attachments, may.records),
      property: itsProperty,
      digitalEvidence: sourceOf(digitalEvidence, may.records),
      vehicles: itsVehicles,
      people,
      arrests: sourceOf(arrests, may.arrests),
      citations: sourceOf(citations, may.citations),
    },
  };
}
