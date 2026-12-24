// What the version of a mapping on the page matches another way than one before it (roadmap 1G.0 PR 15b): for the second person who puts a
// draft live, and for whoever is about to bring an earlier version back. Compared with the live version unless another is chosen. Only
// the matches are versions: the answers to codes are the connection's, and the ones of today count whichever version is live.
import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { DataTable, type DataColumn } from '../../components/DataTable';
import { SelectField } from '../../components/fields';
import type { MappingVersion } from './api';
import { mappingQuery, type Mapping } from './mappingApi';
import { linesOf, type Lines } from './matching';
import { ReadProblem } from './ReadProblem';
import { matchChanges, matchText, type MatchChange } from './versions';
import styles from './matching.module.css';

/** What a version is compared with at first: the live one, else the one it was copied from. */
export const comparedAtFirst = (versions: readonly MappingVersion[], shown: MappingVersion) =>
  versions.find((v) => v.status === 'Live' && v.id !== shown.id) ??
  (shown.status === 'Live' ? undefined : versions.find((v) => v.number === shown.copiedFromNumber));

export function VersionChanges({
  connectionId,
  mapping,
  lines,
  versions,
}: {
  connectionId: string;
  mapping: Mapping;
  /** The matches on the page, saved or not. */
  lines: Lines;
  versions: readonly MappingVersion[];
}) {
  const shown = mapping.version;
  const others = versions.filter((v) => v.id !== shown.id);
  const [chosen, setChosen] = useState<string>();
  const against = others.find((v) => v.id === chosen) ?? comparedAtFirst(versions, shown);
  const other = useQuery({ ...mappingQuery(connectionId, against?.id ?? ''), enabled: against !== undefined });
  if (others.length === 0) return null;

  const nameOf = (v: MappingVersion) => `Version ${v.number}${v.status === 'Live' ? ', live now' : ''}`;
  const changes =
    against && other.data?.version.id === against.id
      ? matchChanges(mapping.fields, linesOf(other.data.lines), lines)
      : undefined;
  const columns: DataColumn<MatchChange>[] = [
    { id: 'field', header: 'Our field', cell: (c) => c.field.name, isRowHeader: true, phone: 'title', width: 10 },
    {
      id: 'before',
      header: against ? nameOf(against) : '',
      cell: (c) => matchText(c.field, c.before),
      wraps: true,
      width: 14,
    },
    {
      id: 'after',
      header: `Version ${shown.number}, this one`,
      cell: (c) => matchText(c.field, c.after),
      wraps: true,
      width: 14,
    },
  ];
  return (
    <section aria-labelledby="changes-title" className={styles.section}>
      <h2 id="changes-title" tabIndex={-1}>
        {against
          ? `What differs from version ${against.number}${against.status === 'Live' ? ', live now' : ''}`
          : 'Compare'}
      </h2>
      {(others.length > 1 || !against) && (
        <div className={styles.typeChoice}>
          <SelectField
            label={`Compare version ${shown.number} with`}
            placeholder="Choose a version"
            options={others.map((v) => ({ id: v.id, label: nameOf(v) }))}
            selectedKey={against?.id ?? null}
            onSelectionChange={setChosen}
          />
        </div>
      )}
      {against && (
        <ReadProblem
          key={against.id}
          query={other}
          action={`Could not load version ${against.number}`}
          focusAfter={() => document.getElementById('changes-title')}
        />
      )}
      {against && !changes && !other.error && <p role="status">Comparing the versions…</p>}
      {against && changes?.length === 0 && (
        <p className={styles.note}>Nothing: every field is matched as in version {against.number}.</p>
      )}
      {changes && changes.length > 0 && (
        <DataTable
          label={`Fields matched another way, ${changes.length} of ${mapping.fields.length}`}
          columns={columns}
          rows={changes}
          rowKey={(c) => c.field.key}
        />
      )}
      {against && (
        <p className={styles.note}>
          The answers to codes are not part of a version: those of today count, whichever is live.
        </p>
      )}
    </section>
  );
}
