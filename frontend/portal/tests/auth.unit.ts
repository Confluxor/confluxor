import { createHash, webcrypto } from 'node:crypto';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { callback, signIn, takeCompletedSignIn } from '../src/auth';
import { registrationBinding } from './sign-in-fixture';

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
const pendingKey = 'confluxor.portal.sign-in.v1';
function responseSequence(...data: unknown[]) {
  const fetch = vi.spyOn(globalThis,'fetch');
  for (const body of data) fetch.mockResolvedValueOnce(reply(body));
  return fetch;
}
function setCallback(state: string, code = 'fixture-code', suffix = '') {
  history.replaceState(null,'','/console/callback?code='+encodeURIComponent(code)+'&state='+encodeURIComponent(state)+suffix);
}
function transaction(overrides: Record<string, unknown> = {}) {
  sessionStorage.setItem(pendingKey,JSON.stringify({ state:'s'.repeat(43),verifier:'v'.repeat(43),registration:registrationBinding(registration),purpose:'session',returnTo:'/console/user/workspace/tasks?filter=open#row',createdAt:Date.now(),...overrides }));
}
beforeEach(() => { vi.stubGlobal('crypto',webcrypto); sessionStorage.clear(); history.replaceState(null,'','/console/user/workspace/tasks?filter=open#row'); });
afterEach(() => {
  for (const purpose of ['session','bootstrap','exception'] as const) takeCompletedSignIn(purpose);
  vi.restoreAllMocks(); vi.unstubAllGlobals(); sessionStorage.clear(); history.replaceState(null,'','/');
});

