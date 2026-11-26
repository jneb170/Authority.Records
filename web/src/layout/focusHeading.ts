// Focus after navigation (Routes.razor's FocusOnNavigate in Blazor): when the route changes, the page's h1 takes
// focus. A screen that loads its data first renders its h1 later, so the request waits until a PageHeader mounts.
let pending = false;

export function requestHeadingFocus() {
  const heading = document.querySelector<HTMLElement>('[data-page-heading]');
  if (heading) {
    pending = false;
    heading.focus();
  } else {
    pending = true;
  }
}

/** Called by PageHeader when its h1 mounts. */
export function takePendingHeadingFocus(heading: HTMLElement | null) {
  if (pending && heading) {
    pending = false;
    heading.focus();
  }
}
