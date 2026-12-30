// Importing a day's file of calls (roadmap 1G.0 PR 8; POST /api/v1/interfaces/connections/{id}/files): for a dispatch that
// exports a file rather than sending its calls. For holders of interface.review, who need not see how the connection is set
// up. The server refuses a demo visitor, whose neighbours would see whatever they uploaded, so the page says so first.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { incomingKeys } from '../../api/incoming';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { formatSize } from '../../components/attachmentForm';
import { SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { BatchResult, FileUpload } from './FileImport';
import { fileBatchQuery, fileConnectionsQuery, type FileBatch } from './fileImportQueries';
import styles from './interfaces.module.css';

export function ImportCallsScreen({ batchId }: { batchId: string | undefined }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const canSeeCalls = hasPermission(user, Permissions.callRead);
  const [uploaded, setUploaded] = useState<string>();
  const isOpen = useIsOpen();
  useEffect(() => {
    document.title = 'Import calls — Authority Records';
  }, []);

  return (
    <>
      {canSeeCalls && (
        <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
          <Link to="/calls" search={{}}>
            Calls
          </Link>
        </nav>
      )}
      <PageHeader
        eyebrow="Dispatch"
        title="Import calls"
        meta="A file your dispatch system exported, such as a day's calls"
      />
      {user.isDemoUser ? (
        <StatusMessage kind="info" title="Visitors to the demo cannot import a file">
          <p>Everyone in the demo would see what it holds. At an agency, a file is imported here.</p>
        </StatusMessage>
      ) : (
        <Upload
          onUploaded={(id) => {
            if (!isOpen.current) return;
            setUploaded(id);
            void navigate({ to: '/calls/import', search: { batch: id } });
          }}
        />
      )}
      {batchId && (
        <>
          <WhenFinished batchId={batchId} />
          <BatchResult
            key={batchId}
            kind="live"
            batchId={batchId}
            isNew={batchId === uploaded}
            actions={(batch) => <NextSteps batch={batch} />}
          />
        </>
      )}
    </>
  );
}

/** Once the file is worked through, the calls and the queue it may have added to are read again where they show. */
function WhenFinished({ batchId }: { batchId: string }) {
  const queryClient = useQueryClient();
  const batch = useQuery(fileBatchQuery('live', batchId)).data;
  const finished = batch?.finished === true;
  // The reports started of it and what is left to answer move once more when the engine is done with it.
  const accepted = batch?.acceptance?.state;
  useEffect(() => {
    if (!finished) return;
    for (const queryKey of [['calls'], incomingKeys.lists, incomingKeys.counts])
      void queryClient.invalidateQueries({ queryKey });
  }, [finished, accepted, queryClient]);
  return null;
}

function NextSteps({ batch }: { batch: FileBatch }) {
  const user = useCurrentUser();
  const unmatched = batch.counts.some((c) => c.heldCause === 'UnmatchedCode' && c.messages > 0);
  const needsPerson = batch.counts.some((c) => (c.outcome === 'Held' || c.outcome === 'Failed') && c.messages > 0);
  return (
    <>
      <Link className={styles.secondaryLink} to="/incoming" search={{}}>
        See what waits for review
      </Link>
      {hasPermission(user, Permissions.callRead) && (
        <Link className={styles.secondaryLink} to="/calls" search={{}}>
          See the calls
        </Link>
      )}
      {needsPerson && hasPermission(user, Permissions.interfaceRead) && (
        <Link
          className={styles.secondaryLink}
          to="/admin/interfaces/messages"
          search={{ connection: batch.connectionId }}
        >
          See what needs attention
        </Link>
      )}
      {unmatched && hasPermission(user, Permissions.interfaceRead) && (
        <Link
          className={styles.secondaryLink}
          to="/admin/interfaces/connections/$connectionId/codes"
          params={{ connectionId: batch.connectionId }}
        >
          Match codes
        </Link>
      )}
    </>
  );
}

function Upload({ onUploaded }: { onUploaded: (batchId: string) => void }) {
  const { data: connections, error } = useQuery(fileConnectionsQuery);
  const [chosenId, setChosenId] = useState<string>();
  if (error && !connections)
    return <ProblemMessage error={error} action="Could not load the connections that take a file" />;
  if (!connections) return <p role="status">Loading the connections…</p>;
  if (connections.length === 0)
    return (
      <StatusMessage kind="info" title="No connection takes a file yet">
        <p>
          An administrator sets one up under Interfaces, from the dispatch file import connector, and turns it on. Then
          files are imported here.
        </p>
      </StatusMessage>
    );
  // With one connection there is nothing to choose, and the page says which it is.
  const chosen = connections.length === 1 ? connections[0] : connections.find((c) => c.id === chosenId);
  return (
    <section aria-labelledby="upload-title" className={styles.section}>
      <h2 id="upload-title">Upload a file</h2>
      <p className={styles.note}>
        Its calls are added to the calls list, or brought up to date. What they would add to your reports waits for a
        person in Incoming review, unless your agency has it done automatically. For a large file, you may be asked to
        confirm the count first.
      </p>
      <div className={styles.uploadForm}>
        {connections.length === 1 ? (
          <p>
            To <strong>{connections[0]?.name}</strong>
          </p>
        ) : (
          <SelectField
            label="Connection"
            placeholder="Choose which system it is from"
            options={connections.map((c) => ({ id: c.id, label: c.name }))}
            selectedKey={chosenId}
            onSelectionChange={(id) => setChosenId(id)}
          />
        )}
        <FileUpload
          kind="live"
          connectionId={chosen?.id}
          maxBytes={chosen?.maxBytes ?? Math.max(...connections.map((c) => c.maxBytes))}
          description={
            chosen
              ? `CSV with a header row, JSON or XML, up to ${formatSize(chosen.maxBytes)} and ${chosen.maxItems.toLocaleString('en-US')} calls.`
              : 'CSV with a header row, JSON or XML.'
          }
          submitLabel="Import the file"
          onUploaded={onUploaded}
        />
      </div>
    </section>
  );
}
