import { createRoot } from 'react-dom/client';
import { App } from './app';
import { callback } from './auth';
import './style.css';

const root = createRoot(document.getElementById('root')!, {
  onCaughtError: () => { console.error('Confluxor caught a page-rendering error.'); },
  onUncaughtError: () => { console.error('Confluxor encountered an application error.'); },
});
async function start() {
  if (location.pathname !== '/console/callback') {
    root.render(<App />);
    return;
  }
  const result = await callback();
  history.replaceState(null, '', result.returnTo);
  root.render(<App callbackError={!result.ok} ownerAction={result.ownerAction} />);
}

void start();
