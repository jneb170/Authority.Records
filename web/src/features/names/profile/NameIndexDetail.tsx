// The name's repeating detail and dated description (classic retirement B8a; the Blazor NameProfilePanel, LEITSC
// section 2): aliases, other dates of birth, identifiers, scars, marks and tattoos, address history, e-mail addresses,
// employers and the description history. Read by every reader of the name; each change is saved at once, offered only
// while the user edits the name (holds its lock), as on the Blazor page, whose Save is for the name's own fields. A
// wrong entry is removed, and the server keeps it in the name's history with who removed it. A business has aliases
// (trade names), identifiers, addresses and e-mail addresses only: the person-only kinds are neither shown nor offered.
import { useState, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Pencil, Plus, Trash2 } from 'lucide-react';
import type { AgencySettings } from '../../../api/agency';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { ConfirmDialog } from '../../../components/ConfirmDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { displayNamesQuery, unlessDeleted, type Name } from '../api';
import { calendarDate, formatDate, formatHeight } from '../nameDisplay';
import { heldText, ReviewState } from '../organizations/organizationText';
import { DescriptionDialog, ItemDialog, kindText, type Editing } from './profileDialogs';
import { RecordedText, type AnyProvenance } from './RecordedText';
import {
  nameProfileKey,
  nameProfileQuery,
  removeProfileItem,
  type NameAlias,
  type NameDescriptorEntry,
  type NameOrganizationRole,
  type NameProfile,
  type ProfileKind,
  type Provenance,
} from './profileApi';
import styles from '../names.module.css';
import { Dd } from '../../../components/Value';

interface Removal {
  kind: ProfileKind;
  id: string;
  what: string;
}

