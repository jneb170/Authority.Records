// Where a signed-in user lands and what a screen of a record type they cannot read answers: the shell's rule for every
// area, so no feature writes its own (Documents/sprint-2026-11.md, "Rules added during the sprint": a type the caller
// cannot read, its module switched off or its read permission missing, is withheld, and its pages answer as not
// found). The session's permissions already leave out a switched-off module's (IAgencyRolePermissions). The session
// also lists the modules the agency has switched off (`switchedOffModules`, #331), so where the area's module is one
// of them `requireRead` says so, and the not-found page reads "{Module} is switched off for this agency" (with the
// module it needs, when that is the cause) instead of "Page not found".
import { notFound, redirect } from '@tanstack/react-router';
import { Permissions } from '../auth/permissions';
import { hasPermission, type CurrentUser } from '../auth/session';
import type { components } from '../api/schema.gen';
import { entryAllowed, navigation, type NavEntry } from './navigation';

/**
 * The first screen of this app the user can read, in the menu's order: where /app lands, and where "Page not found"
 * points. Undefined when the user can read none of them (every area they use is still a classic page, or its entry says it
 * is no place to land).
 */
export function landingEntry(user: CurrentUser | null | undefined): (NavEntry & { to: string }) | undefined {
  for (const section of navigation)
    for (const entry of section.entries)
      if (entry.to && !entry.demoOnly && !entry.neverLanding && !entry.whenOn && user && entryAllowed(entry, user.permissions))
        return entry as NavEntry & { to: string };
  return undefined;
}

/**
 * Where /app sends a user, if anywhere: nowhere for a role the menu offers Home to (records.read), whose home page it
 * is; else the first screen the role can read, and none (undefined, the page pointing to the menu) when it can read
 * none. Never `/` itself, so the home route never redirects to itself: `landingEntry` gives `/` only to a role
 * with records.read.
 */
export function homeRedirect(user: CurrentUser | null | undefined): string | undefined {
  if (hasPermission(user, Permissions.recordsRead)) return undefined;
  const landing = landingEntry(user);
  return landing && landing.to !== '/' ? landing.to : undefined;
}

/** The Super pages' first page, which stays on the server: where the site's root sends a Super user. */
export const superPagesHome = '/super/jurisdictions';

/**
 * The home route's `beforeLoad`: a user with no home page here goes to the first screen they can read (`homeRedirect`),
 * and a holder of super.jurisdictions with none to the Super pages, a full page load that replaces /app in the history,
 * as the site's root sends them (its `/` row in Modules.Records.UI/Endpoints/ClassicRedirects.cs). That row covers only
 * a sign-in on the server's page: this app's sign-in screen, and an address typed, land here. Anyone else stays, on the
 * page that points to the menu (NoScreensScreen).
 */
export function homeBeforeLoad(user: CurrentUser | null | undefined): void {
  const to = homeRedirect(user);
  if (to) throw redirect({ to, search: {} });
  if (!hasPermission(user, Permissions.recordsRead) && hasPermission(user, Permissions.superJurisdictions))
    throw redirect({ href: superPagesHome, reloadDocument: true, replace: true });
}

/** A module the agency has switched off, as the session lists it (and a 403 `module-switched-off` names it). */
export type SwitchedOffModule = components['schemas']['SwitchedOffModuleResponse'];

/** What a withheld area's not-found view is given: the area's module, where the agency has switched it off. */
export interface WithheldArea {
  switchedOff: SwitchedOffModule;
}

export const isWithheldArea = (data: unknown): data is WithheldArea =>
  typeof data === 'object' && data !== null && 'switchedOff' in data;

/**
 * For an area's routes, in `beforeLoad`: a user who cannot read the area's record type gets "Page not found", never a
 * refusal and never an empty screen; where the area's module (`ModuleCatalog` key: "incidents", "arrests"…) is switched
 * off for the agency, the page says that instead. The server still refuses every request on its own.
 */
export function requireRead(user: CurrentUser | null | undefined, permission: string, module?: string): void {
  requireAnyOf(user, [permission], module);
}

/**
 * `requireRead` for a route several permissions open, any one of them enough (the person screen of 1.3R: unit
 * assignments to `admin.org`, role assignments to `admin.users`, read-only views to `audit.read`). The screen then shows
 * each part to its own permission. With no permission listed, nobody is let in.
 */
export function requireAnyOf(
  user: CurrentUser | null | undefined,
  permissions: readonly string[],
  module?: string,
): void {
  if (permissions.some((p) => hasPermission(user, p))) return;
  const switchedOff = module ? user?.switchedOffModules?.find((m) => m.key === module) : undefined;
  throw notFound(switchedOff ? { data: { switchedOff } satisfies WithheldArea } : undefined);
}

/** "Incidents is switched off for this agency.", or "…, because it needs Incidents, which is switched off." */
export function switchedOffSentence(m: SwitchedOffModule): string {
  return m.dependsOn
    ? `${m.name} is switched off for this agency, because it needs ${m.dependsOnName ?? m.dependsOn}, which is switched off.`
    : `${m.name} is switched off for this agency.`;
}
