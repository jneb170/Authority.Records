// Where a signed-in user lands and what a screen of a record type they cannot read answers: the shell's rule for every
// area, so no feature writes its own (Documents/sprint-2026-11.md, "Rules added during the sprint": a type the caller
// cannot read, its module switched off or its read permission missing, is withheld, and its pages answer as not
// found). The session's permissions already leave out a switched-off module's (IAgencyRolePermissions), so both cases
// answer as not found here. Once the API says which modules are switched off, `requireRead` passes the module's name
// and the not-found page says "{Module} is switched off for this agency" instead.
import { notFound } from '@tanstack/react-router';
import { hasPermission, type CurrentUser } from '../auth/session';
import { navigation, type NavEntry } from './navigation';

/**
 * The first screen of this app the user can read, in the menu's order: where /app lands, and where "Page not found"
 * points. Undefined when the user can read none of them (every area they use is still a classic page).
 */
export function landingEntry(user: CurrentUser | null | undefined): (NavEntry & { to: string }) | undefined {
  for (const section of navigation)
    for (const entry of section.entries)
      if (entry.to && !entry.demoOnly && entry.anyOf.some((p) => hasPermission(user, p)))
        return entry as NavEntry & { to: string };
  return undefined;
}

/**
 * For an area's routes, in `beforeLoad`: a user who cannot read the area's record type gets "Page not found", never a
 * refusal and never an empty screen. The server still refuses every request on its own.
 */
export function requireRead(user: CurrentUser | null | undefined, permission: string): void {
  if (!hasPermission(user, permission)) throw notFound();
}
