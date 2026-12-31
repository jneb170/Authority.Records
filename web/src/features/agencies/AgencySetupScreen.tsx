// The guided setup of a new agency (roadmap 1.26, Documents/specs/1.26-agency-configuration.md, "Front end"): the
// agency, then its time zone, clock and numbering with live previews, then its roles and its units (roadmap 1.3R PR 9,
// StructureSteps.tsx), then its first administrator (roadmap 1.5 PR 9, AdministratorStep.tsx), then a review of what setup stores and what the agency still has to add. It sends the same request
// as the Set up an agency form on the classic Agencies page (SetUpAgencyCommand, POST /api/v1/agencies), which names no
// administrator, so the catalog's checks for the chosen state apply unchanged. The administrator's temporary password is in
// this screen's state alone, and gone when it is left. Only a
// jurisdiction admin holds jurisdiction.agency-setup (routes.tsx); the server still decides.
import { Fragment, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useController, useForm, type Control, type FieldErrors } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useShownOnce } from '../../auth/activeAgency';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { ArrowLeft, ArrowRight, Building2, Check } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { SelectField } from '../../components/fields';
import { ErrorSummary, Form, FormTextField, applyServerErrors, fieldId, flatErrors } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { TemporaryPassword } from '../../components/TemporaryPassword';
import { formatInstant } from '../../time/zonedTime';
import { setUpAgency, setupDefaultsQuery, type SetUpResult, type SetupDefaults } from './api';
import { AdministratorStep } from './AdministratorStep';
import { RolesStep, UnitsStep } from './StructureSteps';
import {
  administratorRoleNames,
  fieldOf,
  formId,
  givenUnits,
  initialValues,
  isKnownZone,
  numberFields,
  previewNumber,
  ownNameOf,
  regionValueNote,
  rowLabels,
  serverFieldFor,
  setupLabels,
  setupSchema,
  stepOf,
  steps,
  stillToAdd,
  toSetUpRequest,
  unitText,
  withoutTitle,
  type AgencyFieldName,
  type RoleRow,
  type SetupFieldName,
  type SetupValues,
} from './setupForm';
import { zoneLabel } from '../../time/zoneLabels';
import styles from './agencies.module.css';
import { Dd } from '../../components/Value';

const otherZone = '__other__';

export function AgencySetupScreen() {
  const defaults = useQuery(setupDefaultsQuery);
  useEffect(() => {
    document.title = 'Set up an agency — Authority Records';
  }, []);

  // Read again in the background once loaded (the window's focus): a failure then must not take away what was typed, nor the
  // temporary password the last page holds the only copy of.
  if (defaults.error && !defaults.data)
    return (
      <>
        <PageHeader eyebrow="Administration" title="Set up an agency" />
        <ProblemMessage error={defaults.error} action="Could not load the setup defaults" />
      </>
    );
  if (!defaults.data) return <p aria-busy="true">Loading the defaults…</p>;
  return <SetupWizard defaults={defaults.data} />;
}

