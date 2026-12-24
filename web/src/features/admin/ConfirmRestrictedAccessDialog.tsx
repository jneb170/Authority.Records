// Restricted access is confirmed in the request (roadmap 1.3R, R10). A change to the agency's structure that opens
// restricted access, or a module limited to some units, is refused (422 `confirmation-required`) naming what it opens,
// until it is sent again with `confirmRestrictedAccess` true. The screens send every change with false first: the server
// alone decides what needs the question, and words what each permission lets somebody do and why it is kept apart.
import { useCallback, useRef, useState } from 'react';
import { isProblem, ProblemCodes, type OpenedPermission } from '../../api/problems';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import styles from './admin.module.css';

/** What a refusal says the change opens, or undefined for any other error. */
export function openedBy(error: unknown): OpenedPermission[] | undefined {
  if (!isProblem(error) || error.code !== ProblemCodes.confirmationRequired) return undefined;
  const { opens, permissions } = error.problem;
  return opens ?? (permissions ?? []).map((permission) => ({ permission, area: '', description: permission }));
}

/** What `useConfirmedChange` answers when the person chose not to go on: nothing was changed. */
export const notConfirmed = Symbol('notConfirmed');

/**
 * Sends a change, and where the server asks for the confirmation, asks the person and sends it again confirmed. `run`
 * answers what the change did, or `notConfirmed`; any other refusal is thrown as it came. `dialog` goes on the screen, with
 * `intro` before what the change opens: who it opens it to.
 */
export function useConfirmedChange(intro?: string) {
  const [opens, setOpens] = useState<OpenedPermission[]>();
  const answer = useRef<(confirmed: boolean) => void>(undefined);

  const run = useCallback(
    async <T,>(send: (confirmRestrictedAccess: boolean) => Promise<T>): Promise<T | typeof notConfirmed> => {
      try {
        return await send(false);
      } catch (error) {
        const opened = openedBy(error);
        if (!opened) throw error;
        const confirmed = await new Promise<boolean>((resolve) => {
          answer.current = resolve;
          setOpens(opened);
        });
        setOpens(undefined);
        return confirmed ? await send(true) : notConfirmed;
      }
    },
    [],
  );

  const dialog = (
    <ConfirmRestrictedAccessDialog
      opens={opens}
      intro={intro}
      onConfirm={() => answer.current?.(true)}
      onCancel={() => answer.current?.(false)}
    />
  );
  return { run, dialog };
}

/** Of a change to the agency's structure, which changes no role. */
const structureIntro =
  'This change opens restricted access, or a part of the system that is limited to some units. As far as their roles allow, more people will be able to:';

export function ConfirmRestrictedAccessDialog({
  opens,
  intro = structureIntro,
  onConfirm,
  onCancel,
}: {
  /** What the change opens; the dialog is closed while undefined. */
  opens: readonly OpenedPermission[] | undefined;
  intro?: string | undefined;
  onConfirm: () => void;
  onCancel: () => void;
}) {
  return (
    <ConfirmDialog
      isOpen={opens !== undefined}
      title="Give this access?"
      confirmLabel="Give the access"
      announceBody
      onConfirm={onConfirm}
      onCancel={onCancel}
    >
      {opens && (
        <>
          <p>{intro}</p>
          <ul className={styles.opened}>
            {opens.map((o) => (
              <li key={o.permission}>
                {o.area ? `${o.area}: ${o.description}` : o.description}
                {o.reason && (
                  <>
                    {' '}
                    <span className={styles.reason}>{o.reason}</span>
                  </>
                )}
              </li>
            ))}
          </ul>
          <p>The audit log records that you confirmed it.</p>
        </>
      )}
    </ConfirmDialog>
  );
}
