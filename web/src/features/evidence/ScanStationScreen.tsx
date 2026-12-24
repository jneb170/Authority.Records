// The scan station (roadmap 1.11 PR 9, D9 and D20): scan bags' tags with a keyboard-wedge scanner (or type them), Enter
// after each, then record one act on all of them at once: accept a drop locker's contents, move a shelf, check a batch out
// to the laboratory. A location's label (LOC: and its code) scanned into the tag field chooses the act's location. Each tag is
// looked up as it is scanned, so a tag the user cannot open is said at once. The batch is all or nothing (up to 200 items):
// a refusal records none and names each tag refused, which the list marks; the rest stay scanned to try again.
import { useEffect, useRef, useState } from 'react';
import { useQueries, useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Trash2, X } from 'lucide-react';
import { useAgencySettings } from '../../api/agency';
import { ProblemCodes, isProblem } from '../../api/problems';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { claimFocus } from '../../layout/focusHeading';
import {
  byTagQuery,
  locationsQuery,
  maxPageSize,
  type BatchRefusal,
  type EvidenceListItem,
  type HandOff,
  type TagOnlyItem,
} from './api';
import { CustodyActForm, actDone, actLabels, actPermission, type BatchKind } from './CustodyActForm';
import { storageLocationByCode, whereText } from './display';
import { ItemLabelsButton, ReceiptButton } from './EvidencePrints';
import { EvidencePrintPointer, ItemBadge, useEvidenceLabels } from './EvidenceParts';
import { TagScanField } from './TagField';
import { addTags } from './tagInput';
import styles from './evidence.module.css';

/**
 * The acts a batch of scanned bags takes, in the order a property room most often wants them. A resubmission is left out:
 * it carries one item's values, so it is recorded on the item's page, and so are a recount and a reseal.
 */
export const scanKinds: BatchKind[] = [
  'Accepted',
  'Moved',
  'CheckedOut',
  'CheckedIn',
  'HandedOver',
  'ReturnedFromParty',
  'CheckoutExtended',
  'Withdrawn',
  'Rejected',
  'ReportedMissing',
  'MissingConfirmed',
  'Found',
];

