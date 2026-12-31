// The administrator guide (see guides.ts). Plain words, by task, in the order a new administrator meets them.
// Labels of the classic pages (Agency Settings, Logs) are in “quotes”, not bold: the label test reads web/src only,
// so check those by hand when such a page changes.
import { Permissions } from '../../auth/permissions';
import type { Guide } from './guides';

export const administratorGuide: Guide = {
  id: 'administrator',
  note: 'An administrator’s menu opens with the screens used most, under **Daily work**. The rest are under **Administration**: choose its name to open it. Your changes are recorded in the audit log. Before a change to accounts, roles, agencies or sign-in settings you are asked for your password again if a few minutes have passed, or every time where an agency you belong to is set up that way.',
  tasks: [
    {
      id: 'add-a-user',
      title: 'Add a user',
      topic: 'access',
      menu: 'Users',
      words: 'new account officer employee hire temporary password',
      steps: [
        'Choose **Users**, then **New user**.',
        'Enter the **First name**, **Last name** and **Email**. The user signs in with that address.',
        'Choose the **Primary agency**, add any **Additional agencies**, and tick their **Roles**.',
        'Choose **Save**. Give the temporary password to the user in person: it is shown only now. Then choose **Done**.',
      ],
      notes: [
        'The temporary password works for 7 days. At the first sign-in the user chooses their own.',
        'Changing a user’s roles, agencies or **Active** signs them out everywhere. You cannot change your own roles.',
      ],
    },
    {
      id: 'help-someone-sign-in',
      title: 'Help someone who cannot sign in',
      topic: 'access',
      menu: 'Users',
      words: 'locked out forgot password reset unlock authenticator lost phone',
      intro: 'Confirm who is asking before you reset anything.',
      steps: [
        'Choose **Users** and find the person.',
        'If the account shows **Locked**, choose **Unlock**.',
        'If they forgot the password, choose **Reset** under **Password**, then **Reset password**. Give them the temporary one in person.',
        'If they lost the phone with the authenticator app and have no recovery code, choose **Reset** under **Two-step**, then **Reset two-step sign-in**. At the next sign-in they choose a new password and set up the app again.',
      ],
    },
    {
      id: 'when-someone-leaves',
      title: 'When someone leaves',
      topic: 'access',
      menu: 'Users',
      words: 'deactivate remove resign retire terminate off-boarding',
      steps: [
        'Choose **Users**, open the person, clear **Active** and choose **Save**. Do this on their last day. It signs them out and keeps their name on their records.',
        'Open the person again. If they kept narrative templates of their own, choose **Delete their templates**, then **Delete**. They are deleted without being shown to you.',
        'Choose **Personnel**, tick **Include inactive accounts** and open the person. End each open unit assignment with **End**, and each role they have for dates with **Revoke now**, or with **Cancel** if it has not started.',
      ],
      notes: [
        'If they may come back to writing reports, leave their templates.',
        '**Delete user** removes the account and its narrative templates for good. Use it for an account made by mistake.',
      ],
    },
    {
      id: 'set-what-a-role-can-do',
      title: 'Set what a role can do',
      topic: 'access',
      menu: 'Roles',
      // Whoever reviews access has the menu entry too, and only reads.
      needs: [Permissions.adminRoles],
      words: 'permissions access rights new role',
      steps: [
        'Choose **Roles**, then the role.',
        'Under **Permissions**, open a part of the system, or choose **Open all**. Tick or clear the permissions. Each line says what it allows, and some let you choose whose records it reaches.',
        'Read **What this role lets somebody do**. It follows what you tick.',
        'Choose **Save**. It applies at once to everyone in the role.',
        'To go back, choose **Reset to the default**, then **Reset**.',
      ],
      notes: [
        'A permission marked **Always kept** cannot be removed, so someone can always manage users and roles.',
        'You can give a role only permissions you hold yourself.',
        '**New role** makes a role of your agency’s own, empty or as a copy (**Starts with**). Give it to people on their pages in **Personnel**.',
        'Some permissions open restricted records. Read each one before you tick it, and give it only to people whose work needs it.',
      ],
    },
    {
      id: 'give-a-role-for-some-days',
      title: 'Give someone a role for some days',
      topic: 'access',
      menu: 'Personnel',
      // Whoever sets up units has the menu entry too, and changes nobody's roles.
      needs: [Permissions.adminUsers],
      words: 'acting temporary cover sergeant dates until assign revoke agency personnel vendor contractor',
      steps: [
        'Choose **Personnel** and open the person. If your menu has no **Personnel**, open them in **Users** and follow the link to their page.',
        'Under **Roles**, choose **Give a role**. Pick the **Role**, its **First day** and, if it should stop by itself, its **Last day**. Read the line under them, then choose **Give the role**.',
        'To stop it earlier, choose **End sooner** beside the role, or **Set last day** where it has none. To take it away at once, choose **Revoke now**, or **Cancel** if it has not started.',
      ],
      notes: [
        'A role given from today signs the person out, and so does revoking one: they sign in again. A role that starts or stops by its date signs nobody out.',
        'Under **Agency personnel**, say once whether the person works for your agency. **Personnel** can list everyone it is not said for yet.',
        'You cannot change your own roles.',
      ],
    },
    {
      id: 'choose-where-roles-start',
      title: 'Choose where each role starts',
      topic: 'access',
      menu: 'Settings by role',
      words: 'starting screen home default landing',
      steps: [
        'Choose **Settings by role**.',
        'Next to **Everyone** or a role, choose **Change**, pick the **Value** and choose **Save**.',
        'Under **Order of the roles**, move the roles so the one that should count comes first, then choose **Save the order**.',
      ],
      notes: [
        'Somebody with several roles gets the settings of the highest of them.',
        'People can choose their own on **My settings**, unless you say they can’t.',
      ],
    },
    {
      id: 'set-up-units-and-shifts',
      title: 'Set up units, shifts and assignments',
      topic: 'access',
      menu: 'Units',
      words: 'division squad badge assignment personnel organization',
      steps: [
        'Choose **Units**, then **New unit**. Give it a **Name** and **Kind**, choose what it is **Under**, and save.',
        'Choose **Shifts**, then **New shift**, with its **Starts at** and **Ends at** times.',
        'Choose **Personnel** and open a person. Enter their **Badge or ID number**, then **Add an assignment** to a unit and shift.',
      ],
      notes: [
        'People with no primary unit are listed first. Assign them before your agency turns on access by unit, or their unit permissions reach no unit’s records.',
      ],
    },
    {
      id: 'change-agency-settings',
      title: 'Change agency settings',
      topic: 'setup',
      menu: 'Agency Settings',
      words: 'configuration options defaults export import',
      steps: [
        'Choose **Agency Settings**, then an area.',
        'Read what the setting does, and any legal basis under it. Choose **Edit**, enter the value and choose **Save**.',
        'To undo your change, choose “Reset to default” (or “Reset to the region’s”) and confirm.',
        'Before a large change, choose “Export settings” and keep the file.',
      ],
      notes: [
        'Settings the law fixes can be made stricter, never looser.',
        'A setting your region locks cannot be changed here. Under a region’s limit you may only be stricter. The page says who set each value.',
        'An import shows what would change and applies it only when you confirm.',
      ],
    },
    {
      id: 'lists-and-charges',
      title: 'Keep picklists and charges current',
      topic: 'setup',
      menu: 'Picklist items',
      words: 'codes offense statute dropdown DPS',
      steps: [
        'Choose **Picklist items**, find the list and open it. Use **Add item**, **Change** or **Switch off**.',
        'Choose **Charges** to find a charge. If your role keeps the charges, **Add charge** makes one, and **Switch off** takes it out of the pickers for new records.',
        'Where your state has a code list to load, choose **Import DPS files** on the **Charges** screen when a new one is published.',
      ],
      notes: ['Switching an item off leaves the records that already use it as they are.'],
    },
    {
      id: 'narrative-templates',
      title: 'Offer narrative templates',
      topic: 'setup',
      menu: 'Narrative templates',
      words: 'boilerplate headings',
      steps: [
        'Choose **Narrative templates**, then **New template**.',
        'Enter a **Name**, choose who it is **For** (the agency or one role) and write the **Text**: headings and prompts in square brackets.',
        'To keep it to reports of certain offenses, enter their **Offense codes**. Choose **Save**.',
        'To stop offering one to some roles, choose **Hide by role**, tick the roles and choose **Save**. A template made for one role has no such button.',
        'You cannot change a region’s template. Find it on the same screen and choose **Hide** to keep it from your agency.',
      ],
      notes: [
        'Never put names, numbers or other facts of a real record in a template.',
        'Who a template is **For** cannot be changed later.',
        'Your own templates are on **My settings**, under **Narrative templates**. They are offered to you alone.',
      ],
    },
    {
      id: 'entry-types',
      title: 'Set up the “What happened?” list',
      topic: 'setup',
      menu: 'Entry types',
      words: 'report type kinds of report usual charges',
      intro:
        'Officers start new reports from this list. A type on the pattern “Other information report”, “Vehicle burglary”, “Theft”, “Burglary”, “Stolen vehicle”, “Vandalism”, “Drugs or weapon found”, “Fraud or identity theft” or “Assault or family violence” opens a page of its own; a type on any other pattern opens the blank report until its page comes, and what you set up is kept for it.',
      steps: [
        'Choose **Entry types**. Each type is a name on one of the ways the product asks for a report.',
        'Choose **Change** to rename a type, reword its **Hint**, move it to the other group, choose its **Kind** ahead and tick the **Parts that start open**.',
        'Under **Charges**, add the charges the type names. One charge is put on the report. Two or more are a list the officer chooses from.',
        'Choose **Add a type** for one of your own, such as “Shoplifting”, and choose what it **Asks like**.',
        'Choose **Change the order** to move types up or down, and **Switch off** for one you do not use.',
      ],
      notes: [
        'Where your state has usual charges for a type the product supplies, the type names them and follows them when they change. To name others, use **Choose its own charges**. The type then stops following your state until you use **Use the usual charges again**.',
        'A type adds no question of its own, and what it **Asks like** cannot be changed later.',
        'A type that fills in an offense is only for what that offense covers. Put a robbery or a sex offense on **Other information report**, or start from the blank report.',
        'A type is never deleted: switch it off. At most 40 can be on at once.',
      ],
    },
    {
      id: 'added-fields',
      title: 'Add your own fields to incident reports',
      topic: 'setup',
      menu: 'Added fields',
      words: 'custom field',
      intro:
        'For now only the demo’s menu shows Added fields. Officers cannot fill these in yet and no report shows or prints them: you can set them up and try them.',
      steps: [
        'Choose **Added fields**. Use a field the report already has when there is one.',
        'Choose **Add a field**. Enter a **Name**, answer **What kind of answer?** and **Who is it about?**, then choose **Save, switched off**.',
        'Choose **Preview and switch on** beside the field, try an answer, then choose **Switch on**.',
      ],
      notes: ['Never put a person’s name in a field’s name or its line of help.'],
    },
    {
      id: 'switch-modules',
      title: 'Choose which parts your agency uses',
      topic: 'setup',
      menu: 'Modules',
      words: 'turn off feature hide',
      steps: [
        'Choose **Modules**.',
        'Choose **Switch off** on a part your agency does not use, and confirm.',
        'To limit a part to certain units, choose **Who uses it**, pick **Only members of the units chosen**, tick the units and choose **Save**.',
      ],
      notes: ['While a part is off, nobody has its permissions, and its screens and records are hidden.'],
    },
    {
      id: 'check-the-audit-log',
      title: 'Check the audit log',
      topic: 'setup',
      menu: 'Logs',
      words: 'who looked audit trail history sign-ins',
      steps: [
        'Choose **Logs**.',
        'Pick what to **Show** (**Everything** includes sign-ins and account changes), narrow it by user, record type or dates, then choose **Search**.',
        'Open an entry’s details to see what happened, and follow its session or the record it is about.',
        'Choose “Verify now” to check that the audit trail has not been altered.',
      ],
      notes: ['Looking at the log is itself recorded. Read only what your duties need.'],
    },
    {
      id: 'run-a-region',
      title: 'For a region administrator',
      topic: 'setup',
      menu: 'Region settings',
      words: 'jurisdiction county shared agencies lock',
      intro: 'These screens show only to the administrator of a region, not to an agency’s administrator.',
      steps: [
        'Choose **Region settings** to give every agency a starting value. Choose **Change**, then **Review the change** and **Save for the region**.',
        'Choose **Region picklists**, open a list, change its items, then **Review and publish**.',
        'Choose **Region narrative templates**, then **New template**, to offer a template in every agency.',
      ],
      notes: [
        'A lock keeps agencies’ own values out of use without deleting them. Tell the agencies before you lock or publish.',
        'A template reaches every agency’s writers as soon as you save it. Agree the text first.',
      ],
    },
  ],
};
