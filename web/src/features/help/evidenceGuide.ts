// The evidence tasks (see guides.ts): an officer submitting an item, and the property room keeping it. Plain words, by
// task.
import { Permissions } from '../../auth/permissions';
import type { Guide } from './guides';

export const evidenceGuide: Guide = {
  id: 'evidence',
  tasks: [
    {
      id: 'take-an-item-into-evidence',
      title: 'Take an item into evidence',
      topic: 'investigations',
      menu: 'Incidents',
      needs: [Permissions.evidenceIntake],
      words: 'submit property room locker tag seized found safekeeping bag label chain of custody',
      steps: [
        'Put the item on the report first, with **Add property**. Give it the role that fits, such as Evidence, Seized or Found.',
        'Under **Property**, open the item and choose **Take into evidence**.',
        'Choose what it is **Held as** and its **Category**.',
        'Under **Submit it into**, choose a drop locker or the hands of a custodian. Name a **Witness** where the item needs one.',
        'Check **When it was submitted** and choose **Take into evidence**.',
      ],
      notes: [
        'The item gets a tag. From then on the report shows the tag, and every act on the item is in its chain of custody.',
        'An item listed as stolen or lost is not in your hands, so it has no such button.',
        '**My evidence**, on the **Evidence** screen, lists what waits for you: items handed to you, and acts to confirm as a witness.',
      ],
    },
    {
      id: 'keep-custody',
      title: 'Receive, move and check out evidence',
      topic: 'investigations',
      menu: 'Evidence',
      needs: [Permissions.evidenceCustody],
      words:
        'property room custodian technician locker storage lab court release dispose destroy audit inventory scan barcode label',
      steps: [
        'Choose **Evidence**, then **My evidence**, to see what has been submitted or handed to you.',
        'Open an item. **Where it is** says who or what holds it now.',
        'Under **Record an act**, choose the **Act**, such as **Accept into storage**, **Move** or **Check out**. Fill in what it asks and choose the button, which reads as the act does.',
        'For several items at once, choose **Scan station**, scan their tags and record one act on them all.',
        'Print with **Print its label** or **Print the chain of custody**.',
      ],
      notes: [
        'An act is never deleted. To put one right, choose **Correct** beside it and say why.',
        'To dispose of an item, or to keep it longer, choose **Ask to dispose of it or keep it**. Somebody else approves the request.',
        '**Inventories and audits** counts a storage location against what the records say is there.',
      ],
    },
  ],
};
