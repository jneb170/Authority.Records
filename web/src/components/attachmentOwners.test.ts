// Each record as an attachment owner (roadmap 1.8, A12): who may add and remove, as AttachmentOwnerRules asks, and the
// routes. The screens decide when changes are offered (Modify, or for a case who works it).
import type { CurrentUser } from '../auth/session';
import { arrestAttachmentOwner } from '../features/arrests/arrestAttachments';
import { caseAttachmentOwner, mayChangeCaseFiles } from '../features/cases/caseAttachments';
import type { CaseDetail } from '../features/cases/api';
import { citationAttachmentOwner } from '../features/citations/citationAttachments';
import { incidentAttachmentOwner } from '../features/incidents/incidentAttachments';
import { indexAttachmentOwner } from './indexAttachments';

const user = (...permissions: string[]) => ({ userId: 'me', permissions, roles: [] }) as unknown as CurrentUser;
const state = { isEditing: true, offersModify: false, onActivity: () => undefined, enabled: () => true };

describe('the reports as attachment owners', () => {
  it.each([
    ['incidents', 'incident.write', incidentAttachmentOwner, 'report'],
    ['arrests', 'arrest.write', arrestAttachmentOwner, 'arrest'],
    ['citations', 'citation.write', citationAttachmentOwner, 'citation'],
  ] as const)('%s: adds with %s and records.write, removes with records.delete', (route, write, owner, noun) => {
    expect(owner('r1', user(write, 'records.write', 'records.delete'), state)).toMatchObject({
      route,
      id: 'r1',
      noun,
      mayAdd: true,
      mayRemove: true,
    });
    expect(owner('r1', user(write, 'records.write'), state)).toMatchObject({ mayAdd: true, mayRemove: false });
    // The record permissions alone are not enough: the server asks for the owner's write too.
    expect(owner('r1', user('records.write', 'records.delete'), state)).toMatchObject({
      mayAdd: false,
      mayRemove: false,
    });
  });
});

describe('the case as an attachment owner (A9)', () => {
  const detail = (status: string, primary: string | null) =>
    ({ summary: { id: 'c1', status, primaryInvestigatorUserId: primary } }) as unknown as CaseDetail;

  it('is worked by its primary investigator with case.work while open, and by a supervisor always', () => {
    expect(mayChangeCaseFiles(user('case.work'), detail('Assigned', 'me'))).toBe(true);
    expect(mayChangeCaseFiles(user('case.work'), detail('Assigned', 'other'))).toBe(false);
    expect(mayChangeCaseFiles(user('case.work'), detail('Closed', 'me'))).toBe(false);
    expect(mayChangeCaseFiles(user('case.supervise'), detail('Closed', 'other'))).toBe(true);
  });

  it('offers changes there with no Modify, adding with records.write and removing with records.delete', () => {
    expect(caseAttachmentOwner(detail('Assigned', 'me'), user('case.work', 'records.write'))).toMatchObject({
      route: 'cases',
      id: 'c1',
      noun: 'case',
      isEditing: true,
      offersModify: false,
      mayAdd: true,
      mayRemove: false,
    });
    expect(caseAttachmentOwner(detail('Assigned', 'other'), user('case.work', 'records.write'))).toMatchObject({
      isEditing: false,
      mayAdd: false,
    });
  });
});

describe('the index records as attachment owners (PR 6b)', () => {
  const free = { heldByOther: false, onActivity: () => undefined };

  it.each([
    ['names', 'name.write', 'name'],
    ['locations', 'location.write', 'location'],
    ['property', 'property.write', 'property item'],
    ['vehicles', 'vehicle.write', 'vehicle'],
  ] as const)(
    '%s: adds with %s and records.write, removes with records.delete, with no Modify',
    (route, write, noun) => {
      expect(indexAttachmentOwner(route, 'r1', user(write, 'records.write', 'records.delete'), free)).toMatchObject({
        route,
        id: 'r1',
        noun,
        sharedIndex: true,
        mayAdd: true,
        mayRemove: true,
        isEditing: true,
      });
      expect(indexAttachmentOwner(route, 'r1', user(write, 'records.write'), free)).toMatchObject({ mayRemove: false });
      expect(indexAttachmentOwner(route, 'r1', user('records.write', 'records.delete'), free)).toMatchObject({
        mayAdd: false,
        mayRemove: false,
      });
    },
  );

  it('offers no change while another user holds the lock, and only a name leaves files out', () => {
    const all = user('name.write', 'location.write', 'records.write');
    expect(indexAttachmentOwner('names', 'n1', all, { ...free, heldByOther: true }).isEditing).toBe(false);
    expect(indexAttachmentOwner('names', 'n1', all, free).leavesFilesOut).toBe(true);
    expect(indexAttachmentOwner('locations', 'l1', all, free).leavesFilesOut).toBe(false);
  });
});
