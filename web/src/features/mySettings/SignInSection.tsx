// The signed-in user's own password and two-step sign-in. Both are pages the server draws (Pages/Account), open to anyone
// signed in, so these are plain links that leave the app; the pages say what a shared demo account can't change. Above them, who
// is signed in and every role they hold, which a narrow header leaves out or cuts short.
import { useCurrentUser } from '../../auth/session';
import styles from './mySettings.module.css';

export function SignInSection() {
  const user = useCurrentUser();
  return (
    <section aria-labelledby="my-sign-in" className={styles.section}>
      <h2 id="my-sign-in">Sign-in</h2>
      <p className={styles.who}>
        Signed in as <strong>{user.displayName ?? user.email}</strong>
        {user.roleNames.length > 0 && ` (${user.roleNames.join(', ')})`}.
      </p>
      <div className={styles.actions}>
        <a href="/account/set-password?returnUrl=%2Fapp%2Fsettings" className="standaloneLink">
          Change your password
        </a>
        <a href="/account/mfa" className="standaloneLink">
          Two-step sign-in
        </a>
      </div>
    </section>
  );
}
