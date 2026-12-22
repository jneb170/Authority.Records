// What the pages under a connection share (its fields, its codes, its sample test; roadmap 1G.0 PR 7): the connection and the
// agency's clock are read first, an unknown connection says so, and one with nothing to match is told rather than shown empty.
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { useAgencySettings } from '../../api/agency';
import { isProblem, ProblemCodes } from '../../api/problems';
import { SelectField } from '../../components/fields';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { StatusMessage } from '../../components/StatusMessage';
import { formatInstant, utcInstant } from '../../time/zonedTime';
import { connectionQuery, type Connection } from './api';
import { ConnectionNotFound } from './ConnectionScreen';
import { UnderConnection } from './InterfaceParts';
import { mappedTypes, type MappedType } from './useMapping';
import styles from './matching.module.css';

export interface PageParts {
  connection: Connection;
  /** An instant the API gave, in the agency's zone and clock. */
  when: (utc: string) => string;
}

export function ConnectionPage({
  connectionId,
  title,
  children,
}: {
  connectionId: string;
  title: string;
  children: (parts: PageParts) => ReactNode;
}) {
  const connection = useQuery(connectionQuery(connectionId));
  const { data: settings, error: settingsError } = useAgencySettings();
  const name = connection.data?.name;
  useEffect(() => {
    if (name) document.title = `${title}, ${name} — Authority Records`;
  }, [title, name]);

  if (connection.data && settings) {
    if (!mappedTypes(connection.data).length)
      return (
        <UnderConnection connection={connection.data}>
          <PageHeader eyebrow={connection.data.name} title={title} />
          <StatusMessage kind="info" title="There is nothing to match on this connection">
            <p>
              {connection.data.connectorAvailable
                ? 'Its connector reads its messages as they are.'
                : 'Its connector is not available to your agency.'}
            </p>
          </StatusMessage>
        </UnderConnection>
      );
    const when = (utc: string) => formatInstant(utcInstant(utc), settings.timeZoneId, settings.timeDisplayFormat);
    return children({ connection: connection.data, when });
  }
  if (isProblem(connection.error, ProblemCodes.notFound)) return <ConnectionNotFound />;
  if (connection.error) return <ProblemMessage error={connection.error} action="Could not load the connection" />;
  if (settingsError) return <ProblemMessage error={settingsError} action="Could not load your agency's settings" />;
  return <p role="status">Loading the connection…</p>;
}

/** Which message type the page is about, where the connector receives more than one. */
export function TypeChoice({
  types,
  type,
  onChoose,
}: {
  types: readonly MappedType[];
  type: MappedType | undefined;
  onChoose: (id: string) => void;
}) {
  if (types.length < 2) return null;
  return (
    <SelectField
      label="Message type"
      className={styles.typeChoice}
      options={types.map((t) => ({ id: t.id, label: t.name }))}
      selectedKey={type?.id ?? ''}
      onSelectionChange={(id) => {
        if (id !== type?.id) onChoose(id);
      }}
    />
  );
}
