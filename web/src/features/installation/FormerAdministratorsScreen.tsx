// The narrative templates people kept for themselves while they were jurisdiction administrators (roadmap 3.11, D32). An
// agency's administrator clears those of its own people on the Users screen; these people have no agency, so only Super can.
// The templates are deleted without being shown to anyone: the page says whose they are and how many.
import { useEffect, useRef, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Trash2 } from 'lucide-react';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { focusAfterDialog } from '../../components/focusAfterDialog';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { superPagesHome } from '../../layout/areas';
import {
  deleteFormerAdministratorTemplates,
  formerAdministratorsQuery,
  type FormerAdministrator,
} from './formerAdministratorsApi';
import styles from './installation.module.css';

export function FormerAdministratorsScreen() {
  const queryClient = useQueryClient();
  const { data: people, dataUpdatedAt, error } = useQuery(formerAdministratorsQuery);
  const [asking, setAsking] = useState<FormerAdministrator>();
  const [busy, setBusy] = useState<string>();
  const [said, setSaid] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  // When the list on the page was read, if reading it again after a delete failed.
  const [staleSince, setStaleSince] = useState<number>();
  const heading = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    document.title = 'Former administrators’ templates — Authority Records';
  }, []);

  const remove = async (person: FormerAdministrator) => {
    setAsking(undefined);
    setSaid(undefined);
    setProblem(undefined);
    setBusy(person.userId);
    try {
      await deleteFormerAdministratorTemplates(person.userId);
      setSaid(`The narrative templates ${person.name} kept are deleted.`);
    } catch (e) {
      setProblem(e);
    } finally {
      // Refused, the list may be out of date.
      await queryClient.invalidateQueries({ queryKey: formerAdministratorsQuery.queryKey });
      const list = queryClient.getQueryState(formerAdministratorsQuery.queryKey);
      setStaleSince(list?.status === 'error' ? list.dataUpdatedAt : undefined);
      setBusy(undefined);
      // The button went with the row, or was disabled while this ran.
      focusAfterDialog(() => heading.current);
    }
  };

  const columns: DataColumn<FormerAdministrator>[] = [
    {
      id: 'name',
      header: 'Name',
      isRowHeader: true,
      phone: 'title',
      width: 14,
      wraps: true,
      cell: (p) => (
        <>
          <div>{p.name}</div>
          <div className={styles.email}>{p.email}</div>
        </>
      ),
    },
    { id: 'jurisdiction', header: 'Jurisdiction', width: 12, cell: (p) => p.jurisdiction ?? 'No longer there' },
    { id: 'count', header: 'Templates', align: 'end', cell: (p) => p.count },
    {
      id: 'actions',
      header: 'Actions',
      width: 11,
      wraps: true,
      cell: (p) => (
        <Button
          variant="danger"
          aria-label={`Delete the templates ${p.name} kept`}
          isDisabled={busy !== undefined}
          onPress={() => setAsking(p)}
        >
          <Trash2 aria-hidden="true" />
          Delete
        </Button>
      ),
    },
  ];

  return (
    <>
      <PageHeader
        eyebrow="System"
        title="Former administrators’ templates"
        meta="Narrative templates that jurisdiction administrators kept for themselves before they left"
      />
      <p className={styles.note}>
        Nobody uses these templates now, and you delete them without being shown one. They stay until you do: nothing
        deletes them by itself.
      </p>
      <p className={styles.note}>
        Somebody is listed once their Admin role is taken away on <a href={superPagesHome}>Jurisdictions</a>, under the
        jurisdiction&rsquo;s admins. The people of an agency are not listed: its own administrator does this on the
        Users screen.
      </p>
      {said && <StatusMessage kind="success" title={said} dismissible onDismiss={() => setSaid(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage
          error={problem}
          action="Could not delete the templates"
          onDismiss={() => setProblem(undefined)}
        />
      )}
      {people && staleSince === dataUpdatedAt && (
        <StatusMessage kind="warning" title="The list below could not be read again">
          <p>It still shows who had left templates before. Reload the page to see who has now.</p>
        </StatusMessage>
      )}
      <h2 ref={heading} tabIndex={-1} className={styles.listTitle}>
        Who left templates
      </h2>
      {people === undefined ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the list" />
        ) : (
          <p role="status">Loading the list…</p>
        )
      ) : (
        <DataTable
          label="Former administrators who left templates"
          columns={columns}
          rows={people}
          rowKey={(p) => p.userId}
          empty="No former administrator has left templates."
        />
      )}
      <ConfirmDialog
        isOpen={asking !== undefined}
        title="Delete their narrative templates?"
        confirmLabel="Delete"
        onCancel={() => setAsking(undefined)}
        onConfirm={() => asking && void remove(asking)}
      >
        {asking &&
          `${asking.count === 1 ? 'The template' : `The ${asking.count} templates`} ${asking.name} kept for themselves ${asking.count === 1 ? 'is' : 'are'} deleted for good, without being shown to you. Narratives already written from ${asking.count === 1 ? 'it' : 'them'} do not change.`}
      </ConfirmDialog>
    </>
  );
}
