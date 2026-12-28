// The signed-in user's own password and two-step sign-in. Both are pages the server draws (Pages/Account), open to anyone
// signed in, so these are plain links that leave the app; the pages say what a shared demo account can't change.
import styles from './mySettings.module.css';

export function SignInSection() {
  return (
    <section aria-labelledby="my-sign-in" className={styles.section}>
      <h2 id="my-sign-in">Sign-in</h2>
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
