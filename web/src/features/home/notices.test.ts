import { recordRoute } from '../pins/api';
import { noticeText } from './notices';
import { withoutNotice, type Notice } from './noticesApi';

const notice = (kind: string, more: Partial<Notice> = {}): Notice => ({
  id: 'n1',
  kind,
  recordType: 'Incident',
  recordId: 'i1',
  recordNumber: 10001,
  identifier: '26-004512',
  byName: 'Sam Sergeant',
  dueOn: null,
  happenedAtUtc: '2026-12-27T15:00:00Z',
  ...more,
});
const say = (kind: string, more: Partial<Notice> = {}) => noticeText(notice(kind, more), '2026-12-27');

it.each([
  ['Returned', {}, 'Report 26-004512 was returned to you by Sam Sergeant'],
  [
    'Returned',
    { recordType: 'FieldContact', identifier: '#1024', byName: null },
    'Field contact #1024 was returned to you',
  ],
  ['Approved', { recordType: 'Arrest', identifier: 'A26-0101' }, 'Arrest report A26-0101 was approved by Sam Sergeant'],
  ['BackForReview', {}, 'Report 26-004512 you returned was sent in again by Sam Sergeant'],
  ['SupplementReturned', {}, 'Your supplement on report 26-004512 was returned by Sam Sergeant'],
  ['SupplementApproved', {}, 'Your supplement on report 26-004512 was approved by Sam Sergeant'],
  ['SupplementBackForReview', {}, 'The supplement you returned on report 26-004512 was sent in again by Sam Sergeant'],
  ['ReopenApproved', {}, 'Your request to reopen report 26-004512 was approved by Sam Sergeant'],
  ['ReopenDeclined', {}, 'Your request to reopen report 26-004512 was declined by Sam Sergeant'],
  ['CaseAssigned', { recordType: 'Case' }, 'Case 26-004512 was assigned to you by Sam Sergeant'],
  ['CaseRequestApproved', { recordType: 'Case' }, 'Your request on case 26-004512 was approved by Sam Sergeant'],
  ['CaseRequestReturned', { recordType: 'Case' }, 'Your request on case 26-004512 was returned by Sam Sergeant'],
  ['TaskDone', { recordType: 'Case' }, 'The task you gave on case 26-004512 was done by Sam Sergeant'],
  [
    'AcceptanceStopped',
    { recordType: 'InterfaceConnection', identifier: 'County dispatch', byName: null },
    'Automatic acceptance of incoming data stopped on County dispatch and waits for someone to start it again',
  ],
])('says what happened: %s %j', (kind, more, text) => expect(say(kind, more)).toBe(text));

it('says when a task is due, with the year only when it is another', () => {
  const task = { recordType: 'Case', dueOn: '2026-12-30' };
  expect(say('TaskAssigned', task)).toBe('You have a task on case 26-004512 from Sam Sergeant due Dec 30');
  expect(say('TaskAssigned', { ...task, dueOn: '2027-01-04' })).toMatch(/due Jan 4, 2027$/);
});

it('leaves out who did it where the account has no name, and still leads to the record for a kind it does not know', () => {
  expect(say('Returned', { byName: null })).toBe('Report 26-004512 was returned to you');
  expect(say('SomethingNewer')).toBe('Something changed on report 26-004512');
});

it('takes a cleared one off the list and its count, once', () => {
  const list = { items: [notice('Returned'), notice('Approved', { id: 'n2' })], totalCount: 7, keptDays: 30 };
  const cleared = withoutNotice(list, notice('Returned'));
  expect([cleared.items.map((n) => n.id), cleared.totalCount]).toEqual([['n2'], 6]);
  expect(withoutNotice(cleared, notice('Returned')).totalCount).toBe(6);
});

it('leads to the connection whose automatic acceptance stopped, which is no record', () => {
  expect(recordRoute({ recordType: 'InterfaceConnection', recordId: 'c1' })).toBe('/admin/interfaces/connections/c1');
  expect(recordRoute({ recordType: 'Incident', recordId: 'i1' })).toBe('/incidents/i1');
});
