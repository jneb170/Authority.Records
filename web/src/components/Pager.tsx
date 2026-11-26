import { ChevronLeft, ChevronRight } from 'lucide-react';
import { Button } from './Button';
import { SelectField } from './fields';
import styles from './Pager.module.css';

export const pageSizes = [25, 50, 100, 200] as const;

export interface PagerProps {
  /** What the list holds, for the landmark's name: "Incident pages". */
  label: string;
  page: number;
  pageSize: number;
  totalCount: number;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
}

/** Paging under a list, as ListPager does in Blazor. The range is announced politely when it changes. */
export function Pager({ label, page, pageSize, totalCount, onPageChange, onPageSizeChange }: PagerProps) {
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const first = totalCount === 0 ? 0 : (page - 1) * pageSize + 1;
  const last = Math.min(totalCount, page * pageSize);
  return (
    <nav aria-label={label} className={styles.pager}>
      <p aria-live="polite" className={styles.range}>
        {totalCount === 0
          ? 'No records'
          : `${first.toLocaleString()}–${last.toLocaleString()} of ${totalCount.toLocaleString()}`}
      </p>
      <SelectField
        label="Rows per page"
        className={styles.pageSize}
        options={pageSizes.map((s) => ({ id: String(s), label: String(s) }))}
        selectedKey={String(pageSize)}
        onSelectionChange={(key) => onPageSizeChange(Number(key))}
      />
      <div className={styles.buttons}>
        <Button aria-label="Previous page" isDisabled={page <= 1} onPress={() => onPageChange(page - 1)}>
          <ChevronLeft aria-hidden="true" />
        </Button>
        <Button aria-label="Next page" isDisabled={page >= totalPages} onPress={() => onPageChange(page + 1)}>
          <ChevronRight aria-hidden="true" />
        </Button>
      </div>
    </nav>
  );
}
