// The Help pages (roadmap 1.6, control SA-5). All their text is in this folder, one file per guide, so a wrong step is
// corrected in one place. To add a guide, write its file beside officerGuide.ts and add it to `guides`; to add a task,
// add it to its guide with the `topic` it is listed under.
//
// Every step is written against the real screens. In a step, **two asterisks** mark a label exactly as the screen shows
// it: check those again when a screen changes. An agency's own settings and a user's role change what a screen offers, so
// a guide says where that happens and never names an agency.
//
// Help shows one task at a time (HelpTaskScreen.tsx), and its first page lists the tasks by topic (HelpScreen.tsx): first
// the ones that are this person's work, the rest one step away. A task is somebody's work when the menu shows them the
// entry it starts from (`menu`) and they hold what it also `needs`; nothing here names a role, because agencies make
// their own (audience.ts).
import { administratorGuide } from './administratorGuide';
import { clerkGuide } from './clerkGuide';
import { evidenceGuide } from './evidenceGuide';
import { investigatorGuide } from './investigatorGuide';
import { officerGuide } from './officerGuide';
import type { HelpPicture } from './pictures';
import { supervisorGuide } from './supervisorGuide';

/** What the first page lists tasks under, in this order. */
export const topics = [
  { id: 'basics', title: 'The basics' },
  { id: 'reports', title: 'Incident reports' },
  { id: 'citations-arrests', title: 'Citations, arrests and field contacts' },
  { id: 'investigations', title: 'Cases and evidence' },
  { id: 'names-places', title: 'Names and locations' },
  { id: 'records-desk', title: 'Records desk' },
  { id: 'warrants-orders', title: 'Warrants and protection orders' },
  { id: 'release', title: 'Public records requests' },
  { id: 'nibrs', title: 'NIBRS' },
  { id: 'access', title: 'Users and roles' },
  { id: 'setup', title: 'Agency set-up' },
] as const;

export type TopicId = (typeof topics)[number]['id'];

export interface GuideTask {
  /** Part of the address of the task (`/app/help/officer-…`): keep it when the title is reworded. */
  id: string;
  title: string;
  topic: TopicId;
  /**
   * The menu entry the task starts from, by its label (layout/navigation.tsx). The task is the work of whoever the menu
   * shows that entry, and it is offered first to somebody who comes to Help from that entry's screens. Without one the
   * task is everybody's.
   */
  menu?: string;
  /** Permissions the task needs besides, any one of them: writing, where the menu entry asks only for reading. */
  needs?: readonly string[];
  /** Other words somebody may look for the task by, which its title and steps do not hold. */
  words?: string;
  /** A sentence before the steps, where the task needs one. No **marks** here. */
  intro?: string;
  steps: readonly string[];
  /** What to know besides the steps. */
  notes?: readonly string[];
  /** Where a picture finds the place on a busy screen faster than words do (pictures.ts). */
  picture?: HelpPicture;
}

export interface Guide {
  /** The first part of its tasks' addresses. */
  id: string;
  /** Said under each of its tasks, where the guide has something to say of them all. */
  note?: string;
  tasks: readonly GuideTask[];
}

/** In this order within a topic: a report is written, then reviewed; a case is screened, worked, then filed. */
export const guides: readonly Guide[] = [
  officerGuide,
  supervisorGuide,
  investigatorGuide,
  evidenceGuide,
  clerkGuide,
  administratorGuide,
];

/** A task with its address and the note of its guide. */
export interface HelpTask extends GuideTask {
  /** `officer-write-a-citation`: the guide's id, then the task's. */
  address: string;
  guideNote?: string;
}

export const helpTasks: readonly HelpTask[] = guides.flatMap((guide) =>
  guide.tasks.map((task) => ({
    ...task,
    address: `${guide.id}-${task.id}`,
    ...(guide.note ? { guideNote: guide.note } : {}),
  })),
);

export const taskAt = (address: string): HelpTask | undefined => helpTasks.find((task) => task.address === address);

export const topicTitle = (id: TopicId): string => topics.find((topic) => topic.id === id)?.title ?? '';

/** The texts of a task that may hold **marked** labels. */
export const markedTexts = (task: GuideTask): readonly string[] => [...task.steps, ...(task.notes ?? [])];
