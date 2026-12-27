// The cards of "Waiting for you": which queues make one, in what order, and what leads the page.
import { counts } from '../cases/fixtures';
import { deskPermissions, leadOf, workCards, type WorkAnswers } from './workCards';

const page = <T>(items: T[], totalCount = items.length) => ({ items, totalCount });
const none: WorkAnswers = { supervisor: false };
const keys = (answers: WorkAnswers, lead: 'desk' | 'field' = 'desk') => workCards(answers, lead).map((c) => c.key);

describe('what leads the page', () => {
  const can = (held: string[]) => (p: string) => held.includes(p);

  it('is the field for someone who only reads and writes their own records', () => {
    expect(leadOf(can(['records.read', 'incident.read', 'incident.write', 'arrest.write', 'call.read']))).toBe('field');
    expect(leadOf(can([]))).toBe('field');
  });

  it('is the desk with any one permission over other people’s records, whatever else is held', () => {
    for (const permission of deskPermissions) expect(leadOf(can(['incident.write', permission]))).toBe('desk');
  });
});

describe('the cards', () => {
  it('makes none of an empty queue, a queue not read, or a zero count', () => {
    expect(
      keys({
        supervisor: true,
        awaiting: page([]),
        nibrs: page([]),
        incoming: { open: 0, overdue: 0 } as WorkAnswers['incoming'],
        cases: counts({}),
      }),
    ).toEqual([]);
    expect(keys(none)).toEqual([]);
  });

  it('puts decisions and the records queues first at a desk, the person’s own work first in the field', () => {
    const answers = {
      supervisor: true,
      awaiting: page([{ incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'Theft' }], 2),
      incoming: { open: 5, overdue: 0 },
      returned: page([
        { incidentId: 'i2', incidentNum: '26-000002', recordNumber: 2, returnComments: 'Add the victim' },
      ]),
      cases: counts({ mine: 3, toScreen: 4 }),
    } as unknown as WorkAnswers;
    expect(keys(answers, 'desk')).toEqual([
      'reports-to-review',
      'incoming-review',
      'reports-returned',
      'cases-mine',
      'cases-waiting',
    ]);
    expect(keys(answers, 'field')).toEqual([
      'reports-returned',
      'cases-mine',
      'reports-to-review',
      'incoming-review',
      'cases-waiting',
    ]);
  });

  it('gathers the agency’s case queues on one card for who supervises cases, and gives it no single figure', () => {
    const cases = counts({ toScreen: 4, unassigned: 4, awaitingApproval: 1, stalled: 1 });
    const [card] = workCards({ supervisor: true, cases }, 'desk');
    expect(card).toMatchObject({ key: 'cases-waiting', label: 'Cases waiting', href: '/app/cases' });
    // A case can wait in two queues, so their sum would count it twice.
    expect(card?.count).toBeUndefined();
    expect(card?.parts).toEqual([
      { key: 'approvals', count: 1, label: 'awaiting approval', href: '/app/cases?queue=approvals' },
      { key: 'screening', count: 4, label: 'to screen', href: '/app/cases?queue=screening' },
      { key: 'unassigned', count: 4, label: 'unassigned', href: '/app/cases?queue=unassigned' },
      { key: 'stalled', count: 1, label: 'no recent activity', href: '/app/cases?queue=stalled' },
    ]);
    expect(keys({ supervisor: false, cases })).toEqual([]);
  });

  it('says a records request is overdue or due soon in words, with the date and the days left', () => {
    const request = (flag: string, businessDaysLeft: number | null) =>
      ({
        supervisor: false,
        release: page(
          [{ id: 'q1', number: 'R-2026-000002', dueOn: '2026-12-29', nextDate: null, businessDaysLeft, flag }],
          2,
        ),
      }) as unknown as WorkAnswers;
    const [soon] = workCards(request('DueSoon', 1), 'desk');
    expect(soon).toMatchObject({ count: 2, alert: 'Due soon' });
    expect(soon?.next).toEqual({
      lead: 'Next due',
      text: 'R-2026-000002: Dec 29, 2026, 1 business day left',
      href: '/app/release/q1',
    });
    const [late] = workCards(request('Overdue', -3), 'desk');
    expect(late?.alert).toBe('Overdue');
    expect(late?.next?.text).toBe('R-2026-000002: Dec 29, 2026');
    expect(workCards(request('None', 9), 'desk')[0]?.alert).toBeUndefined();
  });

  it('names a possible duplicate by its record numbers and why, never by the people’s names', () => {
    const [card] = workCards(
      {
        supervisor: false,
        duplicates: {
          items: [
            {
              first: { recordNumber: 10005, displayName: 'Rivera, Ana' },
              second: { recordNumber: 10031, displayName: 'Rivera, Anna' },
              evidence: [{ description: 'Names sound alike and the date of birth is the same' }],
            },
          ],
          totalCount: 1,
        } as unknown as WorkAnswers['duplicates'],
      },
      'desk',
    );
    expect(card?.next?.text).toBe('Names #10005 and #10031: Names sound alike and the date of birth is the same');
    expect(JSON.stringify(card)).not.toContain('Rivera');
  });

  it('cuts a long description short, so a card stays a card', () => {
    const [card] = workCards(
      {
        supervisor: false,
        awaiting: page([
          { incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'x'.repeat(200) },
        ]) as unknown as WorkAnswers['awaiting'],
      },
      'desk',
    );
    expect(card?.next?.text.length).toBeLessThan(80);
    expect(card?.next?.text.endsWith('…')).toBe(true);
  });

  it('says the calls are the person’s own, or the agency’s when they have none', () => {
    const call = {
      id: 'c1',
      callNumber: 'N104402',
      typeReceived: 'THEFT',
      typeClosed: null,
      address: '2200 Harrow Ave',
    };
    const own = workCards(
      { supervisor: false, myCalls: page([call], 2) as unknown as WorkAnswers['myCalls'] },
      'field',
    )[0];
    expect(own).toMatchObject({
      label: 'Your calls that need a report',
      group: 'yours',
      count: 2,
      href: '/app/calls?need=Needed&hasReport=false&mine=true',
    });
    const agency = workCards(
      {
        supervisor: false,
        myCalls: page([]) as unknown as WorkAnswers['myCalls'],
        agencyCalls: page([call], 5) as unknown as WorkAnswers['agencyCalls'],
      },
      'field',
    )[0];
    expect(agency).toMatchObject({
      label: 'Calls that need a report',
      group: 'agency',
      count: 5,
      href: '/app/calls?need=Needed&hasReport=false',
    });
    expect(agency?.next).toEqual({ lead: 'Oldest', text: 'N104402: THEFT, 2200 Harrow Ave', href: '/app/calls/c1' });
  });
});
