// The defendant while the citation is edited (Documents/specs/web-citations.md, "Record", PR 3b): who the defendant is
// (the name index, chosen with the name search or created through the search-before-create dialog) and the defendant as
// they were when cited (the snapshot, "Defendant at the time of the citation"). The two are never blurred: the name
// record is a link to the person as they are now, the snapshot is the citation's own record and editing it never
// changes the name record. Another defendant, or a fresh copy from the name record, is staged and done by the server on
// save, so the screen never handles that person's SSN; the snapshot's own SSN is only ever the mask the API returned,
// kept or replaced on the user's word (SsnField).
import { useState } from 'react';
import { useWatch, type Control } from 'react-hook-form';
import { Link } from '@tanstack/react-router';
import { Copy, Undo2, UserMinus, UserPlus } from 'lucide-react';
import { Button } from '../../components/Button';
import { FormTextField } from '../../components/form';
import { FormHeightField } from '../../components/HeightField';
import { NameSearch } from '../arrests/ArresteePicker';
import { NewNameDialog } from '../arrests/NewNameDialog';
import { PicklistField } from '../arrests/PicklistField';
import { snapshotFields } from '../arrests/arrestForm';
import { NameTypeField, SsnField } from '../arrests/SnapshotSection';
import { focusWhenPresent } from '../../components/focusAfterDialog';
import { recentLabel } from '../recent/recentList';
import { useNoteUsed, useRecordField } from '../recent/recordFields';
import { CitationPicklists, type NameSnapshot } from './api';
import type { CitationFormValues } from './citationForm';
import styles from './citations.module.css';

/** The person-only fields this section shows: kept on screen for a business while they hold a value. */
const personFields = [
  'sFirstName',
  'sMiddleName',
  'sDateOfBirth',
  'sSexId',
  'sRaceId',
  'sEthnicityId',
  'sHeight',
  'sWeightLbs',
  'sSsn',
  'sDriversLicenseNumber',
  'sDriversLicenseStateId',
] as const;

export const defendantSearchId = 'citation-defendant-search';
/** "Keep the details recorded", which undoes a staged copy: focus goes to it once the copy is staged. */
export const keepRecordedId = 'citation-defendant-keep';
export const defendantCopyId = 'citation-defendant-copy';
export const defendantRemoveId = 'citation-defendant-remove';
/** "Keep the defendant", which undoes a staged removal: focus goes to it once the removal is staged. */
export const keepDefendantId = 'citation-defendant-keep-name';

export interface DefendantSectionProps {
  formId: string;
  control: Control<CitationFormValues>;
  /** Editing under the lock: the search, "New name…", the copy and the fields are offered. */
  editing: boolean;
  /** The values as loaded (the stored SSN mask, the picklist values to keep). */
  loaded: CitationFormValues;
  /** The snapshot as read: its addresses' links and whether there is one. */
  snapshot: NameSnapshot | null | undefined;
  /** The linked name record, as read. */
  defendant: { id: string | null | undefined; recordNumber: number | null | undefined };
  /**
   * When the snapshot was last recorded, formatted, and by whom. The server stamps it on a copy from the name record and
   * on a save of typed details alike, so it says neither.
   */
  lastRecorded: string | undefined;
  /**
   * The section's screen-reader status (useAnnouncement), owned by the editor so a change staged from outside this
   * section (the discard dialog) is said through the same region as the section's own choices.
   */
  announcement: string;
  say: (message: string) => void;
  /** Another defendant chosen, waiting for the save. */
  staged: { id: string; label: string } | undefined;
  /** "Copy from the name record" asked for, waiting for the save. */
  copyStaged: boolean;
  /** "Remove the defendant" asked for, waiting for the save. */
  removeStaged: boolean;
  /** Whether the choice is staged, is the defendant already, or waits for the user's word (a dialog). */
  onChoose: (name: { id: string; label: string }) => 'staged' | 'same' | 'asking';
  onUndo: () => void;
  /** What is staged now, to be put back by Undo after a person from the Recent panel took its place. */
  keepStaged: () => () => void;
  /** Stages a copy from the name record; 'asking' when edits to the snapshot must be discarded first. */
  onCopy: () => 'staged' | 'asking';
  onUndoCopy: () => void;
  /** Stages the removal; 'asking' when edits to the snapshot must be discarded first. */
  onRemove: () => 'staged' | 'asking';
  onUndoRemove: () => void;
  onActivity: () => void;
  /** name.read: the name search, the copy and the link to the name record. */
  canReadNames: boolean;
  /** name.write too: "New name…". */
  canCreateNames: boolean;
  /** location.read: the link to the location an address was copied from. */
  canReadLocations: boolean;
}

