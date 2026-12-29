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
    {
      id: 'scan-tags-and-shelf-labels',
      title: 'Scan evidence tags and shelf labels',
      topic: 'investigations',
      menu: 'Evidence',
      needs: [Permissions.evidenceCustody],
      words: 'barcode scanner property room storage location label count inventory audit QR will not scan',
      intro:
        'A tag is on a bag. A shelf label says LOC: and the location’s code. Set the scanner up first (see Use a barcode scanner).',
      steps: [
        'To label shelves, open **Evidence**, then **Locations**, and choose **Print its label** on a location, or print them all. This needs permission to manage storage locations and to print.',
        'To record one act on several items, choose **Scan station** and scan each tag. Each one is added to the list.',
        'Scan a shelf label to choose the location for the act. Then choose the act and record it.',
        'To count a room, open **Inventories and audits**, choose **Open a count**, choose the **Location to count**, then **Open the inventory**.',
        'On the count, scan the label of the shelf you are at, then each tag on it. **Where you are** shows the shelf, and each tag is recorded at once.',
        'When every shelf is scanned, choose the button to complete the inventory, and confirm.',
      ],
      notes: [
        'An audit needs permission to audit. In **Open a count**, choose it under **Kind**, then **Open the audit**.',
        'At the scan station, a wrong barcode shows “is not a tag” or “No item you can open has this tag”. Scan the tag’s barcode, or type the tag.',
        'In a count, another barcode on a package can be recorded at once as an **Unknown tag**, and the count keeps it. Aim at the tag’s barcode.',
        'The scan station refuses the label of a drop locker, of a location no longer in use and of an unknown code. Choose a storage location yourself.',
        'In a count, a label from outside the count stops recording. Scan or choose a shelf that is in it, then scan again any tags it says were not recorded.',
        'A label will not scan: print it again at actual size. A QR label needs a 2D scanner. Long tags in Code 128 on a small label can be too fine to read, so use a larger label.',
        'The agency settings Evidence label barcode and Evidence label size choose how labels print.',
      ],
    },
  ],
};