function SetupWizard({ defaults }: { defaults: SetupDefaults }) {
  const labels = useMemo(() => setupLabels(defaults), [defaults]);
  const blank = useMemo(() => initialValues(defaults), [defaults]);
  const form = useForm<SetupValues>({
    resolver: zodResolver(setupSchema),
    shouldFocusError: false,
    defaultValues: blank,
  });
  const { control, formState, handleSubmit, trigger, getFieldState, reset } = form;

  const [step, setStep] = useState(0);
  const current = steps[Math.min(step, steps.length - 1)] ?? steps[0];
  const [result, setResult] = useState<{ agency: SetUpResult; administrator: string; roles: RoleRow[] }>();
  const [saveError, setSaveError] = useState<unknown>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const stepHeading = useRef<HTMLHeadingElement>(null);
  const focusStepHeading = useRef(false);
  const focusPageHeading = useRef(false);

  // After Next, Back or Change, focus goes to the step's heading, so a screen reader hears where it is. Not on the
  // first render (the page's h1 has it then), and not after a refusal, when the error summary takes it.
  useEffect(() => {
    if (focusStepHeading.current) stepHeading.current?.focus();
    focusStepHeading.current = false;
  }, [step]);
  const goTo = (next: number, focusHeading = true) => {
    focusStepHeading.current = focusHeading;
    setStep(next);
  };

  // After "Set up another agency" the page starts over: its h1 takes the focus the pressed button had.
  useEffect(() => {
    if (!result && focusPageHeading.current) document.querySelector<HTMLElement>('[data-page-heading]')?.focus();
    focusPageHeading.current = false;
  }, [result]);

  // The second click of a double click on Next lands on the same button once the next step shows it, which on the
  // review step is "Set up the agency". A click the browser counts as the second of a double click is ignored, so
  // the agency is only set up from a review the user has seen. Keyboard and single clicks are unaffected.
  const clickCount = useRef(0);
  useEffect(() => {
    const record = (e: MouseEvent) => {
      clickCount.current = e.detail;
    };
    document.addEventListener('click', record, true);
    return () => document.removeEventListener('click', record, true);
  }, []);

  // The first step that has an error, after a refused submit (the client's checks or the server's).
  const firstStepWithError = () => {
    const invalid = (Object.keys(blank) as SetupFieldName[]).filter((f) => getFieldState(f).invalid);
    return invalid.length ? Math.min(...invalid.map(stepOf)) : undefined;
  };

  const next = async () => {
    if (await trigger([...current.fields])) {
      setUnplaced([]);
      goTo(step + 1);
    } else {
      setFailedSubmits((n) => n + 1);
    }
  };

  const submit = () =>
    handleSubmit(
      async (values) => {
        setSaveError(undefined);
        setUnplaced([]);
        try {
          setResult({
            agency: await setUpAgency(toSetUpRequest(values, defaults)),
            administrator: `${values.firstName.trim()} ${values.lastName.trim()}`,
            roles: values.agencyRoles,
          });
        } catch (e) {
          const { handled, unplaced: rest } = applyServerErrors(e, form, serverFieldFor(defaults, values));
          if (!handled) {
            setSaveError(e);
            return;
          }
          // A setting's refusal opens with its title, which the field's label and the summary already show.
          for (const name of Object.keys(blank) as SetupFieldName[]) {
            const { error } = getFieldState(name);
            if (error?.type === 'server' && error.message)
              form.setError(name, { type: 'server', message: withoutTitle(error.message, labels[name]) });
          }
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
          const at = firstStepWithError();
          if (at !== undefined && at !== step) goTo(at, false);
        }
      },
      () => {
        setFailedSubmits((n) => n + 1);
        const at = firstStepWithError();
        if (at !== undefined && at !== step) goTo(at, false);
      },
    )();

  // Read during render: React Hook Form computes isDirty only for a form that reads it.
  const entered = formState.isDirty && !result;
  const blocker = useUnsavedGuard(entered);

  if (result)
    return (
      <SetupDone
        result={result.agency}
        administrator={result.administrator}
        roles={result.roles}
        defaults={defaults}
        onAnother={() => {
          reset(blank);
          focusPageHeading.current = true;
          setResult(undefined);
          setStep(0);
        }}
      />
    );

  const last = step === steps.length - 1;
  // The summary links to fields, so it lists this step's errors; a refusal on another step moves to that step.
  const stepErrors = flatErrors(
    Object.fromEntries(
      Object.entries(formState.errors).filter(([name]) => stepOf(name as SetupFieldName) === step),
    ) as FieldErrors<SetupValues>,
  );

  return (
    <>
      <nav aria-label="Breadcrumb" className={styles.breadcrumb}>
        <ol>
          <li>
            <a href="/admin/agencies">Agencies</a>
          </li>
          <li aria-current="page">Set up an agency</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Administration"
        title="Set up an agency"
        meta="Starts on the region’s values and the recommended defaults. You can change them later in its settings."
      />

      <ol className={styles.steps} aria-label="Setup steps">
        {steps.map((s, i) => (
          <li key={s.id} aria-current={i === step ? 'step' : undefined} className={styles.step}>
            <span className={styles.stepNumber} aria-hidden="true">
              {i < step ? <Check /> : i + 1}
            </span>
            <span className={styles.stepTitle}>
              {s.title}
              {i < step && <span className="sr-only"> (done)</span>}
            </span>
          </li>
        ))}
      </ol>

      {saveError !== undefined && (
        <ProblemMessage
          error={saveError}
          action="Could not set up the agency"
          onDismiss={() => setSaveError(undefined)}
        />
      )}
      <ErrorSummary
        formId={formId}
        errors={stepErrors}
        labels={{ ...labels, ...rowLabels(form.getValues()) }}
        other={unplaced}
        submitCount={failedSubmits}
      />

      <Form
        id={formId}
        label="Set up an agency"
        className={styles.wizard}
        onSubmit={(e) => {
          e.preventDefault();
          const doubleClick = clickCount.current > 1;
          clickCount.current = 0;
          if (formState.isSubmitting || doubleClick) return;
          void (last ? submit() : next());
        }}
      >
        <h2 ref={stepHeading} tabIndex={-1} className={styles.stepHeading}>
          Step {step + 1} of {steps.length}: {current.title}
        </h2>

        {current.id === 'agency' && <AgencyStep defaults={defaults} control={control} labels={labels} />}
        {current.id === 'time' && <TimeStep defaults={defaults} control={control} labels={labels} />}
        {current.id === 'roles' && <RolesStep defaults={defaults} control={control} />}
        {current.id === 'units' && (
          <UnitsStep
            defaults={defaults}
            control={control}
            onRemoved={() => {
              if (getFieldState('units').invalid) void trigger('units');
            }}
          />
        )}
        {current.id === 'administrator' && <AdministratorStep defaults={defaults} form={form} labels={labels} />}
        {current.id === 'review' && (
          <ReviewStep defaults={defaults} values={form.getValues()} labels={labels} onChange={goTo} />
        )}

        <div className={styles.actions}>
          {step > 0 && (
            <Button variant="secondary" isDisabled={formState.isSubmitting} onPress={() => goTo(step - 1)}>
              <ArrowLeft aria-hidden="true" />
              Back
            </Button>
          )}
          <Button type="submit" variant="primary" isDisabled={formState.isSubmitting}>
            {last ? (
              <>
                <Building2 aria-hidden="true" />
                {formState.isSubmitting ? 'Setting up…' : 'Set up the agency'}
              </>
            ) : (
              <>
                Next
                <ArrowRight aria-hidden="true" />
              </>
            )}
          </Button>
        </div>
      </Form>

      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without setting up the agency?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The agency is not set up yet. Leaving discards what you have entered.
      </ConfirmDialog>
    </>
  );
}

