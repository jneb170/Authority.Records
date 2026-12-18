// The name's photos (classic retirement B8c; the Blazor MugshotGallery): the primary one large, the others as
// thumbnails, each with its date and the file name the record holds. While the user edits the name (holds its lock) and
// may change its photos (records.write and name.write, the name not merged away), a photo is added, made the primary one
// or removed, each saved at once, as on the Blazor page, whose buttons showed in Modify mode only. Shown only to who
// holds records.read (the gallery query and the image route need it); the caller checks.
import { useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { ImagePlus, Star, Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstantDate } from '../cases/caseTime';
import { nameMugshotsQuery, namePhotosKey, type Mugshot } from './api';
import { PhotoDialog } from './photos/PhotoDialog';
import { formatPhotoSize, makePrimaryNamePhoto, removeNamePhoto, type MugshotUploadResponse } from './photos/photosApi';
import styles from './names.module.css';

export function NameMugshots({
  nameId,
  title,
  timeZoneId,
  canChange,
  editing,
  onActivity,
}: {
  nameId: string;
  title: string;
  timeZoneId: string;
  /** The user may change photos (records.write and name.write) and the name is not merged away. */
  canChange: boolean;
  /** The user holds the name's lock: photos may change. */
  editing: boolean;
  /** Each change counts as activity on the name, which keeps its lock. */
  onActivity: () => void;
}) {
  const queryClient = useQueryClient();
  const { data, error, isPending } = useQuery(nameMugshotsQuery(nameId));
  const photos = data ?? [];
  const primary = photos.find((m) => m.isPrimary) ?? photos[0];
  const others = photos.filter((m) => m !== primary);
  const taken = (m: Mugshot) => formatInstantDate(m.capturedAtUtc, timeZoneId);
  const alt = (m: Mugshot) => `Mugshot of ${title}, taken ${taken(m)}${m.fileName ? ` (${m.fileName})` : ''}`;
  const what = (m: Mugshot) => `the photo taken ${taken(m)}${m.fileName ? ` (${m.fileName})` : ''}`;
  const mayChange = editing && canChange;

  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<Mugshot>();
  // The photo a change is being sent for: its buttons, and the others', wait for the answer.
  const [busy, setBusy] = useState<string>();
  const [done, setDone] = useState<string>();
  const [failure, setFailure] = useState<{ error: unknown; action: string }>();

  // Changes belong to the edit: once the lock is let go, lapses or is lost, an open dialog or question is withdrawn
  // (an upload under way stops), as the Blazor gallery hid its buttons when Modify mode ended.
  const [couldChange, setCouldChange] = useState(mayChange);
  if (mayChange !== couldChange) {
    setCouldChange(mayChange);
    if (!mayChange) {
      setAdding(false);
      setRemoving(undefined);
      // A change's notice belongs to the edit too; a refusal stays, since it may say why the edit ended.
      setDone(undefined);
    }
  }

  // The gallery as the server now has it, and the name list's thumbnail, which shows the primary photo.
  const refresh = async (gallery?: Mugshot[] | null) => {
    if (gallery) queryClient.setQueryData(namePhotosKey(nameId), gallery);
    else await queryClient.invalidateQueries({ queryKey: namePhotosKey(nameId) });
    void queryClient.invalidateQueries({ queryKey: ['names', 'list'] });
  };
  const focusHeading = () => document.getElementById('name-photos')?.focus();

  const start = () => {
    onActivity();
    setDone(undefined);
    setFailure(undefined);
  };
  const added = (response: MugshotUploadResponse, madePrimary: boolean) => {
    setAdding(false);
    void refresh(response.mugshots);
    setDone(madePrimary ? 'Photo added as the primary photo.' : 'Photo added.');
  };
  const makePrimary = async (m: Mugshot) => {
    start();
    setBusy(m.id);
    try {
      await makePrimaryNamePhoto(nameId, m.id);
      await refresh();
      setDone(`The photo taken ${taken(m)} is now the primary photo.`);
      // Its button has gone (the primary photo has none), and the photos have moved: the focus goes to the heading.
      focusHeading();
    } catch (e) {
      setFailure({ error: e, action: 'Could not make it the primary photo' });
      // A refusal may be because someone else changed the photos: the card shows what is there now, and the focus
      // goes to its heading, since the button pressed may be gone.
      await refresh();
      focusHeading();
    } finally {
      setBusy(undefined);
    }
  };
  const remove = async () => {
    const m = removing;
    setRemoving(undefined);
    if (!m) return;
    start();
    setBusy(m.id);
    try {
      await removeNamePhoto(nameId, m.id);
      await refresh();
      setDone(
        m.isPrimary && photos.length > 1 ? 'Photo removed. Another photo is now the primary one.' : 'Photo removed.',
      );
      // The photo and its buttons have gone: the focus goes to the heading.
      focusHeading();
    } catch (e) {
      setFailure({ error: e, action: 'Could not remove the photo' });
      await refresh();
      focusHeading();
    } finally {
      setBusy(undefined);
    }
  };

  return (
    <section className={styles.card} aria-labelledby="name-photos">
      <h2 id="name-photos" className={styles.cardTitle} tabIndex={-1}>
        Photos
      </h2>
      {mayChange ? (
        <p className={styles.muted}>Changes to the photos are saved as you make them.</p>
      ) : (
        canChange && <p className={styles.muted}>Press Modify to add, change or remove photos.</p>
      )}
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {failure && (
        <ProblemMessage error={failure.error} action={failure.action} onDismiss={() => setFailure(undefined)} />
      )}
      {isPending && <p className={styles.muted}>Loading photos…</p>}
      {error && <ProblemMessage error={error} action="Could not load the photos" />}
      {!isPending && !error && photos.length === 0 && <p className={styles.muted}>No photos on this record.</p>}
      {mayChange ? (
        photos.length > 0 && (
          <ul className={styles.photoList} aria-label="Photos of this name">
            {[primary, ...others].map(
              (m) =>
                m && (
                  <li key={m.id} className={styles.photoItem}>
                    <img src={m.publicUrl} alt={alt(m)} />
                    <div className={styles.photoItemBody}>
                      <p className={styles.photoCaption}>
                        {m.isPrimary && <span className={styles.badge}>Primary</span>} {taken(m)}
                        <br />
                        {m.fileName} · {formatPhotoSize(m.fileSizeBytes)}
                      </p>
                      {!m.isPrimary && (
                        <Button
                          onPress={() => void makePrimary(m)}
                          isDisabled={busy !== undefined}
                          aria-label={`Make primary: ${what(m)}`}
                        >
                          <Star aria-hidden="true" />
                          Make primary
                        </Button>
                      )}
                      <Button
                        variant="quiet"
                        onPress={() => {
                          onActivity();
                          setRemoving(m);
                        }}
                        isDisabled={busy !== undefined}
                        aria-label={`Remove ${what(m)}`}
                      >
                        <Trash2 aria-hidden="true" />
                        Remove
                      </Button>
                    </div>
                  </li>
                ),
            )}
          </ul>
        )
      ) : (
        <>
          {primary && (
            <figure className={styles.photoMain}>
              <img className={styles.photo} src={primary.publicUrl} alt={alt(primary)} />
              <figcaption className={styles.photoCaption}>
                {primary.isPrimary && 'Primary · '}
                {taken(primary)} · {primary.fileName}
              </figcaption>
            </figure>
          )}
          {others.length > 0 && (
            <ul className={styles.thumbs} aria-label="Other photos">
              {others.map((m) => (
                <li key={m.id}>
                  <figure>
                    <img src={m.publicUrl} alt={alt(m)} />
                    <figcaption>
                      {taken(m)} · {m.fileName}
                    </figcaption>
                  </figure>
                </li>
              ))}
            </ul>
          )}
        </>
      )}
      {mayChange && !isPending && !error && (
        <Button
          onPress={() => {
            start();
            setAdding(true);
          }}
          isDisabled={busy !== undefined}
        >
          <ImagePlus aria-hidden="true" />
          Add a photo
        </Button>
      )}

      <PhotoDialog
        isOpen={adding}
        nameId={nameId}
        isFirst={photos.length === 0}
        onActivity={onActivity}
        onCancel={() => setAdding(false)}
        onAdded={added}
        onNotAdded={() => void refresh()}
      />
      <ConfirmDialog
        isOpen={removing !== undefined}
        title="Remove this photo?"
        confirmLabel="Remove the photo"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => void remove()}
      >
        {removing && (
          <>
            {`The photo taken ${taken(removing)}${removing.fileName ? ` (${removing.fileName})` : ''} is taken off this name. `}
            {removing.isPrimary && photos.length > 1 && 'Another photo becomes the primary one. '}
            If it is on no other record, it is deleted.
          </>
        )}
      </ConfirmDialog>
    </section>
  );
}
