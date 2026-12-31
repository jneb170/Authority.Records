// "Start from the entries" for a draft's first narrative (roadmap 4.13, entry by type, E18, rule 7): offered on a draft whose
// type starts its narrative with sentences, once everything they are made from was read.
import { useQuery } from '@tanstack/react-query';
import { locationQuery } from '../../../api/lookups';
import type { AgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, type CurrentUser } from '../../../auth/session';
import type { NarrativeStart } from '../../../components/NarrativesSection';
import { incidentPropertyQuery } from '../../property/api';
import type { Incident } from '../api';
import { entryChoicesQuery } from './api';
import { entryPattern } from './patterns';
import { savedNoCrimeSentences, savedSentences, type SavedDraft } from './savedEntries';
import { incidentNibrsQuery } from '../nibrs/api';
import { incidentPersonsQuery } from '../people';

export function useStartFromEntries(
  incident: Incident,
  user: CurrentUser,
  settings: AgencySettings,
  /** The report's own narratives are open for editing. */
  editing: boolean,
): NarrativeStart | undefined {
  const type = incident.entryType;
  const { crime, noCrime } = (type && entryPattern(type.pattern)) ?? {};
  const asks =
    editing &&
    incident.status === 'Draft' &&
    !incident.isDeleted &&
    type != null &&
    (crime ?? noCrime) !== undefined &&
    // What a sentence would leave out unread is not offered: it would read as if the report did not hold it.
    hasPermission(user, Permissions.recordsRead) &&
    hasPermission(user, Permissions.propertyRead) &&
    hasPermission(user, Permissions.locationRead);
  const types = useQuery({ ...entryChoicesQuery, enabled: asks });
  // A type switched off since is on no list, so whether it starts a narrative is not known: not offered then.
  const starts = asks && types.data?.types.some((t) => t.id === type.id && t.sentencesStartNarrative) === true;
  const persons = useQuery({ ...incidentPersonsQuery(incident.id), enabled: starts });
  const property = useQuery({ ...incidentPropertyQuery(incident.id), enabled: starts });
  const nibrs = useQuery({ ...incidentNibrsQuery(incident.id), enabled: starts });
  const place = useQuery({
    ...locationQuery(incident.locationId ?? ''),
    enabled: starts && Boolean(incident.locationId),
  });
  if (!starts || !persons.data || !property.data || !nibrs.data || (incident.locationId && !place.data))
    return undefined;
  const draft: SavedDraft = {
    incident,
    persons: persons.data.people,
    property: property.data,
    nibrs: nibrs.data,
    place: incident.locationId ? place.data : undefined,
  };
  const on = [incident.occurredOnTimeZoneId ?? settings.timeZoneId, settings.timeDisplayFormat] as const;
  const text = crime
    ? savedSentences(crime, draft, ...on)
    : noCrime
      ? savedNoCrimeSentences(noCrime, draft, ...on)
      : '';
  return text
    ? { label: 'Start from the entries', title: 'Narrative', text, alone: 'Add what you saw and did.' }
    : undefined;
}