describe('same-tab authorization redirect and PKCE exchange', () => {
  it.each([['Below 16,384 bytes',12_000],['of exactly 16,384 bytes',16_384]] as const)('accepts a registration response %s', async (_label,size) => {
    const redirect = vi.fn();
    responseSequence(registrationResponseOfSize(size),metadata,registrationResponseOfSize(size),metadata,secret);
    await expect(signIn(new AbortController().signal,'session',false,redirect)).resolves.toBeNull();
    expect(redirect).toHaveBeenCalledOnce();
    setCallback(new URL(redirect.mock.calls[0]![0]!).searchParams.get('state')!);
    await expect(callback()).resolves.toMatchObject({ok:true});
    expect(takeCompletedSignIn('session')).toMatchObject({canReadIdentity:true});
  });
  it('rejects a registration response of 16,385 bytes before redirecting', async () => {
    const redirect = vi.fn();
    const fetch = responseSequence(registrationResponseOfSize(16_385));
    await expect(signIn(new AbortController().signal,'session',false,redirect)).rejects.toThrow('Sign-in failed');
    expect(fetch).toHaveBeenCalledOnce();
    expect(redirect).not.toHaveBeenCalled();
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
  });
  it('uses state and S256 PKCE, then exchanges the callback code with the matching verifier once', async () => {
    const redirect = vi.fn();
    const fetch = vi.spyOn(globalThis,'fetch');
    for (const item of [registration,metadata,registration,metadata,secret]) fetch.mockResolvedValueOnce(reply(item));
    await expect(signIn(new AbortController().signal,'session',false,redirect)).resolves.toBeNull();
    const authorization = new URL(redirect.mock.calls[0]![0]!);
    const state = authorization.searchParams.get('state')!;
    const saved = JSON.parse(sessionStorage.getItem(pendingKey)!);
    expect(authorization.origin).toBe('https://issuer.test');
    expect(authorization.searchParams.get('redirect_uri')).toBe(registration.redirectUri);
    expect(authorization.searchParams.get('code_challenge_method')).toBe('S256');
    expect(authorization.searchParams.get('resource')).toBe('urn:console');
    expect(saved).toMatchObject({state,purpose:'session',returnTo:'/console/user/workspace/tasks?filter=open#row'});
    const challenge = authorization.searchParams.get('code_challenge');
    setCallback(state);
    const result = await callback();
    expect(result).toEqual({ok:true,returnTo:'/console/user/workspace/tasks?filter=open#row'});
    expect(location.search).toBe('');
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    const session = takeCompletedSignIn('session');
    expect(session).toMatchObject({secret:secret.access_token,canReadIdentity:true});
    expect(session?.expires).toBeGreaterThan(Date.now());
    expect(takeCompletedSignIn('session')).toBeUndefined();
    const body = fetch.mock.calls.at(-1)?.[1]?.body as URLSearchParams;
    expect(body.get('code')).toBe('fixture-code');
    expect(body.get('redirect_uri')).toBe(registration.redirectUri);
    expect(createHash('sha256').update(body.get('code_verifier')!).digest('base64url')).toBe(challenge);
  });
  it.each([
    { issuer:'http://issuer.test' }, { issuer:'https://name@issuer.test' }, { issuer:'https://issuer.test?q=1' },
    { issuer:'https://issuer.test#fragment' }, { discovery:'https://different.test/discovery' },
    { redirectUri:'https://elsewhere.test/console/callback' }, { redirectUri:origin+'/different' },
    { clientId:'\n' }, { clientId:'x'.repeat(2049) }, { clientId:'bad\nvalue' }, { resourceParameter:'scope' },
  ])('rejects invalid public registration %o before redirect', async revision => {
    const redirect = vi.fn(); responseSequence({ ...registration,...revision });
    await expect(signIn(new AbortController().signal,'session',false,redirect)).rejects.toThrow('Sign-in failed');
    expect(redirect).not.toHaveBeenCalled();
  });
  it.each([
    { issuer:'https://different.test' }, { authorization_endpoint:'https://different.test' },
    { token_endpoint:'https://different.test' }, { code_challenge_methods_supported:null },
    { code_challenge_methods_supported:['plain'] },
  ])('rejects conflicting issuer metadata %o before redirect', async revision => {
    const redirect = vi.fn(); responseSequence(registration,{ ...metadata,...revision });
    await expect(signIn(new AbortController().signal,'session',false,redirect)).rejects.toThrow('Sign-in failed');
    expect(redirect).not.toHaveBeenCalled();
  });
  it('supports audience registrations', async () => {
    const redirect = vi.fn(); responseSequence({ ...registration,resourceParameter:'audience',scope:'workspace:read' },metadata);
    await signIn(new AbortController().signal,'session',false,redirect);
    expect(new URL(redirect.mock.calls[0]![0]!).searchParams.get('audience')).toBe('urn:console');
  });
  it('preserves force-fresh owner authentication for bootstrap and exception', async () => {
    for (const [purpose,scope,path] of [['bootstrap','installation:bootstrap','/console/owner-registration'],
      ['exception','governance:exception','/console/exception-owner-registration']] as const) {
      const config = { ...registration,scope,clientId:'fixture-owner',resource:'urn:owner',authenticationContext:'urn:assurance:owner' };
      const redirect = vi.fn();
      const fetch = responseSequence(config,metadata);
      await signIn(new AbortController().signal,purpose,false,redirect);
      const url = new URL(redirect.mock.calls[0]![0]!);
      expect(url.searchParams.get('prompt')).toBe('login');
      expect(url.searchParams.get('max_age')).toBe('0');
      expect(url.searchParams.get('acr_values')).toBe('urn:assurance:owner');
      expect(url.searchParams.get('client_id')).toBe('fixture-owner');
      expect(url.searchParams.get('scope')).toBe(scope);
      expect(fetch.mock.calls[0]?.[0]).toBe(path);
      sessionStorage.clear(); vi.restoreAllMocks();
    }
  });
  it('stores only the non-secret owner action and keeps owner proof in memory across the redirect', async () => {
    const ownerRegistration = { ...registration,scope:'installation:bootstrap',clientId:'fixture-owner',resource:'urn:owner',authenticationContext:'urn:assurance:owner' };
    const principal = '00000000-0000-0000-0000-000000000001';
    const ownerAction = { purpose:'bootstrap',principal,create:true,
      intent:{operation:'00000000-0000-0000-0000-000000000002',displayName:'Café',expectedRevision:0,expectedOwner:principal} } as const;
    const redirect = vi.fn();
    responseSequence(registration,metadata,secret);
    transaction(); setCallback('s'.repeat(43));
    await callback();
    expect(takeCompletedSignIn('session')).toMatchObject({secret:secret.access_token});
    responseSequence(ownerRegistration,metadata,ownerRegistration,metadata,{...secret,scope:'installation:bootstrap'});
    await expect(signIn(new AbortController().signal,'bootstrap',false,redirect,ownerAction)).resolves.toBeNull();
    const state = new URL(redirect.mock.calls[0]![0]!).searchParams.get('state')!;
    const stored = sessionStorage.getItem(pendingKey)!;
    expect(Object.keys(JSON.parse(stored)).sort()).toEqual(['createdAt','ownerAction','purpose','registration','returnTo','state','verifier']);
    expect(JSON.parse(stored).ownerAction).toEqual(ownerAction);
    expect(stored).not.toContain(secret.access_token);
    setCallback(state);
    await expect(callback()).resolves.toMatchObject({ok:true,ownerAction});
    expect(sessionStorage.length).toBe(0);
    expect(takeCompletedSignIn('session')).toBeUndefined();
    expect(takeCompletedSignIn('bootstrap')).toMatchObject({secret:secret.access_token,canReadIdentity:false});
  });
  it.each([undefined,{purpose:'exception'},{purpose:'bootstrap',principal:'bad',create:false},
    {purpose:'bootstrap',principal:'00000000-0000-0000-0000-000000000001',create:true},
  ])('refuses an owner callback with an unusable action before exchanging the code %#', async ownerAction => {
    transaction({purpose:'bootstrap',ownerAction}); setCallback('s'.repeat(43));
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(fetch).not.toHaveBeenCalled();
  });
  it('refuses an owner proof that is already expired', async () => {
    const ownerRegistration = { ...registration,scope:'installation:bootstrap',authenticationContext:'owner' };
    transaction({purpose:'bootstrap',registration:registrationBinding(ownerRegistration),
      ownerAction:{purpose:'bootstrap',principal:'00000000-0000-0000-0000-000000000001',create:false}});
    setCallback('s'.repeat(43));
    responseSequence(ownerRegistration,metadata,{...secret,expires_in:0});
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(takeCompletedSignIn('bootstrap')).toBeUndefined();
  });
  it.each([{ token_type:'Basic' }, { access_token:null }, { access_token:'invalid header\n' }, { access_token:'x'.repeat(8186) }])('rejects unsafe token responses %#', async revision => {
    transaction(); setCallback('s'.repeat(43));
    const fetch = responseSequence(registration,metadata,{ ...secret,...revision });
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(takeCompletedSignIn('session')).toBeUndefined();
  });
  it('supports a token with no advertised expiry and no identity scope', async () => {
    const config = { ...registration,scope:'workspace:read' };
    transaction({registration:registrationBinding(config)}); setCallback('s'.repeat(43));
    responseSequence(config,metadata,{ ...secret,expires_in:null });
    await expect(callback()).resolves.toMatchObject({ok:true});
    expect(takeCompletedSignIn('session')).toMatchObject({expires:null,canReadIdentity:false});
  });
  it('ignores an external return target and completes only at the portal root', async () => {
    const fetch = responseSequence(registration,metadata,secret);
    transaction({returnTo:'https://elsewhere.test/steal'});
    setCallback('s'.repeat(43));
    await expect(callback()).resolves.toEqual({ok:true,returnTo:'/console'});
    expect(fetch).toHaveBeenCalledTimes(3);
  });
  it.each([
    ['missing transaction',null], ['tampered state','wrong'],
  ])('refuses callback with %s and consumes the transaction', async (_label,stateValue) => {
    if (stateValue) transaction();
    const state = stateValue === 'wrong' ? 't'.repeat(43) : 's'.repeat(43);
    setCallback(state);
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toEqual({ok:false,returnTo:stateValue ? '/console/user/workspace/tasks?filter=open#row' : '/console'});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(location.search).toBe('');
    expect(fetch).not.toHaveBeenCalled();
  });
  it.each([
    '/console/callback?code=fixture-code',
    '/console/callback?code=fixture-code&state='+'s'.repeat(43)+'&state='+'s'.repeat(43),
    '/console/callback?code=fixture-code&state='+'s'.repeat(43)+'&code=second',
    '/console/callback?code=fixture-code&state='+'s'.repeat(43)+'#fragment',
    '/console/callback?error=access_denied&state='+'s'.repeat(43),
    '/console/other?code=fixture-code&state='+'s'.repeat(43),
  ])('refuses malformed callback URL %s and removes the transaction', async path => {
    transaction(); history.replaceState(null,'',path);
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(location.search).toBe('');
    expect(fetch).not.toHaveBeenCalled();
  });
  it.each([
    ['an oversized code','?code='+'x'.repeat(4097)+'&state='+'s'.repeat(43)],
    ['an error beside a valid code','?code=fixture-code&state='+'s'.repeat(43)+'&error=failed'],
  ])('refuses a callback with %s before exchanging the code', async (_label,query) => {
    transaction(); history.replaceState(null,'','/console/callback'+query);
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(location.search).toBe('');
    expect(fetch).not.toHaveBeenCalled();
  });
  it('refuses a badly formed state even when the stored transaction has the same value', async () => {
    transaction({state:'bad'}); setCallback('bad');
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(location.search).toBe('');
    expect(fetch).not.toHaveBeenCalled();
  });
  it('refuses an expired transaction before exchanging the code', async () => {
    transaction({createdAt:Date.now()-600_001}); setCallback('s'.repeat(43));
    const fetch = vi.spyOn(globalThis,'fetch');
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(fetch).not.toHaveBeenCalled();
  });
  it('does not redirect or store a transaction when sign-in is aborted after the issuer loads', async () => {
    const controller = new AbortController();
    const redirect = vi.fn();
    const fetch = responseSequence(registration,metadata);
    vi.spyOn(webcrypto.subtle,'digest').mockImplementationOnce(async () => { controller.abort(); return new ArrayBuffer(32); });
    await expect(signIn(controller.signal,'session',false,redirect)).rejects.toMatchObject({name:'AbortError'});
    expect(fetch).toHaveBeenCalledTimes(2);
    expect(redirect).not.toHaveBeenCalled();
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
  });
  it('removes the transaction when code exchange fails', async () => {
    transaction(); setCallback('s'.repeat(43));
    responseSequence(registration,metadata,{token_type:'bearer',access_token:'bad token'});
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(takeCompletedSignIn('session')).toBeUndefined();
  });
  it('rejects a replayed callback safely and offers a clean sign-in page', async () => {
    transaction(); setCallback('s'.repeat(43));
    responseSequence(registration,metadata,secret);
    await expect(callback()).resolves.toMatchObject({ok:true});
    history.replaceState(null,'','/console/callback?code=fixture-code&state='+'s'.repeat(43));
    await expect(callback()).resolves.toEqual({ok:false,returnTo:'/console'});
    expect(location.search).toBe('');
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
  });
});

