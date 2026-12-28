// A Help task's picture: only where it finds the place on a busy screen faster than words do. One file of the light theme
// and one of the dark, taken from the seeded demo by scripts/demo-browser/help-pictures.js, so a picture looks like the
// screen beside it: take both again when the screen changes. They show the demo's made-up people only. No picture is of
// Home, Recent, "Go to", the sign-in screen or the heat map, which are changing.
import reportTopDark from './pictures/report-top-dark.webp';
import reportTopLight from './pictures/report-top-light.webp';
import reviewPanelDark from './pictures/review-panel-dark.webp';
import reviewPanelLight from './pictures/review-panel-light.webp';

export interface HelpPicture {
  light: string;
  dark: string;
  /** The size it is shown at, half the files' own, so the page keeps its place while one loads. */
  width: number;
  height: number;
  alt: string;
  caption: string;
}

export const reportTop: HelpPicture = {
  light: reportTopLight,
  dark: reportTopDark,
  width: 712,
  height: 718,
  alt: 'The top of a draft report: its number and title, a Supervisor review box with Submit for review, then four boxes named Who, What, When and Where, and under them a list headed “Before you submit this report for review, add:”.',
  caption: 'The top of a draft. Under who, what, when and where is the list of what the report still needs.',
};

export const reviewPanel: HelpPicture = {
  light: reviewPanelLight,
  dark: reviewPanelDark,
  width: 662,
  height: 197,
  alt: 'The Supervisor review box of a report waiting for review: under “Before you decide” two checks, then the buttons Approve and Return to author.',
  caption: 'Supervisor review, near the top of a report that waits for you.',
};
