// Time zones by the names people use for them, for a screen that offers a choice of zone.

/** Common names for the zones the server suggests; any other IANA zone is shown by its id. */
const zoneNames: Record<string, string> = {
  'America/New_York': 'Eastern',
  'America/Chicago': 'Central',
  'America/Denver': 'Mountain',
  'America/Phoenix': 'Arizona (no daylight saving)',
  'America/Los_Angeles': 'Pacific',
  'America/Anchorage': 'Alaska',
  'Pacific/Honolulu': 'Hawaii',
  'America/Puerto_Rico': 'Atlantic (Puerto Rico, US Virgin Islands)',
  'Pacific/Guam': 'Chamorro (Guam, Northern Mariana Islands)',
  'Pacific/Pago_Pago': 'Samoa',
};

export const zoneLabel = (zone: string) => (zoneNames[zone] ? `${zoneNames[zone]} (${zone})` : zone);

/** The zones offered where one is chosen from a list: the United States and its territories. */
export const commonZones = Object.keys(zoneNames);
