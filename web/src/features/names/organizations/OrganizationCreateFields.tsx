// A new organization's own parts of the create form (roadmap 1.13 PR 5a; D2, D3, D7, D8, D18): its type, asked first,
// its premises (the address where it operates, its primary location) and its identifiers. Each is checked by the server
// again; what the agency requires (OrganizationRequiredFields) is marked here and refused there.
import { useController, useFieldArray, useWatch, type Control } from 'react-hook-form';
import { useQuery } from '@tanstack/react-query';
import { Plus, Trash2 } from 'lucide-react';
import { useAgencySettings } from '../../../api/agency';
import { isProblem, ProblemCodes } from '../../../api/problems';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { LocationPicker } from '../../../components/LocationPicker';
import { SelectField, TextField } from '../../../components/fields';
import { fieldId } from '../../../components/form';
import { picklistQuery } from '../api';
import { Card, formId } from '../nameFields';
import {
  emptyIdentifier,
  identifierErrors,
  identifierMaxLength,
  issuingAuthorityMaxLength,
  maxIdentifiers,
  nameFormLabels,
  type NameFormValues,
} from '../nameForm';
import { refusedIdentifierType } from '../profile/profileDialogs';
import { organizationTypeHelp, useOrganizationTypes } from './organizationTypes';
import styles from './organizations.module.css';

/** The organization's type, first on the form (D2). Its labels are the server's (organizationTypes.ts). */
export function OrganizationTypeField({
  control,
  isRequired,
}: {
  control: Control<NameFormValues>;
  isRequired: boolean;
}) {
  const { types, error } = useOrganizationTypes();
  const { field, fieldState } = useController({ name: 'organizationType', control });
  return (
    <SelectField
      id={fieldId(formId, 'organizationType')}
      label={nameFormLabels.organizationType}
      help={organizationTypeHelp}
      isRequired={isRequired}
      placeholder="Choose…"
      options={[
        ...(isRequired ? [] : [{ id: '', label: 'Not recorded' }]),
        ...types.map((t) => ({ id: t.code, label: t.label })),
      ]}
      selectedKey={field.value as string}
      onSelectionChange={(code) => {
        field.onChange(code);
        field.onBlur();
      }}
      description={isRequired ? undefined : typesError(error)}
      error={fieldState.error?.message ?? (isRequired ? typesError(error) : undefined)}
    />
  );
}

/**
 * Why the type list is missing. The list needs name.read, so a role that may create names without reading them (the
 * create screen serves one, guards.ts) cannot choose a type, and the server refuses its organizations where the agency
 * requires one: it is told so, not that the list failed.
 */
function typesError(error: unknown): string | undefined {
  if (!error) return undefined;
  return isProblem(error, ProblemCodes.forbidden)
    ? 'Your role cannot read the organization types, so it cannot choose one. Ask an administrator.'
    : 'Could not load the organization types.';
}

/** Where it operates (D7): written as its primary location, chosen from the location index or added there. */
export function PremisesCard({ control, isRequired }: { control: Control<NameFormValues>; isRequired: boolean }) {
  const user = useCurrentUser();
  const { data: settings } = useAgencySettings();
  const { field, fieldState } = useController({ name: 'premisesLocationId', control });
  const canRead = hasPermission(user, Permissions.locationRead);
  return (
    <Card id="name-premises" title="Premises">
      <div className={styles.premises}>
        <LocationPicker
          id={fieldId(formId, 'premisesLocationId')}
          label={nameFormLabels.premisesLocationId}
          isRequired={isRequired}
          value={field.value || null}
          onChange={(locationId) => {
            field.onChange(locationId ?? '');
            field.onBlur();
          }}
          canRead={canRead}
          canCreate={canRead && hasPermission(user, Permissions.locationWrite)}
          canReadPicklists={hasPermission(user, Permissions.picklistRead)}
          agencyState={settings?.state ?? ''}
          error={fieldState.error?.message}
        />
      </div>
      <p className={styles.suggestion}>
        The address where it operates. It becomes the organization’s primary address, and an organization of the same
        name at the same premises is a strong match.
      </p>
    </Card>
  );
}

