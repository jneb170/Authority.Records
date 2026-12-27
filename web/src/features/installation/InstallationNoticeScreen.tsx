// The maintenance notice for every agency of the installation (roadmap 1.6, D32; CJIS CM-3): Super says what is coming and
// when, and everyone signed in sees it above each page until then (layout/MaintenanceBanner.tsx). A release checks that it
// was set early enough (Setup/CheckNoticeCommand.cs), so the page says what a change does to that.
import { useEffect, useRef, useState } from 'react';
import { useForm, useWatch } from 'react-hook-form';
import { zodResolver } from '@hookform/resolvers/zod';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Megaphone, Trash2 } from 'lucide-react';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import {
  ErrorSummary,
  Form,
  FormDateTimeField,
  FormTextField,
  applyServerErrors,
  serverFieldKey,
} from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useUnsavedGuard } from '../../components/useUnsavedGuard';
import { hasPassed, installationNoticeSettingQuery, type InstallationNotice } from '../../layout/maintenanceNotice';
import { isPartialDateTime } from '../../time/typedTime';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { clearInstallationNotice, noticeChanged, readInstallationNotice, setInstallationNotice } from './api';
import {
  maxMessageLength,
  noticeLabels,
  noticeSchema,
  noticeServerFields,
  noticeValues,
  toUtcInstantText,
  type NoticeFormValues,
} from './noticeForm';
import styles from './installation.module.css';
import { Dd } from '../../components/Value';

const formId = 'installation-notice';
const isConflict = (error: unknown) => error instanceof ApiProblem && error.code === ProblemCodes.concurrency;

// Super works in no agency, so there is no agency's zone or clock to show a time in: UTC, and this computer's own.
const here = Intl.DateTimeFormat().resolvedOptions().timeZone;
const inUtc = (instant: number) => formatInstant(instant, 'UTC', '24h');
const onThisComputer = (instant: number) => formatInstant(instant, here, '24h');

export function InstallationNoticeScreen() {
  const { data: notice, error } = useQuery(installationNoticeSettingQuery);
  useEffect(() => {
    document.title = 'Installation notice — Authority Records';
  }, []);

  return (
    <>
      <PageHeader
        eyebrow="System"
        title="Installation notice"
        meta="Tells the users of every agency that maintenance is coming"
      />
      <p className={styles.note}>
        Everyone signed in sees the notice at the top of each page until its time, beside their agency&rsquo;s own
        maintenance notice. The exception is a role whose agency took away &ldquo;Read the agency&rsquo;s
        settings&rdquo;, which every role starts with.
      </p>
      {notice === undefined ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the notice" />
        ) : (
          <p role="status">Loading the notice…</p>
        )
      ) : (
        <NoticeEditor notice={notice} />
      )}
    </>
  );
}

/**
 * The notice there now and the form for the next one. `notice` follows the server; the form keeps the version of the one it
 * began from (`expectedVersion`), so saving is refused, and says why, when somebody else has changed it since.
 */
