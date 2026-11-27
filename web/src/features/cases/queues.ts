// The Cases page's tabs, in the classic order (CaseList.razor, Tabs), with their counts, descriptions and empty
// messages, and the classic rule for the tab a page opens on when the address names none.
import type { CaseCounts, CaseQueueKey } from './api';

/** A tab: a queue of cases, or "My tasks", which lists tasks rather than cases. */
export type TabKey = CaseQueueKey | 'tasks';

export interface QueueTab {
  key: TabKey;
  label: string;
  count: number;
  /** Something in it is waiting on someone now: said in words beside the count, never by colour alone. */
  alert?: string | undefined;
}

/** Each tab's label (CaseList.razor, Tabs). */
export const tabLabels: Record<TabKey, string> = {
  mine: 'My cases',
  tasks: 'My tasks',
  screening: 'To screen',
  approvals: 'Awaiting approval',
  filing: 'To file',
  unassigned: 'Unassigned',
  open: 'All open',
  overdue: 'Overdue',
  stalled: 'No recent activity',
  suspended: 'Suspended',
  closed: 'Closed',
};

/** The tabs with the counts, in the classic order. */
export function queueTabs(counts: CaseCounts): QueueTab[] {
  const waiting = (n: number, words: string) => (n > 0 ? `${n} ${words}` : undefined);
  return [
    { key: 'mine', label: tabLabels.mine, count: counts.mine },
    { key: 'tasks', label: tabLabels.tasks, count: counts.myTasks, alert: waiting(counts.myOverdueTasks, 'overdue') },
    {
      key: 'screening',
      label: tabLabels.screening,
      count: counts.toScreen,
      alert: waiting(counts.toScreen, 'waiting'),
    },
    {
      key: 'approvals',
      label: tabLabels.approvals,
      count: counts.awaitingApproval,
      alert: waiting(counts.awaitingApproval, 'waiting'),
    },
    {
      key: 'filing',
      label: tabLabels.filing,
      count: counts.toFile,
      // Withheld (null) for a reader who cannot read arrests: then nothing is said, never "0 past the deadline".
      alert:
        typeof counts.toFileInCustodyOverdue === 'number'
          ? waiting(counts.toFileInCustodyOverdue, 'in custody past the deadline')
          : undefined,
    },
    {
      key: 'unassigned',
      label: tabLabels.unassigned,
      count: counts.unassigned,
      alert: waiting(counts.unassigned, 'waiting'),
    },
    { key: 'open', label: tabLabels.open, count: counts.open },
    { key: 'overdue', label: tabLabels.overdue, count: counts.overdue, alert: waiting(counts.overdue, 'overdue') },
    { key: 'stalled', label: tabLabels.stalled, count: counts.stalled },
    { key: 'suspended', label: tabLabels.suspended, count: counts.suspended },
    { key: 'closed', label: tabLabels.closed, count: counts.closed },
  ];
}

/**
 * The tab a page opens on when the address names none (CaseList.razor, OnParametersSetAsync and DefaultQueue): your
 * tasks when they are all you have; your own cases if you have any; a supervisor's own backlog (requests to approve,
 * then cases to screen, else the unassigned queue); everyone else the open cases.
 */
export function defaultTab(counts: CaseCounts, isSupervisor: boolean): TabKey {
  if (counts.mine === 0 && counts.myTasks > 0) return 'tasks';
  if (counts.mine > 0) return 'mine';
  if (isSupervisor) return counts.awaitingApproval > 0 ? 'approvals' : counts.toScreen > 0 ? 'screening' : 'unassigned';
  return 'open';
}

/** The one-line description under the tabs (CaseList.razor, QueueDescription). */
export function queueDescription(tab: TabKey, counts: CaseCounts | undefined): string {
  switch (tab) {
    case 'tasks':
      return 'Open tasks given to you on any case, overdue and soonest due first. Mark one done on its case page.';
    case 'mine':
      return 'Open cases where you are the primary investigator, oldest first.';
    case 'approvals':
      return "Investigators' requests to suspend or close a case, oldest first. Approve one, or return it with what still has to be done. A request on a case you work yourself is for another supervisor.";
    case 'screening':
      return 'New cases waiting for the decision to assign them for follow-up or not: felonies first, then the strongest solvability, then the oldest. The score sorts; you decide.';
    case 'unassigned':
      return 'Every case without an investigator: new ones waiting to be screened, and ones screened in or returned to the queue, oldest first.';
    case 'open':
      return 'Every case still being worked or waiting on someone, oldest first.';
    case 'stalled':
      return `Assigned, open cases with no logged activity or new supplement in ${counts?.stalledAfterDays ?? 30} days, quietest first.`;
    case 'overdue':
      return counts && counts.supplementIntervalDays > 0
        ? `Open cases with a task past its due date, or active cases without a progress supplement in ${counts.supplementIntervalDays} days. Longest overdue first.`
        : 'Open cases with a task past its due date, longest overdue first.';
    case 'suspended':
      return 'No workable leads. These can be reopened.';
    case 'closed':
      return 'Finished cases, latest first.';
    case 'filing':
      return 'Cases with an arrest not yet filed with the prosecutor, a draft filing, or a filing the prosecutor returned.';
  }
}

/** What an empty queue says, and the line under it (CaseList.razor, EmptyMessage and EmptySubMessage). */
export function emptyQueue(tab: TabKey): { message: string; detail?: string } {
  switch (tab) {
    case 'tasks':
      return {
        message: 'You have no open tasks.',
        detail: 'Tasks you are given on any case show here, overdue first.',
      };
    case 'mine':
      return {
        message: 'No open cases are assigned to you.',
        detail: 'A supervisor assigns cases from the Unassigned tab.',
      };
    case 'unassigned':
      return {
        message: 'Nothing is waiting for assignment.',
        detail: 'A case opens here when an incident report is opened.',
      };
    case 'screening':
      return {
        message: 'Nothing is waiting to be screened.',
        detail:
          'A case comes here when an incident report is opened. Agencies where the reporting officer keeps the case skip this step.',
      };
    case 'approvals':
      return {
        message: 'No requests are waiting for approval.',
        detail: 'A request comes here when an investigator asks to suspend or close their case.',
      };
    case 'filing':
      return {
        message: 'Nothing is waiting to be filed.',
        detail:
          'A case comes here when an arrest is linked to its incident without a filing, a filing is still a draft, or the prosecutor returns one.',
      };
    case 'stalled':
      return {
        message: 'Every assigned case has had recent activity.',
        detail: 'Log activity or write a supplement on a case to keep it off this list.',
      };
    case 'overdue':
      return {
        message: 'Nothing is overdue.',
        detail: "Tasks go overdue the day after they are due; progress supplements when the agency's interval passes.",
      };
    default:
      return { message: 'No cases here.' };
  }
}
