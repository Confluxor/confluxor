// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://127.0.0.1:44777/"}
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../src/app';
import { localIdentityAvailable, ownerRegistrationAvailable, signIn } from '../src/auth';

const endpoint = '/api/v1/local-identity';
const secret = 'synthetic-local-bearer';
const response = (body: object, status = 200) => Response.json(body, { status });
const fixtureSignal = () => new AbortController().signal;

afterEach(() => { cleanup(); vi.restoreAllMocks(); history.replaceState(null, '', '/'); });

it('checks the local profile before the ordinary sign-in and withdraws credentials on sign-out', async () => {
  const popup = vi.spyOn(window, 'open').mockReturnValue(null);
  const fetch = vi.spyOn(globalThis, 'fetch').mockImplementation(async (input, init) => {
    const path = new URL(String(input), location.origin).pathname;
    if (path === endpoint) {
      if (init?.method === 'DELETE') {
        expect(new Headers(init.headers).get('Authorization')).toBe('Bearer ' + secret);
        return new Response(null, { status: 204 });
      }
      if (init?.method === 'POST') {
        expect(JSON.parse(String(init.body))).toEqual({ purpose: 'session' });
        return response({ accessToken: secret, expiresIn: 600 });
      }
      return response({ available: true });
    }
    if (path === '/api/v1/identity')
      return response({ principalId: '10000000-0000-0000-0000-000000000001' });
    return response({}, 404);
  });

  render(<App/>);
  const button = await screen.findByRole('button', { name: 'Sign in' });
  await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(button);
  fireEvent.click(await screen.findByRole('button', { name: 'Sign out' }));
  await waitFor(() => expect(fetch.mock.calls.filter(([, init]) => init?.method === 'DELETE')).toHaveLength(1));
  expect(popup).not.toHaveBeenCalled();
});

it('retries a failed local profile and preserves synchronous OIDC popup on explicit absence', async () => {
  const popup = vi.spyOn(window, 'open').mockReturnValue(null);
  vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(response({}, 503)).mockResolvedValueOnce(response({}, 404));
  render(<App/>);
  fireEvent.click(await screen.findByRole('button', { name: 'Retry identity check' }));
  const button = await screen.findByRole('button', { name: 'Sign in' });
  await waitFor(() => expect((button as HTMLButtonElement).disabled).toBe(false));
  fireEvent.click(button);
  expect(popup).toHaveBeenCalledOnce();
});

it.each(['bootstrap', 'exception'] as const)('gets a fresh %s credential and withdraws it idempotently', async purpose => {
  const fetch = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(response({ available: true }))
    .mockResolvedValueOnce(response({ accessToken: secret, expiresIn: 60 }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }));
  expect(await ownerRegistrationAvailable(fixtureSignal(), purpose)).toBe(true);
  const proof = await signIn(fixtureSignal(), purpose, true);
  expect(proof).toMatchObject({ secret, canReadIdentity: false });
  expect(fetch.mock.calls[1]?.[0]).toBe(endpoint);
  expect(JSON.parse(String(fetch.mock.calls[1]?.[1]?.body))).toEqual({ purpose });
  await proof.revoke?.();
  await proof.revoke?.();
  expect(fetch).toHaveBeenCalledTimes(3);
});

it.each([{}, { available: false }, { available: true, issuer: 'untrusted' }])('fails closed for malformed profiles %#', async payload => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(response(payload));
  await expect(localIdentityAvailable(fixtureSignal())).rejects.toThrow('profile');
});

it.each([0, 61, '60', null])('rejects invalid native owner expiry %#', async expiresIn => {
  vi.spyOn(globalThis, 'fetch').mockResolvedValue(response({ accessToken: secret, expiresIn }));
  await expect(signIn(fixtureSignal(), 'exception', true)).rejects.toThrow('invalid sign-in response');
});
