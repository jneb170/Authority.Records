// What a record page prints when it is printed from the browser (roadmap 1.7, as the classic pages' PrintUseReportNotice did):
// not the page, which is no copy of the record, but a pointer to the print that is one. While a page shows it, a print of the
// browser's window holds only this notice. It is never seen on screen, and hidden from assistive technology, which reads the
// page itself.
import { useEffect, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import styles from './PrintPointer.module.css';

/** The attribute on <body> that keeps everything but the pointer out of a print. */
const marker = 'data-print-pointer';

export interface PrintPointerProps {
  /** The page whose print to use, as the sentence names it ("incident report"). */
  recordName: string;
  /** The print action's name on that page. */
  action?: string;
  /** Words in place of the default second sentence, for a record printed some other way. */
  children?: ReactNode;
}

export function PrintPointer({ recordName, action = 'Print report', children }: PrintPointerProps) {
  useEffect(() => {
    const body = document.body;
    const count = Number(body.getAttribute(marker) ?? '0') + 1;
    body.setAttribute(marker, String(count));
    return () => {
      const left = Number(body.getAttribute(marker) ?? '1') - 1;
      if (left > 0) body.setAttribute(marker, String(left));
      else body.removeAttribute(marker);
    };
  }, []);
  return createPortal(
    <div className={styles.pointer} aria-hidden="true" data-testid="print-pointer">
      <p>
        <strong>This page is not a printable copy of the record.</strong>
      </p>
      <p>
        {children ?? (
          <>
            Use <strong>{action}</strong> on the {recordName} page: the report is logged, and carries your agency’s
            handling marking and its output number on every page.
          </>
        )}
      </p>
    </div>,
    document.body,
  );
}