export function NameIndexDetail({
  name,
  editing,
  canWrite,
  settings,
  today,
  onActivity,
  onDescriptionRecorded,
}: {
  name: Name;
  /** The user holds the name's lock: details may change. */
  editing: boolean;
  /** name.write on a name not merged away. */
  canWrite: boolean;
  settings: AgencySettings;
  /** The agency's calendar date (YYYY-MM-DD): no date after it. */
  today: string;
  /** Each change counts as activity on the name, which keeps its lock. */
  onActivity: () => void;
  /** A description was recorded: the name's current description may have changed, so it is read again. */
  onDescriptionRecorded: () => Promise<void>;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const isPerson = name.nameType !== 'Business';
  const mayChange = editing && canWrite;
  // Not read again once this screen deleted the name: the deleted name's profile answers 404.
  const { data: profile, error: readError } = useQuery({
    ...nameProfileQuery(name.id),
    enabled: unlessDeleted(queryClient, name.id),
  });
  // Who recorded each entry, by name, for a user who may read display names (records.read), as the record card does.
  const canReadNames = hasPermission(user, Permissions.recordsRead);
  const recorders =
    canReadNames && profile
      ? [
          ...new Set(
            provenances(profile)
              .map((p) => p.recordedByUserId)
              .filter((id): id is string => Boolean(id)),
          ),
        ].sort()
      : [];
  const { data: recorderNames } = useQuery(displayNamesQuery(recorders));
  const [open, setOpen] = useState<Editing>();
  const [removing, setRemoving] = useState<Removal>();
  const [done, setDone] = useState<string>();
  const [error, setError] = useState<unknown>();

  // Changes belong to the edit: once the lock is let go, lapses or is lost, an open dialog or question is withdrawn,
  // as the Blazor panel cancelled its form when CanModify turned false.
  const [couldChange, setCouldChange] = useState(mayChange);
  if (mayChange !== couldChange) {
    setCouldChange(mayChange);
    if (!mayChange) {
      setOpen(undefined);
      setRemoving(undefined);
    }
  }

  const recorded = (p: AnyProvenance) => (
    <RecordedText
      provenance={p}
      who={p.recordedByUserId ? recorderNames?.[p.recordedByUserId] : undefined}
      settings={settings}
    />
  );
  const start = (next: Editing) => {
    onActivity();
    setDone(undefined);
    setError(undefined);
    setOpen(next);
  };
  const saved = (next: NameProfile | null | undefined, text: string) => {
    if (next) queryClient.setQueryData(nameProfileKey(name.id), next);
    else void queryClient.invalidateQueries({ queryKey: nameProfileKey(name.id) });
    setOpen(undefined);
    setDone(text);
  };
  const remove = async () => {
    const r = removing;
    setRemoving(undefined);
    if (!r) return;
    onActivity();
    setError(undefined);
    setDone(undefined);
    try {
      await removeProfileItem(name.id, r.kind, r.id);
      await queryClient.invalidateQueries({ queryKey: nameProfileKey(name.id) });
      setDone(`${capitalise(r.what)} removed.`);
      // The entry and its Remove button have gone: the focus goes to its section's heading.
      document.getElementById(sectionId(r.kind))?.focus();
    } catch (e) {
      setError(e);
      // A refusal may be because someone else removed it already: the list shows what is there now.
      void queryClient.invalidateQueries({ queryKey: nameProfileKey(name.id) });
    }
  };

  // A new address is a location chosen from the index, which needs location.read (the server refuses one without);
  // an address already on the name can still be corrected.
  const canAddAddress = hasPermission(user, Permissions.locationRead);
  const section = <T extends { id: string; provenance: Provenance }>(props: {
    kind: ProfileKind;
    title: string;
    note?: string | undefined;
    items: T[];
    describe: (item: T) => { title: ReactNode; what: string; facts: [string, ReactNode][] };
    edit: (item?: T) => Editing;
  }) => (
    <DetailSection
      key={props.kind}
      id={sectionId(props.kind)}
      title={props.title}
      note={props.note}
      items={props.items}
      mayChange={mayChange}
      one={kindText[props.kind].one}
      describe={props.describe}
      recorded={recorded}
      onAdd={props.kind === 'addresses' && !canAddAddress ? undefined : () => start(props.edit())}
      cannotAdd={
        props.kind === 'addresses' && !canAddAddress
          ? 'Your role cannot read locations, so an address cannot be added here.'
          : undefined
      }
      onCorrect={(item) => start(props.edit(item))}
      onRemove={(item) => setRemoving({ kind: props.kind, id: item.id, what: props.describe(item).what })}
    />
  );

  return (
    <section className={styles.card} aria-labelledby="name-index-detail">
      <h2 id="name-index-detail" className={styles.cardTitle}>
        Name index detail
      </h2>
      {mayChange ? (
        <p className={styles.muted}>Changes to these lists are saved as you make them.</p>
      ) : (
        canWrite && <p className={styles.muted}>Press Modify to add, correct or remove these details.</p>
      )}
      {done && (
        <StatusMessage kind="success" dismissible onDismiss={() => setDone(undefined)}>
          {done}
        </StatusMessage>
      )}
      {error !== undefined && (
        <ProblemMessage error={error} action="Could not remove the detail" onDismiss={() => setError(undefined)} />
      )}
      {readError ? (
        <ProblemMessage error={readError} action="Could not load the name's details" />
      ) : !profile ? (
        <p aria-busy="true">Loading the details…</p>
      ) : (
        <div className={styles.detailSections}>
          {section({
            kind: 'aliases',
            title: isPerson ? 'Aliases and other names' : 'Names over time',
            note: isPerson
              ? undefined
              : 'Its legal name, trade names (DBA) and the names it had before, with the dates each was used. Renaming the organization asks whether to keep the old name here.',
            items: profile.aliases,
            describe: (a) => {
              const text = aliasText(a);
              return {
                title: text,
                what: `alias ${text}`,
                facts: [
                  ['Type', a.aliasTypeLabel || 'Not recorded'],
                  // The dates a name was used (roadmap 1.13, D6): shown for an organization's names.
                  ...(isPerson
                    ? []
                    : ([
                        ['Used from', formatDate(calendarDate(a.fromDate)) ?? 'Not recorded'],
                        [
                          'Used until',
                          formatDate(calendarDate(a.toDate)) ?? (a.fromDate ? 'Still used' : 'Not recorded'),
                        ],
                      ] as [string, ReactNode][])),
                ],
              };
            },
            edit: (item) => ({ kind: 'aliases', item }),
          })}
          {isPerson &&
            section({
              kind: 'dates-of-birth',
              title: 'Other dates of birth given',
              items: profile.additionalDatesOfBirth,
              describe: (d) => {
                const text = formatDate(calendarDate(d.dateOfBirth)) ?? '';
                return { title: text, what: `date of birth ${text}`, facts: [] };
              },
              edit: (item) => ({ kind: 'dates-of-birth', item }),
            })}
          {section({
            kind: 'identifiers',
            title: 'Other identifiers',
            items: profile.identifiers,
            describe: (i) => {
              const type = i.identifierTypeLabel || i.identifierTypeCode || 'Identifier';
              return {
                title: <span className={styles.mono}>{i.value}</span>,
                what: `${type} ${i.value}`,
                facts: [
                  ['Type', type],
                  ['Issued by', i.issuingAuthority || 'Not recorded'],
                ],
              };
            },
            edit: (item) => ({ kind: 'identifiers', item }),
          })}
          {isPerson &&
            section({
              kind: 'scars-marks-tattoos',
              title: 'Scars, marks and tattoos',
              items: profile.scarsMarksTattoos,
              describe: (s) => ({
                title: s.description,
                what: `${(s.typeLabel || 'scar, mark or tattoo').toLowerCase()} ${s.description}`,
                facts: [
                  ['Type', s.typeLabel || 'Not recorded'],
                  ['Body location', s.bodyLocationLabel || 'Not recorded'],
                ],
              }),
              edit: (item) => ({ kind: 'scars-marks-tattoos', item }),
            })}
          {section({
            kind: 'addresses',
            title: isPerson ? 'Address history' : 'Premises and other addresses',
            note: isPerson
              ? undefined
              : 'An address of the type Premises in force today, and its primary and secondary address, are its premises: the location shows it under Organizations here.',
            items: profile.addresses,
            describe: (a) => {
              const text =
                a.addressText || (a.locationRecordNumber ? `Location No. ${a.locationRecordNumber}` : undefined);
              return {
                title: a.locationRecordNumber ? (
                  <Link
                    to="/locations/by-number/$recordNumber"
                    params={{ recordNumber: String(a.locationRecordNumber) }}
                  >
                    {text}
                  </Link>
                ) : (
                  (text ?? 'An address your role cannot read')
                ),
                what: `address ${text ?? ''}`.trim(),
                facts: [
                  ['Type', a.addressTypeLabel || 'Not recorded'],
                  ['From', formatDate(calendarDate(a.fromDate)) ?? 'Not recorded'],
                  ['To', formatDate(calendarDate(a.toDate)) ?? 'Current'],
                ],
              };
            },
            edit: (item) => ({ kind: 'addresses', item }),
          })}
          {section({
            kind: 'emails',
            title: 'E-mail addresses',
            items: profile.emails,
            describe: (e) => ({ title: e.address, what: `e-mail address ${e.address}`, facts: [] }),
            edit: (item) => ({ kind: 'emails', item }),
          })}
          {isPerson &&
            section({
              kind: 'employers',
              title: 'Employment',
              items: profile.employers,
              describe: (e) => ({
                title: e.employerRecordNumber ? (
                  <Link to="/names/by-number/$recordNumber" params={{ recordNumber: String(e.employerRecordNumber) }}>
                    {e.employerName}
                  </Link>
                ) : (
                  e.employerName
                ),
                what: `employer ${e.employerName}`,
                facts: [
                  ['Occupation', e.occupation || 'Not recorded'],
                  ['From', formatDate(calendarDate(e.fromDate)) ?? 'Not recorded'],
                  ['To', formatDate(calendarDate(e.toDate)) ?? 'Current'],
                ],
              }),
              edit: (item) => ({ kind: 'employers', item }),
            })}
          <OrganizationRoles roles={profile.organizations} recorded={recorded} />
          {isPerson && (
            <DescriptionHistory
              entries={profile.descriptorHistory}
              mayChange={mayChange}
              recorded={recorded}
              onRecord={() => start({ kind: 'descriptors' })}
            />
          )}
        </div>
      )}

      {open && open.kind === 'descriptors' ? (
        <DescriptionDialog
          nameId={name.id}
          today={today}
          onCancel={() => setOpen(undefined)}
          onActivity={onActivity}
          onRecorded={async (next, changed) => {
            // The dialog stays busy until the name is read again, so the name's Save is not pressed meanwhile over the
            // version the description replaced.
            if (changed) await onDescriptionRecorded();
            saved(
              next,
              changed ? 'Description recorded.' : 'Nothing was recorded: that description was already in effect.',
            );
          }}
        />
      ) : (
        open && (
          <ItemDialog
            name={name}
            editing={open}
            today={today}
            settings={settings}
            onActivity={onActivity}
            onCancel={() => setOpen(undefined)}
            onSaved={(next, itemId) =>
              saved(
                next,
                // An add the name already had answers that entry's id: nothing new was added.
                !open.item && had(profile, open.kind, itemId)
                  ? `That ${kindText[open.kind].one} is already on the name.`
                  : `${kindText[open.kind].added} ${open.item ? 'corrected' : 'added'}.`,
              )
            }
          />
        )
      )}
      <ConfirmDialog
        isOpen={removing !== undefined}
        title={`Remove ${removing?.what ?? 'this detail'}?`}
        confirmLabel="Remove"
        onCancel={() => setRemoving(undefined)}
        onConfirm={() => void remove()}
      >
        It is kept in the name’s history, with who removed it and when, but no longer shows on the name or counts in a
        search.
      </ConfirmDialog>
    </section>
  );
}

const sectionId = (kind: ProfileKind) => `name-detail-${kind}`;

const kindItems = (p: NameProfile, kind: ProfileKind): { id: string }[] =>
  ({
    aliases: p.aliases,
    'dates-of-birth': p.additionalDatesOfBirth,
    identifiers: p.identifiers,
    'scars-marks-tattoos': p.scarsMarksTattoos,
    addresses: p.addresses,
    emails: p.emails,
    employers: p.employers,
  })[kind];

/** Whether the profile as shown before a save already held the entry the save answered. */
const had = (p: NameProfile | undefined, kind: ProfileKind, itemId: string) =>
  Boolean(p && kindItems(p, kind).some((i) => i.id === itemId));

function provenances(p: NameProfile): AnyProvenance[] {
  return [
    ...p.aliases,
    ...p.additionalDatesOfBirth,
    ...p.identifiers,
    ...p.scarsMarksTattoos,
    ...p.addresses,
    ...p.emails,
    ...p.employers,
    ...p.descriptorHistory,
    ...p.organizations,
  ].map((i) => i.provenance);
}

const capitalise = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);