function NoticeEditor({ notice }: { notice: InstallationNotice | null }) {
  const queryClient = useQueryClient();
  const form = useForm<NoticeFormValues>({
    resolver: zodResolver(noticeSchema),
    shouldFocusError: false,
    defaultValues: noticeValues(notice),
  });
  const { control, handleSubmit, reset, getValues, setValue, formState } = form;
  const at = useWatch({ control, name: 'at' });
  const [said, setSaid] = useState<string>();
  const [meanwhile, setMeanwhile] = useState<string>();
  const [problem, setProblem] = useState<{ action: string; error: unknown }>();
  const [unplaced, setUnplaced] = useState<string[]>([]);
  const [failedSubmits, setFailedSubmits] = useState(0);
  const [clearing, setClearing] = useState<InstallationNotice>();
  const [busy, setBusy] = useState(false);
  const heading = useRef<HTMLHeadingElement>(null);

  const entered = formState.isDirty;
  // Somebody else changed the notice and this tab read it again: a form nobody has typed in starts from the new one. One
  // with typing in it keeps both the typing and the version it began from.
  useEffect(() => {
    if (!entered && (notice?.version ?? null) !== getValues('expectedVersion')) reset(noticeValues(notice));
  }, [notice, entered, getValues, reset]);
  const blocker = useUnsavedGuard(entered);

  const started = () => {
    setSaid(undefined);
    setMeanwhile(undefined);
    setProblem(undefined);
    setUnplaced([]);
  };
  const save = handleSubmit(
    async (values) => {
      started();
      try {
        const saved = await setInstallationNotice(values.message, toUtcInstantText(values.at), values.expectedVersion);
        reset(noticeValues(saved));
        noticeChanged(queryClient, saved);
        setSaid(
          saved.version === values.expectedVersion
            ? 'Nothing was changed: that is the notice already, and it counts from when it was first set.'
            : 'The notice is set. Everyone sees it the next time their page asks for it.',
        );
      } catch (e) {
        const { handled, unplaced: rest } = applyServerErrors(e, form, (n) => noticeServerFields[serverFieldKey(n)]);
        if (handled) {
          setUnplaced(rest);
          setFailedSubmits((n) => n + 1);
          return;
        }
        // Somebody set or took away a notice since this form was read: show theirs, keep what is typed, ask again.
        const latest = isConflict(e) ? await readInstallationNotice(queryClient).catch(() => undefined) : undefined;
        if (latest === undefined) {
          setProblem({ action: 'Could not set the notice', error: e });
          return;
        }
        // Nothing was typed: what was sent is the old notice, which must not go back over theirs. The effect above starts the
        // form from the one there now.
        if (!entered) {
          setMeanwhile(
            latest
              ? 'Someone else set a notice since you opened this one, so nothing was saved. Theirs is shown below.'
              : 'Someone else took the notice away since you opened it, so nothing was saved.',
          );
          return;
        }
        setValue('expectedVersion', latest?.version ?? null);
        setMeanwhile(
          latest
            ? 'Someone else set a notice since you opened this one. Theirs is shown below. Save again to put yours in its place.'
            : 'Someone else took the notice away since you opened it. Save again to set yours.',
        );
      }
    },
    () => {
      started();
      setFailedSubmits((n) => n + 1);
    },
  );

  const clear = async (shown: InstallationNotice) => {
    setClearing(undefined);
    started();
    setBusy(true);
    try {
      await clearInstallationNotice(shown.version);
      // What is typed for the next notice stays; an untouched form is emptied by the effect above.
      if (entered) setValue('expectedVersion', null);
      noticeChanged(queryClient, null);
      setSaid('The notice is taken away. Nobody sees it any more.');
    } catch (e) {
      const latest = isConflict(e) ? await readInstallationNotice(queryClient).catch(() => undefined) : undefined;
      if (latest === undefined) setProblem({ action: 'Could not take the notice away', error: e });
      else
        setMeanwhile(
          latest
            ? 'Someone else changed the notice since you opened it, so nothing was taken away. Theirs is shown below.'
            : 'Someone else has already taken the notice away.',
        );
    } finally {
      setBusy(false);
      // Refused or not, the button that opened the question is gone or was disabled while this ran.
      focusAfterDialog(() => heading.current);
    }
  };

  const passed = notice !== null && hasPassed(notice);
  const changes = notice !== null && !passed;
  return (
    <>
      {said && <StatusMessage kind="success" title={said} dismissible onDismiss={() => setSaid(undefined)} />}
      {meanwhile && <StatusMessage kind="warning" title={meanwhile} />}
      {problem && (
        <ProblemMessage error={problem.error} action={problem.action} onDismiss={() => setProblem(undefined)} />
      )}

      <section className={styles.card} aria-labelledby="notice-now">
        <h2 id="notice-now" ref={heading} tabIndex={-1}>
          The notice now
        </h2>
        {notice === null ? (
          <p>No notice is set.</p>
        ) : (
          <>
            {passed && (
              <StatusMessage kind="info" title="Its time has passed, so nobody sees it any more.">
                It stays here until you replace it or take it away.
              </StatusMessage>
            )}
            <dl className={styles.facts}>
              <dt>Message</dt>
              <Dd>{notice.message}</Dd>
              <dt>Maintenance begins</dt>
              <Dd>
                <Instant value={notice.atUtc} />
              </Dd>
              <dt>Set</dt>
              <Dd>
                <Instant value={notice.setAtUtc} />, by {notice.setBy ?? 'an account that is gone'}
              </Dd>
            </dl>
            <div className={styles.actions}>
              <Button variant="danger" isDisabled={busy || formState.isSubmitting} onPress={() => setClearing(notice)}>
                <Trash2 aria-hidden="true" />
                Take the notice away
              </Button>
            </div>
          </>
        )}
      </section>

      <section className={styles.card} aria-labelledby="notice-form">
        <h2 id="notice-form">{changes ? 'Change the notice' : 'Set a notice'}</h2>
        <ErrorSummary
          formId={formId}
          errors={formState.errors}
          labels={noticeLabels}
          other={unplaced}
          submitCount={failedSubmits}
        />
        <Form
          id={formId}
          label="Installation notice"
          className={styles.form}
          onSubmit={(e) => {
            e.preventDefault();
            if (!busy && !formState.isSubmitting) void save();
          }}
        >
          <FormTextField
            formId={formId}
            name="message"
            control={control}
            label={noticeLabels.message}
            description={`Plain text, at most ${maxMessageLength} characters. The time is shown after it.`}
            isRequired
            multiline
            rows={3}
            maxLength={maxMessageLength}
          />
          <FormDateTimeField
            formId={formId}
            name="at"
            control={control}
            label={noticeLabels.at}
            description={<OnThisComputer at={at} />}
            timeZone="UTC"
            showNow={false}
            isRequired
          />
          <p className={styles.note}>
            Users count as told from the moment you save. Changing the message or the time starts that again, so a
            release that needs a day&rsquo;s notice needs a day from the change.
          </p>
          <div className={styles.actions}>
            <Button type="submit" variant="primary" isDisabled={busy || formState.isSubmitting}>
              <Megaphone aria-hidden="true" />
              {changes ? 'Change the notice' : 'Set the notice'}
            </Button>
          </div>
        </Form>
      </section>

      <ConfirmDialog
        isOpen={clearing !== undefined}
        title="Take the notice away?"
        confirmLabel="Take it away"
        onCancel={() => setClearing(undefined)}
        onConfirm={() => clearing && void clear(clearing)}
      >
        No agency sees it any more. A release that waits for this notice will not run without it.
      </ConfirmDialog>
      <ConfirmDialog
        isOpen={blocker.status === 'blocked'}
        title="Leave without saving?"
        confirmLabel="Leave"
        onCancel={() => blocker.reset?.()}
        onConfirm={() => blocker.proceed?.()}
      >
        The notice you have entered is not saved. Leaving discards it.
      </ConfirmDialog>
    </>
  );
}

/** A time in UTC and, where that differs, on this computer's clock. */
function Instant({ value }: { value: string }) {
  const instant = utcInstant(value);
  const local = onThisComputer(instant);
  const utc = inUtc(instant);
  return (
    <time dateTime={value}>
      {utc}
      {local !== utc && ` (${local} on this computer)`}
    </time>
  );
}

/** What the time typed is on this computer's clock, so a release planned in local time is not set hours off. */
function OnThisComputer({ at }: { at: string }) {
  if (!at || isPartialDateTime(at)) return <>In UTC, not your local time.</>;
  return <>In UTC. On this computer&rsquo;s clock: {onThisComputer(utcInstant(at))}.</>;
}
