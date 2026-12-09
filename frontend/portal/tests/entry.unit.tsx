import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import type { Root, RootOptions } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { PageBoundary } from '../src/page-boundary';

const mounted = vi.hoisted(() => ({root:null as Root | null, options:undefined as RootOptions | undefined}));
vi.mock('react-dom/client', async importActual => {
  const client = await importActual<typeof import('react-dom/client')>();
  return { ...client, createRoot(element:Element, options?:RootOptions) {
    mounted.options = options;
    mounted.root = client.createRoot(element, options);
    return mounted.root;
  }};
});

beforeEach(() => { vi.resetModules(); });
afterEach(async () => {
  if (mounted.root) await act(async () => mounted.root?.unmount());
  mounted.root = null;
  mounted.options = undefined;
  cleanup();
  document.body.replaceChildren();
  history.replaceState(null,'','/');
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

it.each(['valid','invalid'] as const)('renders only the %s callback result and removes the authorization parameters from browser history', async outcome => {
  const state = 'x'.repeat(43);
  const relay = vi.fn();
  vi.stubGlobal('opener',{postMessage:relay});
  vi.spyOn(window,'close').mockImplementation(() => undefined);
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null,'','/console/callback?code=synthetic-code&state='+ (outcome === 'valid' ? state : 'short'));
  await act(async () => { await import('../src/main'); });
  expect(location.search).toBe('');
  expect(screen.queryByRole('button',{name:'Sign in'})).toBeNull();
  const status = screen.getByRole('status');
  expect(status.textContent).toBe(outcome === 'valid' ? 'Return to the original portal tab.' : 'Invalid sign-in callback. Close this window and start again.');
  if (outcome === 'valid') expect(relay).toHaveBeenCalledExactlyOnceWith({kind:'orchestrix-console-code',code:'synthetic-code',state},location.origin);
  else expect(relay).not.toHaveBeenCalled();
});

it('mounts ordinary application routes behind sign-in and exposes no private controls', async () => {
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null,'','/console/admin');
  await act(async () => { await import('../src/main'); });
  expect(screen.getByRole('button',{name:'Sign in'})).toBeTruthy();
  expect(screen.queryByRole('link',{name:'Members & access'})).toBeNull();
});

it('redacts render failure details and permits recovery or a new scoped page', () => {
  let fail = true;
  function Projection() {
    if (fail) throw new Error('Unrenderable private response details');
    return <p>Validated current projection</p>;
  }
  const onCaughtError = vi.fn();
  const view = render(<PageBoundary resetKey="first"><Projection/></PageBoundary>, {onCaughtError});
  expect(screen.getByRole('alert').textContent).not.toContain('private response');
  fail = false;
  fireEvent.click(screen.getByRole('button',{name:'Reload page evidence'}));
  expect(screen.getByText('Validated current projection')).toBeTruthy();
  fail = true;
  view.rerender(<PageBoundary resetKey="first"><Projection/></PageBoundary>);
  expect(screen.getByRole('alert')).toBeTruthy();
  fail = false;
  view.rerender(<PageBoundary resetKey="next"><Projection/></PageBoundary>);
  expect(screen.getByText('Validated current projection')).toBeTruthy();
  expect(screen.queryByRole('alert')).toBeNull();
});

it('root diagnostics disclose only fixed messages for recovered and terminal render failures', async () => {
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null,'','/console/user');
  await act(async () => { await import('../src/main'); });
  const error = new Error('Synthetic confidential response');
  const log = vi.spyOn(console,'error').mockImplementation(() => undefined);
  mounted.options!.onCaughtError!(error, {componentStack:'Private component context'});
  mounted.options!.onUncaughtError!(error, {componentStack:'Private component context'});
  expect(log.mock.calls).toEqual([
    ['Orchestrix caught a page-rendering error.'],
    ['Orchestrix encountered an application error.'],
  ]);
});