interface StepProps {
  defaults: SetupDefaults;
  control: Control<SetupValues>;
  labels: Record<SetupFieldName, string>;
}

/** A select bound to the form, with its id for the error summary. */
function FormSelect({
  name,
  control,
  label,
  options,
  description,
  help,
  isRequired,
}: {
  name: AgencyFieldName;
  control: Control<SetupValues>;
  label: string;
  options: { id: string; label: string }[];
  description?: ReactNode;
  help?: ReactNode;
  isRequired?: boolean;
}) {
  const { field, fieldState } = useController({ name, control });
  return (
    <SelectField
      id={fieldId(formId, name)}
      label={label}
      options={options}
      selectedKey={field.value}
      onSelectionChange={(key) => {
        field.onChange(key);
        field.onBlur();
      }}
      description={description}
      help={help}
      isRequired={isRequired}
      error={fieldState.error?.message}
    />
  );
}

function AgencyStep({ defaults, control, labels }: StepProps) {
  const state = fieldOf(defaults, 'state');
  return (
    <div className={styles.fields}>
      <FormTextField
        formId={formId}
        name="name"
        control={control}
        label={labels.name}
        isRequired
        maxLength={200}
        autoComplete="off"
        help="As it appears on reports."
        placeholder="Plano Police Department"
      />
      <FormTextField
        formId={formId}
        name="code"
        control={control}
        label={labels.code}
        isRequired
        maxLength={20}
        mono
        autoComplete="off"
        help="A short code, unique in your jurisdiction: letters, digits and hyphens, stored in capitals."
      />
      <FormSelect
        name="state"
        control={control}
        label={labels.state}
        isRequired
        options={(state?.allowedValues ?? []).map((s) => ({ id: s.code, label: `${s.label} (${s.code})` }))}
        help="Decides the state's legal minimums and forms."
      />
    </div>
  );
}

