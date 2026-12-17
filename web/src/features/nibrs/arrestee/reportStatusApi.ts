// The state's answers on an arrest's or a citation's Group B report, sent to the record that holds the report: the
// status of an apprehension is its primary record's (or the record whose report the state accepted), which need not be
// the record on screen, and the server takes an answer only on the record that holds the report (as the classic
// NibrsReportStatusPanel sends it to the status's source).
import { api, unwrap } from '../../../api/client';

export interface ReportSource {
  sourceKind: 'Incident' | 'Arrest' | 'Citation';
  sourceId: string;
}

const path = (id: string) => ({ params: { path: { id } } });

export function recordArresteeAcceptance(
  source: ReportSource,
  body: { expectedFingerprint: string; acceptedOn: string; reference: string | null },
): Promise<unknown> {
  const { sourceKind, sourceId } = source;
  if (sourceKind === 'Arrest')
    return unwrap(() => api.POST('/api/v1/arrests/{id}/nibrs/acceptance', { ...path(sourceId), body }));
  if (sourceKind === 'Citation')
    return unwrap(() => api.POST('/api/v1/citations/{id}/nibrs/acceptance', { ...path(sourceId), body }));
  return Promise.reject(new Error('An incident’s report is answered on the incident.'));
}

export function recordArresteeDeletion(source: ReportSource, deletedOn: string): Promise<unknown> {
  const { sourceKind, sourceId } = source;
  if (sourceKind === 'Arrest')
    return unwrap(() => api.POST('/api/v1/arrests/{id}/nibrs/deletion', { ...path(sourceId), body: { deletedOn } }));
  if (sourceKind === 'Citation')
    return unwrap(() => api.POST('/api/v1/citations/{id}/nibrs/deletion', { ...path(sourceId), body: { deletedOn } }));
  return Promise.reject(new Error('An incident’s report is answered on the incident.'));
}
