import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { incidentPropertyRules } from './incidentRules';

const user = (...permissions: string[]) => ({ userId: 'u1', permissions }) as unknown as CurrentUser;
const writer = user('records.write', 'property.read', 'picklist.read');
const incident = (
  status: string,
  extra: Partial<{ isDeleted: boolean; isVoided: boolean; reviewStatus: string }> = {},
) => ({
  status,
  isDeleted: false,
  isVoided: false,
  reviewStatus: 'NotRequired',
  ...extra,
});

describe('what the incident’s Property section offers', () => {
  it('offers everything on a draft or open report to a user who may write reports and read property', () => {
    for (const status of ['Draft', 'Open']) {
      const r = incidentPropertyRules(incident(status), writer);
      expect(r.canLink && r.canRefresh && r.canUnlink && r.canEditFacts('7') && r.canChangeRole('7')).toBe(true);
      expect(r.reason).toBeUndefined();
    }
  });

  it('offers nothing without records.write or property.read', () => {
    for (const u of [user('property.read'), user('records.write'), user('property.read', 'property.write')]) {
      const r = incidentPropertyRules(incident('Open'), u);
      expect(r.canLink || r.canRefresh || r.canUnlink || r.canEditFacts('7')).toBe(false);
    }
  });

  it('offers nothing on an approved report until the user’s amendment is open', () => {
    const approved = incident('Closed', { reviewStatus: 'Approved' });
    const shut = incidentPropertyRules(approved, writer);
    expect(shut.canLink || shut.canUnlink || shut.canRefresh || shut.canEditFacts('7') || shut.canChangeRole('7')).toBe(
      false,
    );
    expect(shut.reason).toMatch(/approved/);
    const canModify = incidentPropertyRules(approved, writer, { amendmentOpen: false, canModify: true });
    expect(canModify.reason).toMatch(/press Modify/);
    const open = incidentPropertyRules(approved, writer, { amendmentOpen: true, canModify: true });
    expect(open.canLink && open.canUnlink && open.canEditFacts('7')).toBe(true);
  });

  it('keeps a closed report’s copy of each item, and allows the rest', () => {
    const r = incidentPropertyRules(incident('Closed'), writer);
    expect(r.canRefresh).toBe(false);
    expect(r.canLink && r.canUnlink && r.canEditFacts('7')).toBe(true);
  });

  it('allows only a recovery on an archived report, and takes nothing off', () => {
    const r = incidentPropertyRules(incident('Archived'), writer);
    expect(r.canLink).toBe(true);
    expect(r.recoveredOnly).toBe(true);
    expect(r.canUnlink).toBe(false);
    expect(r.canRefresh).toBe(false);
    expect(r.canEditFacts('5')).toBe(true);
    expect(r.canEditFacts('7')).toBe(false);
    expect(r.canChangeRole('5')).toBe(true);
    expect(r.canChangeRole('6')).toBe(false);
    expect(r.reason).toMatch(/archived/);
  });

  it('offers nothing on a voided or deleted report, or one waiting for review, and says why', () => {
    for (const i of [
      incident('Open', { isVoided: true }),
      incident('Draft', { isDeleted: true }),
      incident('Draft', { reviewStatus: 'Pending' }),
    ]) {
      const r = incidentPropertyRules(i, writer);
      expect(r.canLink || r.canUnlink || r.canEditFacts('5')).toBe(false);
      expect(r.reason).toBeTruthy();
    }
  });

  it('offers no link or change of role without picklist.read, since no role can be listed; facts stay editable', () => {
    const r = incidentPropertyRules(incident('Open'), user('records.write', 'property.read'));
    expect(r.canLink).toBe(false);
    expect(r.canChangeRole('7')).toBe(false);
    expect(r.canEditFacts('7') && r.canUnlink && r.canRefresh).toBe(true);
    expect(r.reason).toMatch(/picklists/);
  });
});

describe('taking an entry’s item into evidence (roadmap 1.11, D2)', () => {
  const officer = user('evidence.intake', 'evidence.read', 'picklist.read');

  it('is offered through an entry that says the agency has the item, never a stolen or lost one', () => {
    const r = incidentPropertyRules(incident('Open'), officer);
    expect(['5', '6', 'FOUND', 'SAFE'].every(r.canTakeIntoEvidence)).toBe(true);
    expect(r.canTakeIntoEvidence('7')).toBe(false);
    expect(r.canTakeIntoEvidence('LOST')).toBe(false);
  });

  it('needs evidence.intake and picklist.read, but neither records.write nor an open report', () => {
    expect(
      incidentPropertyRules(
        incident('Open'),
        user('records.write', 'property.read', 'picklist.read'),
      ).canTakeIntoEvidence('6'),
    ).toBe(false);
    expect(incidentPropertyRules(incident('Open'), user('evidence.intake')).canTakeIntoEvidence('6')).toBe(false);
    for (const i of [
      incident('Archived'),
      incident('Closed', { reviewStatus: 'Approved' }),
      incident('Open', { reviewStatus: 'Pending' }),
    ])
      expect(incidentPropertyRules(i, officer).canTakeIntoEvidence('6')).toBe(true);
  });

  it('is not offered on a voided or deleted report', () => {
    expect(incidentPropertyRules(incident('Open', { isVoided: true }), officer).canTakeIntoEvidence('6')).toBe(false);
    expect(incidentPropertyRules(incident('Open', { isDeleted: true }), officer).canTakeIntoEvidence('6')).toBe(false);
  });
});
