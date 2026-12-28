// The investigator's tasks (see guides.ts): working a case after the patrol report, and filing it. Plain words, by task.
import { Permissions } from '../../auth/permissions';
import type { Guide } from './guides';

const worksCases = [Permissions.caseWork, Permissions.caseSupervise];

export const investigatorGuide: Guide = {
  id: 'investigator',
  tasks: [
    {
      id: 'work-a-case',
      title: 'Work a case',
      topic: 'investigations',
      menu: 'Cases',
      needs: worksCases,
      words: 'detective follow-up activity log task due supplement suspend close status my cases',
      steps: [
        'Choose **Cases**. **My cases** lists the ones assigned to you, and **My tasks** what you have been asked to do.',
        'Open a case. Each time you work on it, choose **Log activity** and say what you did.',
        'For work still to do, choose **Assign task**, with the date it is due by. Choose **Done** beside a task when it is finished.',
        'Write what you learned under **Report and supplements**: enter a **Title** and the **Narrative**, then choose **Write supplement**.',
        'When the work stops, choose **Ask to suspend** or **Ask to close**, and give the reason. Where your role decides that itself, the buttons read **Suspend** and **Close case**.',
      ],
      notes: [
        'The people, property and evidence are on the incident report: open it from the top of the case.',
        'A log entry made by mistake is struck with **Strike**, never removed.',
        'Only a case closed as cleared by exceptional means also clears the incident for NIBRS.',
      ],
    },
    {
      id: 'file-with-the-prosecutor',
      title: 'File a case with the prosecutor',
      topic: 'investigations',
      menu: 'Cases',
      needs: worksCases,
      words: 'district attorney DA county attorney packet charges disclosure decision declined accepted',
      steps: [
        'Open the case. Under **Prosecutor filing**, choose **Start a filing**.',
        "Choose the **Defendant**, the arrest if there is one, the **Prosecutor's office** and the charges, then choose **Start filing**.",
        'Read the packet with **Preview packet (PDF)**. The filing lists what is still missing from it.',
        'Send the packet the way your prosecutor takes it, then choose **File with prosecutor**. Nothing is sent from here.',
        'When the prosecutor answers, choose **Record decision**.',
      ],
      notes: [
        'What you learn after filing must still reach the prosecutor. Record each time you hand something over with **Disclose to prosecutor**.',
        'A declined filing can be filed again with **Refile**.',
      ],
    },
  ],
};
