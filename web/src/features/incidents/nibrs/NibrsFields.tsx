// The NIBRS editors' controls, each over one of the server's code lists (forms.ts): a single value, a column of selects
// for an element that takes several (the next appears once the one above is filled, until a value that stands alone
// or the element's maximum), a set of boxes, and the person fields a victim and an offender share with the name link.
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link } from '@tanstack/react-router';
import { Building2, UserCheck, UserPlus, X } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../../api/problems';
import { Button } from '../../../components/Button';
import { CheckboxField, SelectField, TextField } from '../../../components/fields';
import { focusAfterDialog, focusWhenPresent } from '../../../components/focusAfterDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { NameSearch } from '../../arrests/ArresteePicker';
import { NewNameDialog } from '../../arrests/NewNameDialog';
import { BusinessPicker } from '../../names/profile/BusinessPicker';
import type { NibrsCodeList, NibrsCodeLists } from './api';
import {
  ageHint,
  boxOffered,
  setSlot,
  singleOptions,
  slotCount,
  slotOptions,
  toggleValue,
  type PersonForm,
} from './forms';
import type { ReportPersonChoice } from './reportPeople';
import { StandIn } from '../../../components/Value';
import styles from './nibrs.module.css';

/** A save the screen refuses itself: the entry changed or went since the editor opened (NibrsSection's check). */
export class ChangedMeanwhile extends Error {}

/**
 * An editor whose entry was removed meanwhile, moved to the top of its block (a refetch's doing): it says why, and where
 * the field being typed in took the focus with it, the warning takes it; focus elsewhere on the page stays where it is.
 */
export function RemovedMeanwhile({ what, children }: { what: string; children: ReactNode }) {
  const warningRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (document.activeElement === null || document.activeElement === document.body) warningRef.current?.focus();
  }, []);
  return (
    <>
      <div ref={warningRef} tabIndex={-1}>
        <StatusMessage kind="warning">
          This {what} was removed meanwhile. What you typed stays here to copy; it can no longer be saved.
        </StatusMessage>
      </div>
      {children}
    </>
  );
}

/**
 * A refused save: the validator's messages listed as it wrote them (the editors' fields are many and conditional, so
 * the messages, which name their field, are shown together), any other refusal by its code.
 */
export function SaveProblem({ error, action, onDismiss }: { error: unknown; action: string; onDismiss: () => void }) {
  if (error instanceof ChangedMeanwhile)
    return (
      <StatusMessage kind="error" title={action} dismissible onDismiss={onDismiss}>
        <p>{error.message}</p>
      </StatusMessage>
    );
  if (error instanceof ApiProblem && error.code === ProblemCodes.validation) {
    const messages = Object.values(error.problem.errors ?? {}).flat();
    return (
      <StatusMessage kind="error" title={action} dismissible onDismiss={onDismiss}>
        {messages.length > 0 ? (
          <ul>
            {messages.map((m, i) => (
              <li key={i}>{m}</li>
            ))}
          </ul>
        ) : (
          error.problem.detail && <p>{error.problem.detail}</p>
        )}
      </StatusMessage>
    );
  }
  return <ProblemMessage error={error} action={action} onDismiss={onDismiss} />;
}

/** One value of a list, "Not set" first; `keep` limits the values offered (the current one always stays). */
export function CodeSelect({
  id,
  label,
  list,
  value,
  onChange,
  keep,
  description,
  help,
}: {
  id: string;
  label: string;
  list: NibrsCodeList;
  value: string;
  onChange: (code: string) => void;
  keep?: (code: string) => boolean;
  description?: string;
  help?: string;
}) {
  return (
    <SelectField
      id={id}
      label={label}
      description={description}
      help={help}
      options={singleOptions(list, value, keep)}
      selectedKey={value}
      onSelectionChange={onChange}
    />
  );
}

