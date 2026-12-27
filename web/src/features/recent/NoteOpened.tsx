// Puts the record whose page this is at the top of the user's recent list (roadmap 5.1), once for each time the page is shown.
// It waits for the pin button's answer, which is refused for a record the user may not see, so a page that is about to say "not
// found" sends nothing that the server would refuse and log a second time.
import { useEffect, useRef } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { pinStatusQuery, type PinRecordType } from '../pins/api';
import { noteRecent } from './api';

export function NoteOpened({ recordType, recordId }: { recordType: PinRecordType; recordId: string }) {
  const queryClient = useQueryClient();
  const allowed = hasPermission(useCurrentUser(), Permissions.recordsRead);
  const { isSuccess } = useQuery({ ...pinStatusQuery(recordType, recordId), enabled: allowed });
  const noted = useRef<string>(undefined);
  useEffect(() => {
    if (!isSuccess || noted.current === recordId) return;
    noted.current = recordId;
    void noteRecent(queryClient, recordType, recordId, 'Opened');
  }, [isSuccess, queryClient, recordType, recordId]);
  return null;
}
