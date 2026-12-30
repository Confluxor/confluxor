import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import type { Root, RootOptions } from 'react-dom/client';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { PageBoundary } from '../src/page-boundary';
import { registrationBinding } from './sign-in-fixture';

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

it.each(['/console/callback?code=synthetic-code&state='+'x'.repeat(43),
  '/console/callback?code=synthetic-code&state=short'])('refuses an unusable callback and offers sign-in again', async url => {
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null,'',url);
  await act(async () => { await import('../src/main'); });
  expect(location.search).toBe('');
  expect(location.pathname).toBe('/console/user');
  expect(screen.getByRole('button',{name:'Sign in'})).toBeTruthy();
  expect(screen.getByRole('alert').textContent).toContain('Sign-in could not be completed');
});

it('returns a completed sign-in to the page that started it and removes the authorization parameters', async () => {
  const issuer = 'https://issuer.test';
  const principal = '10000000-0000-0000-0000-000000000001';
  const config = { issuer,discovery:issuer+'/meta',authorizationEndpoint:issuer+'/authorize',tokenEndpoint:issuer+'/token',
    redirectUri:location.origin+'/console/callback',clientId:'fixture',resource:'urn:console',resourceParameter:'resource',scope:'identity:read workspace:read' };
  vi.spyOn(window,'scrollTo').mockImplementation(() => undefined);
  const identityReads: (string | null)[] = [];
  vi.spyOn(globalThis,'fetch').mockImplementation(async (input,init) => {
    const url = new URL(String(input),location.origin);
    if (url.href === config.discovery) return Response.json({ issuer,authorization_endpoint:config.authorizationEndpoint,
      token_endpoint:config.tokenEndpoint,code_challenge_methods_supported:['S256'] });
    if (url.href === config.tokenEndpoint) return Response.json({ token_type:'bearer',access_token:'synthetic-session',expires_in:600 });
    if (url.pathname === '/console/registration') return Response.json(config);
    if (url.pathname === '/api/v1/identity') {
      identityReads.push(new Headers(init?.headers).get('Authorization'));
      return Response.json({ principalId:principal });
    }
    return new Response(null,{status:404});
  });
  const state = 's'.repeat(43);
  sessionStorage.setItem('confluxor.portal.sign-in.v1',JSON.stringify({ state,verifier:'v'.repeat(43),registration:registrationBinding(config),
    purpose:'session',returnTo:'/console/admin?view=started#here',createdAt:Date.now() }));
  const mount = document.createElement('div');
  mount.id = 'root';
  document.body.appendChild(mount);
  history.replaceState(null,'','/console/callback?code=synthetic-code&state='+state);
  await act(async () => { await import('../src/main'); });
  expect(await screen.findByRole('button',{name:'Sign out'})).toBeTruthy();
  expect(location.pathname+location.search+location.hash).toBe('/console/admin?view=started#here');
  expect(identityReads).toEqual(['Bearer synthetic-session']);
  expect(screen.queryByRole('button',{name:'Sign in'})).toBeNull();
  expect(sessionStorage.length).toBe(0);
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
    ['Confluxor caught a page-rendering error.'],
    ['Confluxor encountered an application error.'],
  ]);
});