/** A column of selects for an element that takes several values (DE 8A, 12, 31; DE 13 has its own, with "automatic"). */
export function SlotColumn({
  id,
  legend,
  list,
  values,
  onChange,
  allowed,
  description,
}: {
  id: string;
  legend: string;
  list: NibrsCodeList;
  values: string[];
  onChange: (values: string[]) => void;
  /** The values the offense or victim allows, when it limits them. */
  allowed?: readonly string[];
  description?: string;
}) {
  const count = slotCount(values, list);
  return (
    <fieldset className={styles.fieldset} id={id} tabIndex={-1}>
      <legend>{legend}</legend>
      {description && <p className={styles.muted}>{description}</p>}
      {Array.from({ length: count }, (_, i) => (
        <SelectField
          key={i}
          id={`${id}-${i}`}
          label={`Value ${i + 1}`}
          options={slotOptions(values, i, list, allowed)}
          selectedKey={values[i] ?? ''}
          onSelectionChange={(code) => onChange(setSlot(values, i, code, list))}
        />
      ))}
      {list.maxValues > 1 && <p className={styles.muted}>Up to {list.maxValues} values.</p>}
    </fieldset>
  );
}

/** A set of boxes for an element that takes several values (DE 8, DE 33). */
export function BoxSet({
  id,
  legend,
  list,
  values,
  onChange,
}: {
  id: string;
  legend: string;
  list: NibrsCodeList;
  values: string[];
  onChange: (values: string[]) => void;
}) {
  return (
    <fieldset className={styles.fieldset} id={id} tabIndex={-1}>
      <legend>{legend}</legend>
      <div className={styles.boxes}>
        {list.codes.map((c) => (
          <CheckboxField
            key={c.code}
            id={`${id}-${c.code}`}
            label={c.meaning}
            isSelected={values.includes(c.code)}
            isDisabled={!boxOffered(values, c.code, list)}
            onChange={(on) => onChange(toggleValue(values, c.code, on, list))}
          />
        ))}
        {/* A saved value the lists no longer hold stays on screen, and is kept unless cleared. */}
        {values
          .filter((v) => !list.codes.some((c) => c.code === v))
          .map((v) => (
            <CheckboxField
              key={v}
              id={`${id}-${v}`}
              label={`${v} (not in the current list)`}
              isSelected
              onChange={(on) => onChange(toggleValue(values, v, on, list))}
            />
          ))}
      </div>
      <p className={styles.muted}>
        Up to {list.maxValues} values.
        {list.standAlone.length > 0 &&
          ` ${list.standAlone.map((s) => list.codes.find((c) => c.code === s)?.meaning ?? s).join(' or ')} stands alone.`}
      </p>
    </fieldset>
  );
}

/**
 * The person in the name index a victim or offender is linked to: searching needs name.read, adding a new name
 * name.write. The save copies a newly linked name's age, sex, race and ethnicity into the blank fields, as of the
 * incident's date; without name.read the stored link is kept as it is and nothing is copied (the server's rule).
 */
