// Whether a person is agency personnel (roadmap 1.3R, R27), as a list or a section shows it: said by an administrator, not said
// yet, or a jurisdiction administrator, whom nobody in the agency marks.
import { StandIn } from '../../components/Value';
import type { Affiliation } from './api';
import { affiliationName, notSaid } from './roleAssignment';

export function AffiliationValue({
  affiliation,
  hasHomeAgency,
}: {
  /** Undefined where the reader is not told, which is not the same as nobody having said. */
  affiliation: Affiliation | undefined;
  /** False for a jurisdiction administrator, whom only a Super user manages. */
  hasHomeAgency: boolean;
}) {
  if (affiliation) return <>{affiliationName(affiliation)}</>;
  if (affiliation === undefined) return <StandIn>Not shown to you</StandIn>;
  return <StandIn>{hasHomeAgency ? notSaid : 'Jurisdiction administrator'}</StandIn>;
}