function TimeStep({ defaults, control, labels }: StepProps) {
  const zone = useController({ name: 'timeZoneId', control });
  const clock = useController({ name: 'timeDisplayFormat', control });
  const zoneField = fieldOf(defaults, 'timeZoneId');
  const clockField = fieldOf(defaults, 'timeDisplayFormat');
  const suggestions = zoneField?.suggestions ?? [];
  // A zone the server does not suggest (any IANA zone is accepted) is typed instead.
  const [typing, setTyping] = useState(() => !suggestions.includes(zone.field.value));
  const [now] = useState(() => new Date());
  const value = zone.field.value.trim();
  const zonePreview = !value
    ? undefined
    : isKnownZone(value)
      ? `Now in this zone: ${formatInstant(now.getTime(), value, clock.field.value)}.`
      : 'Not a zone this browser knows; the server checks it when the agency is set up.';

  return (
    <div className={styles.fields}>
      <SelectField
        id={fieldId(formId, typing ? 'timeZoneChoice' : 'timeZoneId')}
        label={typing ? 'Time zone list' : labels.timeZoneId}
        isRequired={!typing}
        options={[
          ...suggestions.map((z) => ({ id: z, label: zoneLabel(z) })),
          { id: otherZone, label: 'Another zone…' },
        ]}
        selectedKey={typing ? otherZone : zone.field.value}
        onSelectionChange={(key) => {
          if (key === otherZone) {
            setTyping(true);
            zone.field.onChange('');
          } else {
            setTyping(false);
            zone.field.onChange(key);
          }
          zone.field.onBlur();
        }}
        description={typing ? 'Choose a zone from the list, or type its id below.' : zonePreview}
        error={typing ? undefined : zone.fieldState.error?.message}
      />
      {typing && (
        <FormTextField
          formId={formId}
          name="timeZoneId"
          control={control}
          label={labels.timeZoneId}
          isRequired
          mono
          autoComplete="off"
          description={zonePreview}
          help="An IANA time zone id."
          placeholder="America/Chicago"
        />
      )}
      <FormSelect
        name="timeDisplayFormat"
        control={control}
        label={labels.timeDisplayFormat}
        isRequired
        options={(clockField?.allowedValues ?? []).map((c) => ({ id: c.code, label: c.label }))}
        help="How times are shown and entered on every screen and report."
      />

      <fieldset className={styles.group}>
        <legend>Record numbers</legend>
        <p className={styles.muted}>
          yyyy or yy is the year, mm the month, dd the day, x the zero-padded sequence. The year is required. Keep a
          prefix or a dash: the audit trail masks nine or ten bare digits as a social security or telephone number.
        </p>
        {numberFields.map((name) => (
          <NumberFormatField key={name} name={name} control={control} label={labels[name]} now={now} zone={value} />
        ))}
      </fieldset>
    </div>
  );
}

function NumberFormatField({
  name,
  control,
  label,
  now,
  zone,
}: {
  name: (typeof numberFields)[number];
  control: Control<SetupValues>;
  label: string;
  now: Date;
  zone: string;
}) {
  const { field } = useController({ name, control });
  const preview = field.value.trim() ? previewNumber(field.value.trim(), now, zone) : '';
  return (
    <FormTextField
      formId={formId}
      name={name}
      control={control}
      label={label}
      isRequired
      mono
      maxLength={50}
      autoComplete="off"
      description={preview ? `The first number this year: ${preview}` : undefined}
    />
  );
}