export function aliasText(a: Pick<NameAlias, 'lastOrBusinessName' | 'firstName' | 'middleName'>) {
  if (!a.firstName) return a.lastOrBusinessName;
  return `${a.lastOrBusinessName}, ${a.firstName}${a.middleName ? ` ${a.middleName}` : ''}`;
}

function DetailSection<T extends { id: string; provenance: Provenance }>({
  id,
  title,
  note,
  items,
  mayChange,
  one,
  describe,
  recorded,
  onAdd,
  cannotAdd,
  onCorrect,
  onRemove,
}: {
  id: string;
  title: string;
  /** What the list is, said under its heading. */
  note?: string | undefined;
  items: T[];
  mayChange: boolean;
  /** One entry, in words: "alias". */
  one: string;
  describe: (item: T) => { title: ReactNode; what: string; facts: [string, ReactNode][] };
  recorded: (p: AnyProvenance) => ReactNode;
  /** Absent when the user cannot add one; `cannotAdd` then says why. */
  onAdd: (() => void) | undefined;
  cannotAdd?: string | undefined;
  onCorrect: (item: T) => void;
  onRemove: (item: T) => void;
}) {
  return (
    <section aria-labelledby={id} className={styles.detailSection}>
      <div className={styles.detailHead}>
        <h3 id={id} className={styles.detailTitle} tabIndex={-1}>
          {title} <span className={styles.count}>{items.length}</span>
        </h3>
        {mayChange && onAdd && (
          <Button onPress={onAdd}>
            <Plus aria-hidden="true" />
            Add {one}
          </Button>
        )}
      </div>
      {note && <p className={styles.muted}>{note}</p>}
      {mayChange && cannotAdd && <p className={styles.muted}>{cannotAdd}</p>}
      {items.length === 0 ? (
        <p className={styles.empty}>None recorded.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby={id}>
          {items.map((item) => {
            const d = describe(item);
            return (
              <li key={item.id} className={styles.entry}>
                <p className={styles.entryTitle}>{d.title}</p>
                <dl className={styles.facts}>
                  {d.facts.map(([label, value]) => (
                    <Fact key={label} label={label}>
                      {value}
                    </Fact>
                  ))}
                  <Fact label="Recorded">{recorded(item.provenance)}</Fact>
                </dl>
                {mayChange && (
                  <div className={styles.formActions}>
                    <Button onPress={() => onCorrect(item)} aria-label={`Correct ${d.what}`}>
                      <Pencil aria-hidden="true" />
                      Correct
                    </Button>
                    <Button variant="quiet" onPress={() => onRemove(item)} aria-label={`Remove ${d.what}`}>
                      <Trash2 aria-hidden="true" />
                      Remove
                    </Button>
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className={styles.fact}>
      <dt>{label}</dt>
      <Dd>{children}</Dd>
    </div>
  );
}

function DescriptionHistory({
  entries,
  mayChange,
  recorded,
  onRecord,
}: {
  entries: NameDescriptorEntry[];
  mayChange: boolean;
  recorded: (p: AnyProvenance) => ReactNode;
  onRecord: () => void;
}) {
  return (
    <section aria-labelledby="name-detail-descriptors" className={styles.detailSection}>
      <div className={styles.detailHead}>
        <h3 id="name-detail-descriptors" className={styles.detailTitle}>
          Description history
        </h3>
        {mayChange && (
          <Button onPress={onRecord}>
            <Plus aria-hidden="true" />
            Record a description
          </Button>
        )}
      </div>
      {entries.length === 0 ? (
        <p className={styles.empty}>
          No changes recorded. Changes to height, weight, hair, eyes or skin tone are kept here with the date.
        </p>
      ) : (
        <ul className={styles.entries} aria-labelledby="name-detail-descriptors">
          {entries.map((d) => (
            <li key={d.id} className={styles.entry}>
              <p className={styles.entryTitle}>
                As of {formatDate(calendarDate(d.effectiveDate))}
                {d.isCurrent && <span className={styles.badge}>Current</span>}
              </p>
              <dl className={styles.facts}>
                <Fact label="Height">{formatHeight(d.heightInches) ?? 'Not recorded'}</Fact>
                <Fact label="Weight">{d.weightLbs ? `${d.weightLbs} lb` : 'Not recorded'}</Fact>
                <Fact label="Hair">{d.hairColorLabel || 'Not recorded'}</Fact>
                <Fact label="Eyes">{d.eyeColorLabel || 'Not recorded'}</Fact>
                <Fact label="Skin tone">{d.skinToneLabel || 'Not recorded'}</Fact>
                <Fact label="Recorded">{recorded(d.provenance)}</Fact>
              </dl>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/**
 * The parts the name plays for organizations (roadmap 1.13, D15, A4): each contact role it holds for an organization the
 * reader may see, current first, with its review state. Changed on the organization's page, never here.
 */
function OrganizationRoles({
  roles,
  recorded,
}: {
  roles: NameOrganizationRole[];
  recorded: (p: AnyProvenance) => ReactNode;
}) {
  return (
    <section aria-labelledby="name-detail-organizations" className={styles.detailSection}>
      <div className={styles.detailHead}>
        <h3 id="name-detail-organizations" className={styles.detailTitle}>
          Contact for organizations <span className={styles.count}>{roles.length}</span>
        </h3>
      </div>
      <p className={styles.muted}>Recorded on each organization’s page, under People: change a role there.</p>
      {roles.length === 0 ? (
        <p className={styles.empty}>None recorded.</p>
      ) : (
        <ul className={styles.entries} aria-labelledby="name-detail-organizations">
          {roles.map((r) => (
            <li key={r.id} className={styles.entry}>
              <p className={styles.entryTitle}>
                <Link to="/names/$nameId" params={{ nameId: r.organizationNameId }}>
                  {r.organizationName}
                </Link>
                <span className={styles.muted}>No. {r.organizationRecordNumber}</span>
                <span className={styles.badge}>{r.roleLabel}</span>
                <span className={styles.badge}>{r.isCurrent ? 'Current' : 'Past'}</span>
              </p>
              <dl className={styles.facts}>
                <Fact label="Held">{heldText(r.fromDate, r.toDate)}</Fact>
                {r.organizationClosedOn && (
                  <Fact label="Organization closed">{formatDate(calendarDate(r.organizationClosedOn))}</Fact>
                )}
                <Fact label="After-hours phone">{r.phone || 'Their own'}</Fact>
                <Fact label="Review">
                  <ReviewState reviewedOn={r.reviewedOn} dueForReviewSince={r.dueForReviewSince} />
                </Fact>
                <Fact label="Recorded">{recorded(r.provenance)}</Fact>
              </dl>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
