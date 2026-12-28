// The menu's sections for the signed-in user (navigation.tsx), with what the shell reads to work them out: whether the
// server offers the demo, and what the agency has switched on. The shell draws the menu from it, and Help tells from it
// which tasks are this person's work (features/help/audience.ts): the same reads, so one answer, and no request of
// Help's own.
import { useQuery } from '@tanstack/react-query';
import { useAgencySettings } from '../api/agency';
import { Permissions } from '../auth/permissions';
import { hasPermission, signInOptionsQuery, type CurrentUser } from '../auth/session';
import { switchedOnOf, visibleNavigation, type NavSection } from './navigation';
import { worksInAgency } from './noAgency';

export function useMenuSections(user: CurrentUser): NavSection[] {
  const { data: signInOptions } = useQuery(signInOptionsQuery);
  // The one entry that waits for a setting (Records checks approved reports): the settings are asked for here only of
  // somebody who could open it, and until they answer the entry is not shown. Never of a session in no agency, which the
  // server refuses or answers with no agency's defaults (layout/noAgency.ts).
  const { data: agencySettings } = useAgencySettings({
    enabled: worksInAgency(user) && hasPermission(user, Permissions.incidentRecordsCheck),
  });
  return visibleNavigation(user.permissions, signInOptions?.demoSignIn ?? false, switchedOnOf(agencySettings));
}
