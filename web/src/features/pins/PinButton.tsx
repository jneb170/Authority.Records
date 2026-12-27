// The pin button on a record's page (roadmap 5.5): a toggle, so a screen reader hears "Pin, toggle button, not pressed"
// and the state is aria-pressed, not a changed label. Keyboard: Tab to it, Space or Enter to press, as any button. It is
// not shown to a user without records.read, nor while the server has not said whether the record is pinned (it refuses a
// record the user cannot see, so no button appears then). It is not disabled while a request is out, which would drop the
// keyboard focus; a press in the meantime is ignored.
import { Pin } from 'lucide-react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ToggleButton } from 'react-aria-components';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { ProblemMessage } from '../../components/ProblemMessage';
import buttons from '../../components/Button.module.css';
import { recentKey } from '../recent/api';
import styles from './pins.module.css';
import { pinRecord, pinsKey, pinStatusQuery, unpinRecord, type PinRecordType } from './api';

export function PinButton({ recordType, recordId }: { recordType: PinRecordType; recordId: string }) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const allowed = hasPermission(user, Permissions.recordsRead);
  const status = useQuery({ ...pinStatusQuery(recordType, recordId), enabled: allowed });
  const toggle = useMutation({
    mutationFn: (pinned: boolean) => (pinned ? pinRecord(recordType, recordId) : unpinRecord(recordType, recordId)),
    onSettled: () =>
      Promise.all([
        queryClient.invalidateQueries({ queryKey: pinsKey }),
        // The Recent panel leads with the pinned records (roadmap 5.1).
        queryClient.invalidateQueries({ queryKey: recentKey }),
      ]),
  });

  if (!allowed || status.data === undefined) return null;
  const pinned = toggle.isPending && toggle.variables !== undefined ? toggle.variables : status.data.pinned;
  return (
    <>
      <ToggleButton
        className={`${buttons.button} ${buttons.secondary}`}
        isSelected={pinned}
        onChange={(next) => {
          if (!toggle.isPending) toggle.mutate(next);
        }}
      >
        <Pin aria-hidden="true" className={pinned ? styles.pinnedIcon : undefined} />
        Pin
      </ToggleButton>
      {toggle.error && (
        <div className={styles.problem}>
          <ProblemMessage
            error={toggle.error}
            action={toggle.variables === false ? 'Could not unpin this record' : 'Could not pin this record'}
          />
        </div>
      )}
    </>
  );
}
