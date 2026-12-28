// The officer guide (see guides.ts). Plain words, by task, in the order a patrol officer meets them.
import type { Guide } from './guides';

export const officerGuide: Guide = {
  id: 'officer',
  title: 'Officer guide',
  intro:
    'How to do the everyday patrol tasks. Your role and your agency’s settings decide what you see, which fields are required and whether a supervisor approves reports. If a screen differs from this guide, follow the screen and your agency’s policy.',
  tasks: [
    {
      id: 'get-around',
      title: 'Get around',
      steps: [
        'Choose a screen in the menu. On a phone or an upright tablet, open it with the menu button (three lines) at the top.',
        'The menu is in groups, such as **Daily work** and **Indexes**. Choose a group’s name to fold it or open it. This device remembers how you leave it.',
        'To jump to a screen or a record, press **Ctrl K** (**⌘ K** on a Mac) or choose the **Go to** box at the top.',
        'To go back to a record you opened lately, choose it under **Recent**, on the right edge of the screen. On a phone, open Recent with the clock button at the top. A wide screen shows it from the start, and this device remembers whether you leave it open.',
        'Check **Home** at the start of a shift. **Waiting for you** has the calls that need a report and the reports returned to you, and your recent work and the records you have open are under it.',
        'On an incident report, choose **Sections** at the bottom of the screen to jump to a part of it. **Ctrl K** lists the parts too, under **On this screen**.',
        'Sign out when you finish, especially on a shared computer. The button is at the top right.',
      ],
      notes: [
        'When you press **Modify**, the record is locked to you. **Save** saves your changes and lets the record go. **Release** lets it go and discards unsaved changes, after asking.',
        'The lock lapses if you stop typing for too long, and someone with permission can take it over. Save before you step away.',
        'The screen locks after a while without input. Unlock it to carry on where you were.',
      ],
    },
    {
      id: 'your-sign-in',
      title: 'Change your password or two-step sign-in',
      steps: [
        'Choose **My settings** in the menu.',
        'Under **Sign-in**, choose **Change your password** or **Two-step sign-in**.',
      ],
    },
    {
      id: 'find-a-record',
      title: 'Find a person, vehicle or report',
      intro: 'Search before you add anyone or anything, so that one person or vehicle does not get two records.',
      steps: [
        'Choose **Search** in the menu.',
        'In **Search for**, type a name (“Last, First” works, with a year of birth if you know it), a report, citation or field contact number, a plate, VIN or serial number, an address or a date of birth.',
        'Choose **Search**, then open a result.',
      ],
      notes: [
        'You can also open a list, such as **Names**, **Vehicles** or **Incidents**, and search inside it.',
        'No warrant or protection order shown here does not mean there is none. Check your state’s system and NCIC.',
      ],
    },
    {
      id: 'start-a-report',
      title: 'Start an incident report',
      steps: [
        'Choose **Incidents** in the menu, then **New incident**.',
        'Leave **Incident number** blank to get your agency’s next number. Enter the **CFS number** from the call if you have it.',
        'Enter **Occurred from**. Type the time as 1430, 14:30 or 2:30p, or press **Now**. Use **Occurred to** when you only know a window, as with a car broken into overnight.',
        'Check **Reported on**. It starts as the time you began the report, so change it if the call came in earlier.',
        'Choose the **Location** and write a short **Description**.',
        'Use **Add an offense** to add the charges. Enter when it occurred first, because the list shows the charges in effect then.',
        'Choose **Create report**. The report opens as a draft, ready for you to keep working.',
        'Choose **Save**. To change it again, open the report and choose **Modify**.',
      ],
      notes: [
        'The top of the report shows who, what, when and where. Below it, the report lists what it still needs. Choose an item to go to it.',
        'Parts with nothing in them yet are gathered under **Not on this report**. Choose the button there to add to one.',
        'If the address is not in the **Location** list, choose **New location from** (followed by what you typed), enter the city and choose **Create location**. If the form lists places that may be the same, choose **Use this one** where one is this address. If you are asked **Is it one of these?** and none is, tick that you have checked and choose **Create anyway**.',
        'Your agency may have drafts started for you from dispatch calls that need a report. Look under **My drafts** on **Home** before you start one yourself.',
      ],
    },
    {
      id: 'add-people',
      title: 'Add people, vehicles and property',
      steps: [
        'Open the report and choose **Add person**, under **People** or **Not on this report**.',
        'Search for the person in **Person**. If there is no record, choose **New name…**. For someone you cannot identify, tick **Not identified (an unknown person)** and describe them.',
        'Choose the **Role**, such as Victim, Suspect or Witness, then **Add to the report**.',
        'For a vehicle, choose **Add a vehicle**, find it by plate, choose its **Role on this report**, then **Add to report**.',
        'For a stolen or recovered vehicle, choose **Add a stolen or recovered vehicle** instead. If the report has no vehicle yet, choose **Add a vehicle**, then **Cancel**, to show that button.',
        'For other property, choose **Add property**, find the item, choose its role, then **Put on the report**.',
      ],
      notes: [
        'If a vehicle or item is not found, the form has a link to add it. It opens in a new tab: add it there, then find it on the report.',
        'The report keeps a copy of how a person was described at the time.',
        'To add photos and other files, choose **Modify**, then **Add a file**. Choose **Save** when you finish.',
      ],
    },
    {
      id: 'write-the-narrative',
      title: 'Write the narrative',
      steps: [
        'Open the report. If you have saved it, choose **Modify**.',
        'If there is no **Narratives** part, choose **Add a narrative** under **Not on this report**.',
        'In **Narratives**, you can pick **Start from a template** and choose **Insert template** to get headings to replace.',
        'Enter a **Title** and write the **Narrative**.',
        'Choose **Add narrative**. The narrative is saved by itself, so do this before you leave the screen.',
      ],
      notes: ['Write what you saw and did, and say who told you the rest. Do not put facts only in coded fields.'],
    },
    {
      id: 'family-violence',
      title: 'Answer the family violence section',
      steps: [
        'Add the victims and the suspect under **People** first. If you have saved the report, choose **Modify**.',
        'In **Family violence**, choose **Answer the family violence section**.',
        'Answer **Is this family violence?** Then answer what is asked about each victim, the written notice first.',
        'Choose **Save the family violence section**. It is saved by itself.',
      ],
      notes: [
        'A Texas agency asks for this section on a report that shows signs of family violence before you can submit it, unless it has changed that setting.',
        'The section then lists what is still owed, such as a notice or photographs.',
      ],
    },
    {
      id: 'submit-for-review',
      title: 'Submit a report for review',
      steps: [
        'Finish or cancel any person, vehicle or property form you have open. If you are still editing, choose **Save**.',
        'In **Supervisor review**, choose **Submit for review**.',
      ],
      notes: [
        'While it waits, you cannot change the report. To take it back, choose **Withdraw submission**.',
        'If your agency does not require approval, choose **Modify**, then **Open report**, to make the draft part of the record.',
      ],
    },
    {
      id: 'fix-a-returned-report',
      title: 'Fix a report a reviewer returned',
      steps: [
        'On **Home**, look under **Waiting for you** for **Reports returned to you** and open the report it names.',
        'Read the reviewer’s note after **To fix:** in **Supervisor review**.',
        'Choose **Modify**, make the changes, then choose **Save**.',
        'Choose **Submit for review** again.',
      ],
    },
    {
      id: 'add-to-an-approved-report',
      title: 'Add to an approved report',
      steps: [
        'To add new information, such as a follow-up, go to **Narratives**, or choose **Write a supplement** under **Not on this report**. If your agency lets you add a supplement to this report, write it and choose **Write supplement**.',
        'If your agency reviews supplements, choose **Submit supplement for review**.',
      ],
      notes: [
        'To correct the report itself, choose **Modify**, if your role offers it. You are asked why, and the reason is kept with the change. The narratives already on the report stay fixed.',
        'Some agencies send a corrected report back for approval. If **Submit for review** shows again, choose it.',
      ],
    },
    {
      id: 'restrict-a-record',
      title: 'Restrict a sensitive record',
      intro:
        'You can do this on an incident, arrest, citation or field contact, if your role allows it. If not, ask a supervisor.',
      steps: [
        'Open the record and choose **Restrict** at the top. If it already has a mark, choose **Who can open this**.',
        'Choose **Sensitive** or **Internal** (a record about somebody who works here), and say why. On a record that already has a mark, choose **Mark it** first.',
        'Choose the **Mark it** button at the bottom of the box.',
      ],
      notes: [
        'Once marked, only people whose role opens marked records, whoever wrote or worked on it, and the people and units on its list can find or open it.',
        'To add or remove people and units, choose **Who can open this**, then **Change the list**.',
      ],
    },
    {
      id: 'write-a-citation',
      title: 'Write a citation',
      steps: [
        'Choose **Citations**, then **New citation**.',
        'Check **Issue date and time**, then choose the **Defendant**, or **New name…** if there is no record.',
        'Add each charge with **Add a charge**, and choose the **Location**.',
        'If asked, answer **From a motor vehicle stop?** Link the incident if there is one.',
        'Choose **Create the citation**.',
        'On the citation, read the message under **Before this citation can be issued:**. It lists what is still missing, such as the court and the date to appear. **Ready to issue.** means nothing is.',
        'Choose **Modify** and fill in anything missing.',
        'While you are still editing, choose **Issue…**. If the message says something is missing, choose **Cancel** and fill it in. Otherwise choose **Issue**.',
      ],
      notes: [
        'An issued citation is the document the defendant holds. It cannot go back to pending.',
        'Where your state has a printed form here, print the citation with **Print citation (letter)** or **Print citation (4-inch)**.',
        'For a traffic stop, where your state asks for stop data, **Save** first and then choose **Record stop data**. Some agencies need it before the citation can be issued.',
      ],
    },
    {
      id: 'record-an-arrest',
      title: 'Record an arrest',
      steps: [
        'Choose **Arrests**, then **New arrest**.',
        'Choose the **Arrestee**, or **New name…** if there is no record.',
        'Check **Arrested at**, choose the **Arrest type** and enter the **Location**.',
        'Under **Custody**, say where the person went, if you know.',
        'Link the incident, add each charge with **Add a charge**, and choose **Create the arrest**.',
        'On the arrest, check the warning about warrants, the deadlines under **Custody** and anything listed as missing.',
        'Choose **Modify** to add narratives, photos or files, then **Save**.',
      ],
      notes: [
        'The **Status** card and the review panel offer the steps your role and agency allow, such as **Open** or **Submit for review**.',
        'For a juvenile, **Custody** asks for the processing office, the parent or guardian and the juvenile court. The jail is not offered.',
        'Your agency’s policy and the magistrate’s deadlines apply whether or not a screen shows them.',
      ],
    },
  ],
};
