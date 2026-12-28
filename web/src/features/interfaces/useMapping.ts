// Which mapping a page under a connection works on: a message type its connector receives, and one version of that type's
// mapping: the one the address names, else the draft, else the live one. The field mapper, the codes and the
// sample test all choose the same way, so going from one to the next stays on the same version.
import { useQuery } from '@tanstack/react-query';
import { mappingsQuery, type Connection, type MappingVersion } from './api';
import { mappingQuery, type TypeRef } from './mappingApi';

export interface MatchSearch {
  /** The message type, as `key/version`, where the connector receives more than one. */
  type?: string | undefined;
  /** The mapping version's id. */
  mapping?: string | undefined;
}

export interface MappedType extends TypeRef {
  id: string;
  name: string;
}

/** The message types the connection's messages are mapped to; none where its connector is not mapped. */
export const mappedTypes = (connection: Connection): MappedType[] =>
  connection.connector?.mapped
    ? connection.connector.messageTypes
        .filter((t) => t.direction !== 'Outbound')
        .map((t) => ({ id: `${t.key}/${t.version}`, key: t.key, version: t.version, name: t.name }))
    : [];

const isOf = (v: MappingVersion, type: TypeRef) =>
  v.messageTypeKey === type.key && v.messageTypeVersion === type.version;

/** The version a page works on when none is named: the draft being written, else the live one. */
export const workingVersion = (versions: readonly MappingVersion[]) =>
  versions.find((v) => v.status === 'Draft') ?? versions.find((v) => v.status === 'Live');

export function chooseVersion(types: readonly MappedType[], all: readonly MappingVersion[], search: MatchSearch) {
  const named = all.find((v) => v.id === search.mapping);
  const type = (named && types.find((t) => isOf(named, t))) ?? types.find((t) => t.id === search.type) ?? types[0];
  // Newest first, as the server lists them.
  const versions = type ? all.filter((v) => isOf(v, type)) : [];
  const version = versions.find((v) => v === named) ?? workingVersion(versions);
  return { type, versions, version };
}

export function useMapping(connection: Connection, search: MatchSearch) {
  const types = mappedTypes(connection);
  const all = useQuery({ ...mappingsQuery(connection.id), enabled: types.length > 0 });
  const { type, versions, version } = chooseVersion(types, all.data ?? [], search);
  const mapping = useQuery({ ...mappingQuery(connection.id, version?.id ?? ''), enabled: version !== undefined });
  return {
    types,
    type,
    versions,
    version,
    mapping: version ? mapping.data : undefined,
    isLoading: types.length > 0 && !all.data,
    error: all.error ?? (version ? mapping.error : null),
  };
}
