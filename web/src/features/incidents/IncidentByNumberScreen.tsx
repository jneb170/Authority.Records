// /app/incidents/by-number/{n}: the classic pages, people and printouts give record numbers; the app's URLs use ids.
// Reads the incident by its number and replaces this URL with the id's, so Back does not return here.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { isProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { NotFoundScreen, OtherAgencyHint } from '../../layout/NotFoundScreen';
import { incidentByNumberQuery } from './api';

export function IncidentByNumberScreen({ recordNumber }: { recordNumber: string }) {
  // At most 15 digits: a longer number would not survive as a JavaScript number and could open another record.
  const valid = /^\d{1,15}$/.test(recordNumber);
  const { data, error } = useQuery({ ...incidentByNumberQuery(Number(recordNumber)), enabled: valid });
  const navigate = useNavigate();
  useEffect(() => {
    if (data)
      void navigate({ to: '/incidents/$incidentId', params: { incidentId: data.id }, search: {}, replace: true });
  }, [data, navigate]);
  if (!valid) return <NotFoundScreen />;
  if (error)
    return (
      <>
        <ProblemMessage error={error} action={`Could not open incident ${recordNumber}`} />
        {isProblem(error, ProblemCodes.notFound) && <OtherAgencyHint />}
      </>
    );
  return <p aria-busy="true">Opening incident {recordNumber}…</p>;
}
