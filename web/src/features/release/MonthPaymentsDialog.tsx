// A month's payments on records requests as a CSV for the finance office (Documents/specs/3.4-letters-and-fees.md, part
// "Fees"). The month that ended is offered first: that is the one the office asks for.
import { useState } from 'react';
import { useAgencySettings } from '../../api/agency';
import { Permissions } from '../../auth/permissions';
import { useCurrentUser } from '../../auth/session';
import { Button } from '../../components/Button';
import { ExportCsvButton } from '../../components/DownloadButtons';
import { FormDialog } from '../../components/FormDialog';
import { SelectField } from '../../components/fields';
import { toLocalInput } from '../../time/zonedTime';
import { paymentsFile } from './api';
import styles from './release.module.css';

/** The month of an agency's day ("2026-12-28") and the 23 before it, the newest first: "2026-12", "December 2026". */
export function recentMonths(today: string): { id: string; label: string }[] {
  const [year = 0, month = 1] = today.split('-').map(Number);
  return Array.from({ length: 24 }, (_, back) => {
    const first = new Date(Date.UTC(year, month - 1 - back, 1));
    return {
      id: first.toISOString().slice(0, 7),
      label: first.toLocaleDateString('en-US', { month: 'long', year: 'numeric', timeZone: 'UTC' }),
    };
  });
}

export function MonthPaymentsDialog({ onClose }: { onClose: () => void }) {
  const user = useCurrentUser();
  const zone = useAgencySettings().data?.timeZoneId;
  const [opened] = useState(() => Date.now());
  const months = zone ? recentMonths(toLocalInput(opened, zone).slice(0, 10)) : [];
  const [chosen, setChosen] = useState<string>();
  const month = chosen ?? months[1]?.id;
  const [y = 0, m = 0] = (month ?? '').split('-').map(Number);
  return (
    <FormDialog isOpen title="A month's payments" onCancel={onClose} holdsInput={false}>
      <div className={styles.dialogForm}>
        <SelectField
          label="Month"
          description="By the day paid. The file names no requester and no payer."
          options={months}
          selectedKey={month ?? null}
          onSelectionChange={setChosen}
        />
        <div className={styles.formActions}>
          {month && (
            <ExportCsvButton
              user={user}
              readPermission={Permissions.releaseRead}
              exportList={paymentsFile(y, m)}
              fallbackName={`records-request-payments-${month}.csv`}
              failure="Could not export the payments"
            />
          )}
          <Button variant="quiet" onPress={onClose}>
            Close
          </Button>
        </div>
      </div>
    </FormDialog>
  );
}
