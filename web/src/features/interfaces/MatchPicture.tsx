// The matches as a picture (the owner's field mapper concept): their fields on the left, ours on the right, a line for each
// match. It only repeats the list above it, so it is folded away, takes no input and is hidden from a screen reader; it is
// not shown where the page is too narrow for two columns.
import type { MappingLine, OurField } from './mappingApi';
import { reads, type Lines } from './matching';
import type { Theirs } from './TheirField';
import styles from './matching.module.css';

/** Their fields the picture shows: the sample's, then any a line reads that the sample lacks. */
export function pictured(fields: readonly OurField[], lines: Lines, theirs: Theirs) {
  const made = fields.flatMap((f): [OurField, MappingLine][] => {
    const line = lines.get(f.key);
    return line ? [[f, line]] : [];
  });
  const left = [...new Set([...(theirs ?? []).map((t) => t.name), ...made.flatMap(([, line]) => reads(line))])].filter(
    Boolean,
  );
  const links = made.flatMap(([field, line]) =>
    reads(line)
      .filter(Boolean)
      .map((name) => ({ from: left.indexOf(name), to: fields.indexOf(field) })),
  );
  return { left, links };
}

export function MatchPicture({ fields, lines, theirs }: { fields: readonly OurField[]; lines: Lines; theirs: Theirs }) {
  const { left, links } = pictured(fields, lines, theirs);
  const rows = Math.max(left.length, fields.length);
  if (!links.length) return null;
  return (
    <details className={styles.picture}>
      <summary>Show the matches as a picture</summary>
      <p className={styles.note}>
        A line goes from each of their fields to the field of ours it makes. The list above says the same in words.
      </p>
      <div className={styles.pictureGrid} aria-hidden="true">
        <ol>
          {left.map((name, i) => (
            <li key={name} className={links.some((l) => l.from === i) ? undefined : styles.unused}>
              {name}
            </li>
          ))}
        </ol>
        {/* Each list's items are one row high, so a row's middle is at n and a half. */}
        <svg viewBox={`0 0 100 ${rows}`} preserveAspectRatio="none">
          {links.map((l) => (
            <path
              key={`${l.from} ${l.to}`}
              d={`M0 ${l.from + 0.5} C50 ${l.from + 0.5} 50 ${l.to + 0.5} 100 ${l.to + 0.5}`}
            />
          ))}
        </svg>
        <ol>
          {fields.map((f) => (
            <li key={f.key} className={lines.has(f.key) ? undefined : styles.unused}>
              {f.name}
            </li>
          ))}
        </ol>
      </div>
    </details>
  );
}
