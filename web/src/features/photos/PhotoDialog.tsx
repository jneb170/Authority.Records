// "Add a photo" on a name (classic retirement B8c) or an arrest (B11), the Blazor MugshotGallery's upload: one photo at a time,
// chosen with a button or dropped, and whether it becomes the primary photo. Sent in one multipart request through
// XMLHttpRequest, so its progress is shown and heard. The browser checks the type and size as a hint only; the server
// reads the kind from the bytes and decides. A refusal leaves the chosen file in the form.
import { useEffect, useId, useRef, useState, type FormEvent, type RefObject } from 'react';
import { Upload, X } from 'lucide-react';
import { Button } from '../../components/Button';
import { CheckboxField, FileField } from '../../components/fields';
import { FormDialog } from '../../components/FormDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import {
  checkPhoto,
  formatPhotoSize,
  photoTypes,
  uploadPhoto,
  type MugshotUploadResponse,
  type PhotoOwner,
} from './photosApi';
import styles from './photos.module.css';

export interface PhotoDialogProps {
  isOpen: boolean;
  owner: PhotoOwner;
  /** The record has no photo yet: the first one is the primary one whatever is chosen. */
  isFirst: boolean;
  /** Each step counts as activity on the record, which keeps its lock. */
  onActivity: () => void;
  onCancel: () => void;
  onAdded: (response: MugshotUploadResponse, madePrimary: boolean) => void;
  /** A sending stopped or failed: the server may have kept the photo all the same, so the gallery is read again. */
  onNotAdded: () => void;
}

export function PhotoDialog({ isOpen, ...props }: PhotoDialogProps) {
  // The upload under way, if any: Escape and a press outside do not cancel it (its own button does).
  const abortRef = useRef<AbortController>(undefined);
  return (
    <FormDialog
      isOpen={isOpen}
      title="Add a photo"
      onCancel={() => {
        if (!abortRef.current) props.onCancel();
      }}
    >
      {/* Mounted only while open, so each opening starts empty. */}
      <PhotoForm {...props} abortRef={abortRef} />
    </FormDialog>
  );
}

function PhotoForm({
  owner,
  isFirst,
  onActivity,
  onCancel,
  onAdded,
  onNotAdded,
  abortRef,
}: Omit<PhotoDialogProps, 'isOpen'> & { abortRef: RefObject<AbortController | undefined> }) {
  const formId = useId();
  const fileId = `${formId}-file`;
  const [file, setFile] = useState<File>();
  const [makePrimary, setMakePrimary] = useState(false);
  const [fileError, setFileError] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [progress, setProgress] = useState<{ sent: number; total: number }>();
  const uploading = progress !== undefined;

  // Closing the dialog while the photo is going (the lock let go, lapsed or lost) stops it.
  useEffect(() => () => abortRef.current?.abort(), [abortRef]);

  const choose = (chosen: File) => {
    onActivity();
    setFile(chosen);
    setProblem(undefined);
    setFileError(checkPhoto(chosen));
  };

  const submit = async (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    event.stopPropagation();
    if (uploading) return;
    const error = file ? checkPhoto(file) : 'Choose a photo to add.';
    setFileError(error);
    if (error || !file) {
      document.getElementById(fileId)?.focus();
      return;
    }
    const controller = new AbortController();
    abortRef.current = controller;
    setProblem(undefined);
    setProgress({ sent: 0, total: file.size });
    onActivity();
    try {
      const primary = isFirst || makePrimary;
      const response = await uploadPhoto(owner, file, primary, {
        signal: controller.signal,
        onProgress: (sent, total) => setProgress({ sent, total }),
      });
      abortRef.current = undefined;
      onAdded(response, primary);
    } catch (e) {
      abortRef.current = undefined;
      setProgress(undefined);
      onNotAdded();
      if (e instanceof DOMException && e.name === 'AbortError') return;
      setProblem(e);
    }
  };

  const percent = progress && progress.total > 0 ? Math.round((progress.sent / progress.total) * 100) : 0;
  return (
    <form id={formId} noValidate onSubmit={(e) => void submit(e)} className={styles.dialogForm}>
      <FileField
        id={fileId}
        label="Photo"
        isRequired
        file={file}
        onChange={choose}
        acceptedFileTypes={photoTypes}
        describeFile={(f) => `${f.name} (${formatPhotoSize(f.size)})`}
        description="A JPEG, PNG or WebP photo of at most 5 MB."
        error={fileError}
        isDisabled={uploading}
        focusOnOpen
      />
      {isFirst ? (
        <p className={styles.muted}>
          The first photo on {owner.kind === 'name' ? 'a name' : 'an arrest'} is its primary photo.
        </p>
      ) : (
        <CheckboxField
          label="Make it the primary photo"
          description={`The primary photo is the one the ${owner.kind} list and the top of this card show.`}
          isSelected={makePrimary}
          onChange={(selected) => {
            onActivity();
            setMakePrimary(selected);
          }}
          isDisabled={uploading}
        />
      )}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not add the photo" onDismiss={() => setProblem(undefined)} />
      )}
      <p role="status" className={styles.muted}>
        {uploading ? `Sending the photo… ${percent}%` : ''}
      </p>
      <div className={styles.dialogActions}>
        <Button
          onPress={() => {
            if (abortRef.current) abortRef.current.abort();
            else onCancel();
          }}
        >
          <X aria-hidden="true" />
          {uploading ? 'Stop sending' : 'Cancel'}
        </Button>
        <Button type="submit" variant="primary" isDisabled={uploading}>
          <Upload aria-hidden="true" />
          Add the photo
        </Button>
      </div>
    </form>
  );
}
