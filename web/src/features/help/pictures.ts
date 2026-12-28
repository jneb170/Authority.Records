// A Help task's picture: only where it finds the place on a busy screen faster than words do. One file of the light theme
// and one of the dark, taken from the seeded demo, so a picture looks like the screen beside it; take both again when the
// screen changes. No task has one yet.
export interface HelpPicture {
  light: string;
  dark: string;
  /** The files' own size, so the page keeps its place while one loads. */
  width: number;
  height: number;
  alt: string;
  caption: string;
}
