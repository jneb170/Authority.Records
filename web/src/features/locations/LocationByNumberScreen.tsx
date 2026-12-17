// /app/locations/by-number/{n}: the classic pages, the related-records screen and printouts give record numbers; the app's
// URLs use ids. Reads the location by its number and replaces this URL with the id's, so Back does not return here.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { isProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { recordNumberPattern } from '../../layout/commandPalette';
import { NotFoundScreen, OtherAgencyHint } from '../../layout/NotFoundScreen';
import { locationByNumberQuery } from './api';

export function LocationByNumberScreen({ recordNumber }: { recordNumber: string }) {
  // At most 15 digits: a longer number would not survive as a JavaScript number and could open another record.
  const valid = recordNumberPattern.test(recordNumber);
  const { data, error } = useQuery({ ...locationByNumberQuery(Number(recordNumber)), enabled: valid });
  const navigate = useNavigate();
  useEffect(() => {
    if (data) void navigate({ to: '/locations/$locationId', params: { locationId: data.id }, replace: true });
  }, [data, navigate]);
  if (!valid) return <NotFoundScreen />;
  if (error)
    return (
      <>
        <ProblemMessage error={error} action={`Could not open location ${recordNumber}`} />
        {isProblem(error, ProblemCodes.notFound) && <OtherAgencyHint />}
      </>
    );
  return <p aria-busy="true">Opening location {recordNumber}…</p>;
}
