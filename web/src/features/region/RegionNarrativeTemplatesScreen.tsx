// The narrative templates a region gives its agencies (roadmap 3.11, D32): each says which agencies hide it, and every change is
// asked about first, because it reaches the writers of every agency at once and their administrators did not make it. For a
// jurisdiction administrator, as the region's settings are; the route answers "Page not found" to anyone else.
import { useEffect, useState } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { Pencil, Plus, Power, PowerOff } from 'lucide-react';
import { narrativeTemplatesRoot } from '../../api/narrativeTemplates';
import { Button } from '../../components/Button';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import { NarrativeTemplateDialog } from '../../components/NarrativeTemplateDialog';
import { NarrativeTemplateItem } from '../../components/NarrativeTemplateItem';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import styles from '../../components/NarrativeTemplates.module.css';
import {
  createRegionNarrativeTemplate,
  regionNarrativeTemplatesQuery,
  setRegionNarrativeTemplateActive,
  updateRegionNarrativeTemplate,
  type RegionNarrativeTemplate,
} from './api';

/** Who keeps a change from reaching their writers; nothing when nobody does. */
const exceptions = (hiddenBy: string[]) =>
  hiddenBy.length > 0 ? ` These agencies hide it and stay as they are: ${hiddenBy.join(', ')}.` : '';

export function RegionNarrativeTemplatesScreen() {
  const queryClient = useQueryClient();
  const { data, error } = useQuery(regionNarrativeTemplatesQuery);
  const [editing, setEditing] = useState<RegionNarrativeTemplate | 'new'>();
  const [switching, setSwitching] = useState<RegionNarrativeTemplate>();
  const [notice, setNotice] = useState<string>();
  const [problem, setProblem] = useState<unknown>();
  const [busy, setBusy] = useState<string>();

  useEffect(() => {
    document.title = 'Region narrative templates — Authority Records';
  }, []);

  const refresh = () => queryClient.invalidateQueries({ queryKey: narrativeTemplatesRoot });
  const edit = (template: RegionNarrativeTemplate | 'new') => {
    setNotice(undefined);
    setProblem(undefined);
    setEditing(template);
  };
  const toggle = async (t: RegionNarrativeTemplate) => {
    setSwitching(undefined);
    setNotice(undefined);
    setProblem(undefined);
    setBusy(t.id);
    try {
      await setRegionNarrativeTemplateActive(t.id, !t.isActive);
      await refresh();
      setNotice(t.isActive ? `"${t.name}" is switched off in every agency.` : `"${t.name}" is switched on.`);
    } catch (e) {
      setProblem(e);
      // Refused, what is shown may be out of date.
      await refresh();
    } finally {
      setBusy(undefined);
    }
  };

  const changing = editing === 'new' ? undefined : editing;
  return (
    <>
      <PageHeader
        eyebrow="Administration"
        title="Region narrative templates"
        meta="Headings and prompts every agency of your region offers its writers"
        actions={
          <Button variant="primary" onPress={() => edit('new')}>
            <Plus aria-hidden="true" />
            New template
          </Button>
        }
      />
      <p className={styles.note}>
        A template reaches the writers of every agency as soon as you save it, beside the agency&rsquo;s own. An agency can hide
        one and can&rsquo;t change it. Agree the text with the agencies first, and with the prosecutor who reads the reports.
      </p>
      {notice && <StatusMessage kind="success" title={notice} dismissible onDismiss={() => setNotice(undefined)} />}
      {problem !== undefined && (
        <ProblemMessage error={problem} action="Could not change the template" onDismiss={() => setProblem(undefined)} />
      )}
      {!data ? (
        error ? (
          <ProblemMessage error={error} action="Could not load the region's narrative templates" />
        ) : (
          <p role="status">Loading the region&rsquo;s narrative templates…</p>
        )
      ) : data.length === 0 ? (
        <p className={styles.note}>The region has no narrative templates yet. Each agency has its own.</p>
      ) : (
        <ul className={styles.list} aria-label="Region narrative templates">
          {data.map((t) => (
            <NarrativeTemplateItem
              key={t.id}
              template={t}
              state={t.isActive ? 'On' : 'Off'}
              headingLevel={2}
              notes={
                <p className={styles.codes}>
                  {t.hiddenBy.length > 0
                    ? `Hidden by: ${t.hiddenBy.join(', ')}`
                    : t.isActive
                      ? 'No agency hides it'
                      : 'No agency offers it'}
                </p>
              }
            >
              <Button onPress={() => edit(t)}>
                <Pencil aria-hidden="true" />
                Change <span className="sr-only">{t.name}</span>
              </Button>
              <Button onPress={() => setSwitching(t)} isPending={busy === t.id}>
                {t.isActive ? <PowerOff aria-hidden="true" /> : <Power aria-hidden="true" />}
                {t.isActive ? 'Switch off' : 'Switch on'} <span className="sr-only">{t.name}</span>
              </Button>
            </NarrativeTemplateItem>
          ))}
        </ul>
      )}
      {editing && (
        <NarrativeTemplateDialog
          title={changing ? `Change "${changing.name}"` : 'New region template'}
          template={changing}
          save={(body, edition) =>
            changing
              ? updateRegionNarrativeTemplate(changing.id, { ...body, edition })
              : createRegionNarrativeTemplate(body)
          }
          // One that is switched off reaches nobody until it is switched on, which asks for itself.
          confirm={
            changing && !changing.isActive
              ? undefined
              : (name) =>
                  changing
                    ? {
                        title: 'Change it in every agency?',
                        confirmLabel: 'Change in every agency',
                        body: `Every agency offers "${name}" as it now reads, at once. Narratives already written from it do not change.${exceptions(changing.hiddenBy)}`,
                      }
                    : {
                        title: 'Add it to every agency?',
                        confirmLabel: 'Add to every agency',
                        body: `Every agency offers "${name}" to its writers at once, until the agency hides it.`,
                      }
          }
          onCancel={() => setEditing(undefined)}
          onChangedMeanwhile={refresh}
          onSaved={async (name) => {
            setEditing(undefined);
            await refresh();
            setNotice(`"${name}" is saved.`);
          }}
        >
          <p className={styles.note}>
            Write headings and prompts in square brackets for the writer to replace. Do not put names, numbers or other facts of
            a real record in a template: every agency of the region reads it.
          </p>
        </NarrativeTemplateDialog>
      )}
      <ConfirmDialog
        isOpen={switching !== undefined}
        title={switching?.isActive ? 'Switch it off in every agency?' : 'Switch it on in every agency?'}
        confirmLabel={switching?.isActive ? 'Switch off' : 'Switch on'}
        confirmVariant={switching?.isActive ? 'danger' : 'primary'}
        onCancel={() => setSwitching(undefined)}
        onConfirm={() => switching && void toggle(switching)}
      >
        {switching &&
          (switching.isActive
            ? `No agency offers "${switching.name}" any more. It is kept here, and you can switch it on again.`
            : `Every agency offers "${switching.name}" to its writers at once.${exceptions(switching.hiddenBy)}`)}
      </ConfirmDialog>
    </>
  );
}