export function NameLink({
  idPrefix,
  form,
  canSearch,
  canCreate,
  fromReport = [],
  onChange,
  onActivity,
}: {
  idPrefix: string;
  form: PersonForm;
  canSearch: boolean;
  canCreate: boolean;
  /** The report's own people who can be linked here (reportPersonChoices), offered before the name index search. */
  fromReport?: readonly ReportPersonChoice[];
  onChange: (name: { id: string; label: string } | null) => void;
  onActivity: () => void;
}) {
  const [creating, setCreating] = useState(false);
  const [typed, setTyped] = useState('');
  const searchId = `${idPrefix}-name-search`;
  if (form.nameWithheld)
    return (
      <div className={styles.block}>
        <p className={styles.chosen}>
          <span>Person in the name index:</span>
          <StandIn>{form.nameLabel ?? 'Name withheld'}</StandIn>
        </p>
        <p className={styles.muted}>
          A victim with a pseudonym is linked here. Their name is withheld from you, and only a user who may see it can
          change who is linked; saving keeps the link.
        </p>
      </div>
    );
  return (
    <div className={styles.block}>
      <p className={styles.chosen}>
        <span>Person in the name index:</span>
        {form.nameId ? (
          <>
            {canSearch ? (
              <Link to="/names/$nameId" params={{ nameId: form.nameId }}>
                {form.nameLabel ?? 'Linked name'}
              </Link>
            ) : (
              // Without name.read the name record would refuse: the name is shown, not linked (as the list does).
              <span>{form.nameLabel ?? 'Linked name'}</span>
            )}
            {canSearch && (
              <Button variant="quiet" onPress={() => onChange(null)}>
                <X aria-hidden="true" />
                Unlink <span className="sr-only">{form.nameLabel ?? 'the name'}</span>
              </Button>
            )}
          </>
        ) : (
          <span>none linked</span>
        )}
      </p>
      {canSearch ? (
        <>
          {/* Usability item 6, "Add from people": someone already on the report is one press away, before any search.
              The choice pressed leaves the list once linked, so the focus goes on to the search below it. */}
          {fromReport.length > 0 && (
            <fieldset className={styles.fieldset} id={`${idPrefix}-from-report`}>
              <legend>{form.nameId ? 'Or link someone else on this report' : 'Add from people on this report'}</legend>
              <div className={styles.actions}>
                {fromReport.map((p) => (
                  <Button
                    key={p.nameId}
                    onPress={() => {
                      onChange({ id: p.nameId, label: p.label });
                      focusWhenPresent(() => document.getElementById(searchId));
                    }}
                  >
                    <UserCheck aria-hidden="true" />
                    <span className="sr-only">Link</span> {p.label} ({p.detail})
                  </Button>
                ))}
              </div>
            </fieldset>
          )}
          <NameSearch
            id={searchId}
            label={form.nameId ? 'Link another person' : 'Link a person'}
            onActivity={onActivity}
            onTyped={setTyped}
            onChoose={(n) => onChange(n)}
          />
          {canCreate && (
            <div className={styles.actions}>
              <Button variant="quiet" onPress={() => setCreating(true)}>
                <UserPlus aria-hidden="true" />
                New name…
              </Button>
            </div>
          )}
          <p className={styles.muted}>
            Linking another person clears the age, sex, race and ethnicity here; on save, the person's record fills
            them, as of the incident date.
          </p>
        </>
      ) : (
        <p className={styles.muted}>Your role cannot read the name index, so the link cannot change here.</p>
      )}
      {creating && (
        <NewNameDialog
          typed={typed}
          onCancel={() => {
            setCreating(false);
            focusAfterDialog(() => document.getElementById(searchId));
          }}
          onChosen={(n) => {
            setCreating(false);
            onChange(n);
            focusAfterDialog(() => document.getElementById(searchId));
          }}
        />
      )}
    </div>
  );
}

/** An organization linked to a victim: what the link chooses and how it suggests the victim's type (roadmap 1.13, D17). */
export interface ChosenOrganization {
  id: string;
  label: string;
  organizationType?: string | null | undefined;
}

/**
 * The organization of the name index a business, financial institution, government, religious organization or other victim
 * is linked to (roadmap 1.13, D17): the report's own organizations first, then a search of the index's organizations, both
 * needing name.read. Nothing is copied from the organization into the segment. While the victim's type is not the user's
 * (`suggests`), linking one chooses the type its own type suggests (the editor's `withOrganization`).
 */
