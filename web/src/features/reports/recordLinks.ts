// Where a record a report names opens in this app: its React screen, by its id. The server names only records the
// reader may open (D10, D19), so every row links.

const paths: Record<string, string> = {
  Incident: 'incidents',
  Arrest: 'arrests',
  Citation: 'citations',
  Case: 'cases',
};

/** "/app/incidents/{id}", or undefined for a record type with no screen here. */
export function recordHref(recordType: string, recordId: string): string | undefined {
  const path = paths[recordType];
  return path ? `/app/${path}/${recordId}` : undefined;
}
