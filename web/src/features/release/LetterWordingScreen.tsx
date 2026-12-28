// The agency's wording of the letters to requesters (Documents/specs/3.4-letters-and-fees.md, /app/release/letter-wording):
// per letter, the opening and closing the agency may set in place of the supplied ones, the statements the law
// requires (shown, never editable) and whether the agency's attorney has reviewed the wording as it stands. Changing
// a text clears the review: the mark is of this exact wording. Needs admin.config (the server checks it).
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { zodResolver } from '@hookform/resolvers/zod';
import { useForm } from 'react-hook-form';
import { z } from 'zod';
import { useAgencySettings } from '../../api/agency';
import { ApiProblem, ProblemCodes } from '../../api/problems';
import { Button } from '../../components/Button';
import { applyServerErrors, ErrorSummary, Form, FormTextField, serverFieldKey } from '../../components/form';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { useReportUnsaved } from '../../components/useUnsavedGuard';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import {
  letterWordingQuery,
  markLetterWordingReviewed,
  releaseKeys,
  setLetterWording,
  type ReleaseLetterWording,
} from './api';
import styles from './release.module.css';

export function LetterWordingScreen() {
  const settings = useAgencySettings();
  const { data, error } = useQuery(letterWordingQuery());
  useEffect(() => {
    document.title = 'Letter wording — Authority Records';
  }, []);
  if (error) return <ProblemMessage error={error} action="Could not load the letter wording" />;
  if (settings.error) return <ProblemMessage error={settings.error} action="Could not load the agency's settings" />;
  if (!data || !settings.data) return <p role="status">Loading…</p>;
  return (
    <>
      <PageHeader
        eyebrow="Records requests"
        title="Letter wording"
        meta="The opening and closing of each letter to a requester. The required statements between them are fixed."
      />
      <div className={styles.stack}>
        <StatusMessage kind="info" title="Have your attorney read these letters">
          The supplied wording is a starting point, not legal advice and not the Attorney General&apos;s forms. A letter
          says on its draft that its wording has not been reviewed until the review is recorded here.
        </StatusMessage>
        {data.map((w) => (
          <WordingCard
            key={w.kind}
            wording={w}
            timeZone={settings.data.timeZoneId}
            clock={settings.data.timeDisplayFormat}
          />
        ))}
      </div>
    </>
  );
}

// ReleaseLetters.WordingMaxLength.
const schema = z.object({ opening: z.string().max(2000), closing: z.string().max(2000) });
type Values = z.infer<typeof schema>;
const labels = { opening: 'Your opening', closing: 'Your closing' };

function WordingCard({ wording, timeZone, clock }: { wording: ReleaseLetterWording; timeZone: string; clock: string }) {
  const queryClient = useQueryClient();
  const titleId = `wording-${wording.kind}-title`;
  const [dirty, setDirty] = useState(false);
  // The wording on the screen: the one its form began with, which stays while something typed is unsaved. A review is
  // recorded of this one, by its fingerprint, so a text changed by somebody else meanwhile is refused, not marked.
  const [shown, setShown] = useState(wording);
  if (!dirty && shown.fingerprint !== wording.fingerprint) setShown(wording);
  const [problem, setProblem] = useState<{ error: unknown; action: string }>();
  const [notice, setNotice] = useState<string>();
  const [marking, setMarking] = useState(false);
  const reread = () => queryClient.invalidateQueries({ queryKey: releaseKeys.letterWording });
  const mark = async (reviewed: boolean) => {
    setProblem(undefined);
    setNotice(undefined);
    setMarking(true);
    try {
      await markLetterWordingReviewed(wording.kind, reviewed, reviewed ? shown.fingerprint : null);
      await reread();
    } catch (e) {
      setProblem({ error: e, action: 'Could not record the review' });
      if (e instanceof ApiProblem && e.code === ProblemCodes.concurrency) await reread();
    } finally {
      setMarking(false);
    }
  };

  return (
    <section className={styles.card} aria-labelledby={titleId}>
      <h2 id={titleId} className={styles.cardTitle}>
        {wording.label}
        {wording.citation && <span className={styles.citation}>{wording.citation}</span>}
      </h2>
      {problem && <ProblemMessage error={problem.error} action={problem.action} />}
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      <WordingForm
        // A saved wording starts its form afresh.
        key={shown.fingerprint}
        wording={shown}
        onDirty={setDirty}
        onStart={() => {
          setProblem(undefined);
          setNotice(undefined);
        }}
        onSaved={async (changed) => {
          const lost = changed && wording.reviewed;
          await reread();
          setDirty(false);
          setNotice(
            !changed
              ? 'Nothing was changed.'
              : lost
                ? 'The wording is saved. The attorney\u2019s review was of the wording before it and no longer stands.'
                : 'The wording is saved.',
          );
        }}
        onProblem={(error) => {
          setProblem({ error, action: 'Could not save the wording' });
          if (error instanceof ApiProblem && error.code === ProblemCodes.concurrency) void reread();
        }}
        newer={dirty && shown.fingerprint !== wording.fingerprint ? wording : undefined}
        onLoadNewer={() => {
          setProblem(undefined);
          setDirty(false);
        }}
      />
      <div className={styles.letterReview}>
        {wording.reviewed ? (
          <>
            <p>
              <strong>Reviewed by the agency&apos;s attorney.</strong> Recorded by{' '}
              {wording.reviewedBy ?? 'a user with no name set'}
              {wording.reviewedAtUtc && `, ${formatInstant(utcInstant(wording.reviewedAtUtc), timeZone, clock)}`}.
            </p>
            <Button isPending={marking} onPress={() => void mark(false)}>
              Remove the review
            </Button>
          </>
        ) : (
          <>
            <p>
              <strong>Not reviewed.</strong> Drafts of this letter say that your attorney has not reviewed the wording.
            </p>
            <Button isPending={marking} isDisabled={dirty} onPress={() => void mark(true)}>
              Record that the attorney reviewed this wording
            </Button>
          </>
        )}
      </div>
    </section>
  );
}

