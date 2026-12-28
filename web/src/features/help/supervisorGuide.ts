// The reviewer's tasks (see guides.ts): what waits for somebody who approves other people's work. Plain words, by task.
// Nothing here names a role: each task is the work of whoever holds its permission.
import { Permissions } from '../../auth/permissions';
import type { Guide } from './guides';
import { reviewPanel } from './pictures';

export const supervisorGuide: Guide = {
  id: 'supervisor',
  tasks: [
    {
      id: 'review-a-report',
      title: 'Approve or return a report',
      topic: 'reports',
      menu: 'Incidents',
      needs: [Permissions.incidentApprove],
      words: 'review supervisor sergeant reject send back kick back waiting queue supplement',
      steps: [
        'On **Home**, open a report that waits for your review. In the **Incidents** list, such a report says **Waiting for review**.',
        'Read the report. In **Supervisor review**, **Before you decide** says what the report still lacks and what the NIBRS check finds.',
        'If it is right, choose **Approve**, then **Confirm approval**.',
        'If it is not, choose **Return to author**, write **What must be fixed** and choose **Return**. The author sees your words with the report.',
      ],
      notes: [
        'Approving a draft opens it: from then on it is part of the record.',
        'You cannot approve a report you wrote, unless your agency allows it. Where it does, the approval is recorded as your own.',
        'A supplement is reviewed the same way, where your agency reviews them: choose **Approve supplement** or **Return supplement** beside it.',
      ],
      picture: reviewPanel,
    },
    {
      id: 'review-field-contacts',
      title: 'Review field contacts',
      topic: 'citations-arrests',
      menu: 'Field contacts',
      needs: [Permissions.fieldContactReview],
      words: 'FI field interview stop detention approve return supervisor retention hold',
      steps: [
        'Choose **Field contacts**, then **To review**.',
        'Open a contact. Read its **Legal basis** and **Narrative**, and what was done under **Actions taken**.',
        'Choose **Mark reviewed**. If something must be fixed, choose **Return to the officer…** and say what.',
      ],
      notes: [
        'Contacts past the time your agency keeps them are listed under **Retention**, if your role shows it. **Place a hold…** on a contact keeps it while the hold lasts.',
      ],
    },
    {
      id: 'screen-new-cases',
      title: 'Screen and assign new cases',
      topic: 'investigations',
      menu: 'Cases',
      needs: [Permissions.caseSupervise],
      words: 'detective investigator CID solvability caseload unassigned suspend close approve request',
      intro:
        'Every report that is opened gets a case. A new one waits until somebody decides whether it will be followed up.',
      steps: [
        'Choose **Cases**, then **To screen**.',
        'Open a case and read **Solvability**: the facts in the report that say whether follow-up can find who did it.',
        'To have it followed up, choose **Screen in** and pick an investigator. Left without one, the case waits under **Unassigned**.',
        "If nobody will follow it up, choose **Don't assign** and say why not.",
      ],
      notes: [
        '**Awaiting approval** lists investigators’ requests to suspend or close a case. Open one and approve it, or choose **Return request** and say why.',
        '**Overdue** and **No recent activity** list the cases to ask about. **Open caseload**, under the list, shows how many each investigator has.',
        'To move a case to somebody else, open it and choose **Reassign**.',
      ],
    },
  ],
};