describe('registration binding', () => {
  const owner = { ...registration,scope:'installation:bootstrap',clientId:'fixture-owner',resource:'urn:owner',authenticationContext:'urn:assurance:owner' };
  const ownerAction = { purpose:'bootstrap',principal:'00000000-0000-0000-0000-000000000001',create:false } as const;
  const other = 'https://replacement.test';
  // Each replacement is valid on its own, with matching issuer metadata, so only the binding can refuse it.
  async function returnWith(purpose: 'session' | 'bootstrap', initial: typeof registration, change: object) {
    const current = { ...initial,...change };
    const redirect = vi.fn();
    const fetch = responseSequence(initial,metadata,current,{ ...metadata,issuer:current.issuer,
      authorization_endpoint:current.authorizationEndpoint,token_endpoint:current.tokenEndpoint },secret);
    await signIn(new AbortController().signal,purpose,false,redirect,purpose === 'bootstrap' ? ownerAction : undefined);
    setCallback(new URL(redirect.mock.calls[0]![0]!).searchParams.get('state')!);
    const result = await callback();
    return { result, posts:fetch.mock.calls.filter(([,init]) => init?.method === 'POST').length };
  }
  it.each([
    ['issuer',{ issuer:other,discovery:other+'/meta' }], ['discovery',{ discovery:'https://issuer.test/other' }],
    ['authorization endpoint',{ authorizationEndpoint:other+'/authorize' }], ['token endpoint',{ tokenEndpoint:other+'/token' }],
    ['client',{ clientId:'replacement-client' }], ['resource',{ resource:'urn:replacement' }],
    ['resource parameter',{ resourceParameter:'audience' }], ['scope',{ scope:'workspace:read' }],
  ])('refuses the callback without a token request when the %s changes during sign-in', async (_label,change) => {
    const { result, posts } = await returnWith('session',registration,change);
    expect(result).toMatchObject({ok:false});
    expect(posts).toBe(0);
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
    expect(takeCompletedSignIn('session')).toBeUndefined();
  });
  it.each([
    ['authentication context',{ authenticationContext:'urn:assurance:weaker' }], ['client',{ clientId:'replacement-client' }],
    ['token endpoint',{ tokenEndpoint:other+'/token' }],
  ])('refuses the owner callback without a token request when the %s changes during sign-in', async (_label,change) => {
    const { result, posts } = await returnWith('bootstrap',owner,change);
    expect(result).toMatchObject({ok:false});
    expect(posts).toBe(0);
    expect(takeCompletedSignIn('bootstrap')).toBeUndefined();
  });
  it.each([['session',registration],['bootstrap',owner]] as const)('exchanges the %s code once when the registration is unchanged', async (purpose,config) => {
    await expect(returnWith(purpose,config,{})).resolves.toMatchObject({result:{ok:true},posts:1});
  });
  it('refuses a stored transaction that has no registration binding', async () => {
    transaction({registration:undefined}); setCallback('s'.repeat(43));
    const fetch = responseSequence(registration,metadata,secret);
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(fetch.mock.calls.some(([,init]) => init?.method === 'POST')).toBe(false);
  });
});

