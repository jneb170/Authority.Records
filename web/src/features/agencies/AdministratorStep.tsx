// The setup's step for the agency's first administrator (roadmap 1.5 PR 9): their name, the e-mail address they sign in with,
// and any role besides Admin. The account is made with the agency, by the rules of the Users page, with a temporary password
// the last page shows once. It may be left for later: then the Users page adds them, as before this step.
import { useController, useWatch, type UseFormReturn } from 'react-hook-form';
import { CheckboxField } from '../../components/fields';
import { FormTextField, fieldId } from '../../components/form';
import { temporaryPasswordDays } from '../../components/TemporaryPassword';
import { limits } from '../users/userForm';
import type { SetupDefaults } from './api';
import {
  administratorRoleNames,
  formId,
  otherAdministratorRoles,
  type SetupFieldName,
  type SetupValues,
} from './setupForm';
import styles from './agencies.module.css';

export function AdministratorStep({
  defaults,
  form,
  labels,
}: {
  defaults: SetupDefaults;
  form: UseFormReturn<SetupValues>;
  labels: Record<SetupFieldName, string>;
}) {
  const { control, clearErrors } = form;
  const add = useController({ name: 'addAdministrator', control });
  const roles = useController({ name: 'roles', control });
  const chosen = roles.field.value;
  // By the names the roles were given on their step, and without those the agency starts without.
  const agencyRoles = useWatch({ control, name: 'agencyRoles' });
  const rolesError = roles.fieldState.error?.message;
  const rolesId = fieldId(formId, 'roles');
  return (
    <div className={styles.fields}>
      <p className={styles.muted}>
        The person who will manage the agency’s users, roles and settings. They sign in with their e-mail address and a
        temporary password, shown once when the agency is set up, and must change it at first sign-in, within{' '}
        {temporaryPasswordDays} days.
      </p>
      <CheckboxField
        id={fieldId(formId, 'addAdministrator')}
        label={labels.addAdministrator}
        description={
          add.field.value
            ? undefined
            : 'You can add them on the Users page once the agency is set up: you are a member of it.'
        }
        isSelected={add.field.value}
        onChange={(selected) => {
          add.field.onChange(selected);
          // Nothing about them is asked any more, so nothing about them is wrong.
          if (!selected) clearErrors(['firstName', 'lastName', 'email', 'roles']);
        }}
        onBlur={add.field.onBlur}
      />
      {add.field.value && (
        <>
          <div className={styles.fieldRow}>
            <FormTextField
              formId={formId}
              name="firstName"
              control={control}
              label={labels.firstName}
              isRequired
              maxLength={limits.name}
              autoComplete="off"
            />
            <FormTextField
              formId={formId}
              name="lastName"
              control={control}
              label={labels.lastName}
              isRequired
              maxLength={limits.name}
              autoComplete="off"
            />
          </div>
          <FormTextField
            formId={formId}
            name="email"
            control={control}
            label={labels.email}
            type="email"
            isRequired
            maxLength={limits.email}
            autoComplete="off"
            help="They sign in with it. No other account can have it."
          />
          <fieldset
            id={rolesId}
            tabIndex={-1}
            className={styles.group}
            aria-describedby={rolesError ? `${rolesId}-error` : undefined}
          >
            <legend>{labels.roles}</legend>
            <p className={styles.roles}>{administratorRoleNames(defaults, { agencyRoles, roles: chosen })}</p>
            <details>
              <summary>Give other roles too</summary>
              <div className={styles.checks}>
                {otherAdministratorRoles(defaults, agencyRoles).map(({ role, name }) => (
                  <CheckboxField
                    key={role}
                    label={name}
                    isSelected={chosen.includes(role)}
                    onChange={(selected) =>
                      roles.field.onChange(selected ? [...chosen, role] : chosen.filter((r) => r !== role))
                    }
                  />
                ))}
              </div>
            </details>
            {rolesError && (
              <p id={`${rolesId}-error`} className={styles.fieldError}>
                {rolesError}
              </p>
            )}
          </fieldset>
        </>
      )}
    </div>
  );
}
