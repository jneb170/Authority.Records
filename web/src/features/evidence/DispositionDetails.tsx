// What a custody event that carried out a disposition says besides (roadmap 1.11 PR 10b): on the chain, and where its witness reads it.
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { picklistQuery } from '../../api/lookups';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import type { CustodyEvent } from './api';
import { codeLabel, formatDate } from './display';
import { destructionMethods } from './dispositionApi';
import { attestationLabels, identificationLabels, type Identification } from './labels';

/** What an act that carried out a disposition says besides: the request, how, who took it and by what identification, and what was confirmed. */
export function DispositionDetails({ event: e }: { event: CustodyEvent }) {
  const user = useCurrentUser();
  const methods = useQuery({
    ...picklistQuery(destructionMethods),
    enabled: Boolean(e.destructionMethodCode) && hasPermission(user, Permissions.picklistRead),
  });
  const isReturn = e.kind === 'ReleasedToOwner';
  return (
    <>
      {e.dispositionRequestId && (
        <p>
          On{' '}
          <Link to="/evidence/dispositions/$dispositionId" params={{ dispositionId: e.dispositionRequestId }}>
            its disposition request
          </Link>
        </p>
      )}
      {e.destructionMethodCode && <p>How: {codeLabel(methods.data)(e.destructionMethodCode)}</p>}
      {e.reviewOn && <p>To be looked at again on {formatDate(e.reviewOn)}</p>}
      {isReturn && (
        <p>
          Went back to{' '}
          {e.recipientNotShown ? 'someone you may not see in the name index' : (e.recipientName ?? 'its owner')}
          {'. '}
          {e.receivedByName
            ? `Taken by ${e.receivedByName}.`
            : e.wordsWithheld
              ? 'Who took it is withheld.'
              : 'They took it themselves.'}
        </p>
      )}
      {!isReturn && e.wordsWithheld && <p>What was written about it is withheld.</p>}
      {e.identificationSeen && (
        <p>Identification shown: {identificationLabels[e.identificationSeen as Identification].toLowerCase()}</p>
      )}
      {e.attestations.map((a) => (
        <p key={a}>Confirmed: {attestationLabels[a]}.</p>
      ))}
    </>
  );
}
