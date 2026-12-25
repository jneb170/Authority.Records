// The reads the case's header is composed from (roadmap 4.13 PR 2): the page's own, and three of the report the case is on,
// its people, its NIBRS part and its place. Each is a request that exists, checked and recorded by the server as a view of
// that report. None is sent for a report hidden from the reader (asking is recorded as a refused attempt) or a deleted one.
import { useQuery } from '@tanstack/react-query';
import { locationQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../auth/session';
import { sourceOf } from '../../components/sourceState';
import { incidentNibrsQuery } from '../incidents/nibrs/api';
import { incidentPersonsQuery } from '../incidents/people';
import { caseFilingsQuery, incidentByNumberQuery, type CaseDetail } from './api';
import type { CaseSources } from './caseSummary';

export function useCaseSources(detail: CaseDetail, user: CurrentUser): CaseSources {
  const { id, incidentId, incidentRecordNumber } = detail.summary;
  const may = {
    incidents: hasPermission(user, Permissions.incidentRead),
    records: hasPermission(user, Permissions.recordsRead),
    locations: hasPermission(user, Permissions.locationRead),
  };
  const report = useQuery({
    ...incidentByNumberQuery(incidentRecordNumber),
    enabled: may.incidents && !detail.incidentHidden,
  });
  // Only once the report was read and is there, as the incident's own screen asks.
  const isThere = may.incidents && !detail.incidentHidden && report.data !== undefined && !report.data.isDeleted;
  const persons = useQuery({ ...incidentPersonsQuery(incidentId), enabled: isThere && may.records });
  const nibrs = useQuery({ ...incidentNibrsQuery(incidentId), enabled: isThere && may.records });
  const locationId = (isThere && report.data.locationId) || null;
  const location = useQuery({ ...locationQuery(locationId ?? ''), enabled: Boolean(locationId) && may.locations });
  const filings = useQuery(caseFilingsQuery(id));

  return {
    report: detail.incidentHidden ? { status: 'hidden' } : sourceOf(report, may.incidents),
    persons: sourceOf(persons, may.records),
    nibrs: sourceOf(nibrs, may.records),
    location: locationId ? sourceOf(location, may.locations) : undefined,
    filings: sourceOf(filings),
  };
}
