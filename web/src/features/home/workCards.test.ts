// The cards of "Waiting for you": which queues make one, how they are merged, and which a person's page shows.
import { counts } from '../cases/fixtures';
import type { WorkArea } from './layout';
import { homeWork, type WorkAnswers, type WorkCard } from './workCards';

const page = <T>(items: T[], totalCount = items.length) => ({ items, totalCount });
const none: WorkAnswers = { supervisor: false };
const every: WorkArea[] = ['review', 'cases', 'records'];
/** Every card of the page, other people's work first, then the person's own (cards, or the one line). */
const workCards = (answers: WorkAnswers, areas: WorkArea[] = every): WorkCard[] => {
  const work = homeWork(answers, areas);
  return [...work.groups.flatMap((g) => g.cards), ...work.yours];
};
const keys = (answers: WorkAnswers, areas: WorkArea[] = every) => workCards(answers, areas).map((c) => c.key);

describe('the page by kind of work', () => {
  const answers = {
    supervisor: true,
    awaiting: page([{ incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'Theft' }], 2),
    incoming: { open: 5, overdue: 0 },
    returned: page([{ incidentId: 'i2', incidentNum: '26-000002', recordNumber: 2, returnComments: 'Add the victim' }]),
    cases: counts({ mine: 3, toScreen: 4 }),
  } as unknown as WorkAnswers;

  it('groups other people’s work by kind, in one order, and gives the person’s own one line under it', () => {
    const work = homeWork(answers, every);
    expect(work.groups.map((g) => [g.group, g.cards.map((c) => c.key)])).toEqual([
      ['review', ['reports-to-review']],
      ['cases', ['cases-screening']],
      ['records', ['incoming-review']],
    ]);
    expect(work.yours.map((c) => c.brief)).toEqual(['1 returned to you', '3 cases']);
  });

  it('shows only the kinds of work the page has, whatever was read', () => {
    expect(homeWork(answers, ['review']).groups.map((g) => g.group)).toEqual(['review']);
    expect(homeWork(answers, ['records']).groups.map((g) => g.group)).toEqual(['records']);
  });

  it('makes the person’s own work the cards where the page has no other', () => {
    const work = homeWork(answers, []);
    expect(work.groups.map((g) => [g.group, g.cards.map((c) => c.key)])).toEqual([
      ['yours', ['reports-returned', 'cases-mine']],
    ]);
    expect(work.yours).toEqual([]);
  });

  it('puts queues the person asked to see under their own work, where that is their page', () => {
    const calls = { id: 'c1', callNumber: 'N104402' };
    const work = homeWork(
      { ...answers, supervisor: false, agencyCalls: page([calls]) } as unknown as WorkAnswers,
      ['records'],
      true,
    );
    expect(work.groups.map((g) => [g.group, g.cards.map((c) => c.key)])).toEqual([
      ['yours', ['reports-returned', 'calls-needing-report', 'cases-mine']],
      ['records', ['incoming-review']],
    ]);
    expect(work.yours).toEqual([]);
  });

  it('keeps the one line while the queues are empty, so the page keeps its shape', () => {
    const work = homeWork({ supervisor: false, returned: answers.returned }, ['review']);
    expect(work.groups).toEqual([]);
    expect(work.yours.map((c) => c.key)).toEqual(['reports-returned']);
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

  it('puts an arrest report first for a reviewer, and makes one card of reports and supplements', () => {
    const report = { incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'Theft' };
    const supplement = { incidentId: 'i2', incidentNum: '26-000002', recordNumber: 2, title: 'Lab results' };
    const both = workCards({
      supervisor: false,
      awaiting: page([{ ...report, submittedAtUtc: '2026-12-02T10:00:00Z' }], 4),
      supplements: page([{ ...supplement, submittedAtUtc: '2026-12-01T10:00:00Z' }], 2),
      arrests: page([{ arrestId: 'a1', arrestNum: 'A26-0001', recordNumber: 5 }]),
    } as unknown as WorkAnswers);
    expect(both.map((c) => c.key)).toEqual(['arrests-to-review', 'reports-to-review']);
    // The count is the two queues together, the one named is whichever has waited longer, and the card opens both lists.
    expect(both[1]).toMatchObject({
      label: 'Reports and supplements to review',
      count: 6,
      next: { lead: 'Oldest', text: '26-000002: Lab results', href: '/app/incidents/i2' },
      opens: ['awaiting', 'supplements'],
    });
    const [alone] = workCards({ supervisor: false, supplements: page([supplement]) } as unknown as WorkAnswers);
    expect(alone).toMatchObject({
      key: 'supplements-to-review',
      label: 'Supplements to review',
      opens: ['supplements'],
    });
    const [reports] = workCards({ supervisor: false, awaiting: page([report], 3) } as unknown as WorkAnswers);
    expect(reports).toMatchObject({
      key: 'reports-to-review',
      label: 'Reports to review',
      count: 3,
      opens: ['awaiting'],
    });
  });

  it('gives who supervises cases a card for each queue that holds somebody up, and one for the rest', () => {
    const cases = counts({ toScreen: 4, unassigned: 3, awaitingApproval: 1, stalled: 2, overdue: 1, toFile: 5 });
    const cards = workCards({ supervisor: true, cases });
    expect(cards.map((c) => [c.key, c.count, c.href])).toEqual([
      ['cases-screening', 4, '/app/cases?queue=screening'],
      ['cases-unassigned', 3, '/app/cases?queue=unassigned'],
      ['cases-approvals', 1, '/app/cases?queue=approvals'],
      ['cases-to-watch', undefined, '/app/cases'],
    ]);
    // A case can wait in two of them, so the card of several queues has no single figure.
    expect(cards[3]?.parts).toEqual([
      { key: 'overdue', count: 1, label: 'overdue', href: '/app/cases?queue=overdue' },
      { key: 'stalled', count: 2, label: 'no recent activity', href: '/app/cases?queue=stalled' },
      { key: 'filing', count: 5, label: 'to file', href: '/app/cases?queue=filing' },
    ]);
    // Not somebody's job (they do not supervise cases, or their page leaves the queues out): no card of the agency's cases.
    expect(keys({ supervisor: false, cases }, ['cases'])).toEqual([]);
  });

  it('shows the records unit one thing of a case: that it is ready to file', () => {
    const cases = counts({ toScreen: 4, toFile: 2, toFileInCustodyOverdue: 1 });
    const [card] = workCards({ supervisor: false, cases }, ['records']);
    expect(card).toMatchObject({
      key: 'cases-to-file',
      group: 'records',
      label: 'Cases ready to file',
      count: 2,
      href: '/app/cases?queue=filing',
      alert: '1 in custody past the deadline',
    });
    expect(keys({ supervisor: false, cases: counts({ toScreen: 4 }) }, ['records'])).toEqual([]);
    // Whoever supervises cases too has it once, among the case queues.
    expect(keys({ supervisor: true, cases: counts({ toFile: 2 }) })).toEqual(['cases-to-watch']);
  });

  it('makes one card of the NIBRS queues when more than one holds a report', () => {
    const changed = { acceptedNumber: '26-000010', changeSummary: 'Offense changed' };
    const rejected = { item: { reportNumber: '26-000011', sourceRecordNumber: 11 }, sentOn: '2026-12-01' };
    const one = workCards({ supervisor: false, nibrs: page([changed], 2) } as unknown as WorkAnswers);
    expect(one).toHaveLength(1);
    expect(one[0]).toMatchObject({ key: 'nibrs-to-fix', label: 'NIBRS reports to resubmit or delete', count: 2 });
    const [all] = workCards({
      supervisor: false,
      nibrs: page([changed], 2),
      nibrsRejected: page([rejected], 6),
      nibrsRejectedAfter: page([rejected], 1),
    } as unknown as WorkAnswers);
    expect(all).toMatchObject({
      key: 'nibrs-to-fix',
      label: 'NIBRS reports to fix',
      href: '/app/nibrs/queue',
      parts: [
        { count: 6, label: 'the state rejected', href: '/app/nibrs/queue?queue=rejected' },
        { count: 2, label: 'to resubmit or delete', href: '/app/nibrs/queue' },
        { count: 1, label: 'rejected after acceptance', href: '/app/nibrs/queue?queue=rejectedAfter' },
      ],
    });
    // No total: a report rejected after it was accepted, and corrected since, waits in two of the queues.
    expect(all?.count).toBeUndefined();
  });

  it('makes one card of what was returned to the person, whoever returned it', () => {
    const returned = page([
      { incidentId: 'i2', incidentNum: '26-000002', recordNumber: 2, returnComments: 'Add the victim' },
    ]);
    const returnedArrests = page(
      [{ arrestId: 'a1', arrestNum: 'A26-0001', recordNumber: 5, returnComments: 'Charge level' }],
      2,
    );
    const recordsSentBack = page([
      { incidentId: 'i9', incidentNum: '26-000009', recordNumber: 9, lastNote: 'Date of birth' },
    ]);
    const [card] = workCards(
      { supervisor: false, returned, returnedArrests, recordsSentBack } as unknown as WorkAnswers,
      [],
    );
    expect(card).toMatchObject({
      key: 'returned-to-you',
      label: 'Returned to you',
      count: 4,
      next: { text: '26-000002: Add the victim', href: '/app/incidents/i2' },
      opens: ['returned', 'returnedArrests', 'sentBack'],
      brief: '4 returned to you',
    });
    // One source alone keeps its own name.
    const [alone] = workCards({ supervisor: false, returnedArrests } as unknown as WorkAnswers, []);
    expect(alone).toMatchObject({ key: 'arrests-returned', label: 'Arrest reports returned to you', count: 2 });
  });

  it('puts a person’s cases and their tasks on one card', () => {
    const [mine] = workCards({ supervisor: false, cases: counts({ mine: 3, myTasks: 5, myOverdueTasks: 1 }) }, []);
    expect(mine).toMatchObject({
      key: 'cases-mine',
      label: 'Your cases',
      count: 3,
      href: '/app/cases?queue=mine',
      next: { lead: 'Tasks', text: '5 open', href: '/app/cases?queue=tasks' },
      alert: '1 task overdue',
    });
    // A task on somebody else's case.
    const [tasks] = workCards({ supervisor: false, cases: counts({ myTasks: 2 }) }, []);
    expect(tasks).toMatchObject({ key: 'cases-tasks', label: 'Your open tasks', count: 2, brief: '2 open tasks' });
  });

  it('says a records request is overdue or due soon in words, with the date and the days left', () => {
    const request = (flag: string | null, businessDaysLeft: number | null, nextDate: string | null = '2026-12-29') =>
      ({
        supervisor: false,
        release: page(
          [
            {
              id: 'q1',
              number: 'R-2026-000002',
              dueOn: '2026-12-29',
              nextDate,
              businessDaysLeft,
              flag,
              statusLabel: 'Working on it',
            },
          ],
          2,
        ),
      }) as unknown as WorkAnswers;
    const [soon] = workCards(request('DueSoon', 1));
    expect(soon).toMatchObject({ count: 2, alert: 'Due soon' });
    expect(soon?.next).toEqual({
      lead: 'Next due',
      text: 'R-2026-000002: Dec 29, 2026, 1 business day left',
      href: '/app/release/q1',
    });
    const [late] = workCards(request('Overdue', -3));
    expect(late?.alert).toBe('Overdue');
    expect(late?.next?.text).toBe('R-2026-000002: Dec 29, 2026');
    expect(workCards(request(null, 9))[0]?.alert).toBeUndefined();
    // Its response recorded: the due date is one already met, not the next.
    expect(workCards(request(null, null, null))[0]?.next).toMatchObject({
      lead: 'First',
      text: 'R-2026-000002: Working on it',
    });
  });

  it('names a possible duplicate by its record numbers and why, never by the people’s names', () => {
    const [card] = workCards({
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
    });
    expect(card?.next?.text).toBe('Names #10005 and #10031: Names sound alike and the date of birth is the same');
    expect(JSON.stringify(card)).not.toContain('Rivera');
  });

  it('says a name of the pair was deleted rather than giving it no number', () => {
    const pair = (first: number | null, second: number | null) =>
      workCards({
        supervisor: false,
        duplicates: {
          items: [{ first: { recordNumber: first }, second: { recordNumber: second }, evidence: [] }],
          totalCount: 1,
        } as unknown as WorkAnswers['duplicates'],
      })[0]?.next?.text;
    expect(pair(12, null)).toBe('Name #12 and a deleted name');
    expect(pair(null, 12)).toBe('Name #12 and a deleted name');
    expect(pair(null, null)).toBe('Two deleted names');
  });

  it('counts the drafts still to finish, not a report returned or with a reviewer', () => {
    const draft = (recordId: string, review: string | null) => ({
      recordType: 'Incident',
      recordId,
      identifier: `26-${recordId}`,
      description: 'Theft',
      review,
    });
    const card = (drafts: unknown[], toFinishCount: number) =>
      workCards({
        supervisor: false,
        recentWork: { drafts, draftCount: drafts.length, toFinishCount, recent: [] } as unknown as NonNullable<
          WorkAnswers['recentWork']
        >,
      })[0];
    expect(card([draft('1', 'Returned'), draft('2', 'Pending'), draft('3', null)], 1)).toMatchObject({
      label: 'Drafts to finish',
      count: 1,
      next: { text: '26-3: Theft', href: '/app/incidents/3' },
    });
    expect(card([draft('1', 'Returned'), draft('2', 'Pending')], 0)).toBeUndefined();
    // More drafts than the read lists: the count stands, with none to name.
    const unnamed = card([draft('1', 'Returned')], 4);
    expect(unnamed?.count).toBe(4);
    expect(unnamed?.next).toBeUndefined();
  });

  it('says what a card’s list holds, which is not always all the card counts', () => {
    const supplement = { incidentId: 'i2', incidentNum: '26-000002', recordNumber: 2, title: 'Lab results' };
    const drafts = { drafts: [], draftCount: 1, toFinishCount: 1, recent: [] };
    const owed = { supervisor: false, toFinish: page([supplement], 3), recentWork: drafts } as unknown as WorkAnswers;
    // The drafts are listed under "My recent work": the card counts both and opens the supplements.
    expect(workCards(owed, [])).toEqual([
      expect.objectContaining({ count: 4, opens: ['toFinish'], lists: { rows: 1, total: 3, what: 'supplements' } }),
    ]);
    // In a line under other people's queues each says its own.
    expect(workCards(owed, ['review']).map((c) => [c.brief, c.opens])).toEqual([
      ['3 supplements to finish', ['toFinish']],
      ['1 draft to finish', undefined],
    ]);
    const report = { incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'Theft' };
    const [review] = workCards({
      supervisor: false,
      awaiting: page([report, report], 25),
      supplements: page([supplement]),
    } as unknown as WorkAnswers);
    expect(review).toMatchObject({ count: 26, lists: { rows: 3, total: 26 } });
  });

  it('says a field contact’s kind in the words its screens use', () => {
    const [card] = workCards({
      supervisor: false,
      fieldContacts: page([{ id: 'f1', recordNumber: 7, kind: 'MotorVehicleStop' }]) as unknown as NonNullable<
        WorkAnswers['fieldContacts']
      >,
    });
    expect(card?.next?.text).toBe('#7: Motor vehicle stop');
  });

  it('cuts a long description short, so a card stays a card', () => {
    const [card] = workCards({
      supervisor: false,
      awaiting: page([
        { incidentId: 'i1', incidentNum: '26-000001', recordNumber: 1, description: 'x'.repeat(200) },
      ]) as unknown as WorkAnswers['awaiting'],
    });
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
    const own = workCards({ supervisor: false, myCalls: page([call], 2) as unknown as WorkAnswers['myCalls'] })[0];
    expect(own).toMatchObject({
      label: 'Your calls that need a report',
      group: 'yours',
      count: 2,
      href: '/app/calls?need=Needed&hasReport=false&desc=false&mine=true',
    });
    const agency = workCards({
      supervisor: false,
      myCalls: page([]) as unknown as WorkAnswers['myCalls'],
      agencyCalls: page([call], 5) as unknown as WorkAnswers['agencyCalls'],
    })[0];
    expect(agency).toMatchObject({
      label: 'Calls that need a report',
      group: 'agency',
      count: 5,
      href: '/app/calls?need=Needed&hasReport=false&desc=false',
    });
    expect(agency?.next).toEqual({ lead: 'Oldest', text: 'N104402: THEFT, 2200 Harrow Ave', href: '/app/calls/c1' });
  });

  it('puts the calls the agency owes with a reviewer’s queues, never under their own work', () => {
    const owed: WorkAnswers = {
      supervisor: false,
      myCalls: page([]) as unknown as WorkAnswers['myCalls'],
      agencyCalls: page([{ id: 'c1', callNumber: 'N104402' }], 5) as unknown as WorkAnswers['agencyCalls'],
    };
    const reviewer = homeWork(owed, ['review']);
    expect(reviewer.groups.map((g) => [g.group, g.cards.map((c) => c.key)])).toEqual([
      ['review', ['calls-needing-report']],
    ]);
    expect(reviewer.yours).toEqual([]);
    // Somebody whose page is their own work has it among their cards.
    expect(homeWork(owed, []).groups.map((g) => [g.group, g.cards.map((c) => c.key)])).toEqual([
      ['yours', ['calls-needing-report']],
    ]);
    // The records unit's page has no place for the patrol shift's calls (they are not asked for there either).
    const clerk = homeWork(owed, ['records']);
    expect(clerk.groups).toEqual([]);
    expect(clerk.yours).toEqual([]);
  });
});

describe('Records’ check of approved reports', () => {
  const report = (over: Record<string, unknown> = {}) => ({
    incidentId: 'i9',
    incidentNum: '26-000009',
    recordNumber: 9,
    description: 'Burglary of a building',
    lastNote: null,
    ...over,
  });

  it('gives Records a card that opens the list, with the oldest approval to take first', () => {
    const [card] = workCards({ supervisor: false, recordsToCheck: page([report()], 7) } as unknown as WorkAnswers);
    expect(card).toMatchObject({
      key: 'reports-for-records',
      group: 'records',
      label: 'Reports for Records to check',
      count: 7,
      href: '/app/incidents/records-check',
      next: { lead: 'Oldest', text: '26-000009: Burglary of a building', href: '/app/incidents/i9' },
    });
  });

  it('gives the officer a card for a report sent back, with Records’ note', () => {
    const [card] = workCards({
      supervisor: false,
      recordsSentBack: page([report({ lastNote: 'Add the victim’s date of birth.' })]),
    } as unknown as WorkAnswers);
    expect(card).toMatchObject({
      key: 'reports-sent-back-by-records',
      group: 'yours',
      label: 'Sent back by Records',
      count: 1,
      next: { text: '26-000009: Add the victim’s date of birth.', href: '/app/incidents/i9' },
    });
  });

  it('makes no card where the agency has the check off (the lists are never asked) or nothing waits', () => {
    expect(keys(none)).toEqual([]);
    expect(keys({ supervisor: false, recordsToCheck: page([]), recordsSentBack: page([]) })).toEqual([]);
  });
});
