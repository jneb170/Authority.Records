// The sample a mapping is written against: a few of the other system's own items, so real content. This shows it by size,
// count and dates only; what it holds is opened by the field mapper for a holder of interface.content. Uploading takes
// interface.configure and replaces the one before. The server deletes it when a mapping goes live, or after 30 days (D32).
import { useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { formatSize } from '../../components/attachmentForm';
import { Button } from '../../components/Button';
import { FileField } from '../../components/fields';
import { ProblemMessage } from '../../components/ProblemMessage';
import { interfaceKeys, type Connection } from './api';
import { uploadSample, type SampleSummary, type TypeRef } from './mappingApi';
import { sampleContentType, sampleFileProblem } from './matching';
import styles from './matching.module.css';

export function SamplePanel({
  connection,
  type,
  sample,
  canUpload,
  when,
}: {
  connection: Connection;
  type: TypeRef;
  sample: SampleSummary | null;
  canUpload: boolean;
  when: (utc: string) => string;
}) {
  const queryClient = useQueryClient();
  const [file, setFile] = useState<File>();
  const [replacing, setReplacing] = useState(false);
  const fileProblem = file && sampleFileProblem(file);
  const upload = useMutation({
    mutationFn: (chosen: File) => uploadSample(connection.id, type, chosen, sampleContentType(chosen) ?? ''),
    onSuccess: async () => {
      setFile(undefined);
      setReplacing(false);
      await queryClient.invalidateQueries({ queryKey: interfaceKeys.detail(connection.id) });
    },
  });

  return (
    <section aria-labelledby="sample-title" className={styles.section}>
      <h2 id="sample-title">Sample file</h2>
      {sample ? (
        <p className={styles.plain} role="status">
          {sample.itemCount.toLocaleString('en-US')} {sample.itemCount === 1 ? 'item' : 'items'},{' '}
          {formatSize(sample.sizeBytes)}, uploaded by {sample.uploadedBy} on {when(sample.uploadedUtc)}. It is deleted
          when a version goes live, or on {when(sample.expiresUtc)}.
        </p>
      ) : (
        <p className={styles.note}>
          No sample is stored.
          {canUpload && ' With one, you can choose their fields from a list and test before anything goes live.'}
        </p>
      )}
      {canUpload && sample && !replacing && (
        <div className={styles.actions}>
          <Button onPress={() => setReplacing(true)}>Upload another sample</Button>
        </div>
      )}
      {canUpload && (!sample || replacing) && (
        <>
          <FileField
            label="Sample"
            acceptedFileTypes={['.csv', '.txt', '.json', '.xml']}
            file={file}
            onChange={(f) => {
              upload.reset();
              setFile(f);
            }}
            describeFile={(f) => `${f.name}, ${formatSize(f.size)}`}
            isDisabled={upload.isPending}
            error={fileProblem}
            description="A few items the other system exported: CSV with a header row, JSON or XML, up to 1 MB."
            help="It is stored encrypted, and only people who may open message content can see what is in it."
          />
          {upload.error && <ProblemMessage error={upload.error} action="Could not store the sample" />}
          <div className={styles.actions}>
            <Button
              variant="primary"
              isDisabled={!file || fileProblem !== undefined}
              isPending={upload.isPending}
              onPress={() => file && upload.mutate(file)}
            >
              Upload the sample
            </Button>
            {replacing && (
              <Button
                isDisabled={upload.isPending}
                onPress={() => {
                  setReplacing(false);
                  setFile(undefined);
                  upload.reset();
                }}
              >
                Keep the one stored
              </Button>
            )}
          </div>
        </>
      )}
    </section>
  );
}
