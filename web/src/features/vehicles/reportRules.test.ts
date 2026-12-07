// What the incident's Vehicles panel offers by the report's state (spec 1.9, D14) and the user's permissions.
import { describe, expect, it } from 'vitest';
import type { CurrentUser } from '../../auth/session';
import { vehicleReportRules } from './reportRules';

const writer = {
  userId: 'me',
  permissions: ['records.write', 'vehicle.read', 'picklist.read', 'property.read', 'property.write'],
} as unknown as CurrentUser;
const incident = (status: string, extra: Record<string, unknown> = {}) =>
  ({ status, isDeleted: false, isVoided: false, reviewStatus: 'None', ...extra }) as unknown as Parameters<
    typeof vehicleReportRules
  >[0];

describe('vehicleReportRules', () => {
  it('allows everything on a Draft or Open report', () => {
    expect(vehicleReportRules(incident('Open'), writer)).toMatchObject({
      canLink: true,
      canEditFacts: true,
      canRefresh: true,
      canUnlink: true,
      canAddAsProperty: true,
    });
  });

  it('keeps a closed report’s copy: everything but the refresh', () => {
    expect(vehicleReportRules(incident('Closed'), writer)).toMatchObject({ canLink: true, canRefresh: false });
  });

  it('allows only a recovery as property on an archived report, and nothing while one waits for review', () => {
    expect(vehicleReportRules(incident('Archived'), writer)).toMatchObject({
      canLink: false,
      canEditFacts: false,
      canAddAsProperty: true,
      propertyRecoveredOnly: true,
    });
    const pending = vehicleReportRules(incident('Open', { reviewStatus: 'Pending' }), writer);
    expect(pending).toMatchObject({ canLink: false, canEditFacts: false, canAddAsProperty: false });
    expect(pending.reason).toMatch(/waiting for review/);
  });

  it('offers no change without records.write, and no role without picklist.read', () => {
    const reader = { ...writer, permissions: ['vehicle.read'] } as unknown as CurrentUser;
    expect(vehicleReportRules(incident('Open'), reader)).toMatchObject({ canLink: false, canUnlink: false });
    const noPicklists = {
      ...writer,
      permissions: ['records.write', 'vehicle.read', 'property.read', 'property.write'],
    } as unknown as CurrentUser;
    expect(vehicleReportRules(incident('Open'), noPicklists)).toMatchObject({
      canLink: false,
      canEditFacts: true,
      canAddAsProperty: false,
    });
  });

  it('offers the stolen or recovered vehicle only to a user who may make and read property', () => {
    const noProperty = {
      ...writer,
      permissions: ['records.write', 'vehicle.read', 'picklist.read'],
    } as unknown as CurrentUser;
    expect(vehicleReportRules(incident('Open'), noProperty).canAddAsProperty).toBe(false);
  });

  it('offers nothing on an approved report but under the user’s open amendment, and says how to open one', () => {
    const approved = incident('Closed', { reviewStatus: 'Approved' });
    const shut = vehicleReportRules(approved, writer, { amendmentOpen: false, canModify: true });
    expect(shut).toMatchObject({ canLink: false, canEditFacts: false, canUnlink: false, canAddAsProperty: false });
    expect(shut.reason).toMatch(/press Modify and say why/);
    expect(vehicleReportRules(approved, writer, { amendmentOpen: false, canModify: false }).reason).toBe(
      'This report is approved, so its vehicles cannot change.',
    );
    expect(vehicleReportRules(approved, writer, { amendmentOpen: true, canModify: true })).toMatchObject({
      canLink: true,
      canEditFacts: true,
    });
  });
});