describe('fresh owner proof', () => {
  const ownerRegistration = { ...registration,scope:'installation:bootstrap',clientId:'fixture-owner',resource:'urn:owner',authenticationContext:'urn:assurance:owner' };
  const ownerAction = { purpose:'bootstrap',principal:'00000000-0000-0000-0000-000000000001',create:false } as const;
  it.each([{ scope:'identity:read' }, { authenticationContext:'a b' }, { authenticationContext:'' }, { authenticationContext:'z'.repeat(513) }])('rejects alternate owner authority %#', async change => {
    const redirect = vi.fn();
    responseSequence({ ...ownerRegistration,...change },metadata);
    await expect(signIn(new AbortController().signal,'bootstrap',false,redirect,ownerAction)).rejects.toThrow('Sign-in failed');
    expect(redirect).not.toHaveBeenCalled();
    expect(sessionStorage.getItem(pendingKey)).toBeNull();
  });
  it('rejects a bootstrap token returned with different scopes', async () => {
    transaction({purpose:'bootstrap',registration:registrationBinding(ownerRegistration),ownerAction}); setCallback('s'.repeat(43));
    const fetch = responseSequence(ownerRegistration,metadata,{ ...secret,scope:'installation:bootstrap workspace:admin' });
    await expect(callback()).resolves.toMatchObject({ok:false});
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(takeCompletedSignIn('bootstrap')).toBeUndefined();
  });
});

