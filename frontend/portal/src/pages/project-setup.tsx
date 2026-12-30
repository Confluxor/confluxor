import { useState } from 'react';

// The native window provides this handler only when this start does not include project setup.
const native = () => (window as unknown as {
  webkit?: { messageHandlers?: { confluxorProjectSetup?: { postMessage: (request: null) => Promise<unknown> } } };
}).webkit?.messageHandlers?.confluxorProjectSetup;
export const projectSetupOffered = () => !!native();

export function ProjectSetup() {
  const [state, setState] = useState<'idle' | 'asking' | 'restarting' | 'refused'>('idle');
  async function start() {
    setState('asking');
    try {
      await native()!.postMessage(null);
      setState('restarting');
    } catch {
      setState('refused');
    }
  }
  return <>
    <p>This start does not include project setup. Turn it on to create a project. Confluxor restarts its local service and
      this window opens again.</p>
    <div className="actions">
      <button type="button" className="primary" disabled={state === 'asking' || state === 'restarting'}
        onClick={() => void start()}>Turn on project setup</button>
    </div>
    {state === 'restarting' && <p role="status">Restarting Confluxor. This window will open again.</p>}
    {state === 'refused' && <p role="status">Project setup was not turned on. Nothing was changed.</p>}
  </>;
}
