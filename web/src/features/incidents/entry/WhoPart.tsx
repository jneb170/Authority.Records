// "Who" on an entry page (roadmap 4.13, entry by type, E8 and E9): the people of the report, kept on the page until the
// one save. A person on file is found by the name search; one who is not is typed in here, and becomes a name record only
// when the report is saved (the New name dialog saves at once, so it has no place on this page). Each holds one role or
// more from the agency's list.
import { useId, useRef, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { UserPlus, X } from 'lucide-react';
import { picklistQuery } from '../../../api/lookups';
import { Button } from '../../../components/Button';
import { SelectField, TextField } from '../../../components/fields';
import { focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { NameSearch } from '../../arrests/ArresteePicker';
import { personRolePicklist } from '../people';
import { emptyPerson, newPersonLabel, type NewPerson, type StagedPerson } from './startRequest';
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
  /** The server's refusals of an entry, by its place in the list. */
  errors: ReadonlyMap<number, string[]>;
  searchId: string;
}

const newRef = () => crypto.randomUUID();

export function WhoPart({ people, onChange, canSearch, canAdd, errors, searchId }: WhoPartProps) {
  const roles = useQuery(picklistQuery(personRolePicklist));
  const roleOptions = (roles.data ?? []).filter((r) => r.isActive).map((r) => ({ id: r.id, label: r.label }));
  const [typing, setTyping] = useState<NewPerson>();
  const [typingError, setTypingError] = useState<string>();
  const [said, setSaid] = useState('');
  const lastNameId = useId();
  const addButton = useRef<HTMLButtonElement>(null);
  // What was last typed in the name search, as a name term (never an identifier): the new person starts from it.
  const lastTyped = useRef('');

  const add = (person: StagedPerson) => {
    onChange([...people, person]);
    setSaid(`${person.label} added. Choose their role.`);
    focusWhenPresent(() => document.getElementById(`${searchId}-role-${person.ref}`));
  };
  const change = (ref: string, with_: Partial<StagedPerson>) =>
    onChange(people.map((p) => (p.ref === ref ? { ...p, ...with_ } : p)));

  // Enter in one of the new person's fields adds the person; it must not reach the page's form, whose Enter saves.
  const onEnter = (e: { key: string; preventDefault: () => void }) => {
    if (e.key !== 'Enter') return;
    e.preventDefault();
    addTyped();
  };
  const addTyped = () => {
    if (!typing) return;
    if (!typing.lastName.trim()) {
      setTypingError('Enter the last name.');
      return;
    }
    add({ ref: newRef(), label: newPersonLabel(typing), fresh: typing, roleIds: [], differentFromRefs: [] });
    setTyping(undefined);
    setTypingError(undefined);
  };

  return (
    <div className={own.who}>
      {people.length > 0 && (
        <ul className={own.people}>
          {people.map((p, at) => {
            const left = roleOptions.filter((r) => !p.roleIds.includes(r.id));
            return (
              <li key={p.ref} className={own.person}>
                <div className={own.personName}>
                  <strong>{p.label}</strong>
                  <span className={own.quiet}>
                    {p.recordNumber !== undefined ? `on file, #${p.recordNumber}` : p.nameId ? 'on file' : 'new'}
                  </span>
                </div>
                <ul className={own.roles} aria-label={`Roles of ${p.label}`}>
                  {p.roleIds.map((id) => (
                    <li key={id}>
                      <strong>{roleOptions.find((r) => r.id === id)?.label ?? 'Role'}</strong>
                      <Button
                        variant="quiet"
                        aria-label={`Take the role ${roleOptions.find((r) => r.id === id)?.label ?? ''} from ${p.label}`}
                        onPress={() => change(p.ref, { roleIds: p.roleIds.filter((r) => r !== id) })}
                      >
                        <X aria-hidden="true" />
                      </Button>
                    </li>
                  ))}
                </ul>
                {left.length > 0 && (
                  <SelectField
                    id={`${searchId}-role-${p.ref}`}
                    label={p.roleIds.length === 0 ? `Role of ${p.label}` : `Another role of ${p.label}`}
                    options={left}
                    selectedKey={null}
                    placeholder={p.roleIds.length === 0 ? 'Choose a role' : 'Add a role'}
                    onSelectionChange={(id) => change(p.ref, { roleIds: [...p.roleIds, id] })}
                    error={p.roleIds.length === 0 ? errors.get(at)?.join(' ') : undefined}
                  />
                )}
                {p.roleIds.length > 0 && errors.get(at) && (
                  <p className={own.entryError}>{errors.get(at)?.join(' ')}</p>
                )}
                <Button
                  variant="quiet"
                  onPress={() => {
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
          label={people.length === 0 ? 'Find a person on file' : 'Find another person on file'}
          onChoose={(n) => {
            if (people.some((p) => p.nameId === n.id)) {
              setSaid(`${n.label} is on this report already. Give them another role above.`);
              return;
            }
            add({
              ref: newRef(),
              nameId: n.id,
              recordNumber: n.recordNumber,
              label: n.label,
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

      {canAdd &&
        (typing ? (
          <fieldset className={own.newPerson}>
            <legend>A person not on file</legend>
            <div className={own.newPersonFields}>
              <TextField
                id={lastNameId}
                label="Last name"
                onKeyDown={onEnter}
                value={typing.lastName}
                onChange={(lastName) => setTyping({ ...typing, lastName })}
                error={typingError}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
                isRequired
              />
              <TextField
                label="First name"
                onKeyDown={onEnter}
                value={typing.firstName}
                onChange={(firstName) => setTyping({ ...typing, firstName })}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
              />
              <TextField
                label="Middle name"
                onKeyDown={onEnter}
                value={typing.middleName}
                onChange={(middleName) => setTyping({ ...typing, middleName })}
                maxLength={nameMax}
                autoComplete="off"
                autoCapitalize="words"
                spellCheck={false}
              />
              <TextField
                label="Date of birth"
                onKeyDown={onEnter}
                type="date"
                value={typing.dateOfBirth}
                onChange={(dateOfBirth) => setTyping({ ...typing, dateOfBirth })}
                autoComplete="off"
              />
              <TextField
                label="Phone"
                onKeyDown={onEnter}
                type="tel"
                inputMode="tel"
                value={typing.phone}
                onChange={(phone) => setTyping({ ...typing, phone })}
                maxLength={30}
                autoComplete="off"
              />
            </div>
            <p className={own.quiet}>
              Saved to the names on file when the report is saved. The rest is added on their record.
            </p>
            <div className={own.newPersonActions}>
              <Button onPress={addTyped}>Add to the report</Button>
              <Button
                variant="quiet"
                onPress={() => {
                  setTyping(undefined);
                  setTypingError(undefined);
                  focusWhenPresent(() => addButton.current);
                }}
              >
                Don’t add
              </Button>
            </div>
          </fieldset>
        ) : (
          <Button
            ref={addButton}
            onPress={() => {
              setTyping({ ...emptyPerson, ...splitTyped(lastTyped.current) });
              focusWhenPresent(() => document.getElementById(lastNameId));
            }}
          >
            <UserPlus aria-hidden="true" />
            Add a person who is not on file
          </Button>
        ))}
      <p role="status" className="sr-only">
        {said}
      </p>
    </div>
  );
}

/** "Doe, Jane" or "Doe" as typed in the search: the parts of a new person's name. */
export function splitTyped(term: string): Pick<NewPerson, 'lastName' | 'firstName'> {
  const [last = '', first = ''] = term.split(',').map((s) => s.trim());
  return { lastName: last, firstName: first };
}
