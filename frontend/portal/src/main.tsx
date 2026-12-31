import { createRoot } from 'react-dom/client';
import { App } from './app';
import { callback } from './auth';
import { t } from './i18n';
import './style.css';

const root = createRoot(document.getElementById('root')!, {
  onCaughtError: () => { console.error('Confluxor caught a page-rendering error.'); },
  onUncaughtError: () => { console.error('Confluxor encountered an application error.'); },
});
if (location.pathname === '/console/callback') {
  const accepted = callback();
  root.render(<main className="sign-in"><h1>{t('Confluxor sign-in')}</h1><p role="status">{accepted ? t('Return to the original portal tab.') : t('Invalid sign-in callback. Close this window and start again.')}</p></main>);
} else {
  root.render(<App />);
}
