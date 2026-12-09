import { createRoot } from 'react-dom/client';
import { App } from './app';
import { callback } from './auth';
import './style.css';

const root = createRoot(document.getElementById('root')!, {
  onCaughtError: () => { console.error('Orchestrix caught a page-rendering error.'); },
  onUncaughtError: () => { console.error('Orchestrix encountered an application error.'); },
});
if (location.pathname === '/console/callback') {
  const accepted = callback();
  root.render(<main className="sign-in"><h1>Orchestrix sign-in</h1><p role="status">{accepted ? 'Return to the original portal tab.' : 'Invalid sign-in callback. Close this window and start again.'}</p></main>);
} else {
  root.render(<App />);
}
