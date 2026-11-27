// Where a signed-in user lands and what a screen of a record type they cannot read answers: the shell's rule for every
// area, so no feature writes its own (Documents/sprint-2026-11.md, "Rules added during the sprint": a type the caller
// cannot read, its module switched off or its read permission missing, is withheld, and its pages answer as not
// found). The session's permissions already leave out a switched-off module's (IAgencyRolePermissions), so both cases
// answer as not found here; an area that passes its module's key (ModuleCatalog) gets "{Module} is switched off for
// this agency" instead when /auth/me's switchedOffModules lists it.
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

/** What a not-found thrown by `requireRead` carries: the switched-off module, when that is why. */
export interface NotFoundData {
  switchedOff?: SwitchedOffModule;
}

export type SwitchedOffModule = CurrentUser['switchedOffModules'][number];

/**
 * For an area's routes, in `beforeLoad`: a user who cannot read the area's record type gets "Page not found", never a
 * refusal and never an empty screen; with `moduleKey` (the area's key in ModuleCatalog: "cases", "arrests"…), a module
 * the agency has switched off is named instead. The server still refuses every request on its own.
 */
export function requireRead(user: CurrentUser | null | undefined, permission: string, moduleKey?: string): void {
  if (hasPermission(user, permission)) return;
  const switchedOff = moduleKey ? user?.switchedOffModules?.find((m) => m.key === moduleKey) : undefined;
  throw notFound(switchedOff ? { data: { switchedOff } satisfies NotFoundData } : undefined);
}
