// Focus after navigation (Routes.razor's FocusOnNavigate in Blazor): when the route changes, the page's h1 takes
// focus. A screen that loads its data first renders its h1 later, so the request waits until a PageHeader mounts.
// The request expires after a few seconds, so a screen without a PageHeader (an error, the sign-in screen) cannot
// leave it waiting for some later, unrelated heading.
const pendingForMs = 5_000;
let pendingSince: number | undefined;

export function requestHeadingFocus() {
  const heading = document.querySelector<HTMLElement>('[data-page-heading]');
  if (heading) {
    pendingSince = undefined;
    heading.focus();
  } else {
    pendingSince = Date.now();
  }
}

/** Called by PageHeader when its h1 mounts. */
export function takePendingHeadingFocus(heading: HTMLElement | null) {
  if (pendingSince !== undefined && heading && Date.now() - pendingSince < pendingForMs) heading.focus();
  pendingSince = undefined;
}

// A screen that moves focus itself once a navigation lands (a notice it shows, cleared from the history entry's
// state) claims it, so the heading does not take it back a moment later. The claim lasts until the next navigation
// starts (`startNavigation`, useFocusOnNavigate.ts).
let claimed = false;

/**
 * Focuses `element` in place of the page's heading for the navigation in progress. `inPlace` leaves the page where it
 * is scrolled: for an element stuck to the screen's edge, which is in view wherever the page stands.
 */
export function claimFocus(element: HTMLElement | null, inPlace = false) {
  if (!element) return;
  claimed = true;
  pendingSince = undefined;
  element.focus({ preventScroll: inPlace });
}

/** A navigation started: the heading may take focus again unless a screen claims it. */
export function startNavigation() {
  claimed = false;
}

/** The heading focus a navigation asks for (useFocusOnNavigate.ts), unless a screen has claimed focus since. */
export function focusHeadingAfterNavigation() {
  if (!claimed) requestHeadingFocus();
}