describe('issuer scope mapping', () => {
  const provider = (scope: string) => 'https://api.example.test/'+scope;
  const scopeMappings = Object.fromEntries(['identity:read','workspace:read','installation:bootstrap','governance:exception']
    .map(scope => [provider(scope),scope]));
  const requested = provider('workspace:read')+' '+provider('identity:read');
  const ownerRegistration = { ...registration, scopeMappings, clientId:'fixture-owner', resource:'urn:owner', authenticationContext:'urn:assurance:owner' };
  const id = '00000000-0000-0000-0000-000000000001';
  const ownerActions = { bootstrap:{ purpose:'bootstrap',principal:id,create:false }, exception:{ purpose:'exception',workspace:id,grant:id } } as const;
  async function roundTrip(purpose: 'session' | 'bootstrap' | 'exception', config: object, token: object = secret) {
    const redirect = vi.fn();
    const fetch = responseSequence(config,metadata,config,metadata,token);
    await signIn(new AbortController().signal,purpose,false,redirect,purpose === 'session' ? undefined : ownerActions[purpose]);
    const authorization = new URL(redirect.mock.calls[0]![0]!);
    setCallback(authorization.searchParams.get('state')!);
    const result = await callback();
    // The fifth request is the token exchange, so a refusal here is about the returned token and not the registration.
    expect(fetch).toHaveBeenCalledTimes(5);
    return { scope:authorization.searchParams.get('scope'), ok:result.ok, completed:takeCompletedSignIn(purpose) };
  }
  it('requests provider names and recognises mapped identity access', async () => {
    await expect(roundTrip('session',{ ...registration, scope:requested, scopeMappings }))
      .resolves.toMatchObject({scope:requested,ok:true,completed:{canReadIdentity:true}});
  });
  it.each([
    { scope:provider('workspace:read') }, { scope:'identity:read' }, { scope:'https://other.example.test/identity:read' }, { scope:'constructor' },
  ])('does not infer identity access from %o', async change => {
    await expect(roundTrip('session',{ ...registration, scopeMappings, ...change })).resolves.toMatchObject({ok:true,completed:{canReadIdentity:false}});
  });
  it('accepts a registration without scope mappings and keeps pass-through behavior', async () => {
    await expect(roundTrip('session',{ ...registration, scopeMappings:null })).resolves.toMatchObject({ok:true,completed:{canReadIdentity:true}});
  });
  it('accepts a registration with only the mappings required by its requested scopes', async () => {
    const filteredMappings = {
      [provider('workspace:read')]: 'workspace:read',
      [provider('identity:read')]: 'identity:read',
    };
    await expect(roundTrip('session',{ ...registration, scope:requested, scopeMappings:filteredMappings }))
      .resolves.toMatchObject({scope:requested,ok:true,completed:{canReadIdentity:true}});
  });
  it.each([['bootstrap','installation:bootstrap'],['exception','governance:exception']] as const)('accepts the mapped %s owner scope', async (purpose,name) => {
    const scope = provider(name);
    await expect(roundTrip(purpose,{ ...ownerRegistration, scope },{ ...secret, scope })).resolves.toMatchObject({scope,ok:true,completed:{canReadIdentity:false}});
  });
  it.each([provider('identity:read'), 'installation:bootstrap'])('rejects owner registration scope %s before redirect', async scope => {
    const redirect = vi.fn();
    responseSequence({ ...ownerRegistration, scope },metadata);
    await expect(signIn(new AbortController().signal,'bootstrap',false,redirect,ownerActions.bootstrap)).rejects.toThrow('Sign-in failed');
    expect(redirect).not.toHaveBeenCalled();
  });
  it.each([provider('identity:read'), 'https://other.example.test/unmapped'])('rejects an owner token that also carries %s', async extra => {
    const scope = provider('installation:bootstrap');
    const outcome = await roundTrip('bootstrap',{ ...ownerRegistration, scope },{ ...secret, scope:scope+' '+extra });
    expect(outcome.ok).toBe(false);
    expect(outcome.completed).toBeUndefined();
  });
});
