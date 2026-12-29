// Putting a draft of a mapping live (interface.activate): asked first, because the next message is read by it and the sample
// goes with it. What still stands in its way is the server's list. Used by the field mapper and by the sample test.
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { CircleCheck } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { CheckboxField } from '../../components/fields';
import { acceptanceQuery, interfaceKeys, type Connection } from './api';
import { mappingChanged, mappingKeys, putLive, type Mapping } from './mappingApi';
import { inTestMode } from './labels';
import styles from './matching.module.css';

export function PutLiveButton({
  connection,
  mapping,
  isDisabled = false,
  variant = 'primary',
  warning,
  onStart,
  onDone,
  onRefused,
}: {
  connection: Connection;
  mapping: Mapping;
  isDisabled?: boolean;
  variant?: 'primary' | 'secondary';
  /** What a test found wrong, said again in the question. */
  warning?: string | undefined;
  onStart: () => void;
  onDone: (live: Mapping) => void;
  onRefused: (error: unknown) => void;
}) {
  const queryClient = useQueryClient();
  // The revision the question was asked about: a draft changed meanwhile is refused, never put live unseen.
  const [asking, setAsking] = useState<Mapping['version']>();
  const [busy, setBusy] = useState(false);
  // A connection that accepts a kind automatically stops accepting when a new version goes live, unless the person putting it
  // live says that acceptance goes on (roadmap 1G.0 PR 23): a version is where a field shifts.
  const acceptance = useQuery(acceptanceQuery(connection.id));
  const accepts = acceptance.data?.stopped === false && acceptance.data.kinds.some((k) => k.position === 'On');
  // What the question says of acceptance is read again before it is asked: the server stops acceptance whatever was said here.
  const unread = acceptance.isError;
  const [checking, setChecking] = useState(false);
  const [goesOn, setGoesOn] = useState(false);

  const confirm = async (version: Mapping['version']) => {
    setAsking(undefined);
    if (busy) return;
    setBusy(true);
    try {
      const live = await putLive(connection.id, version.id, version.revision, accepts && !unread && goesOn);
      await mappingChanged(queryClient, connection.id, live);
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.acceptance(connection.id) });
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.history(connection.id) });
      onDone(live);
    } catch (e) {
      onRefused(e);
      // What it was refused for may be a change made meanwhile: read it again, so the next try is asked about that.
      void queryClient.invalidateQueries({ queryKey: mappingKeys.mapping(connection.id, version.id) });
      void queryClient.invalidateQueries({ queryKey: interfaceKeys.mappings(connection.id) });
    } finally {
      setBusy(false);
    }
  };

  return (
    <>
      <Button
        variant={variant}
        isPending={busy || checking}
        isDisabled={isDisabled}
        onPress={() => {
          onStart();
          setGoesOn(false);
          setChecking(true);
          void acceptance.refetch().finally(() => {
            setChecking(false);
            setAsking(mapping.version);
          });
        }}
      >
        <CircleCheck aria-hidden="true" />
        Put version {mapping.version.number} live
      </Button>
      <ConfirmDialog
        isOpen={asking !== undefined}
        title={`Put version ${asking?.number ?? ''} live?`}
        confirmLabel="Put it live"
        cancelLabel="Not yet"
        confirmVariant="primary"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void confirm(asking)}
      >
        {warning && <p>{warning}</p>}
        <p>
          The next message is read with it, and the version live before it, if any, is kept as an earlier one you can go
          back to.
          {inTestMode(connection.status) && ' The connection stays in test mode until it is turned on.'}
        </p>
        <p>The sample file is deleted. Upload one again to test a later version.</p>
        {unread && (
          <p>
            We could not check whether this connection accepts incoming data automatically. If it does, that stops when
            this version goes live, until someone starts it again on the connection’s page.
          </p>
        )}
        {accepts && !unread && (
          <>
            <p>
              This connection accepts incoming data automatically. A new version can shift a field, so automatic
              acceptance stops when this one goes live, and incoming data waits for a person until someone starts it
              again on the connection’s page.
            </p>
            <CheckboxField
              label="Keep accepting automatically under this version"
              description="Tick it only when this version was tested against real messages."
              isSelected={goesOn}
              onChange={setGoesOn}
            />
          </>
        )}
      </ConfirmDialog>
    </>
  );
}

/** Said wherever the button is offered: the server refuses the one who last changed the draft (D35). */
export function SecondPerson({ mapping }: { mapping: Mapping }) {
  if (!mapping.secondPersonRequired) return null;
  return (
    <p className={styles.note}>
      Your agency requires a second person to put it live: not {mapping.version.lastEditedBy}, who last changed it.
    </p>
  );
}