export function ScanStationScreen() {
  const user = useCurrentUser();
  const { data: settings, error: settingsError } = useAgencySettings();
  const labels = useEvidenceLabels();
  const [tags, setTags] = useState<string[]>([]);
  const [refusals, setRefusals] = useState<BatchRefusal[]>([]);
  const [scannedLocation, setScannedLocation] = useState<{ code: string; at: number }>();
  const [lastScanned, setLastScanned] = useState<string[]>([]);
  const [repeated, setRepeated] = useState(0);
  // The last batch recorded: what it was and, for bags handed to someone else, what their receipt covers.
  const [done, setDone] = useState<{ text: string; handOffs: HandOff[] }>();
  const field = useRef<HTMLInputElement & HTMLTextAreaElement>(null);
  const kinds = scanKinds.filter((k) => hasPermission(user, actPermission[k]));
  // Scanned tags are typed input, reported as unsaved as a form's are (an agency switch asks first).
  useReportUnsaved(tags.length > 0);

  useEffect(() => {
    document.title = 'Scan station — Authority Records';
    // The scanner types into the tag field, so it takes focus in place of the heading, also after an in-app navigation.
    claimFocus(field.current);
  }, []);

  const lookups = useQueries({ queries: tags.map((t) => byTagQuery(t)) });
  const locations = useQuery(locationsQuery);
  // Said as soon as the label is read: whether it chose the act's location, and why not.
  const locationNote = (code: string) => {
    if (!locations.data) return `Location label scanned: ${code}.`;
    const scanned = storageLocationByCode(locations.data, code);
    return scanned.location
      ? `Location label scanned: ${code}.`
      : `Location label ${code} not used: ${scanned.problem} Choose the storage location.`;
  };
  const notFound = lookups.filter(
    (l) => l.error !== undefined && l.error !== null && isProblem(l.error, ProblemCodes.notFound),
  ).length;
  // Said after each scan, and again as the lookups find tags nobody may open, so a user who cannot see the list hears it.
  // A tag scanned again is said to be in the list already, so the note changes and is heard, not taken for a lost scan.
  const scanNote =
    lastScanned.length === 0
      ? undefined
      : `${lastScanned.length === 1 ? `Tag ${lastScanned[0]}` : `${lastScanned.length} tags`} scanned` +
        (repeated > 0
          ? `, ${lastScanned.length === 1 ? 'already' : `${repeated} already`} in the list; ${tags.length} in the list`
          : `; ${tags.length} in the list`) +
        (notFound > 0 ? `, ${notFound} not found.` : '.');
  const refusalOf = (tag: string) => refusals.find((r) => r.item.toUpperCase() === tag);
  const tooMany = tags.length > maxPageSize;
  const targetError =
    tags.length === 0
      ? 'Scan or type at least one tag.'
      : tooMany
        ? `A batch takes at most ${maxPageSize} tags: remove ${tags.length - maxPageSize}.`
        : undefined;

  const remove = (tag: string) => {
    setTags((list) => list.filter((t) => t !== tag));
    setRefusals((list) => list.filter((r) => r.item.toUpperCase() !== tag));
    field.current?.focus();
  };

  return (
    <>
      <EvidencePrintPointer />
      <PageHeader
        eyebrow="Evidence"
        title="Scan station"
        meta="Scan bags’ tags, then record one act on all of them"
        actions={
          <div className={styles.headerActions}>
            <Link className={styles.secondaryLink} to="/evidence/mine">
              My evidence
            </Link>
            <Link className={styles.secondaryLink} to="/evidence" search={{}}>
              All evidence
            </Link>
          </div>
        }
      />
      {settingsError !== undefined && settingsError !== null && (
        <ProblemMessage error={settingsError} action="Could not load your agency's settings" />
      )}
      {done && (
        <StatusMessage
          kind="success"
          dismissible
          onDismiss={() => setDone(undefined)}
          actions={done.handOffs.length > 0 && <ReceiptButton user={user} handOffs={done.handOffs} />}
        >
          {done.text}
        </StatusMessage>
      )}
      <div className={styles.scanLayout}>
        <section className={styles.card} aria-labelledby="scan-tags-title">
          <h2 id="scan-tags-title" className={styles.cardTitle}>
            Tags scanned <span className={styles.muted}>({tags.length.toLocaleString()})</span>
          </h2>
          <TagScanField
            label="Scan or type a tag"
            help="Enter after each. A location’s label (LOC: and its code) chooses the location for the act."
            inputRef={field}
            onTags={(read) => {
              setTags((list) => addTags(list, read));
              setLastScanned(read);
              setRepeated(read.filter((t) => tags.includes(t)).length);
              // A changed list is a new batch: the last attempt's refusals no longer describe it.
              setRefusals([]);
              setDone(undefined);
            }}
            onLocation={(code) => setScannedLocation({ code, at: Date.now() })}
          />
          <p className={styles.muted} role="status">
            {scanNote}
            {scannedLocation && ` ${locationNote(scannedLocation.code)}`}
          </p>
          {tags.length === 0 ? (
            <p className={styles.muted}>No tag scanned yet.</p>
          ) : (
            <>
              <ul className={styles.scanned} aria-label="Tags scanned">
                {tags.map((tag, i) => (
                  <ScannedTag
                    key={tag}
                    tag={tag}
                    lookup={lookups[i]}
                    refusal={refusalOf(tag)}
                    where={(item) => whereText(item, labels.party, user.userId)}
                    onRemove={() => remove(tag)}
                  />
                ))}
              </ul>
              <div className={styles.actions}>
                <ItemLabelsButton user={user} tags={tags.slice(0, maxPageSize)} />
                <Button
                  variant="quiet"
                  onPress={() => {
                    setTags([]);
                    setLastScanned([]);
                    setRefusals([]);
                    field.current?.focus();
                  }}
                >
                  <X aria-hidden="true" />
                  Clear the list
                </Button>
              </div>
            </>
          )}
        </section>
        <section className={styles.card} aria-labelledby="scan-act-title">
          <h2 id="scan-act-title" className={styles.cardTitle}>
            Record an act
          </h2>
          {!settings ? (
            <p aria-busy="true" className={styles.muted}>
              Loading…
            </p>
          ) : kinds.length === 0 ? (
            <p>Your role records no custody acts. Items handed to you are received from My evidence.</p>
          ) : (
            <CustodyActForm
              kinds={kinds}
              target={{ tags: tags.slice(0, maxPageSize) }}
              targetError={targetError}
              // Kept for the other tags, whose act may be a late one: the server refuses a time for these alone, tag by tag.
              whenNote={
                lookups.some((l) => l.data?.tagOnly)
                  ? 'Leave it blank with a tag under a legal hold on the list.'
                  : undefined
              }
              scannedLocation={scannedLocation}
              settings={settings}
              label="Record an act on the tags scanned"
              submitLabel={(k) => (tags.length > 1 ? `${actLabels[k]} (${tags.length} items)` : actLabels[k])}
              onRecorded={(result, kind, sent) => {
                const n = result.items.length;
                const handedOver = kind === 'HandedOver' || (kind === 'CheckedOut' && sent.userId !== user.userId);
                setDone({
                  text: `${n === 1 ? `Tag ${result.items[0]?.tagNumber ?? ''}` : `${n} items`} ${actDone[kind]}: ${result.items
                    .map((r) => r.tagNumber)
                    .join(', ')}.`,
                  handOffs: handedOver ? result.items.map((r) => ({ itemId: r.itemId, eventId: r.eventId })) : [],
                });
                setTags([]);
                setLastScanned([]);
                setRefusals([]);
                setScannedLocation(undefined);
                field.current?.focus();
              }}
              onRefused={(found) => setRefusals(found)}
            />
          )}
        </section>
      </div>
    </>
  );
}