function WordingForm({
  wording,
  onDirty,
  onStart,
  onSaved,
  onProblem,
  newer,
  onLoadNewer,
}: {
  wording: ReleaseLetterWording;
  onDirty: (dirty: boolean) => void;
  onStart: () => void;
  onSaved: (changed: boolean) => Promise<void>;
  onProblem: (error: unknown) => void;
  /** The wording somebody else saved since this form began, once it is known. */
  newer: ReleaseLetterWording | undefined;
  /** Gives up what was typed for the wording as it is now. */
  onLoadNewer: () => void;
}) {
  const formId = `wording-${wording.kind}`;
  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { opening: wording.opening ?? '', closing: wording.closing ?? '' },
    shouldFocusError: false,
  });
  const isDirty = form.formState.isDirty;
  useReportUnsaved(isDirty);
  useEffect(() => {
    onDirty(isDirty);
    return () => onDirty(false);
  }, [isDirty, onDirty]);
  const [unplaced, setUnplaced] = useState<string[]>([]);

  const submit = form.handleSubmit(async (v) => {
    onStart();
    setUnplaced([]);
    try {
      const changed = v.opening.trim() !== (wording.opening ?? '') || v.closing.trim() !== (wording.closing ?? '');
      if (changed)
        await setLetterWording(wording.kind, {
          opening: v.opening.trim() || null,
          closing: v.closing.trim() || null,
          fingerprint: wording.fingerprint,
        });
      form.reset(v);
      await onSaved(changed);
    } catch (e) {
      const { handled, unplaced: rest } = applyServerErrors(e, form, (name) => {
        const key = serverFieldKey(name);
        return key === 'opening' ? 'opening' : key === 'closing' ? 'closing' : undefined;
      });
      if (handled) setUnplaced(rest);
      else onProblem(e);
    }
  });

  return (
    <Form id={formId} label={`Wording of the letter: ${wording.label}`} onSubmit={(e) => void submit(e)}>
      <div className={styles.stack}>
        <ErrorSummary
          formId={formId}
          errors={form.formState.errors}
          labels={labels}
          other={unplaced}
          submitCount={form.formState.submitCount}
        />
        <FormTextField
          formId={formId}
          name="opening"
          control={form.control}
          label={labels.opening}
          multiline
          rows={3}
          maxLength={2000}
          placeholder="Blank uses the supplied opening"
        />
        <p className={styles.note}>Supplied opening: {wording.suppliedOpening}</p>
        <div>
          <h3 className={styles.subTitle}>Required statements</h3>
          {wording.requiredStatements.length === 0 ? (
            <p className={styles.note}>None for this letter in your agency&apos;s state.</p>
          ) : (
            <ul className={styles.list}>
              {wording.requiredStatements.map((s) => (
                <li key={s} className={styles.letterFixed}>
                  <p className={styles.letterText}>{s}</p>
                </li>
              ))}
            </ul>
          )}
          <p className={styles.note}>
            These print in every letter of this kind, with the letter&apos;s own facts where the brackets are. They
            cannot be changed or removed here.
          </p>
        </div>
        <FormTextField
          formId={formId}
          name="closing"
          control={form.control}
          label={labels.closing}
          multiline
          rows={3}
          maxLength={2000}
          placeholder="Blank uses the supplied closing"
        />
        <p className={styles.note}>Supplied closing: {wording.suppliedClosing}</p>
        {newer && (
          <div className={styles.refusal}>
            <p>
              Somebody saved this wording after you opened it. What you typed is still here: copy what you need before
              you load theirs.
            </p>
            <p className={styles.note}>Their opening: {newer.opening ?? 'the supplied one'}</p>
            <p className={styles.note}>Their closing: {newer.closing ?? 'the supplied one'}</p>
            <Button onPress={onLoadNewer}>Load the saved wording</Button>
          </div>
        )}
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" isPending={form.formState.isSubmitting}>
            Save the wording
          </Button>
        </div>
      </div>
    </Form>
  );
}
