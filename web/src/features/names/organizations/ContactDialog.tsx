// Adds or corrects one contact of an organization (roadmap 1.13 PR 5b; D11, D12): another name of the index, a person or
// an organization, found by a name search first; a person who is not there is created with the "New name" dialog the
// report screens use, and linked in the same flow. The roles offered are the server's, with its labels, limited to the
// ones the organization's type may hold (D12). The screen checks what it can; the server checks again and decides, and
// its validation errors land on the fields they name.
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { useQuery } from '@tanstack/react-query';
import { UserPlus } from 'lucide-react';
import { Button } from '../../../components/Button';
import { FormDialog } from '../../../components/FormDialog';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { SelectField, TextField } from '../../../components/fields';
import { NewNameDialog } from '../../arrests/NewNameDialog';
import { NamePicker, type ChosenName } from '../../vehicles/NamePicker';
import type { Name } from '../api';
import { calendarDate } from '../nameDisplay';
import { fieldErrors, type Errors } from '../profile/profileDialogs';
import { contactRolesQuery, personText, roleAllowed, saveContact, type OrganizationPerson } from './peopleApi';
import names from '../names.module.css';

/** The after-hours phone's longest text (NameOrganizationContact on the server). */
export const contactPhoneMax = 30;

export interface ContactValues {
  role: string;
  fromDate: string;
  toDate: string;
  phone: string;
}

/** What the screen checks before sending (the server checks again and decides). */
export function checkContact(v: ContactValues, chosen: boolean, today: string): Errors {
  const errors: Errors = {};
  if (!chosen) errors.contactNameId = 'Choose the contact from the name index, or add a new person.';
  if (!v.role) errors.role = 'Choose the role.';
  if (v.fromDate && v.fromDate > today) errors.fromDate = 'The start date cannot be after today.';
  if (v.toDate && v.toDate > today) errors.toDate = 'The end date cannot be after today.';
  if (!errors.toDate && v.fromDate && v.toDate && v.toDate < v.fromDate)
    errors.toDate = 'The end date cannot be before the start date.';
  if (v.phone.trim().length > contactPhoneMax) errors.phone = `At most ${contactPhoneMax} characters.`;
  return errors;
}

