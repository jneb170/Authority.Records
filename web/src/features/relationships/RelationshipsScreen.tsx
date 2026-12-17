// A record's related records, one step away (classic retirement B3, the five classic Relationships pages in one screen):
// /app/{area}/by-number/{n}/relationships, over GET /api/v1/{area}/by-number/{n}/relationships. The server decides
// what is shown: a record the caller may not see is a 404 like a number not there, and a group they may see nothing of
// is left out, so the empty state says "none you can open" to a user who cannot read every record type a record links
// to, as the classic panel did. Each related record opens through its type's by-number route.
import { useEffect, type ReactNode } from 'react';
import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { ArrowLeft } from 'lucide-react';
import { isProblem, ProblemCodes } from '../../api/problems';
import { hasPermission, useCurrentUser } from '../../auth/session';
import { PageHeader } from '../../components/PageHeader';
import { ProblemMessage } from '../../components/ProblemMessage';
import { NotFoundScreen, OtherAgencyHint } from '../../layout/NotFoundScreen';
import { recordNumberPattern } from '../../layout/commandPalette';
import { areaOf, relationshipAreas, relationshipsQuery, type RelatedRecord, type RelationshipArea } from './api';
import styles from './relationships.module.css';

export function RelationshipsScreen({ area, recordNumber }: { area: RelationshipArea; recordNumber: string }) {
  const user = useCurrentUser();
  const { singular } = relationshipAreas[area];
  // At most 15 digits: a longer number would not survive as a JavaScript number and could read another record.
  const valid = recordNumberPattern.test(recordNumber);
  const number = Number(recordNumber);
  const { data, error } = useQuery({ ...relationshipsQuery(area, number), enabled: valid });
  const title = data ? `Records related to ${data.source.title}` : `Related records of ${singular} ${number}`;
  useEffect(() => {
    // A number that is not one gets the not-found page, which sets its own title.
    if (valid) document.title = `${title} — Authority Records`;
  }, [title, valid]);

  if (!valid) return <NotFoundScreen />;
  if (error)
    return (
      <>
        <ProblemMessage error={error} action={`Could not open the related records of ${singular} ${number}`} />
        {isProblem(error, ProblemCodes.notFound) && <OtherAgencyHint />}
      </>
    );
  if (!data) return <p aria-busy="true">Loading the related records…</p>;

  // Groups of a type the user cannot read are withheld, so "none in the system" is said only to a user who reads every
  // type a record links to.
  const readsEveryType = Object.values(relationshipAreas).every((a) => hasPermission(user, a.read));
  return (
    <>
      <PageHeader
        eyebrow={`${capitalised(singular)} · #${number}`}
        title={title}
        meta={data.source.subtitle ? <span>{data.source.subtitle}</span> : undefined}
        actions={
          <RecordLink area={area} recordNumber={number} className={styles.secondaryLink}>
            <ArrowLeft aria-hidden="true" />
            Back to the {singular}
          </RecordLink>
        }
      />
      {data.groups.length === 0 ? (
        <section className={styles.card} aria-labelledby="relationships-none">
          <h2 id="relationships-none" className={styles.cardTitle}>
            {readsEveryType ? 'No direct relationships found' : 'No linked records you can open'}
          </h2>
          <p className={styles.muted}>
            {readsEveryType
              ? `This ${singular} has no records linked to it directly.`
              : "Records of a type you can't open are not listed here."}
          </p>
        </section>
      ) : (
        data.groups.map((group, index) => (
          <section key={`${index}-${group.title}`} className={styles.card} aria-labelledby={`relationships-${index}`}>
            <h2 id={`relationships-${index}`} className={styles.cardTitle}>
              {group.title}{' '}
              <span className={styles.count}>
                ({group.items.length} {group.items.length === 1 ? 'record' : 'records'})
              </span>
            </h2>
            <ul className={styles.list}>
              {group.items.map((item) => (
                <li
                  key={`${item.recordType}-${item.recordNumber}-${item.relationshipLabel ?? ''}`}
                  className={styles.item}
                >
                  <Related item={item} />
                </li>
              ))}
            </ul>
          </section>
        ))
      )}
    </>
  );
}

function Related({ item }: { item: RelatedRecord }) {
  const area = areaOf(item.recordType);
  const what = [`${item.recordType} #${item.recordNumber}`, item.relationshipLabel, item.subtitle].filter(Boolean);
  return (
    <>
      {area ? (
        <RecordLink area={area} recordNumber={item.recordNumber} className={styles.itemTitle}>
          {item.title}
        </RecordLink>
      ) : (
        <span className={styles.itemTitle}>{item.title}</span>
      )}
      <span className={styles.muted}>{what.join(' · ')}</span>
    </>
  );
}

/** A link to a record by its number: its type's by-number route, which replaces itself with the record's own screen. */
export function RecordLink({
  area,
  recordNumber,
  className,
  children,
}: {
  area: RelationshipArea;
  recordNumber: number;
  className?: string;
  children: ReactNode;
}) {
  const params = { recordNumber: String(recordNumber) };
  switch (area) {
    case 'incidents':
      return (
        <Link to="/incidents/by-number/$recordNumber" params={params} className={className}>
          {children}
        </Link>
      );
    case 'arrests':
      return (
        <Link to="/arrests/by-number/$recordNumber" params={params} className={className}>
          {children}
        </Link>
      );
    case 'citations':
      return (
        <Link to="/citations/by-number/$recordNumber" params={params} className={className}>
          {children}
        </Link>
      );
    case 'names':
      return (
        <Link to="/names/by-number/$recordNumber" params={params} className={className}>
          {children}
        </Link>
      );
    case 'locations':
      return (
        <Link to="/locations/by-number/$recordNumber" params={params} className={className}>
          {children}
        </Link>
      );
  }
}

const capitalised = (text: string) => text.charAt(0).toUpperCase() + text.slice(1);