/**
 * Its tax, permit and license numbers (D8), sent with the create so the search before create can weigh them (D9). The
 * types a person holds, and the Social Security type, are left out, as the server refuses them on an organization.
 */
export function IdentifiersCard({ control, showErrors }: { control: Control<NameFormValues>; showErrors: boolean }) {
  const { fields, append, remove } = useFieldArray({ name: 'identifiers', control });
  const rows = useWatch({ name: 'identifiers', control });
  const errors = showErrors ? identifierErrors(rows ?? []) : [];
  const { data: types, error: typesError } = useQuery(picklistQuery('NameIdentifierType'));
  const options = (types ?? [])
    .filter((i) => !refusedIdentifierType(false)(i))
    .map((i) => ({ id: i.id, label: i.label }));
  return (
    <Card id="name-identifiers" title="Identifiers">
      <p className={styles.suggestion} id={fieldId(formId, 'identifiers')} tabIndex={-1}>
        A federal employer number, state taxpayer number, sales tax permit or a license. Never a Social Security number,
        even when an owner uses theirs for the business.
      </p>
      {fields.length > 0 && (
        <ol className={styles.identifiers} aria-label="Identifiers">
          {fields.map((f, index) => (
            <IdentifierRow
              key={f.id}
              index={index}
              control={control}
              options={options}
              optionsFailed={Boolean(typesError)}
              errors={errors[index] ?? {}}
              onRemove={() => remove(index)}
            />
          ))}
        </ol>
      )}
      {fields.length < maxIdentifiers && (
        <div className={styles.cardActions}>
          <Button variant="secondary" onPress={() => append(emptyIdentifier(), { shouldFocus: false })}>
            <Plus aria-hidden="true" />
            Add an identifier
          </Button>
        </div>
      )}
    </Card>
  );
}

function IdentifierRow({
  index,
  control,
  options,
  optionsFailed,
  errors,
  onRemove,
}: {
  index: number;
  control: Control<NameFormValues>;
  options: { id: string; label: string }[];
  optionsFailed: boolean;
  errors: Partial<Record<'identifierTypeId' | 'value' | 'issuingAuthority', string>>;
  onRemove: () => void;
}) {
  const type = useController({ name: `identifiers.${index}.identifierTypeId`, control });
  const value = useController({ name: `identifiers.${index}.value`, control });
  const issuer = useController({ name: `identifiers.${index}.issuingAuthority`, control });
  const n = index + 1;
  return (
    <li className={styles.identifierRow}>
      <SelectField
        label={`Identifier ${n} type`}
        placeholder="Choose…"
        options={options}
        selectedKey={type.field.value}
        onSelectionChange={(id) => {
          type.field.onChange(id);
          type.field.onBlur();
        }}
        error={errors.identifierTypeId ?? (optionsFailed ? 'Could not load this list.' : undefined)}
      />
      <TextField
        label={`Identifier ${n} number`}
        value={value.field.value}
        onChange={value.field.onChange}
        onBlur={value.field.onBlur}
        maxLength={identifierMaxLength}
        error={errors.value}
        mono
        autoComplete="off"
        autoCapitalize="characters"
        spellCheck={false}
      />
      <TextField
        label={`Identifier ${n} issued by`}
        value={issuer.field.value}
        onChange={issuer.field.onChange}
        onBlur={issuer.field.onBlur}
        maxLength={issuingAuthorityMaxLength}
        error={errors.issuingAuthority}
        help="The state or licensing body that issued it."
      />
      <Button variant="quiet" onPress={onRemove} aria-label={`Remove identifier ${n}`}>
        <Trash2 aria-hidden="true" />
        Remove
      </Button>
    </li>
  );
}
