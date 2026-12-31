// New-agency setup over /api/v1/agencies (Modules.Records.UI/Api/AgencySetupApiEndpoints.cs, roadmap 1.26): what setup
// asks for with each value's default, and the setup itself. Both need the jurisdiction-level jurisdiction.agency-setup.
import { queryOptions } from '@tanstack/react-query';
import { api, unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';

export type SetupDefaults = components['schemas']['AgencySetupDefaults'];
export type SetupField = components['schemas']['AgencySetupField'];
export type SetupRegionValue = components['schemas']['AgencySetupRegionValue'];
export type SetupRole = components['schemas']['SetupRole'];
export type SetupUnit = components['schemas']['SetupUnit'];
export type SetUpAgencyRequest = components['schemas']['SetUpAgencyCommand'];
export type SetUpResult = components['schemas']['AgencySetUpResult'];

export const agencyKeys = {
  setupDefaults: ['agencies', 'setup-defaults'] as const,
};

export const setupDefaultsQuery = queryOptions({
  queryKey: agencyKeys.setupDefaults,
  queryFn: ({ signal }) => unwrap(() => api.GET('/api/v1/agencies/setup-defaults', { signal })),
});

export function setUpAgency(body: SetUpAgencyRequest): Promise<SetUpResult> {
  return unwrap(() => api.POST('/api/v1/agencies', { body }));
}
