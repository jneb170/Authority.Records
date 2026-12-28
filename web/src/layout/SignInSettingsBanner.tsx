// The banner that tells an administrator this server has a sign-in setting looser than the CJIS Security Policy, or runs the public
// demo (roadmap 1.5 PR 7a, D18). The server decides whom it is for (CurrentUserResponse.SignInSettingsBelowPolicy); the demo's own
// administrator is not told of the demo. Not dismissible: it goes when the settings are put right. Which settings they are is in
// the server's log, not here.
import { AlertTriangle } from 'lucide-react';
import type { CurrentUser } from '../auth/session';
import styles from './NoAgencyBanner.module.css';

export function SignInSettingsBanner({ user }: { user: CurrentUser }) {
  if (!user.signInSettingsBelowPolicy) return null;
  return (
    <div className={styles.banner} role="status" data-testid="sign-in-settings-banner">
      <AlertTriangle aria-hidden="true" className={styles.icon} />
      <p className={styles.text}>
        This server&rsquo;s sign-in settings do not meet the CJIS Security Policy. Its log names each one when it starts.
      </p>
    </div>
  );
}
