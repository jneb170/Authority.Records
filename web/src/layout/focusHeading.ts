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
