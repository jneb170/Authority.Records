// The case queue counts home shows as work waiting for the signed-in user, each with the Cases tab it links to.
// A zero is left out rather than shown as a wall of zeros. Whole-agency totals (open, suspended, closed) are not work
// waiting and stay on the Cases page.
import type { CaseCounts, CaseQueueKey } from '../cases/api';

export interface WaitingItem {
  key: string;
  label: string;
  count: number;
  queue: CaseQueueKey | 'tasks';
}

export function workWaiting(c: CaseCounts): WaitingItem[] {
  const all: WaitingItem[] = [
    { key: 'mine', label: 'My cases', count: c.mine, queue: 'mine' },
    { key: 'tasks', label: 'My open tasks', count: c.myTasks, queue: 'tasks' },
    { key: 'overdueTasks', label: 'My overdue tasks', count: c.myOverdueTasks, queue: 'tasks' },
    { key: 'returned', label: 'My requests returned', count: c.myReturnedRequests, queue: 'mine' },
    { key: 'approvals', label: 'Awaiting approval', count: c.awaitingApproval, queue: 'approvals' },
    { key: 'screening', label: 'To screen', count: c.toScreen, queue: 'screening' },
    { key: 'unassigned', label: 'Unassigned', count: c.unassigned, queue: 'unassigned' },
    { key: 'overdue', label: 'Overdue cases', count: c.overdue, queue: 'overdue' },
    { key: 'filing', label: 'To file', count: c.toFile, queue: 'filing' },
    { key: 'stalled', label: 'No recent activity', count: c.stalled, queue: 'stalled' },
  ];
  return all.filter((i) => i.count > 0);
}
