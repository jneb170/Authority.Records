// A session that works in no agency (classic B0, D10): a Super user, by design; an account whose agency was deactivated
// or taken away; a jurisdiction administrator while no agency of the jurisdiction is active. The first two hold no
// agency's permissions, so the server refuses them the agency's reads (GET /agency/settings and
// /agency/maintenance-notice answer 403). The third keeps its role's default permissions (ActiveAgencyPermissions) and is
// answered with the defaults of no agency (200, and 204 for the notice). The shell itself asks none of them for either
// read, so it sends nothing the server refuses; it uses the settings when a screen has read them (the jurisdiction
// administrator's home page does). It shows what the classic layout's banner said (MainLayout.razor,
// AgencyBannerMessage), on every screen, as the classic layout did, except to a Super user, whom it never showed it to.
import type { CurrentUser } from '../auth/session';

/** The Super role's name, as the session lists it (RoleNames.Super). */
export const superRole = 'Super';

/** Whether the session works in an agency: `/auth/me` reports none (null) for each of the sessions above. */
export function worksInAgency(user: CurrentUser | null | undefined): boolean {
  return Boolean(user?.agencyId);
}

/**
 * The classic agency banner's message for a session in no agency, or undefined (in an agency, or a Super user). Which of
 * the two follows the classic layout: an account with a home agency holds no agency's permission at all and its pages
 * are unavailable (`ActiveAgency.HoldsNoAgencyPermission`), and one without (a jurisdiction administrator, who still
 * reaches the screens its permissions open, the home page among them) is told record creation is disabled.
 */
export function noAgencyMessage(user: CurrentUser | null | undefined): string | undefined {
  if (!user || worksInAgency(user) || user.roles.includes(superRole)) return undefined;
  return user.homeAgencyId
    ? 'No active agency is available for this session, so its pages are unavailable until an administrator restores your agency access.'
    : 'No active agency is available for this session. Record creation is disabled until an administrator assigns you a default agency and agency access.';
}
