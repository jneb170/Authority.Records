// The order of the agency's roles (roadmap 3.11 PR 11, D21): somebody with several roles gets the settings of the highest of them.
// Moved by the buttons, by dragging, or by keyboard (React Aria's drag and drop: Enter on the handle, arrows, Enter), and saved
// once as a whole, since each save is a line of the audit trail. It says nothing about access.
import { useRef, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { ArrowDown, ArrowUp, GripVertical, RotateCcw } from 'lucide-react';
import { Button as AriaButton, GridList, GridListItem, useDragAndDrop } from 'react-aria-components';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { refreshRoleSettings, resetRoleOrder, setRoleOrder, type RoleRank } from './api';
import styles from './roleSettings.module.css';

/** The roles as moved and not saved yet, over the agency's as they are now: one made since comes last, one gone is left out. */
export function orderShown(order: RoleRank[], moved: string[] | undefined): RoleRank[] {
  if (!moved) return order;
  const byKey = new Map(order.map((r) => [r.role, r]));
  return [...moved.flatMap((key) => byKey.get(key) ?? []), ...order.filter((r) => !moved.includes(r.role))];
}

/** The keys with `moving` taken out and put before or after `target`. */
export function movedTo(keys: string[], moving: string, target: string, position: 'before' | 'after'): string[] {
  if (moving === target) return keys;
  const rest = keys.filter((k) => k !== moving);
  rest.splice(rest.indexOf(target) + (position === 'after' ? 1 : 0), 0, moving);
  return rest;
}

export function RoleOrderSection({ order, isOwn }: { order: RoleRank[]; isOwn: boolean }) {
  const queryClient = useQueryClient();
  const [moved, setMoved] = useState<string[]>();
  const [notice, setNotice] = useState<string>();
  const [said, setSaid] = useState('');
  const heading = useRef<HTMLHeadingElement>(null);
  const list = useRef<HTMLDivElement>(null);

  const shown = orderShown(order, moved);
  const keys = shown.map((r) => r.role);
  const isChanged = keys.some((k, i) => k !== order[i]?.role);
  // Counted as unsaved input (classic B0, D17), with no prompt on leaving.
  useReportUnsaved(isChanged);

  const save = useMutation({
    mutationFn: (to: string[] | null): Promise<unknown> => (to === null ? resetRoleOrder() : setRoleOrder(to)),
    networkMode: 'always',
    onMutate: () => setNotice(undefined),
    onSuccess: async (_, to) => {
      await refreshRoleSettings(queryClient);
      setMoved(undefined);
      setSaid('');
      setNotice(to === null ? 'The roles are in their standard order again.' : 'The order of the roles is saved.');
      // The buttons pressed are turned off or gone now.
      heading.current?.focus();
    },
  });

  const place = (role: string, to: string[]) => {
    setNotice(undefined);
    save.reset();
    setMoved(to);
    setSaid(`${shown.find((r) => r.role === role)?.name ?? role} is now ${to.indexOf(role) + 1} of ${to.length}.`);
  };
  const step = (role: string, by: -1 | 1) => {
    const at = keys.indexOf(role);
    const other = keys[at + by];
    if (other === undefined) return;
    const to = movedTo(keys, role, other, by === 1 ? 'after' : 'before');
    place(role, to);
    // At either end the button just pressed is turned off: the keyboard stays with the role, on its other button.
    if (at + by === 0 || at + by === to.length - 1)
      focusWhenPresent(() =>
        list.current?.querySelector<HTMLElement>(`[data-move="${role} ${by === 1 ? 'up' : 'down'}"]:not(:disabled)`),
      );
  };

  const { dragAndDropHooks } = useDragAndDrop({
    getItems: (dragged) => [...dragged].map((key) => ({ 'text/plain': String(key) })),
    onReorder: ({ keys: dragged, target }) => {
      const role = String([...dragged][0]);
      if (target.dropPosition !== 'on') place(role, movedTo(keys, role, String(target.key), target.dropPosition));
    },
    isDisabled: save.isPending,
  });

  const refusal =
    save.error instanceof ApiProblem && save.error.code === ProblemCodes.validation
      ? Object.values(save.error.problem.errors ?? {})[0]?.[0]
      : undefined;

  return (
    <section aria-labelledby="role-order" className={styles.section}>
      <h2 id="role-order" ref={heading} tabIndex={-1}>
        Order of the roles
      </h2>
      <p className={styles.note}>
        Somebody with several roles gets the settings of the highest of them here, and of that one alone. Where it has
        none, they have the same as everyone. The order gives nobody a permission.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {save.error &&
        (refusal ? (
          <StatusMessage kind="error" title="Could not save the order">
            <p>{refusal}</p>
          </StatusMessage>
        ) : (
          <ProblemMessage error={save.error} action="Could not save the order" />
        ))}
      <GridList
        ref={list}
        aria-label="Roles, the highest first"
        items={shown}
        // A role's place and which of its buttons work are not part of the item, so the rows are drawn again for them.
        dependencies={[keys.join(), save.isPending]}
        dragAndDropHooks={dragAndDropHooks}
        keyboardNavigationBehavior="tab"
        className={styles.order}
      >
        {(r) => {
          const at = keys.indexOf(r.role);
          return (
            <GridListItem id={r.role} textValue={r.name} className={styles.rank}>
              <AriaButton slot="drag" className={styles.handle}>
                <GripVertical aria-hidden="true" />
              </AriaButton>
              <span className={styles.place}>{at + 1}</span>
              <span className={styles.rankName}>
                {r.name}
                {r.isRetired && <span className={styles.retired}> (retired)</span>}
              </span>
              <Button
                aria-label={`Move ${r.name} up`}
                data-move={`${r.role} up`}
                onPress={() => step(r.role, -1)}
                isDisabled={at === 0 || save.isPending}
              >
                <ArrowUp aria-hidden="true" />
              </Button>
              <Button
                aria-label={`Move ${r.name} down`}
                data-move={`${r.role} down`}
                onPress={() => step(r.role, 1)}
                isDisabled={at === shown.length - 1 || save.isPending}
              >
                <ArrowDown aria-hidden="true" />
              </Button>
            </GridListItem>
          );
        }}
      </GridList>
      <p role="status" className="sr-only">
        {said}
      </p>
      <div className={styles.actions}>
        <Button
          variant="primary"
          onPress={() => save.mutate(keys)}
          isDisabled={!isChanged || (save.isPending && save.variables === null)}
          isPending={save.isPending && save.variables !== null}
        >
          Save the order
        </Button>
        <Button
          onPress={() => {
            save.reset();
            setMoved(undefined);
            setSaid('The order is as it was.');
            heading.current?.focus();
          }}
          isDisabled={!isChanged || save.isPending}
        >
          Discard
        </Button>
        {isOwn && (
          <Button
            onPress={() => save.mutate(null)}
            isPending={save.isPending && save.variables === null}
            isDisabled={save.isPending && save.variables !== null}
          >
            <RotateCcw aria-hidden="true" />
            Use the standard order
          </Button>
        )}
      </div>
    </section>
  );
}