export function DefendantSection({
  formId,
  control,
  editing,
  loaded,
  snapshot,
  defendant,
  lastRecorded,
  announcement,
  say,
  staged,
  copyStaged,
  removeStaged,
  onChoose,
  onUndo,
  keepStaged,
  onCopy,
  onUndoCopy,
  onRemove,
  onUndoRemove,
  onActivity,
  canReadNames,
  canCreateNames,
  canReadLocations,
}: DefendantSectionProps) {
  const [creatingName, setCreatingName] = useState(false);
  const [nameTyped, setNameTyped] = useState('');
  // A staged removal sends no details (the server keeps those recorded), so they are not edited until it is saved.
  const isReadOnly = !editing || removeStaged;
  const common = { formId, control, isReadOnly };
  const nameType = useWatch({ control, name: 'sNameType' });
  const isPerson = nameType !== 'Business';
  // Person-only values on a business stay on screen (with a note), so an error on one is never on a hidden field: the
  // server checks them whatever the type (NameSnapshotInputValidator).
  const personValues = useWatch({ control, name: personFields });
  const strayPersonValues = !isPerson && personValues.some(Boolean);
  // A business loaded with person values keeps their fields while it stays a business, so clearing the last of them
  // does not take away the field being typed in (and focus with it).
  const loadedStray = loaded.sNameType === 'Business' && personFields.some((f) => Boolean(loaded[f]));
  const showPerson = isPerson || strayPersonValues || loadedStray;
  const all = useWatch({ control });
  // Required once the snapshot will be sent: the citation has one, or something is typed into it.
  const lastNameRequired = Boolean(snapshot) || snapshotFields.some((f) => (all[f] ?? '') !== loaded[f]);

  /** What came of a choice, in words. One that asks first is said by its dialog. */
  const stage = (n: { id: string; label: string }) => {
    const outcome = onChoose(n);
    if (outcome === 'asking') return undefined;
    return outcome === 'same'
      ? { staged: false, text: `${n.label} is already the defendant.` }
      : { staged: true, text: `${n.label} will be the defendant on save.` };
  };
  const noteUsed = useNoteUsed();
  /** Chosen in the search, or just created. */
  const choose = (n: { id: string; label: string }) => {
    noteUsed('Name', n.id);
    const said = stage(n);
    if (said) say(said.text);
  };
  const recent = useRecordField({
    kind: 'person',
    label: 'Defendant',
    hint: 'Drop here to make this person the defendant.',
    enabled: editing && canReadNames,
    value: staged?.id ?? (removeStaged ? undefined : defendant.id),
    saved: defendant.id,
    take: (record) => {
      const putBack = keepStaged();
      setNameTyped('');
      const said = stage({ id: record.recordId, label: recentLabel(record) });
      // The defendant as recorded, chosen again, is as after the field's own Undo: nothing is offered for that.
      return said && { text: said.text, ...(said.staged && { undo: putBack, hasOwnUndo: true }) };
    },
  });

  const titleId = 'citation-defendant-title';
  // As the classic page's Clear Name: offered with or without name.read, as the server takes it either way.
  const removeButton = (
    <Button
      id={defendantRemoveId}
      variant="quiet"
      onPress={() => {
        if (onRemove() === 'staged') {
          say('The defendant will be removed on save. The details recorded stay.');
          // The button goes with the staged removal: focus moves to the button that undoes it.
          focusWhenPresent(() => document.getElementById(keepDefendantId));
        }
      }}
    >
      <UserMinus aria-hidden="true" />
      Remove the defendant
    </Button>
  );
  const currentLink =
    canReadNames && defendant.id ? (
      <Link to="/names/$nameId" params={{ nameId: defendant.id }}>
        Name record{defendant.recordNumber ? ` #${defendant.recordNumber}` : ''}: the person as they are now
      </Link>
    ) : defendant.id ? (
      <span>A name record is linked.</span>
    ) : (
      <span className={styles.muted}>No name record is linked to this citation.</span>
    );

  return (
    <section className={styles.card} aria-labelledby={titleId}>
      <h2 id={titleId} className={styles.cardTitle} tabIndex={-1}>
        Defendant at the time of the citation
      </h2>
      <p className={styles.cardIntro}>
        Kept on this citation, apart from the name record.
        {lastRecorded && <> Last recorded {lastRecorded}.</>}
      </p>

      <div {...recent.fieldProps} className={`${styles.defendant} ${recent.fieldProps.className}`}>
        <p className={styles.linkRow}>
          {staged ? (
            <>
              <span>
                {defendant.id && (
                  <>
                    <del>Name record{defendant.recordNumber ? ` #${defendant.recordNumber}` : ''}</del> →{' '}
                  </>
                )}
                <strong>{staged.label}</strong>
                <span className={styles.tag}>
                  Becomes the defendant on save; their details are copied from the name record
                </span>
              </span>
              {/* Staging is the editor's: once the lock lapses or is lost the staged change stays shown, read only. */}
              {editing && (
                <Button
                  variant="quiet"
                  onPress={() => {
                    onUndo();
                    say('The defendant stays as recorded.');
                    // The button goes with the staged change: focus moves to the search, which stays.
                    focusWhenPresent(() => document.getElementById(defendantSearchId));
                  }}
                >
                  <Undo2 aria-hidden="true" />
                  Undo the change of defendant
                </Button>
              )}
            </>
          ) : removeStaged ? (
            <>
              <span>
                <del>Name record{defendant.recordNumber ? ` #${defendant.recordNumber}` : ''}</del>
                <span className={styles.tag}>Removed from the citation on save; the details recorded stay</span>
              </span>
              {editing && (
                <Button
                  id={keepDefendantId}
                  variant="quiet"
                  onPress={() => {
                    onUndoRemove();
                    say('The defendant stays as recorded.');
                    focusWhenPresent(() => document.getElementById(titleId));
                  }}
                >
                  <Undo2 aria-hidden="true" />
                  Keep the defendant
                </Button>
              )}
            </>
          ) : (
            currentLink
          )}
        </p>
        {editing && canReadNames && (
          <>
            <NameSearch
              id={defendantSearchId}
              given={recent.given}
              label={defendant.id || staged ? 'Change the defendant' : 'Choose the defendant'}
              onActivity={onActivity}
              onTyped={setNameTyped}
              onChoose={choose}
            />
            <div className={styles.linkRow}>
              {canCreateNames && (
                <Button variant="quiet" onPress={() => setCreatingName(true)}>
                  <UserPlus aria-hidden="true" />
                  New name…
                </Button>
              )}
              {defendant.id && !staged && !copyStaged && !removeStaged && (
                <Button
                  id={defendantCopyId}
                  variant="quiet"
                  onPress={() => {
                    if (onCopy() === 'staged') {
                      say('The details will be copied from the name record on save.');
                      // The button goes with the staged copy: focus moves to the button that undoes it.
                      focusWhenPresent(() => document.getElementById(keepRecordedId));
                    }
                  }}
                >
                  <Copy aria-hidden="true" />
                  Copy from the name record
                </Button>
              )}
              {defendant.id && !staged && !copyStaged && !removeStaged && removeButton}
            </div>
          </>
        )}
        {editing && !canReadNames && (
          <>
            <p className={styles.muted}>Your role cannot search names, so another defendant cannot be chosen here.</p>
            {defendant.id && !removeStaged && <div className={styles.linkRow}>{removeButton}</div>}
          </>
        )}
        {recent.note}
      </div>
      {creatingName && (
        <NewNameDialog
          typed={nameTyped}
          onCancel={() => setCreatingName(false)}
          onChosen={(n) => {
            setCreatingName(false);
            choose(n);
          }}
        />
      )}

      {staged ? (
        // The details on screen are the previous person's and are not sent (the server copies the new person's on
        // save), so none of them is shown under the new name, where they would read as theirs.
        <p className={styles.cardIntro} role="status">
          The details will be copied from {staged.label}&rsquo;s name record when you save. Edit them after saving.
        </p>
      ) : copyStaged ? (
        <div className={styles.linkRow}>
          <p className={styles.cardIntro} role="status">
            The details will be copied again from the name record when you save, replacing those recorded on this
            citation. Edit them after saving.
          </p>
          {editing && (
            <Button
              id={keepRecordedId}
              variant="quiet"
              onPress={() => {
                onUndoCopy();
                say('The details recorded on this citation are kept.');
                focusWhenPresent(() => document.getElementById(titleId));
              }}
            >
              <Undo2 aria-hidden="true" />
              Keep the details recorded
            </Button>
          )}
        </div>
      ) : (
        <>
          {removeStaged && (
            <p className={styles.cardIntro} role="status">
              No name record will be linked once you save. The details below stay on the citation as recorded; change
              them after saving if they were wrong.
            </p>
          )}
          {!snapshot && (
            <p className={styles.muted}>
              {defendant.id && !removeStaged
                ? 'No details were recorded for the defendant. Saving the citation with none typed here copies them from the name record.'
                : 'No details were recorded for the defendant.'}
            </p>
          )}
          <h3 className={styles.subTitle}>Identity</h3>
          <div className={styles.grid}>
            <NameTypeField {...common} />
            <FormTextField
              {...common}
              name="sLastOrBusinessName"
              label={isPerson ? 'Last name' : 'Business name'}
              isRequired={lastNameRequired}
              maxLength={250}
              autoComplete="off"
            />
            {showPerson && (
              <>
                <FormTextField {...common} name="sFirstName" label="First name" maxLength={100} autoComplete="off" />
                <FormTextField {...common} name="sMiddleName" label="Middle name" maxLength={100} autoComplete="off" />
              </>
            )}
          </div>
          {strayPersonValues && (
            <p className={styles.muted}>
              The fields below apply to a person. They are kept because they hold values; clear them for a business.
            </p>
          )}
          {showPerson && (
            <>
              <h3 className={styles.subTitle}>Description</h3>
              <div className={styles.grid}>
                <FormTextField {...common} name="sDateOfBirth" label="Date of birth" type="date" />
                <PicklistField
                  {...common}
                  name="sSexId"
                  label="Sex"
                  picklist={CitationPicklists.sex}
                  loadedId={loaded.sSexId}
                />
                <PicklistField
                  {...common}
                  name="sRaceId"
                  label="Race"
                  picklist={CitationPicklists.race}
                  loadedId={loaded.sRaceId}
                />
                <PicklistField
                  {...common}
                  name="sEthnicityId"
                  label="Ethnicity"
                  picklist={CitationPicklists.ethnicity}
                  loadedId={loaded.sEthnicityId}
                />
                <FormHeightField {...common} name="sHeight" />
                <FormTextField
                  {...common}
                  name="sWeightLbs"
                  label="Weight (lbs)"
                  maxLength={4}
                  inputMode="numeric"
                  mono
                />
              </div>
              <h3 className={styles.subTitle}>Identifiers</h3>
              <div className={styles.grid}>
                <SsnField {...common} storedMask={loaded.sSsnMode === 'keep' ? loaded.sSsn : ''} />
                <FormTextField
                  {...common}
                  name="sDriversLicenseNumber"
                  label="License number"
                  upperCase
                  maxLength={50}
                  mono
                  autoComplete="off"
                />
                <PicklistField
                  {...common}
                  name="sDriversLicenseStateId"
                  label="License state"
                  picklist={CitationPicklists.state}
                  loadedId={loaded.sDriversLicenseStateId}
                />
              </div>
            </>
          )}
          <h3 className={styles.subTitle}>Address</h3>
          <div className={styles.grid}>
            <div className={styles.wide}>
              <FormTextField
                {...common}
                name="sPrimaryAddress"
                label="Primary address"
                multiline
                rows={2}
                maxLength={500}
                description={
                  canReadLocations && snapshot?.primaryAddress?.locationId ? (
                    <>
                      Copied from{' '}
                      <Link to="/locations/$locationId" params={{ locationId: snapshot.primaryAddress.locationId }}>
                        location
                        {snapshot.primaryAddress.locationRecordNumber
                          ? ` #${snapshot.primaryAddress.locationRecordNumber}`
                          : ''}
                      </Link>
                      . Only the text is edited here.
                    </>
                  ) : undefined
                }
              />
            </div>
          </div>
        </>
      )}
      <p role="status" className="sr-only">
        {announcement}
      </p>
    </section>
  );
}
