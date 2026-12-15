// The citation's staged links and their reconciliation with the newest read, after arrests/links.test.ts: an add
// already linked and a remove no longer linked are dropped, and what is still a change counts as unsaved.
import type { Charge } from '../../api/lookups';
import {
  hasCitationLinkChanges,
  noCitationLinks,
  reconcileCitationLinks,
  stageAdd,
  stageChargeAdd,
  stageChargeRemove,
  stageRemove,
  undoChargeRemove,
  undoRemove,
} from './citationLinks';

const inc = (id: string) => ({ id, recordNumber: 1, incidentNum: id });
const charge = (id: string) => ({ id, offenseName: id }) as Charge;

describe('reconcileCitationLinks', () => {
  it('sends what is staged when it still changes the citation', () => {
    let s = stageAdd(noCitationLinks, inc('i2'), ['i1']);
    s = stageRemove(s, 'i1');
    s = stageChargeAdd(s, charge('c2'), ['c1']);
    s = stageChargeRemove(s, 'c1', ['c1']);
    expect(reconcileCitationLinks(s, ['i1'], ['c1'])).toEqual({
      incidentIdsToAdd: ['i2'],
      incidentIdsToRemove: ['i1'],
      chargeIdsToAdd: ['c2'],
      chargeIdsToRemove: ['c1'],
    });
    expect(hasCitationLinkChanges(s, ['i1'], ['c1'])).toBe(true);
  });

  it('drops an add someone else linked meanwhile and a remove no longer linked', () => {
    let s = stageAdd(noCitationLinks, inc('i2'), ['i1']);
    s = stageRemove(s, 'i1');
    s = stageChargeAdd(s, charge('c2'), ['c1']);
    s = stageChargeRemove(s, 'c1', ['c1']);
    // Newest read: i2 and c2 linked, i1 and c1 gone.
    expect(reconcileCitationLinks(s, ['i2'], ['c2'])).toEqual({
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    });
    expect(hasCitationLinkChanges(s, ['i2'], ['c2'])).toBe(false);
    // Unread, the staged changes count.
    expect(hasCitationLinkChanges(s)).toBe(true);
  });

  it('sends nothing when nothing is staged, and nothing once a removal is undone', () => {
    expect(hasCitationLinkChanges(noCitationLinks, ['i1'], ['c1'])).toBe(false);
    const s = undoChargeRemove(
      undoRemove(stageRemove(stageChargeRemove(noCitationLinks, 'c1', ['c1']), 'i1'), 'i1'),
      'c1',
    );
    expect(reconcileCitationLinks(s, ['i1'], ['c1'])).toEqual({
      incidentIdsToAdd: [],
      incidentIdsToRemove: [],
      chargeIdsToAdd: [],
      chargeIdsToRemove: [],
    });
  });

  it('unlinks a staged link someone else made meanwhile, and only drops one not linked', () => {
    const staged = stageAdd(noCitationLinks, inc('i2'), []);
    expect(stageRemove(staged, 'i2', ['i2']).removeIncidentIds).toEqual(['i2']);
    expect(stageRemove(staged, 'i2', [])).toMatchObject({ addIncidents: [], removeIncidentIds: [] });
  });
});
