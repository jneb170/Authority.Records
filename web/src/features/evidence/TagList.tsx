// The items a disposition request names, by their tags (roadmap 1.11, D14; PR 10b): scanned or typed into a list, each of which can be
// taken out again before it is sent.
import { Button } from '../../components/Button';
import { TagScanField } from './TagField';
import styles from './evidence.module.css';

/** What to say of a tag typed and not yet read into the list (no Enter after it): sent now, the request would leave it out unsaid. */
export function textLeftIn(id: string): string | undefined {
  const text = document.querySelector<HTMLInputElement>(`#${CSS.escape(id)}`)?.value.trim();
  return text ? `“${text}” is not in the list yet. Press Enter after it, or clear it.` : undefined;
}

/** Tags scanned or typed into a list, each of which can be taken out again. */
export function TagList({
  label,
  tags,
  onChange,
  error,
  id,
}: {
  label: string;
  tags: string[];
  onChange: (tags: string[]) => void;
  error: string | undefined;
  id: string;
}) {
  return (
    <div className={styles.stack}>
      <TagScanField
        id={id}
        label={label}
        help="Scan or type each tag, Enter after each."
        onTags={(read) => onChange([...new Set([...tags, ...read])])}
        error={error}
      />
      {tags.length > 0 && (
        <ul className={styles.tagList} aria-label="Items named">
          {tags.map((tag) => (
            <li key={tag}>
              <span className={styles.mono}>{tag}</span>
              <Button
                variant="quiet"
                aria-label={`Take out ${tag}`}
                onPress={() => {
                  onChange(tags.filter((t) => t !== tag));
                  requestAnimationFrame(() => document.getElementById(id)?.focus());
                }}
              >
                Take out
              </Button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
