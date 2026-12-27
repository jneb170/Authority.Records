// The records clerk guide (see guides.ts). Plain words, by task, in the order the records desk meets them.
import type { Guide } from './guides';

export const clerkGuide: Guide = {
  id: 'clerk',
  title: 'Records clerk guide',
  intro:
    'How to do the everyday records tasks. Your role and your agency’s settings decide what you see and what you may do. If a screen differs from this guide, follow the screen and your agency’s policy. The officer guide covers signing out, record locks and searching.',
  tasks: [
    {
      id: 'add-or-correct-a-name',
      title: 'Add or correct a name',
      intro: 'Search first, so that one person does not get two records.',
      steps: [
        'Choose **Names** in the menu, then **New name**.',
        'If you have the licence or ID card, use **Scan licence**. Check the fields it fills.',
        'Enter the **Last name** and what else you know. If a likely match appears, check it and choose **Use this record** when it is the same person.',
        'Choose **Create name**.',
        'To correct a record, open it, choose **Modify**, make the change, then choose **Save**.',
      ],
      notes: ['A report keeps a copy of how a person was described at the time.'],
    },
    {
      id: 'merge-duplicate-names',
      title: 'Merge duplicate names',
      steps: [
        'Choose **Possible duplicate names** in the menu. **Scan now** checks again without waiting for the hourly scan.',
        'On a pair, choose **Compare and merge**. If they are two people, choose **Not the same** instead.',
        'For a pair the scan missed, open one record, choose **Merge with another name**, enter the **Other record number** and choose **Compare**.',
        'Answer **Which record survives?** and pick the value to keep in each field that differs.',
        'Enter a **Reason for merging**, choose the merge button and confirm.',
      ],
      notes: [
        'Read what the screen says will move before you merge. A merge can be undone from either record’s merge history.',
      ],
    },
    {
      id: 'add-a-location',
      title: 'Add a location',
      intro: 'Look for the address first, so that one place does not get two records.',
      steps: [
        'Choose **Locations** in the menu, then **New location**.',
        'Choose the **Kind of location**: a street address, or an intersection, a named place, a described place or coordinates.',
        'Enter the street number, street name and city, or what the form asks for that kind.',
        'Check **May already be in the index**. If one of the places is this one, open it instead.',
        'Otherwise fill in what else you know and choose **Save**. If you are asked **Is it one of these?**, tick that you have checked and choose **Create anyway**.',
      ],
    },
    {
      id: 'check-locations',
      title: 'Check the locations that need it',
      steps: [
        'Choose **Location review** in the menu. Each place says why it is listed and what settles it.',
        'If the address is right as recorded, choose **Verify**.',
        'Otherwise open the location and correct it.',
        'For a hazard note, open the location. Choose **Still true** if it holds, **Change** to correct it, or **Remove** and say why it no longer holds.',
      ],
      notes: [
        'A hazard note is about the place, such as a dog or a gate code. Do not name a person or a report in it.',
        'A hazard note nobody reviews in time goes out of view until somebody does.',
      ],
    },
    {
      id: 'review-what-dispatch-sent',
      title: 'Review what dispatch sent',
      steps: [
        'Choose **Incoming review**. What another system sends waits here for a person, unless your agency has it accepted automatically.',
        'Choose an item and compare it with your records, such as the **Place**. If it says a report may cover it already, check that report before you accept.',
        'Choose **Accept and next**, **Reject…** or **Skip**.',
      ],
      notes: [
        'Accepting a new report starts a draft linked to the call. The officer writes the rest.',
        'Your agency may have these drafts started automatically, each for the first officer dispatch lists. When none could be started, the call waits here and says why.',
      ],
    },
    {
      id: 'enter-a-warrant',
      title: 'Enter a warrant',
      steps: [
        'Choose **Warrants**, then **New warrant**.',
        'Enter it as the court’s paper states it: the **Warrant #**, **Issuing court**, dates and charges.',
        'Find the wanted person in the name index, or add them there first.',
        'Set the bond, cautions and extradition, then choose **Enter the warrant**.',
      ],
      notes: [
        'The state file is kept by hand. Recording an entry here sends nothing to the state file or NCIC.',
        'Where your agency uses a second-party check, another person chooses **Record the second-party check**.',
      ],
    },
    {
      id: 'keep-warrants-current',
      title: 'Keep warrants current',
      steps: [
        'Choose **Warrants**, then **Validation worklist**.',
        'Contact the court, its clerk or the prosecutor, choose **Validate**, and record who you spoke to and what they said. If it is no longer valid, also **Record a recall or other closing**: validating does not close it.',
        'On a warrant, record what happens to it: **Record a confirmation**, **Record a service attempt**, **Record service** or **Record a recall or other closing**.',
        'Record what was done in the state file with **Record a state file entry**.',
      ],
      notes: ['Confirm a warrant with the court, and in the state file and NCIC, before anyone acts on it.'],
    },
    {
      id: 'enter-a-protection-order',
      title: 'Enter a protection order',
      steps: [
        'Choose **Protection orders**, then **New protection order**.',
        'Enter it as the court’s document states it, with the restrained person, protected people, conditions and places.',
        'Choose **Enter the order**.',
        'To add contact details and places’ descriptions, choose **Modify**, **Show confidential details**, **Edit confidential details**, then **Save confidential details**.',
        'When it is served, choose **Record service**. For later changes use **Record a modification**, **Change the expiry** or **Record a termination**.',
      ],
      notes: ['Each time confidential details are shown is recorded in the access audit.'],
    },
    {
      id: 'log-a-records-request',
      title: 'Log a public records request',
      steps: [
        'Choose **Records requests**, then **Log a request**.',
        'Enter the **Requester**, **Kind of requester**, **How it arrived** and **Received at**. Deadlines count from that date.',
        'Enter **What was asked for**, and add the **Incidents the request names**.',
        'Choose **Log the request**.',
        'Work from the list, which shows the next date and time left on each request. Open one and choose **Assign to me** to take it.',
        'Use **Record a step** for a clarification, a ruling request or a notice.',
      ],
      notes: ['The requester’s details are never printed on a copy.'],
    },
    {
      id: 'release-a-copy',
      title: 'Prepare and issue a release copy',
      steps: [
        'Open the request. Under the incident, choose **Prepare basic information** or **Prepare a release copy**.',
        'For each item, choose **Include** or **Withhold…** and give the reason. Where asked, **Confirm the age…** or **Confirm the location…** first.',
        'For longer text, choose **Review and decide**, mark what to withhold, confirm that you have read it and choose **Include, with the marked parts withheld**.',
        'Have a second person open the copy, check the preview, choose **Issue the copy…** and confirm with **Issue the copy**.',
        'Download it with **Download the issued copy (PDF)** and send it to the requester.',
        'When the request is finished, choose **Close**, give the **Disposition** and **What was released**, then **Close the request**.',
      ],
      notes: [
        'Unless your agency’s setting allows it, nobody who decided an item can issue the copy. A second person who changes a decision can no longer issue it.',
        'Some items are withheld by law and cannot be added.',
      ],
    },
    {
      id: 'check-approved-reports',
      title: 'Check approved reports for Records',
      intro: 'Only where your agency has Records check approved reports. The menu entry is not there otherwise.',
      steps: [
        'Choose **Reports to check** in the menu. **To check** lists approved reports, the oldest approval first.',
        'Open a report and read it. The **Records check** box says what is new since Records last looked.',
        'If it is right, choose **Records checked**.',
        'If the officer must correct it, choose **Send back for a correction…** and say what to correct. The report stays approved.',
        'A report you sent back is under **With the officer**. It returns to **To check** when it is changed or the officer answers.',
      ],
      notes: [
        'Nothing waits for the check. State reporting and release copies go on, with the mark **Not yet checked by Records**.',
        'Unless your agency allows people to approve their own reports, somebody else checks a report you wrote or approved.',
      ],
    },
    {
      id: 'correct-an-incident-number',
      title: 'Correct an incident number',
      steps: [
        'Open the report and choose **Correct incident number**.',
        'Enter the **Corrected incident number** and **Why are you correcting it?**, then choose **Correct number**.',
      ],
      notes: [
        'The old number and your reason are kept on the report and in the audit trail.',
        'The button is missing while the report is being edited or waits for review.',
      ],
    },
    {
      id: 'separate-duplicate-numbers',
      title: 'Separate two records with one number',
      intro: 'A number can be used once for a report, an arrest or a citation. Records that already shared one are listed for you.',
      steps: [
        'Choose **Duplicate numbers** in the menu, and open the records that share a number.',
        'Decide which one keeps it, for example the one whose number is on paper.',
        'For a report, choose **Correct incident number**. For an arrest or a citation, choose **Modify**, type another number, then choose **Save**.',
      ],
      notes: [
        'The number leaves the list once only one record has it.',
        'A closed arrest or citation, or a voided or archived report, can’t be changed. Give the other record the new number.',
      ],
    },
    {
      id: 'send-the-monthly-nibrs-file',
      title: 'Send the monthly NIBRS file',
      steps: [
        'Choose **NIBRS submissions**, check the month and choose **Prepare**. Check the counts and choose **Prepare** again.',
        'Open the submission and choose **Download file**. Upload it in the state program’s portal: nothing is sent from here.',
        'Choose **Record as sent** and enter the date and the state’s reference.',
        'When the state answers, choose **Load response**.',
        'An error file does not accept the reports it leaves out. When it is complete, choose **Accept the rest**, ticking **DPS reported nothing else** if asked.',
        'Fix each rejected record. A changed one goes into the next file by itself. To send one unchanged, choose **Prepare again with its rejected reports**.',
      ],
      notes: [
        'Reports held for errors are not in the file. Look under **Held** to see why.',
        'Use **Record outcome** only for an answer you have to enter by hand.',
      ],
    },
    {
      id: 'work-the-nibrs-queue',
      title: 'Follow up changed and rejected NIBRS reports',
      steps: [
        'Choose **NIBRS work queue**. It opens on accepted reports that have changed or need deleting at the state. The next **Prepare** takes those into the monthly file.',
        'For rejections, choose **Rejected**. A row opens the submission that reported it.',
        'Only if you made a change directly in the state program’s portal, open the record’s NIBRS section and choose **Record acceptance** or **Record deletion**.',
      ],
    },
  ],
};
