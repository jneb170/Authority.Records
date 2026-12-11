import { counts } from './fixtures';
import { caseListSearch, withDefaults } from './listSearch';
import { defaultTab, queueDescription, queueTabs } from './queues';

describe('the default tab (CaseList.razor: OnParametersSetAsync and DefaultQueue)', () => {
  it('is My tasks when the user has tasks but no cases of their own', () => {
    expect(defaultTab(counts({ myTasks: 2 }), false)).toBe('tasks');
    expect(defaultTab(counts({ myTasks: 2, awaitingApproval: 3 }), true)).toBe('tasks');
  });

  it('is My cases whenever the user has any, supervisor or not', () => {
    expect(defaultTab(counts({ mine: 1, myTasks: 4 }), false)).toBe('mine');
    expect(defaultTab(counts({ mine: 1, awaitingApproval: 3, toScreen: 2 }), true)).toBe('mine');
  });

  it("is a supervisor's own backlog otherwise: requests, then cases to screen, else the unassigned queue", () => {
    expect(defaultTab(counts({ awaitingApproval: 1, toScreen: 5 }), true)).toBe('approvals');
    expect(defaultTab(counts({ toScreen: 5 }), true)).toBe('screening');
    expect(defaultTab(counts(), true)).toBe('unassigned');
  });

  it('is All open for anyone else', () => {
    expect(defaultTab(counts({ awaitingApproval: 1, toScreen: 5 }), false)).toBe('open');
  });
});

describe('the tabs', () => {
  it('are in the classic order', () => {
    expect(queueTabs(counts()).map((t) => t.label)).toEqual([
      'My cases',
      'My tasks',
      'To screen',
      'Awaiting approval',
      'To file',
      'Unassigned',
      'All open',
      'Overdue',
      'No recent activity',
      'Suspended',
      'Closed',
    ]);
  });

  it('say in words when something is overdue', () => {
    const tabs = queueTabs(counts({ myTasks: 3, myOverdueTasks: 2, toFile: 4, toFileInCustodyOverdue: 1 }));
    expect(tabs.find((t) => t.key === 'tasks')?.alert).toBe('2 overdue');
    expect(tabs.find((t) => t.key === 'filing')?.alert).toBe('1 in custody past the deadline');
  });

  it('say in words what waits on a supervisor or is overdue, and nothing while it is empty', () => {
    const tabs = queueTabs(counts({ unassigned: 3, toScreen: 2, awaitingApproval: 1, overdue: 4 }));
    const alert = (key: string) => tabs.find((t) => t.key === key)?.alert;
    expect([alert('unassigned'), alert('screening'), alert('approvals'), alert('overdue')]).toEqual([
      '3 waiting',
      '2 waiting',
      '1 waiting',
      '4 overdue',
    ]);
    expect(queueTabs(counts()).every((t) => t.alert === undefined)).toBe(true);
    expect(alert('closed')).toBeUndefined();
  });

  it('say nothing about custody when the count is withheld (a reader who cannot read arrests), never "0"', () => {
    const filing = queueTabs(counts({ toFile: 4, toFileInCustodyOverdue: null })).find((t) => t.key === 'filing');
    expect(filing?.alert).toBeUndefined();
    expect(filing?.count).toBe(4);
  });
});

describe('the descriptions', () => {
  it("name the agency's intervals from the counts", () => {
    expect(queueDescription('stalled', counts({ stalledAfterDays: 21 }))).toContain('in 21 days');
    expect(queueDescription('overdue', counts({ supplementIntervalDays: 14 }))).toContain(
      'progress supplement in 14 days',
    );
    expect(queueDescription('overdue', counts())).not.toContain('supplement');
  });
});

describe('the URL', () => {
  it('falls back to its defaults for a bad value, and leaves the tab to the counts when it names none', () => {
    expect(withDefaults(caseListSearch.parse({ queue: 'nonsense', page: -3, size: 7 }))).toEqual({
      queue: undefined,
      page: 1,
      size: 50,
    });
    expect(withDefaults(caseListSearch.parse({ queue: 'tasks', page: 2, size: 100 }))).toEqual({
      queue: 'tasks',
      page: 2,
      size: 100,
    });
  });

  it('reads the tab ignoring case, as the classic list did, so its saved links keep their tab', () => {
    expect(caseListSearch.parse({ queue: 'Screening' }).queue).toBe('screening');
    expect(caseListSearch.parse({ queue: 'TASKS' }).queue).toBe('tasks');
    expect(caseListSearch.parse({ queue: 'All' }).queue).toBeUndefined();
  });

  it('never carries typed search text', () => {
    expect(caseListSearch.parse({ queue: 'open', search: 'Smith' })).not.toHaveProperty('search');
  });
});