function ReviewStep({
  defaults,
  values,
  labels,
  onChange,
}: {
  defaults: SetupDefaults;
  values: SetupValues;
  labels: Record<SetupFieldName, string>;
  onChange: (step: number) => void;
}) {
  const choice = (name: AgencyFieldName) => {
    const value = values[name];
    const allowed = fieldOf(defaults, name)?.allowedValues.find((c) => c.code === value);
    if (name === 'timeZoneId') return zoneLabel(value);
    if (name === 'state' && allowed) return `${allowed.label} (${allowed.code})`;
    return allowed?.label ?? value;
  };
  const units = givenUnits(values.units);
  const isDefault = (name: AgencyFieldName) => fieldOf(defaults, name)?.defaultValue === values[name];
  const rows: { name: AgencyFieldName; mono?: boolean }[] = [
    { name: 'name' },
    { name: 'code', mono: true },
    { name: 'state' },
    { name: 'timeZoneId' },
    { name: 'timeDisplayFormat' },
    ...numberFields.map((name) => ({ name, mono: true })),
  ];
  return (
    <>
      <dl className={styles.review}>
        {rows.map(({ name, mono }) => (
          <div key={name} className={styles.reviewRow}>
            <dt>{labels[name]}</dt>
            <Dd>
              <span className={mono ? styles.mono : undefined}>
                {name === 'code' ? values.code.trim().toUpperCase() : choice(name)}
              </span>
              {name !== 'name' && name !== 'code' && isDefault(name) && (
                <span className={styles.muted}> (the default)</span>
              )}
            </Dd>
            <Dd>
              <Button variant="quiet" onPress={() => onChange(stepOf(name))}>
                Change<span className="sr-only"> {labels[name]}</span>
              </Button>
            </Dd>
          </div>
        ))}
        <div className={styles.reviewRow}>
          <dt>Roles</dt>
          <Dd>
            <RolesChosen roles={values.agencyRoles} />
          </Dd>
          <Dd>
            <Button variant="quiet" onPress={() => onChange(stepOf('agencyRoles'))}>
              Change<span className="sr-only"> Roles</span>
            </Button>
          </Dd>
        </div>
        <div className={styles.reviewRow}>
          <dt>Units</dt>
          {units.length === 0 ? (
            <Dd standIn>None: add any on the Units page</Dd>
          ) : (
            <Dd>{units.map(unitText).join(', ')}</Dd>
          )}
          <Dd>
            <Button variant="quiet" onPress={() => onChange(stepOf('units'))}>
              Change<span className="sr-only"> Units</span>
            </Button>
          </Dd>
        </div>
        <div className={styles.reviewRow}>
          <dt>First administrator</dt>
          <Dd>
            {values.addAdministrator ? (
              <>
                {values.firstName.trim()} {values.lastName.trim()}, {values.email.trim()}
                <span className={styles.muted}> ({administratorRoleNames(defaults, values)})</span>
              </>
            ) : (
              'Not now: add them on the Users page'
            )}
          </Dd>
          <Dd>
            <Button variant="quiet" onPress={() => onChange(stepOf('addAdministrator'))}>
              Change<span className="sr-only"> First administrator</span>
            </Button>
          </Dd>
        </div>
      </dl>
      <FromRegion defaults={defaults} heading="h3" />
      <section aria-labelledby={`${formId}-applies`} className={styles.group}>
        <h3 id={`${formId}-applies`}>What setup stores</h3>
        <ul>
          {defaults.applies.map((line) => (
            <li key={line}>{line}</li>
          ))}
          {values.addAdministrator && (
            <li>The first administrator’s account. Its temporary password is shown once, on the next page.</li>
          )}
        </ul>
      </section>
      <section aria-labelledby={`${formId}-still`} className={styles.group}>
        <h3 id={`${formId}-still`}>What the agency adds itself</h3>
        <ul>
          {stillToAdd(defaults, {
            administrator: values.addAdministrator ? 'made' : 'none',
            units: units.length,
          }).map((line) => (
            <li key={line}>{line}</li>
          ))}
        </ul>
      </section>
    </>
  );
}

/** The roles in one glance: how many of the standard ones, and what is not standard about them. */
function RolesChosen({ roles }: { roles: readonly RoleRow[] }) {
  const renamed = roles.filter(ownNameOf);
  const without = roles.filter((role) => role.retired);
  if (renamed.length === 0 && without.length === 0)
    return (
      <>
        All {roles.length} standard roles<span className={styles.muted}> (the default)</span>
      </>
    );
  return (
    <>
      {without.length === 0
        ? `All ${roles.length} standard roles`
        : `${roles.length - without.length} of the ${roles.length} standard roles`}
      {renamed.length > 0 && (
        <span className={styles.line}>
          <span className={styles.muted}>Renamed: </span>
          {renamed.map((role, i) => (
            <Fragment key={role.role}>
              {i > 0 && ', '}
              {ownNameOf(role)}
              <span className={styles.muted}> ({role.standardName})</span>
            </Fragment>
          ))}
        </span>
      )}
      {without.length > 0 && (
        <span className={styles.line}>
          <span className={styles.muted}>Left out: </span>
          {without.map((role) => role.standardName).join(', ')}
        </span>
      )}
    </>
  );
}

/** What the new agency has from its region from the first day (roadmap 3.11, D17); nothing where the region sets nothing. */
function FromRegion({ defaults, heading: Heading }: { defaults: SetupDefaults; heading: 'h2' | 'h3' }) {
  if (defaults.fromRegion.length === 0) return null;
  return (
    <section aria-labelledby={`${formId}-region`} className={styles.group}>
      <Heading id={`${formId}-region`}>What it has from the region</Heading>
      <ul>
        {defaults.fromRegion.map((value) => (
          <li key={value.key}>
            {value.title}: <strong>{value.value}</strong> ({regionValueNote(value)})
          </li>
        ))}
      </ul>
    </section>
  );
}

