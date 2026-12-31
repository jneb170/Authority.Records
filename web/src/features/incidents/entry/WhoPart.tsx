// "Who" on an entry page (roadmap 4.13, entry by type, E8 and E9): the people of the report, kept on the page until the
// one save. A person on file is found by the name search; one who is not is typed in here, and becomes a name record only
// when the report is saved (the New name dialog saves at once, so it has no place on this page); somebody not identified
// is described, as in the People part. Each holds one role or more from the agency's list. What is typed and not yet added
// belongs to the page, which saves nothing and is not left while it is there.
import { useId, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Store, UserPlus, UserRoundX, X } from 'lucide-react';
import { picklistQuery } from '../../../api/lookups';
import { Button } from '../../../components/Button';
import { SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { heightInches, heightText } from '../../../components/typedHeight';
import { fieldId } from '../../../components/form';
import { NameSearch } from '../../arrests/ArresteePicker';
import { NamePicklists } from '../../names/api';
import { personLimits, personRolePicklist } from '../people';
import { UnidentifiedFields } from '../UnidentifiedFields';
import {
  emptyUnidentified,
  rowDetailsText,
  unidentifiedIssues,
  type UnidentifiedField,
  type UnidentifiedValues,
} from '../unidentified';
import {
  changePerson,
  emptyPerson,
  newPersonLabel,
  unidentifiedLabel,
  type NewPerson,
  type StagedPerson,
  type TypedPerson,
} from './startRequest';
import own from './entry.module.css';

/** The longest name part the name index takes. */
const nameMax = 100;

export interface WhoPartProps {
  people: readonly StagedPerson[];
  onChange: (people: StagedPerson[]) => void;
  /** name.read: the search of the name index. */
  canSearch: boolean;
  /** name.write: a person who is not on file yet. */
  canAdd: boolean;
  /** What is wrong with an entry, by its key. */
  errors: ReadonlyMap<string, string[]>;
  searchId: string;
  /** The person being typed in, not on the list yet. */
  typing: TypedPerson | undefined;
  onTyping: (typing: TypedPerson | undefined) => void;
  /** Why the page did not save: somebody is typed in and not added. Said, with `typingHoldId`, above their fields. */
  typingHeld: boolean;
  /** The roles a pattern's page asks for, each one press for a person who has none yet ("Victim, and reported it"). */
  quickRoles?: readonly { label: string; roleIds: string[]; personOnly?: boolean }[] | undefined;
  /**
   * The roles of somebody missing: whoever holds one is asked what they look like and what they wore. An answer given before the type
   * or the role was changed stays in view, and is saved.
   */
  describedRoleIds?: readonly string[] | undefined;
  /** A business or another organization can be put on too: whom a crime was against. */
  takesBusinesses?: boolean;
}

/** The line that says a person typed in is not on the report yet: the page puts the focus here when it holds its save. */
export const typingHoldId = 'entry-typing-hold';

/** An entry of the list, by the page's key: the page puts the focus here when a save refuses that person. */
export const personEntryId = (ref: string) => `entry-person-entry-${ref}`;

const newRef = () => crypto.randomUUID();

export function WhoPart({
  people,
  onChange,
  canSearch,
  canAdd,
  errors,
  searchId,
  typing,
  onTyping,
  typingHeld,
  quickRoles,
  describedRoleIds,
  takesBusinesses = false,
}: WhoPartProps) {
  const roles = useQuery(picklistQuery(personRolePicklist));
  const describedAs = useDescribedAs(people.some((p) => p.unidentified));
  const roleOptions = (roles.data ?? []).filter((r) => r.isActive).map((r) => ({ id: r.id, label: r.label }));
  const [typingError, setTypingError] = useState<string>();
  const [issues, setIssues] = useState<Partial<Record<UnidentifiedField, string>>>({});
  const [said, setSaid] = useState('');
  const lastNameId = useId();
  const unidentifiedId = `${searchId}-unidentified`;
  const addButton = useRef<HTMLButtonElement>(null);
  // What was last typed in the name search, as a name term (never an identifier): the new person starts from it.
  const lastTyped = useRef('');
  // The search box is emptied once a new person is added from what was typed in it, so nothing is left there unpicked.
  // Text typed there since, for somebody else, stays.
  const startedFrom = useRef('');
  const [searchEmptied, setSearchEmptied] = useState(0);
  const searchText = () => (document.getElementById(searchId) as HTMLInputElement | null)?.value.trim() ?? '';

  const add = (person: StagedPerson) => {
    onChange([...people, person]);
    setSaid(`${person.label} added. Choose their role.`);
    focusWhenPresent(() => document.getElementById(`${searchId}-role-${person.ref}`));
  };
  const change = (ref: string, with_: Partial<StagedPerson>) =>
    onChange(people.map((p) => (p.ref === ref ? { ...p, ...with_ } : p)));

  const open = (next: TypedPerson) => {
    // Not an identifier typed in the box: the new person is not started from one (`lastTyped` holds name terms only).
    if (next.ref === undefined)
      startedFrom.current = next.kind !== 'unidentified' && lastTyped.current ? searchText() : '';
    onTyping(next);
    setTypingError(undefined);
    setIssues({});
    focusWhenPresent(() =>
      document.getElementById(next.kind === 'unidentified' ? fieldId(unidentifiedId, 'ageLow') : lastNameId),
    );
  };
  const close = () => {
    onTyping(undefined);
    setTypingError(undefined);
    setIssues({});
  };
  const setPerson = (field: keyof NewPerson) => (value: string) => {
    if (typing && typing.kind !== 'unidentified') onTyping({ ...typing, values: { ...typing.values, [field]: value } });
  };

  // Enter in one of the new person's fields adds the person; it must not reach the page's form, whose Enter saves.
  const onEnter = (e: { key: string; preventDefault: () => void }) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addTyped();
  };
  // A field that handles keys keeps the rest from the page unless it passes them on: Save and Ctrl+K work from here too.
  const onPersonKey = (e: Parameters<typeof onEnter>[0] & { continuePropagation: () => void }) =>
    e.key === 'Enter' ? onEnter(e) : e.continuePropagation();
  const addTyped = () => {
    if (!typing) return;
    const { ref } = typing;
    if (typing.kind !== 'unidentified' && !typing.values.lastName.trim()) {
      setTypingError(typing.kind === 'person' ? 'Enter the last name.' : 'Enter the name of the business.');
      focusWhenPresent(() => document.getElementById(lastNameId));
      return;
    }
    if (typing.kind === 'unidentified') {
      const found = unidentifiedIssues(typing.values);
      setIssues(found);
      const first = Object.keys(found)[0];
      if (first) {
        focusWhenPresent(() => document.getElementById(fieldId(unidentifiedId, first)));
        return;
      }
    }
    const now =
      typing.kind !== 'unidentified'
        ? {
            label: newPersonLabel(typing.values),
            fresh: typing.values,
            ...(typing.kind === 'organization' && { organization: true }),
          }
        : {
            label: people.find((p) => p.ref === ref)?.label ?? unidentifiedLabel(people),
            unidentified: typing.values,
          };
    if (ref !== undefined && people.some((p) => p.ref === ref)) {
      onChange(changePerson(people, ref, now));
      setSaid(`${now.label} changed.`);
      focusWhenPresent(() => document.getElementById(`${searchId}-change-${ref}`));
    } else {
      add({ ref: newRef(), ...now, roleIds: [], differentFromRefs: [] });
      // Emptied only for the person searched for: the box as it was, and the last name still beginning as it did.
      const { lastName } = splitTyped(startedFrom.current);
      const searchedFor =
        typing.kind !== 'unidentified' &&
        typing.values.lastName.trim().toLowerCase().startsWith(lastName.toLowerCase());
      if (searchedFor && startedFrom.current && searchText() === startedFrom.current) {
        lastTyped.current = '';
        setSearchEmptied((n) => n + 1);
      }
    }
    close();
  };

  return (
    <div className={own.who}>
      {people.length > 0 && (
        <ul className={own.people}>
          {people.map((p) => {
            const left = roleOptions.filter((r) => !p.roleIds.includes(r.id));
            const wrong = errors.get(p.ref);
            const again: TypedPerson | undefined = p.nameId
              ? undefined
              : p.unidentified
                ? { kind: 'unidentified', ref: p.ref, values: p.unidentified }
                : p.fresh && { kind: p.organization ? 'organization' : 'person', ref: p.ref, values: p.fresh };
            return (
              <li key={p.ref} id={personEntryId(p.ref)} tabIndex={-1} className={own.person}>
                <div className={own.personName}>
                  <strong>{p.label}</strong>
                  <span className={own.quiet}>
                    {p.organization && 'business or organization, '}
                    {p.recordNumber !== undefined
                      ? `on file, #${p.recordNumber}`
                      : p.nameId
                        ? 'on file'
                        : p.unidentified
                          ? describedAs(p.unidentified) || 'nothing described yet'
                          : 'new'}
                  </span>
                </div>
                <ul className={own.roles} aria-label={`Roles of ${p.label}`}>
                  {p.roleIds.map((id) => (
                    <li key={id}>
                      <strong>{roleOptions.find((r) => r.id === id)?.label ?? 'Role'}</strong>
                      <Button
                        variant="quiet"
                        aria-label={`Take the role ${roleOptions.find((r) => r.id === id)?.label ?? ''} from ${p.label}`}
                        onPress={() => {
                          change(p.ref, { roleIds: p.roleIds.filter((r) => r !== id) });
                          focusWhenPresent(() => document.getElementById(`${searchId}-role-${p.ref}`));
                        }}
                      >
                        <X aria-hidden="true" />
                      </Button>
                    </li>
                  ))}
                </ul>
                {p.roleIds.length === 0 &&
                  quickRoles
                    ?.filter((q) => !(p.organization && q.personOnly))
                    .map((q) => (
                      <Button
                        key={q.label}
                        onPress={() => {
                          change(p.ref, { roleIds: q.roleIds });
                          focusWhenPresent(() => document.getElementById(`${searchId}-role-${p.ref}`));
                        }}
                      >
                        {q.label}
                        <span className="sr-only">: {p.label}</span>
                      </Button>
                    ))}
                {left.length > 0 && (
                  <SelectField
                    id={`${searchId}-role-${p.ref}`}
                    label={p.roleIds.length === 0 ? `Role of ${p.label}` : `Another role of ${p.label}`}
                    options={left}
                    selectedKey={null}
                    placeholder={p.roleIds.length === 0 ? 'Choose a role' : 'Add a role'}
                    onSelectionChange={(id) => change(p.ref, { roleIds: [...p.roleIds, id] })}
                    error={p.roleIds.length === 0 ? wrong?.join(' ') : undefined}
                  />
                )}
                {p.roleIds.length > 0 && wrong && <p className={own.entryError}>{wrong.join(' ')}</p>}
                {!p.unidentified &&
                  !p.organization &&
                  (p.describedAs !== undefined || p.roleIds.some((id) => describedRoleIds?.includes(id))) && (
                    <div className={own.description}>
                      <TextField
                        label="Description and clothing at the time"
                        placeholder="Height, build, hair; clothes, shoes, bag"
                        value={p.describedAs ?? ''}
                        onChange={(describedAs) => change(p.ref, { describedAs })}
                        multiline
                        rows={2}
                        maxLength={personLimits.description}
                      />
                    </div>
                  )}
                {again && canAdd && !typing && (
                  <Button id={`${searchId}-change-${p.ref}`} variant="quiet" onPress={() => open(again)}>
                    Change<span className="sr-only"> {p.label}</span>
                  </Button>
                )}
                <Button
                  variant="quiet"
                  onPress={() => {
                    if (typing?.ref === p.ref) close();
                    onChange(people.filter((x) => x.ref !== p.ref));
                    setSaid(`${p.label} taken off.`);
                    focusWhenPresent(() => document.getElementById(searchId) ?? addButton.current);
                  }}
                >
                  Take off<span className="sr-only"> {p.label}</span>
                </Button>
              </li>
            );
          })}
        </ul>
      )}
      {roles.error && <ProblemMessage error={roles.error} action="Could not load the roles" />}

      {canSearch ? (
        <NameSearch
          id={searchId}
          given={searchEmptied}
          label={searchLabel(people.length, takesBusinesses)}
          orBusiness={takesBusinesses}
          onChoose={(n) => {
            lastTyped.current = '';
            if (people.some((p) => p.nameId === n.id)) {
              setSaid(`${n.label} is on this report already. Give them another role above.`);
              return;
            }
            add({
              ref: newRef(),
              nameId: n.id,
              recordNumber: n.recordNumber,
              label: n.label,
              ...(n.dateOfBirth && { filedBirth: n.dateOfBirth }),
              filed: { lastName: n.lastName, firstName: n.firstName ?? '', middleName: n.middleName ?? '' },
              ...(n.nameType === 'Business' && { organization: true }),
              roleIds: [],
              differentFromRefs: [],
            });
          }}
          onTyped={(term) => {
            lastTyped.current = term;
          }}
        />
      ) : (
        <StatusMessage kind="info">Your roles don’t let you search the names on file.</StatusMessage>
      )}

      {canAdd && typing && (
        <fieldset className={own.newPerson}>
          <legend>
            {typing.ref !== undefined
              ? `Change ${people.find((p) => p.ref === typing.ref)?.label ?? 'this person'}`
              : typing.kind === 'person'
                ? 'A person not on file'
                : typing.kind === 'organization'
                  ? 'A business not on file'
                  : 'Somebody not identified'}
          </legend>
          {typingHeld && (
            <p id={typingHoldId} tabIndex={-1} className={own.entryError}>
              {typing.ref !== undefined
                ? `Nothing is saved yet: the change to ${typedThing(typing)} is not kept. Press “Keep the change” or “${dropLabel(typing)}”, and save again.`
                : `Nothing is saved yet: ${typedThing(typing)} is not on the report. Add ${typing.kind === 'organization' ? 'it' : 'them'}, or press “${dropLabel(typing)}”, and save again.`}
            </p>
          )}
          {typing.kind === 'organization' ? (
            <div className={own.newPersonFields}>
              <TextField
                id={lastNameId}
                label="Name of the business"
                onKeyDown={onPersonKey}
                value={typing.values.lastName}
                onChange={setPerson('lastName')}
                error={typingError}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
                isRequired
              />
              <TextField
                label="Phone"
                onKeyDown={onPersonKey}
                type="tel"
                inputMode="tel"
                value={typing.values.phone}
                onChange={setPerson('phone')}
                maxLength={30}
                autoComplete="off"
              />
            </div>
          ) : typing.kind === 'person' ? (
            <div className={own.newPersonFields}>
              <TextField
                id={lastNameId}
                label="Last name"
                onKeyDown={onPersonKey}
                value={typing.values.lastName}
                onChange={setPerson('lastName')}
                error={typingError}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
                isRequired
              />
              <TextField
                label="First name"
                onKeyDown={onPersonKey}
                value={typing.values.firstName}
                onChange={setPerson('firstName')}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
              />
              <TextField
                label="Middle name"
                onKeyDown={onPersonKey}
                value={typing.values.middleName}
                onChange={setPerson('middleName')}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
              />
              <TextField
                label="Date of birth"
                onKeyDown={onPersonKey}
                type="date"
                value={typing.values.dateOfBirth}
                onChange={setPerson('dateOfBirth')}
                autoComplete="off"
              />
              <TextField
                label="Phone"
                onKeyDown={onPersonKey}
                type="tel"
                inputMode="tel"
                value={typing.values.phone}
                onChange={setPerson('phone')}
                maxLength={30}
                autoComplete="off"
              />
            </div>
          ) : (
            // Enter in one of these must not reach the page's form either: caught here, but for the description's own lines.
            <div
              role="presentation"
              className={own.described}
              onKeyDownCapture={(e) => {
                if (e.key === 'Enter' && e.target instanceof HTMLInputElement) {
                  e.stopPropagation();
                  onEnter(e);
                }
              }}
            >
              <UnidentifiedFields
                formId={unidentifiedId}
                values={typing.values}
                issues={issues}
                onChange={(field) => (value) => {
                  onTyping({ ...typing, values: { ...typing.values, [field]: value } });
                  setIssues((i) => ({ ...i, [field]: undefined }));
                }}
                createdNumber={undefined}
                isReadOnly={false}
                roleField={null}
              />
            </div>
          )}
          <p className={own.quiet}>
            {typing.kind !== 'unidentified'
              ? 'Saved to the names on file when the report is saved. The rest is added on their record.'
              : 'Give what was seen of them. A name record marked unidentified is made when the report is saved.'}
          </p>
          <div className={own.newPersonActions}>
            <Button onPress={addTyped}>{typing.ref !== undefined ? 'Keep the change' : 'Add to the report'}</Button>
            <Button
              variant="quiet"
              onPress={() => {
                const ref = typing.ref;
                close();
                focusWhenPresent(() => document.getElementById(`${searchId}-change-${ref ?? ''}`) ?? addButton.current);
              }}
            >
              {dropLabel(typing)}
            </Button>
          </div>
        </fieldset>
      )}
      {canAdd && !typing && (
        <div className={own.newPersonActions}>
          <Button
            ref={addButton}
            onPress={() => open({ kind: 'person', values: { ...emptyPerson, ...splitTyped(lastTyped.current) } })}
          >
            <UserPlus aria-hidden="true" />
            Add a person who is not on file
          </Button>
          {takesBusinesses && (
            <Button
              variant="quiet"
              onPress={() =>
                open({ kind: 'organization', values: { ...emptyPerson, lastName: lastTyped.current.trim() } })
              }
            >
              <Store aria-hidden="true" />
              Add a business
            </Button>
          )}
          <Button variant="quiet" onPress={() => open({ kind: 'unidentified', values: emptyUnidentified })}>
            <UserRoundX aria-hidden="true" />
            Add somebody not identified
          </Button>
        </div>
      )}
      <p role="status" className="sr-only">
        {said}
      </p>
    </div>
  );
}

