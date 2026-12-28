// The incident report as a narrative owner: what else is read again once one of its narratives or supplements is saved.
import type { CurrentUser } from '../../auth/session';
import { incidentNarrativeOwner, incidentSupplementOwner } from './incidentNarratives';
import { recordsCheckKeys } from './review/recordsCheckApi';

const user = { userId: 'u', permissions: ['incident.write', 'records.write'], roles: [] } as unknown as CurrentUser;
const onActivity = () => undefined;

describe('the incident report as a narrative owner', () => {
  it('has Records’ check read again after a narrative or a supplement: it can return the report to Records', () => {
    const own = incidentNarrativeOwner('i1', user, { isEditing: true, onActivity, offersModify: false });
    const supplements = incidentSupplementOwner('i1', user, { onActivity });
    for (const owner of [own, supplements]) {
      expect(owner.alsoInvalidates).toContainEqual(recordsCheckKeys.one('i1'));
      expect(owner.alsoInvalidates).toContainEqual(['cases', 'detail']);
    }
  });
});
