import { createHash, webcrypto } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { callback, signIn } from '../src/auth';

const origin = 'https://console.test';
const registration = { issuer:'https://issuer.test', discovery:'https://issuer.test/meta',
  authorizationEndpoint:'https://issuer.test/authorize', tokenEndpoint:'https://issuer.test/token',
  redirectUri:origin+'/console/callback', scope:'workspace:read identity:read', clientId:'test-client',
  resource:'urn:console', resourceParameter:'resource' };
const metadata = { issuer:registration.issuer, authorization_endpoint:registration.authorizationEndpoint,
  token_endpoint:registration.tokenEndpoint, code_challenge_methods_supported:['S256'] };
const secret = { token_type:'bearer', access_token:'fixture-access-token', expires_in:120 };
const reply = (data: unknown) => data instanceof Response ? data : new Response(JSON.stringify(data));
function registrationResponseOfSize(size: number) {
  const value = { ...registration, discovery:'https://issuer.test/', padding:'' };
  const base = JSON.stringify(value);
  const padding = size - Buffer.byteLength(base);
  if (padding < 0) throw new Error('Requested registration response size is too small.');
  const body = JSON.stringify({ ...value, padding:'x'.repeat(padding) });
  if (Buffer.byteLength(body) !== size) throw new Error('Registration fixture did not reach the requested byte size.');
  return new Response(body);
}
function popupFixture(handler?: (url: URL, popup: Window) => void) {
  const close = vi.fn();
  const popup = { closed:false, close, location:{ replace:vi.fn((url: string) => handler?.(new URL(url), popup as unknown as Window)) } };
  vi.spyOn(window,'open').mockReturnValue(popup as unknown as Window);
  return popup;
}
function responseSequence(...data: unknown[]) {
  const fetch = vi.spyOn(globalThis,'fetch');
  for (const body of data) fetch.mockResolvedValueOnce(reply(body));
  return fetch;
}
function deliver(url: URL, popup: Window, overrides: Record<string, string> = {}, originOverride = origin) {
  window.dispatchEvent(new MessageEvent('message', { origin:originOverride,source:popup,
    data:{kind:'confluxor-console-code',state:url.searchParams.get('state'),code:'fixture-code',...overrides} }));
}
beforeEach(() => { vi.stubGlobal('crypto',webcrypto); });
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); history.replaceState(null,'','/'); });

