// Classify organizations (roadmap 1.13 PR 5a, D20): the organizations whose type is not recorded, each with the type its
// name suggests chosen for it, to save one at a time or the selected ones together. Nothing is written by itself: the
// suggestion is only a starting choice, and each save is its own, under its own lock (classify.ts). Saved records leave
// the list, which the server reads again.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { Save } from 'lucide-react';
import { Permissions } from '../../../auth/permissions';
import { hasPermission, useCurrentUser } from '../../../auth/session';
import { Button } from '../../../components/Button';
import { PageHeader } from '../../../components/PageHeader';
import { Pager } from '../../../components/Pager';
import { ProblemMessage } from '../../../components/ProblemMessage';
import { StatusMessage } from '../../../components/StatusMessage';
import { CheckboxField, SelectField } from '../../../components/fields';
import { nameKeys, nameListQuery, NameSort, organizationTypeNotRecorded, type Name } from '../api';
import names from '../names.module.css';
import { classifyOne, outcomeText, type ClassifyOutcome } from './classify';
import { organizationTypeHelp, useOrganizationTypes } from './organizationTypes';
import styles from './organizations.module.css';

interface Outcome {
  recordNumber: number;
  name: string;
  outcome: ClassifyOutcome;
}

export function ClassifyOrganizationsScreen({
  page,
  size,
  onPage,
}: {
  page: number;
  size: number;
  onPage: (page: number, size: number) => void;
}) {
  const user = useCurrentUser();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(user, Permissions.nameWrite);
  const { types, labelOf, error: typesError } = useOrganizationTypes();
  const params = {
    type: 'Business' as const,
    org: organizationTypeNotRecorded,
    sort: NameSort.lastName,
    desc: false,
    page,
    size,
  };
  const { data, error, isFetching } = useQuery(nameListQuery(params, undefined, undefined));
  const rows = data?.items ?? [];
  // The type chosen for each record, by id: its suggestion until the user picks another.
  const [chosen, setChosen] = useState<Record<string, string>>({});
  const [selected, setSelected] = useState<Set<string>>(new Set());
  const [running, setRunning] = useState(false);
  const [outcomes, setOutcomes] = useState<Outcome[]>();
  const outcomesRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    document.title = 'Classify organizations — Authority Records';
  }, []);
  useEffect(() => {
    if (outcomes) outcomesRef.current?.focus();
  }, [outcomes]);

  const choiceOf = (n: Name) => chosen[n.id] ?? n.suggestedOrganizationType ?? '';
  const save = async (batch: Name[]) => {
    setRunning(true);
    setOutcomes(undefined);
    const done: Outcome[] = [];
    // One after another: each its own save under its own lock (D20).
    for (const n of batch) {
      const code = choiceOf(n);
      const outcome = code
        ? await classifyOne(n, code, user.userId)
        : ({ kind: 'failed', message: 'no type chosen' } as const);
      done.push({ recordNumber: n.recordNumber, name: n.lastOrBusinessName, outcome });
    }
    const saved = new Set(batch.filter((_, i) => done[i]?.outcome.kind === 'saved').map((n) => n.id));
    setSelected((s) => new Set([...s].filter((id) => !saved.has(id))));
    setChosen((c) => Object.fromEntries(Object.entries(c).filter(([id]) => !saved.has(id))));
    await queryClient.invalidateQueries({ queryKey: nameKeys.all });
    setOutcomes(done);
    setRunning(false);
  };

  const selectedRows = rows.filter((n) => selected.has(n.id));
  const allSelected = rows.length > 0 && rows.every((n) => selected.has(n.id));
  const savedCount = outcomes?.filter((o) => o.outcome.kind === 'saved').length ?? 0;
  const skipped = outcomes?.filter((o) => o.outcome.kind !== 'saved') ?? [];

  return (
    <>
      <nav aria-label="Breadcrumb" className={names.breadcrumb}>
        <ol>
          <li>
            <Link to="/names" search={{ type: 'Business' }}>
              Organizations
            </Link>
          </li>
          <li aria-current="page">Classify organizations</li>
        </ol>
      </nav>
      <PageHeader
        eyebrow="Master name index"
        title="Classify organizations"
        meta="Organizations whose type is not recorded. Each starts with the type its name suggests, if any: check it, change it if it is wrong, then save."
      />
      {!canWrite && (
        <StatusMessage kind="info">You can see these organizations but not record their type.</StatusMessage>
      )}
      {typesError !== undefined && typesError !== null && (
        <ProblemMessage error={typesError} action="Could not load the organization types" />
      )}
      <div ref={outcomesRef} tabIndex={-1}>
        {outcomes && (
          <>
            {savedCount > 0 && (
              <StatusMessage kind="success" dismissible onDismiss={() => setOutcomes(undefined)}>
                {savedCount === 1 ? '1 organization classified.' : `${savedCount} organizations classified.`}
              </StatusMessage>
            )}
            {skipped.length > 0 && (
              <StatusMessage
                kind="warning"
                title={
                  skipped.length === 1
                    ? '1 organization not classified'
                    : `${skipped.length} organizations not classified`
                }
              >
                <ul className={styles.outcomes}>
                  {skipped.map((o) => (
                    <li key={o.recordNumber}>
                      {o.name} (No. {o.recordNumber}): {outcomeText(o.outcome)}
                    </li>
                  ))}
                </ul>
              </StatusMessage>
            )}
          </>
        )}
      </div>
      {error ? (
        <ProblemMessage error={error} action="Could not list the organizations" />
      ) : (
        <section className={names.listCard} aria-labelledby="classify-title" aria-busy={isFetching || undefined}>
          <div className={names.summary}>
            <h2 id="classify-title" className={names.summaryTitle}>
              Type not recorded
            </h2>
            {data && (
              <p className={names.muted} role="status">
                {data.totalCount === 0
                  ? 'Every organization has a type.'
                  : `${data.totalCount.toLocaleString()} ${data.totalCount === 1 ? 'organization' : 'organizations'}`}
              </p>
            )}
          </div>
          {canWrite && rows.length > 0 && (
            <div className={styles.batchBar}>
              <CheckboxField
                label="Select every organization on this page"
                isSelected={allSelected}
                isDisabled={running}
                onChange={(on) => setSelected(on ? new Set(rows.map((n) => n.id)) : new Set())}
              />
              <Button
                variant="primary"
                isDisabled={running || selectedRows.length === 0}
                onPress={() => void save(selectedRows)}
              >
                <Save aria-hidden="true" />
                {running ? 'Saving…' : `Save selected (${selectedRows.length})`}
              </Button>
            </div>
          )}
          {rows.length > 0 && (
            <ul className={styles.classifyList} aria-label="Organizations to classify">
              {rows.map((n) => (
                <li key={n.id} className={styles.classifyRow}>
                  <div className={styles.classifyName}>
                    <Link className={`${names.name} ${styles.classifyLink}`} to="/names/$nameId" params={{ nameId: n.id }}>
                      {n.lastOrBusinessName}
                    </Link>
                    <span className={names.muted}>
                      Name No. {n.recordNumber}
                      {n.suggestedOrganizationType
                        ? ` · suggested from its name: ${labelOf(n.suggestedOrganizationType)}`
                        : ' · no suggestion from its name'}
                    </span>
                  </div>
                  <SelectField
                    label={`Type of ${n.lastOrBusinessName}`}
                    help={organizationTypeHelp}
                    placeholder="Choose…"
                    options={types.map((t) => ({ id: t.code, label: t.label }))}
                    selectedKey={choiceOf(n)}
                    onSelectionChange={(code) => setChosen((c) => ({ ...c, [n.id]: code }))}
                    isDisabled={!canWrite || running}
                  />
                  {canWrite && (
                    <div className={styles.classifyActions}>
                      <CheckboxField
                        label={`Select ${n.lastOrBusinessName}`}
                        isSelected={selected.has(n.id)}
                        isDisabled={running}
                        onChange={(on) =>
                          setSelected((s) => {
                            const next = new Set(s);
                            if (on) next.add(n.id);
                            else next.delete(n.id);
                            return next;
                          })
                        }
                      />
                      <Button
                        variant="secondary"
                        isDisabled={running || !choiceOf(n)}
                        onPress={() => void save([n])}
                        aria-label={`Save the type of ${n.lastOrBusinessName}`}
                      >
                        Save
                      </Button>
                    </div>
                  )}
                </li>
              ))}
            </ul>
          )}
          {data && (
            <Pager
              label="Organization pages"
              page={data.pageNumber}
              pageSize={data.pageSize}
              totalCount={data.totalCount}
              onPageChange={(p) => onPage(p, size)}
              onPageSizeChange={(s) => onPage(1, s)}
            />
          )}
        </section>
      )}
    </>
  );
}
