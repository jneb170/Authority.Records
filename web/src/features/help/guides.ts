// The guides on the Help page (roadmap 1.6, control SA-5). All their text is in this folder, one file per guide, so a
// wrong step is corrected in one place. To add a guide, write its file beside officerGuide.ts and add it to `guides`;
// the page shows the guides that are listed here and nothing else.
//
// Every step is written against the real screens. In a step, **two asterisks** mark a label exactly as the screen shows
// it: check those again when a screen changes. An agency's own settings and a user's role change what a screen offers, so
// a guide says where that happens and never names an agency.
import { administratorGuide } from './administratorGuide';
import { clerkGuide } from './clerkGuide';
import { officerGuide } from './officerGuide';

export interface GuideTask {
  /** Part of the address of the task (`/app/help#…`): keep it when the title is reworded. */
  id: string;
  title: string;
  /** A sentence before the steps, where the task needs one. */
  intro?: string;
  steps: readonly string[];
  /** What to know besides the steps. */
  notes?: readonly string[];
}

export interface Guide {
  id: string;
  title: string;
  intro: string;
  tasks: readonly GuideTask[];
}

export const guides: readonly Guide[] = [officerGuide, clerkGuide, administratorGuide];