describe('issuer and PKCE exchange', () => {
  it('accepts a registration response Below 16,384 bytes', async () => {
    const popup = popupFixture((url,source) => deliver(url,source));
    responseSequence(registrationResponseOfSize(12000),metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:true});
    expect(popup.location.replace).toHaveBeenCalledOnce();
  });

  it('accepts a registration response of exactly 16,384 bytes', async () => {
    const popup = popupFixture((url,source) => deliver(url,source));
    responseSequence(registrationResponseOfSize(16_384),metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:true});
    expect(popup.location.replace).toHaveBeenCalledOnce();
  });
  it('rejects a registration response of 16,385 bytes before redirecting', async () => {
    const popup = popupFixture();
    const fetch = responseSequence(registrationResponseOfSize(16_385));
    await expect(signIn(new AbortController().signal)).rejects.toThrow('Sign-in failed');
    expect(fetch).toHaveBeenCalledOnce();
    expect(popup.location.replace).not.toHaveBeenCalled();
  });
  it('confirms an exact issuer and accepts the matching callback only', async () => {
    let challenge = '';
    const popup = popupFixture((url,source) => {
      expect(url.origin).toBe('https://issuer.test');
      expect(url.searchParams.get('code_challenge_method')).toBe('S256');
      expect(url.searchParams.get('resource')).toBe('urn:console');
      challenge = url.searchParams.get('code_challenge') ?? '';
      deliver(url,source,{},'https://untrusted.test');
      deliver(url,source,{state:'wrong'});
      deliver(url,source);
    });
    const fetch = responseSequence(registration,metadata,secret);
    const session = await signIn(new AbortController().signal);
    expect(session).toMatchObject({ secret:secret.access_token, canReadIdentity:true });
    expect(session.expires).toBeGreaterThan(Date.now());
    expect(popup.close).toHaveBeenCalledOnce();
    const body = fetch.mock.calls[2]?.[1]?.body as URLSearchParams;
    expect(body.get('code')).toBe('fixture-code');
    expect(createHash('sha256').update(body.get('code_verifier')!).digest('base64url')).toBe(challenge);
  });
  it.each([
    { issuer:'http://issuer.test' }, { issuer:'https://name@issuer.test' }, { issuer:'https://issuer.test?q=1' },
    { issuer:'https://issuer.test#fragment' }, { discovery:'https://different.test/discovery' },
    { redirectUri:'https://elsewhere.test/console/callback' }, { redirectUri:origin+'/different' },
    { clientId:'\n' }, { clientId:'x'.repeat(2049) }, { clientId:'bad\nvalue' }, { resourceParameter:'scope' },
  ])('rejects invalid public registration %o', async revision => {
    const popup = popupFixture();
    responseSequence({ ...registration,...revision });
    await expect(signIn(new AbortController().signal)).rejects.toThrow('Sign-in failed');
    expect(popup.location.replace).not.toHaveBeenCalled();
    expect(popup.close).toHaveBeenCalledOnce();
  });
  it.each([
    { issuer:'https://different.test' }, { authorization_endpoint:'https://different.test' },
    { token_endpoint:'https://different.test' }, { code_challenge_methods_supported:null },
    { code_challenge_methods_supported:['plain'] },
  ])('rejects conflicting issuer metadata %o', async revision => {
    const popup = popupFixture();
    responseSequence(registration,{ ...metadata,...revision });
    await expect(signIn(new AbortController().signal)).rejects.toThrow('Sign-in failed');
    expect(popup.location.replace).not.toHaveBeenCalled();
  });
  it.each([{ token_type:'Basic' }, { access_token:null }, { access_token:'invalid header\n' }, { access_token:'x'.repeat(8186) }])('rejects unsafe token responses %#', async revision => {
    popupFixture((url,source) => deliver(url,source));
    responseSequence(registration,metadata,{ ...secret,...revision });
    await expect(signIn(new AbortController().signal)).rejects.toThrow('Sign-in failed');
  });
  it('supports the existing audience form and a token with no advertised expiry', async () => {
    popupFixture((url,source) => { expect(url.searchParams.get('audience')).toBe('urn:console'); deliver(url,source); });
    responseSequence({ ...registration, resourceParameter:'audience', scope:'workspace:read' },metadata,{ ...secret, expires_in:null });
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({ expires:null, canReadIdentity:false });
  });
  it('closes the popup and discards the code on local cancellation', async () => {
    const controller = new AbortController();
    const popup = popupFixture(() => controller.abort());
    const fetch = responseSequence(registration,metadata);
    await expect(signIn(controller.signal)).rejects.toMatchObject({ name:'AbortError' });
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(popup.close).toHaveBeenCalledOnce();
  });
  it('reports popup refusal before network contact', async () => {
    vi.spyOn(window,'open').mockReturnValue(null);
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(signIn(new AbortController().signal)).rejects.toThrow('Allow the sign-in popup');
    expect(fetch).not.toHaveBeenCalled();
  });
});

describe('callback window', () => {
  it.each(['/console/callback?code=x', '/console/callback?code=x&state='+'a'.repeat(43)+'&code=y',
    '/console/callback?code=x&state='+'a'.repeat(43)+'#wrong', '/console/callback?code=x&state='+'a'.repeat(43)+'&error=failed',
    '/console/callback?code=x&state=bad', '/console/other?code=x&state='+'a'.repeat(43)])('clears and refuses invalid callback URL %#', path => {
    const postMessage = vi.fn();
    Object.defineProperty(window,'opener',{ configurable:true,value:{postMessage} });
    history.replaceState(null,'',path);
    expect(callback()).toBe(false);
    expect(location.search).toBe('');
    expect(postMessage).not.toHaveBeenCalled();
  });
  it('sends a single code to the exact origin and clears the callback URL', () => {
    const postMessage=vi.fn();
    Object.defineProperty(window,'opener',{ configurable:true,value:{postMessage} });
    const close=vi.spyOn(window,'close').mockImplementation(() => undefined);
    const state = 'a'.repeat(43);
    history.replaceState(null,'','/console/callback?code=synthetic&state='+state);
    expect(callback()).toBe(true);
    expect(postMessage).toHaveBeenCalledWith({kind:'confluxor-console-code',code:'synthetic',state},origin);
    expect(close).toHaveBeenCalledOnce();
    expect(location.search).toBe('');
  });
});

