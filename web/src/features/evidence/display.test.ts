import { whereText } from './display';
import { anItem } from './testEvidence';

const party = (code: string) => code;

describe('whereText', () => {
  it('does not send anyone to the shelf of an item recorded as destroyed', () => {
    const item = anItem();
    expect(whereText(item, party)).toBe(item.locationPath);
    expect(whereText({ ...item, disposedKind: 'Destroyed' }, party)).toBe(
      `Recorded as destroyed from ${item.locationPath}, not confirmed by the witness yet`,
    );
    expect(whereText({ ...item, status: 'Disposed', locationPath: null, disposedKind: 'Destroyed' }, party)).toBe(
      'Disposed of',
    );
  });

  it('says that an item was reported missing while a second person has not confirmed it', () => {
    const item = anItem({ pendingMissingEventId: 'ev-miss' });
    expect(whereText(item, party)).toBe(`${item.locationPath}; reported missing, not confirmed yet`);
    expect(whereText({ ...item, status: 'CheckedOut', holderPartyCode: 'CrimeLaboratory' }, party)).toBe(
      'Out to CrimeLaboratory; reported missing, not confirmed yet',
    );
  });
});
