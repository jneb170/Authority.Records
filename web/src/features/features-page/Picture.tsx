// One picture with its caption. It opens at full size in a new tab: a computer's screen is too small to read on a phone.
import type { ReactNode } from 'react';
import type { PictureFile } from './pictures';
import styles from './FeaturesScreen.module.css';

export function Picture({
  picture,
  eager = false,
  children,
}: {
  picture: PictureFile;
  /** In view when the page opens: every other picture loads as the page is scrolled to it. */
  eager?: boolean;
  children: ReactNode;
}) {
  return (
    <figure className={styles.picture}>
      <a href={picture.src} target="_blank" rel="noopener">
        <img
          src={picture.src}
          width={picture.width}
          height={picture.height}
          alt={picture.alt}
          loading={eager ? 'eager' : 'lazy'}
        />
        <span className="sr-only"> Opens at full size in a new tab.</span>
      </a>
      <figcaption>{children}</figcaption>
    </figure>
  );
}