export function ContactDialog({
  organization,
  item,
  today,
  onActivity,
  onCancel,
  onSaved,
}: {
  organization: Name;
  /** The row to correct, or none to add one. */
  item?: OrganizationPerson | undefined;
  today: string;
  onActivity: () => void;
  onCancel: () => void;
  /** Saved: what to say. */
  onSaved: (text: string) => Promise<void> | void;
}) {
  const { data: roles, error: rolesError } = useQuery(contactRolesQuery);
  const correcting = item?.contactItemId != null;
  const [chosen, setChosen] = useState<ChosenName | undefined>(
    item ? { id: item.nameId, label: personText(item), recordNumber: item.recordNumber } : undefined,
  );
  const [values, setValues] = useState<ContactValues>({
    role: item?.role ?? '',
    fromDate: calendarDate(item?.fromDate) ?? '',
    toDate: calendarDate(item?.toDate) ?? '',
    phone: item?.phone ?? '',
  });
  const [errors, setErrors] = useState<Errors>({});
  const [problem, setProblem] = useState<unknown>();
  const [sending, setSending] = useState(false);
  const [creating, setCreating] = useState(false);
  const formRef = useRef<HTMLFormElement>(null);
  // The dialog opens to ask for the contact: its first field takes the focus (the dialog pattern).
  useEffect(() => {
    if (!creating) formRef.current?.querySelector<HTMLElement>('input, textarea, button:not([data-info-tip])')?.focus();
  }, [creating]);

  const set = (change: Partial<ContactValues>) => {
    onActivity();
    setValues((v) => ({ ...v, ...change }));
  };
  // The roles this organization's type may hold (D12), and a stored role kept so a correction can show it.
  const offered = (roles ?? []).filter((r) => roleAllowed(r, organization.organizationType) || r.code === item?.role);
  const buildingOnly = (roles ?? []).some((r) => !roleAllowed(r, organization.organizationType));

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (sending) return;
    const found = checkContact(values, chosen !== undefined, today);
    setErrors(found);
    if (Object.keys(found).length > 0 || !chosen) {
      formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
      return;
    }
    setProblem(undefined);
    setSending(true);
    onActivity();
    try {
      await saveContact(organization.id, correcting ? (item?.contactItemId ?? undefined) : undefined, {
        contactNameId: chosen.id,
        role: values.role,
        fromDate: values.fromDate || null,
        toDate: values.toDate || null,
        phone: values.phone.trim() || null,
      });
      const role = offered.find((r) => r.code === values.role)?.label ?? values.role;
      await onSaved(`${chosen.label} ${correcting ? 'corrected' : 'added'} as ${role.toLowerCase()}.`);
    } catch (e) {
      const { fields, rest } = fieldErrors(e);
      setErrors(fields);
      if (rest) setProblem(e);
    } finally {
      setSending(false);
    }
  };

  // A person not in the index: the "New name" dialog searches first, then creates, and answers the person chosen.
  if (creating)
    return (
      <NewNameDialog
        typed=""
        onCancel={() => setCreating(false)}
        onChosen={(person) => {
          onActivity();
          setChosen({ id: person.id, label: person.label });
          setErrors((e) => ({ ...e, contactNameId: undefined }));
          setCreating(false);
        }}
      />
    );

  return (
    <FormDialog isOpen title={correcting ? 'Correct the contact' : 'Add a contact'} onCancel={onCancel}>
      <form ref={formRef} onSubmit={(e) => void submit(e)} noValidate className={names.dialogForm}>
        {problem !== undefined && (
          <ProblemMessage error={problem} action={`Could not ${correcting ? 'correct' : 'add'} the contact`} />
        )}
        {rolesError ? <ProblemMessage error={rolesError} action="Could not read the contact roles" /> : null}
        <NamePicker
          id="organization-contact-name"
          label="Contact"
          isRequired
          value={chosen}
          onChange={(next) => {
            onActivity();
            setChosen(next);
          }}
          removeLabel="Choose someone else"
          error={errors.contactNameId}
        />
        {!chosen && (
          <p className={names.chosenLine}>
            <span className={names.muted}>Not in the name index?</span>
            <Button variant="quiet" onPress={() => setCreating(true)}>
              <UserPlus aria-hidden="true" />
              Add a new person
            </Button>
          </p>
        )}
        <SelectField
          label="Role"
          isRequired
          placeholder={roles ? 'Choose…' : 'Loading…'}
          options={offered.map((r) => ({ id: r.code, label: r.label }))}
          selectedKey={values.role || undefined}
          onSelectionChange={(role) => set({ role })}
          help={
            buildingOnly
              ? 'Who to call about the building. A religious organization, club or association, school, other or unclassified organization holds building contacts only: its members, staff or students are never listed here.'
              : 'Who runs the organization, or whom to call about it or its premises.'
          }
          error={errors.role}
        />
        <TextField
          label="After-hours phone"
          type="tel"
          inputMode="tel"
          value={values.phone}
          onChange={(phone) => set({ phone })}
          maxLength={contactPhoneMax}
          description="Only when it differs from the contact’s own number."
          error={errors.phone}
        />
        <TextField
          label="Holds the role from"
          type="date"
          value={values.fromDate}
          onChange={(fromDate) => set({ fromDate })}
          error={errors.fromDate}
        />
        <TextField
          label="Until"
          type="date"
          value={values.toDate}
          onChange={(toDate) => set({ toDate })}
          description="Leave empty while it is current."
          error={errors.toDate}
        />
        <div className={names.dialogActions}>
          <Button variant="quiet" onPress={onCancel}>
            Cancel
          </Button>
          <Button variant="primary" type="submit" isDisabled={sending || !roles}>
            {sending ? 'Saving…' : correcting ? 'Save correction' : 'Add contact'}
          </Button>
        </div>
      </form>
    </FormDialog>
  );
}
