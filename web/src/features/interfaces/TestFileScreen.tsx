// Uploading a file to a connection in test (roadmap 1G.0 PR 8; POST /api/v1/interfaces/connections/{id}/test-files): each
// call is read and matched as a real one would be, and adds nothing. For holders of interface.configure, while the
// connection is testing and its connector takes files.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { isProblem, ProblemCodes } from '../../api/problems';
import { Permissions } from '../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { formatSize } from '../../components/attachmentForm';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useIsOpen } from '../../components/useIsOpen';
import { connectionQuery, interfaceKeys, type Connection } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { BatchResult, FileUpload } from './FileImport';
import { dayFileMaxBytes, fileBatchQuery } from './fileImportQueries';
import { UnderConnection } from './InterfaceParts';
import { takesFiles } from './labels';
import styles from './interfaces.module.css';

export function TestFileScreen({ connectionId, batchId }: { connectionId: string; batchId: string | undefined }) {
  const { data: connection, error } = useQuery(connectionQuery(connectionId));
  if (connection) return <TestFile connection={connection} batchId={batchId} />;
  if (isProblem(error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (error) return <ProblemMessage error={error} action="Could not load the connection" />;
  return <p role="status">Loading the connection…</p>;
}

function TestFile({ connection, batchId }: { connection: Connection; batchId: string | undefined }) {
  const user = useCurrentUser();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const [uploaded, setUploaded] = useState<string>();
  const isOpen = useIsOpen();
  const canUpload = hasPermission(user, Permissions.interfaceConfigure);
  const inTest = connection.status === 'Test';
  useEffect(() => {
    document.title = `Test file: ${connection.name} — Authority Records`;
  }, [connection.name]);

  // The connection's page counts its test messages and the codes they brought: read them again once these are done.
  const finished =
    useQuery({ ...fileBatchQuery('test', batchId ?? ''), enabled: batchId !== undefined && canUpload }).data
      ?.finished === true;
  useEffect(() => {
    if (!finished) return;
    void queryClient.invalidateQueries({ queryKey: interfaceKeys.activity });
    void queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(connection.id) });
  }, [finished, queryClient, connection.id]);

  return (
    <UnderConnection connection={connection}>
      <PageHeader eyebrow={connection.name} title="Test with a file" meta="Read and matched as real calls would be" />
      {!canUpload ? (
        <StatusMessage kind="info" title="Your role cannot upload a test file" />
      ) : user.isDemoUser ? (
        <StatusMessage kind="info" title="Visitors to the demo cannot upload a file" />
      ) : !takesFiles(connection) ? (
        <StatusMessage kind="info" title="This connection takes no files" />
      ) : !inTest ? (
        <StatusMessage
          kind="info"
          title={
            connection.status === 'Setup'
              ? 'Start testing the connection first'
              : 'This connection is no longer in test'
          }
        />
      ) : (
        <section aria-labelledby="upload-title" className={styles.section}>
          <h2 id="upload-title">Upload a file</h2>
          <p className={styles.note}>
            Nothing it holds is added to your records. Its codes nobody has matched are listed under Match codes. The
            test messages are deleted after 7 days.
          </p>
          <div className={styles.uploadForm}>
            <FileUpload
              kind="test"
              connectionId={connection.id}
              maxBytes={dayFileMaxBytes}
              description={`CSV with a header row, JSON or XML, up to ${formatSize(dayFileMaxBytes)}.`}
              submitLabel="Test the file"
              onUploaded={(id) => {
                if (!isOpen.current) return;
                setUploaded(id);
                void navigate({
                  to: '/admin/interfaces/connections/$connectionId/test-file',
                  params: { connectionId: connection.id },
                  search: { batch: id },
                });
              }}
            />
          </div>
        </section>
      )}
      {batchId && canUpload && (
        <BatchResult
          key={batchId}
          kind="test"
          batchId={batchId}
          isNew={batchId === uploaded}
          actions={() => (
            <Link
              className={styles.secondaryLink}
              to="/admin/interfaces/connections/$connectionId/codes"
              params={{ connectionId: connection.id }}
            >
              Match codes
            </Link>
          )}
        />
      )}
    </UnderConnection>
  );
}
