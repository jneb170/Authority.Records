// /app/names/by-number/{n}: the classic pages, the related-records screen and printouts give record numbers; the app's
// URLs use ids. Reads the name by its number and replaces this URL with the id's, so Back does not return here.
import { useEffect } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { isProblem, ProblemCodes } from '../../api/problems';
import { ProblemMessage } from '../../components/ProblemMessage';
import { recordNumberPattern } from '../../layout/commandPalette';
import { NotFoundScreen, OtherAgencyHint } from '../../layout/NotFoundScreen';
import { nameByNumberQuery } from './api';

export function NameByNumberScreen({ recordNumber }: { recordNumber: string }) {
  // At most 15 digits: a longer number would not survive as a JavaScript number and could open another record.
  const valid = recordNumberPattern.test(recordNumber);
  const { data, error } = useQuery({ ...nameByNumberQuery(Number(recordNumber)), enabled: valid });
  const navigate = useNavigate();
  useEffect(() => {
    if (data) void navigate({ to: '/names/$nameId', params: { nameId: data.id }, replace: true });
  }, [data, navigate]);
  if (!valid) return <NotFoundScreen />;
  if (error)
    return (
      <>
        <ProblemMessage error={error} action={`Could not open name ${recordNumber}`} />
        {isProblem(error, ProblemCodes.notFound) && <OtherAgencyHint />}
      </>
    );
  return <p aria-busy="true">Opening name {recordNumber}…</p>;
}
