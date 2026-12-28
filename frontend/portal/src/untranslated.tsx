import type { ReactNode } from 'react';
import { useLanguage } from './i18n';

/** Screens with no Arabic text yet stay English and left to right inside a right-to-left shell. */
export function Untranslated({ children }: { children: ReactNode }) {
  const arabic = useLanguage() === 'ar';
  return <div className="untranslated" lang={arabic ? 'en' : undefined} dir={arabic ? 'ltr' : undefined}>{children}</div>;
}