export function OrganizationLink({
  idPrefix,
  organizationId,
  organizationLabel,
  nameWithheld,
  canSearch,
  suggests,
  fromReport = [],
  onChange,
  onActivity,
}: {
  idPrefix: string;
  organizationId: string | null;
  organizationLabel: string | null;
  nameWithheld?: boolean | undefined;
  canSearch: boolean;
  /** The victim's type is still the form's, so linking an organization sets it. */
  suggests: boolean;
  /** The report's own organizations that can be linked here (reportPersonChoices with organizations). */
  fromReport?: readonly ReportPersonChoice[];
  onChange: (organization: ChosenOrganization | null) => void;
  onActivity: () => void;
}) {
  const searchId = `${idPrefix}-organization-search`;
  if (nameWithheld)
    return (
      <div className={styles.block}>
        <p className={styles.chosen}>
          <span>Organization in the name index:</span>
          <StandIn>{organizationLabel ?? 'Name withheld'}</StandIn>
        </p>
        <p className={styles.muted}>
          The victim linked here has a pseudonym. Its name is withheld from you, and only a user who may see it can
          change what is linked; saving keeps the link.
        </p>
      </div>
    );
  return (
    <div className={styles.block}>
      <p className={styles.chosen}>
        <span>Organization in the name index:</span>
        {organizationId ? (
          <>
            {canSearch ? (
              <Link className="standaloneLink" to="/names/$nameId" params={{ nameId: organizationId }}>
                {organizationLabel ?? 'Linked organization'}
              </Link>
            ) : (
              <span>{organizationLabel ?? 'Linked organization'}</span>
            )}
            {canSearch && (
              <Button variant="quiet" onPress={() => onChange(null)}>
                <X aria-hidden="true" />
                Unlink <span className="sr-only">{organizationLabel ?? 'the organization'}</span>
              </Button>
            )}
          </>
        ) : (
          <span>none linked</span>
        )}
      </p>
      {canSearch ? (
        <>
          {fromReport.length > 0 && (
            <fieldset className={styles.fieldset} id={`${idPrefix}-organization-from-report`}>
              <legend>
                {organizationId
                  ? 'Or link another organization on this report'
                  : 'Add from organizations on this report'}
              </legend>
              <div className={styles.actions}>
                {fromReport.map((p) => (
                  <Button
                    key={p.nameId}
                    onPress={() => {
                      onChange({ id: p.nameId, label: p.label, organizationType: p.organizationType });
                      focusWhenPresent(() => document.getElementById(searchId));
                    }}
                  >
                    <Building2 aria-hidden="true" />
                    <span className="sr-only">Link</span> {p.label} ({p.detail})
                  </Button>
                ))}
              </div>
            </fieldset>
          )}
          <BusinessPicker
            id={searchId}
            label={organizationId ? 'Link another organization' : 'Link an organization'}
            noun="organization"
            onActivity={onActivity}
            onChoose={(o) => onChange({ id: o.id, label: o.name, organizationType: o.organizationType })}
          />
          <p className={styles.muted}>
            Nothing is copied from the organization: a business or other organization victim has no age, sex, race or
            ethnicity.
            {suggests &&
              ' Linking one sets the type of victim its own type suggests; choose another type if it is wrong.'}
          </p>
        </>
      ) : (
        <p className={styles.muted}>Your role cannot read the name index, so the link cannot change here.</p>
      )}
    </div>
  );
}

/** Age, sex, race and ethnicity (DE 26 to 29 for a victim, DE 37 to 39A for an offender). */
export function PersonFields({
  idPrefix,
  form,
  lists,
  victim,
  onChange,
}: {
  idPrefix: string;
  form: PersonForm;
  lists: NibrsCodeLists;
  victim: boolean;
  onChange: (change: Partial<PersonForm>) => void;
}) {
  return (
    <div className={styles.fieldGrid}>
      <TextField
        id={`${idPrefix}-age`}
        label={victim ? 'Age (DE 26)' : 'Age (DE 37)'}
        value={form.age}
        onChange={(age) => onChange({ age })}
        // NibrsAge: two characters, or four for a range (the column's size).
        maxLength={4}
        mono
        help={ageHint(lists, victim)}
      />
      <CodeSelect
        id={`${idPrefix}-sex`}
        label="Sex"
        list={lists.sex}
        value={form.sex}
        onChange={(sex) => onChange({ sex })}
      />
      <CodeSelect
        id={`${idPrefix}-race`}
        label="Race"
        list={lists.race}
        value={form.race}
        onChange={(race) => onChange({ race })}
      />
      <CodeSelect
        id={`${idPrefix}-ethnicity`}
        label="Ethnicity"
        list={lists.ethnicity}
        value={form.ethnicity}
        onChange={(ethnicity) => onChange({ ethnicity })}
      />
    </div>
  );
}