/** How somebody not identified was described, in the words of the lists their fields were chosen from. */
function useDescribedAs(enabled: boolean) {
  const [sexes, races, ethnicities, hair, eyes] = [
    useQuery({ ...picklistQuery(NamePicklists.sex), enabled }),
    useQuery({ ...picklistQuery(NamePicklists.race), enabled }),
    useQuery({ ...picklistQuery(NamePicklists.ethnicity), enabled }),
    useQuery({ ...picklistQuery(NamePicklists.hairColor), enabled }),
    useQuery({ ...picklistQuery(NamePicklists.eyeColor), enabled }),
  ].map((q) => q.data);
  const word = (items: typeof sexes, id: string) => items?.find((i) => i.id === id)?.label;
  return (v: UnidentifiedValues) => {
    const colored = (label: string | undefined, of: string) => label && `${label.toLowerCase()} ${of}`;
    return [
      word(sexes, v.sexId),
      word(races, v.raceId),
      word(ethnicities, v.ethnicityId),
      heightText(heightInches(v.height)),
      v.weightLbs.trim() && `${v.weightLbs.trim()} lb`,
      colored(word(hair, v.hairColorId), 'hair'),
      colored(word(eyes, v.eyeColorId), 'eyes'),
      rowDetailsText(v),
    ]
      .filter(Boolean)
      .join(', ');
  };
}

/** The button that puts what is typed away: nothing of it reaches the report. */
const dropLabel = (typing: TypedPerson) => (typing.ref !== undefined ? 'Leave it as it was' : 'Don’t add');

const typedThing = (typing: TypedPerson) => (typing.kind === 'organization' ? 'this business' : 'this person');

/** The name search's label: the page names it too, where text in it was not chosen. */
export const searchLabel = (people: number, takesBusinesses: boolean) =>
  `Find ${people === 0 ? 'a' : 'another'} person${takesBusinesses ? ' or business' : ''} on file`;

/** "Doe, Jane" or "Doe" as typed in the search: the parts of a new person's name. */
export function splitTyped(term: string): Pick<NewPerson, 'lastName' | 'firstName'> {
  const [last = '', first = ''] = term.split(',').map((s) => s.trim());
  return { lastName: last, firstName: first };
}