function SetupDone({
  result,
  administrator,
  roles,
  defaults,
  onAnother,
}: {
  result: SetUpResult;
  /** The first administrator's name, as typed. */
  administrator: string;
  /** The roles as they were chosen: the result names those it renamed and retired by their keys. */
  roles: readonly RoleRow[];
  defaults: SetupDefaults;
  onAnother: () => void;
}) {
  // The password, or why there is none, and what setup stored cannot be read again.
  useShownOnce();
  // The page changed under the user: the new heading takes the focus, as after a navigation.
  useEffect(() => {
    document.querySelector<HTMLElement>('[data-page-heading]')?.focus();
  }, []);
  const { settingsWritten, picklistsSeeded } = result.defaults;
  const { rolesRenamed, rolesRetired, unitsCreated } = result.structure;
  const roleOf = (key: string) => roles.find((r) => r.role === key);
  const standardName = (key: string) => roleOf(key)?.standardName ?? key;
  // The result names the setting keys stored; the setup fields give their titles.
  const title = (key: string) => defaults.fields.find((f) => f.key === key)?.title ?? key;
  const others = defaults.fromRegion.length
    ? 'the region’s value or its recommended default'
    : 'its recommended default';
  const administratorState = result.administrator ? 'made' : result.administratorNotCreated ? 'notCreated' : 'none';
  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title={`${result.name} (${result.code}) is set up`}
        meta={
          result.administrator
            ? 'It is active, and its first administrator can sign in.'
            : result.administratorNotCreated
              ? 'It is active, but its first administrator cannot sign in yet.'
              : 'It is active and ready for its first administrator. You are a member of it, so you can add them.'
        }
      />
      <div className={styles.done}>
        <StatusMessage kind="success">
          {result.name} is set up. Its settings page shows every setting and where its value comes from.
        </StatusMessage>
        {result.administrator && (
          <TemporaryPassword password={result.administrator.temporaryPassword} forName={administrator} />
        )}
        {result.administratorNotCreated && (
          <StatusMessage kind="warning" title="The first administrator cannot sign in yet">
            {result.administratorNotCreated}
          </StatusMessage>
        )}
        <section aria-labelledby="setup-stored" className={styles.group}>
          <h2 id="setup-stored">What setup stored</h2>
          <ul>
            <li>
              {settingsWritten.length === 0
                ? `No setting: every one follows ${others}.`
                : `Settings: ${settingsWritten.map(title).join(', ')}. Every other setting follows ${others}.`}
            </li>
            <li>
              {picklistsSeeded.length === 1
                ? '1 picklist was given its default items.'
                : `${picklistsSeeded.length} picklists were given their default items.`}
            </li>
            {rolesRenamed.length > 0 && (
              <li>
                Roles renamed:{' '}
                {rolesRenamed.map((key) => `${roleOf(key)?.name.trim() ?? key} (${standardName(key)})`).join(', ')}.
              </li>
            )}
            {rolesRetired.length > 0 && (
              <li>
                Roles left out: {rolesRetired.map(standardName).join(', ')}. The Roles page lists them as retired and
                can bring one back.
              </li>
            )}
            {unitsCreated > 0 && (
              <li>{unitsCreated === 1 ? '1 unit was added.' : `${unitsCreated} units were added.`}</li>
            )}
          </ul>
        </section>
        <FromRegion defaults={defaults} heading="h2" />
        <section aria-labelledby="setup-next" className={styles.group}>
          <h2 id="setup-next">What to add next</h2>
          <ul>
            {stillToAdd(defaults, { administrator: administratorState, units: unitsCreated }).map((line) => (
              <li key={line}>{line}</li>
            ))}
          </ul>
        </section>
        <div className={styles.actions}>
          <Link to="/admin/users" className={styles.primaryLink}>
            {administratorState === 'none' ? 'Add the first administrator on the Users page' : 'Go to the Users page'}
          </Link>
          <a href="/admin/agencies">Go to Agencies</a>
          <Button variant="secondary" onPress={onAnother}>
            Set up another agency
          </Button>
        </div>
      </div>
    </>
  );
}