describe('fresh owner proof', () => {
  const ownerRegistration = { ...registration, scope:'installation:bootstrap', clientId:'fixture-owner', resource:'urn:owner', authenticationContext:'urn:assurance:owner' };
  it('uses the separate public owner registration with a fresh login and its exact client, audience and assurance', async () => {
    popupFixture((url, source) => {
      for (const [key,value] of Object.entries({ client_id:'fixture-owner', resource:'urn:owner', scope:'installation:bootstrap', max_age:'0', prompt:'login', acr_values:'urn:assurance:owner' }))
        expect(url.searchParams.get(key)).toBe(value);
      deliver(url,source);
    });
    const fetch = responseSequence(ownerRegistration, metadata, { ...secret, scope:'installation:bootstrap' });
    await expect(signIn(new AbortController().signal, 'bootstrap')).resolves.toMatchObject({canReadIdentity:false});
    expect(fetch.mock.calls[0]?.[0]).toBe('/console/owner-registration');
  });
  it.each([{ scope:'identity:read' }, { authenticationContext:'a b' }, { authenticationContext:'' }, { authenticationContext:'z'.repeat(513) }])('rejects alternate owner authority %#', async change => {
    const popup = popupFixture();
    responseSequence({ ...ownerRegistration, ...change });
    await expect(signIn(new AbortController().signal,'bootstrap')).rejects.toThrow('Sign-in failed');
    expect(popup.location.replace).not.toHaveBeenCalled();
  });
  it('rejects a bootstrap token returned with different scopes', async () => {
    popupFixture((url,source) => deliver(url,source));
    responseSequence(ownerRegistration,metadata,{ ...secret, scope:'installation:bootstrap workspace:admin' });
    await expect(signIn(new AbortController().signal,'bootstrap')).rejects.toThrow('Sign-in failed');
  });
});

describe('issuer scope mapping', () => {
  const provider = (scope: string) => 'https://api.example.test/'+scope;
  const scopeMappings = Object.fromEntries(['identity:read','workspace:read','installation:bootstrap','governance:exception']
    .map(scope => [provider(scope),scope]));
  const requested = provider('workspace:read')+' '+provider('identity:read');
  const ownerRegistration = { ...registration, scopeMappings, clientId:'fixture-owner', resource:'urn:owner', authenticationContext:'urn:assurance:owner' };
  it('requests provider names and recognises mapped identity access', async () => {
    popupFixture((url,source) => { expect(url.searchParams.get('scope')).toBe(requested); deliver(url,source); });
    responseSequence({ ...registration, scope:requested, scopeMappings },metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:true});
  });
  it.each([
    { scope:provider('workspace:read') }, { scope:'identity:read' }, { scope:'https://other.example.test/identity:read' }, { scope:'constructor' },
  ])('does not infer identity access from %o', async change => {
    popupFixture((url,source) => deliver(url,source));
    responseSequence({ ...registration, scopeMappings, ...change },metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:false});
  });
  it('accepts a registration without scope mappings and keeps pass-through behavior', async () => {
    popupFixture((url,source) => deliver(url,source));
    responseSequence({ ...registration, scopeMappings:null },metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:true});
  });
  it('accepts a registration with only the mappings required by its requested scopes', async () => {
    const filteredMappings = {
      [provider('workspace:read')]: 'workspace:read',
      [provider('identity:read')]: 'identity:read',
    };
    popupFixture((url,source) => {
      expect(url.searchParams.get('scope')).toBe(requested);
      deliver(url,source);
    });
    responseSequence({ ...registration, scope:requested, scopeMappings:filteredMappings },metadata,secret);
    await expect(signIn(new AbortController().signal)).resolves.toMatchObject({canReadIdentity:true});
  });
  it.each([['bootstrap','installation:bootstrap'],['exception','governance:exception']] as const)('accepts the mapped %s owner scope', async (purpose,name) => {
    const scope = provider(name);
    popupFixture((url,source) => { expect(url.searchParams.get('scope')).toBe(scope); deliver(url,source); });
    responseSequence({ ...ownerRegistration, scope },metadata,{ ...secret, scope });
    await expect(signIn(new AbortController().signal,purpose)).resolves.toMatchObject({canReadIdentity:false});
  });
  it.each([provider('identity:read'), 'installation:bootstrap'])('rejects owner registration scope %s before redirect', async scope => {
    const popup = popupFixture();
    responseSequence({ ...ownerRegistration, scope });
    await expect(signIn(new AbortController().signal,'bootstrap')).rejects.toThrow('Sign-in failed');
    expect(popup.location.replace).not.toHaveBeenCalled();
  });
  it.each([provider('identity:read'), 'https://other.example.test/unmapped'])('rejects an owner token that also carries %s', async extra => {
    const scope = provider('installation:bootstrap');
    popupFixture((url,source) => deliver(url,source));
    responseSequence({ ...ownerRegistration, scope },metadata,{ ...secret, scope:scope+' '+extra });
    await expect(signIn(new AbortController().signal,'bootstrap')).rejects.toThrow('Sign-in failed');
  });
});