function ScannedTag({
  tag,
  lookup,
  refusal,
  where,
  onRemove,
}: {
  tag: string;
  lookup: { data?: EvidenceListItem | TagOnlyItem | undefined; error: unknown } | undefined;
  refusal: BatchRefusal | undefined;
  where: (item: EvidenceListItem | TagOnlyItem) => string;
  onRemove: () => void;
}) {
  const item = lookup?.data;
  const notFound =
    lookup?.error !== undefined && lookup?.error !== null && isProblem(lookup.error, ProblemCodes.notFound);
  return (
    <li className={refusal ? `${styles.scannedItem} ${styles.scannedRefused}` : styles.scannedItem}>
      <span className={styles.scannedText}>
        <span>
          {item ? (
            <Link to="/evidence/$evidenceId" params={{ evidenceId: item.id }} className={styles.tag} target="_blank">
              {tag}
              <span className="sr-only"> (opens in a new tab)</span>
            </Link>
          ) : (
            <span className={styles.tag}>{tag}</span>
          )}{' '}
          {item && <ItemBadge item={item} />}
        </span>
        <span className={styles.muted}>
          {item
            ? where(item)
            : notFound
              ? 'No item you can open has this tag.'
              : lookup?.error
                ? 'Could not look it up.'
                : 'Looking it up…'}
        </span>
        {refusal && <span className={styles.refusal}>Refused: {refusal.message}</span>}
      </span>
      <Button variant="quiet" onPress={onRemove} aria-label={`Remove tag ${tag}`}>
        <Trash2 aria-hidden="true" />
        Remove
      </Button>
    </li>
  );
}
