import { ApiError, bounded, parse, record, text, uuid, sameId, version } from './api';

export type Membership = { workspace: string; principal: string; revision: number; administrator: boolean; active: boolean };
export function membership(value: unknown, workspace: string, principal: string): Membership {
  const data = record(value);
  if (!sameId(data.workspace, workspace) || !sameId(data.principal, principal) || !version(data.revision) ||
    ![0, 1, 'Engineer', 'Administrator'].includes(data.role as string | number) ||
    ![0, 1, 'Invited', 'Active'].includes(data.status as string | number)) {
    throw new ApiError(403, 'Current membership could not be verified.');
  }
  return {
    workspace, principal, revision: data.revision,
    administrator: data.role === 1 || data.role === 'Administrator',
    active: data.status === 1 || data.status === 'Active',
  };
}
export function principal(value: unknown): string {
  const actor = record(value);
  if (!uuid(actor.principalId)) throw new ApiError(0, 'The server did not return a verified user identity.');
  return actor.principalId;
}
const encode = (value: Uint8Array) => btoa(String.fromCharCode(...value)).replaceAll('=', '').replaceAll('+', '-').replaceAll('/', '_');
function secureUrl(value: unknown) {
  const url = new URL(text(value));
  if (url.protocol !== 'https:' || url.username || url.password || url.search || url.hash) throw new Error('Invalid issuer URL');
  return url;
}

const ownerPurposes = {
  bootstrap: { path: '/console/owner-registration', scope: 'installation:bootstrap' },
  exception: { path: '/console/exception-owner-registration', scope: 'governance:exception' },
};
type OwnerPurpose = keyof typeof ownerPurposes;

function confluxorScopes(config: ReturnType<typeof record>, scope: unknown) {
  const names = text(scope);
  if (config.scopeMappings == null) return names;
  const mappings = record(config.scopeMappings);
  return names.split(/\s+/).map(name => Object.hasOwn(mappings, name) ? text(mappings[name]) : '?').join(' ');
}
function ownerContext(config: ReturnType<typeof record>, purpose: OwnerPurpose) {
  const context = text(config.authenticationContext);
  if (confluxorScopes(config, config.scope) !== ownerPurposes[purpose].scope || !context || context.length > 512 || /[\s\p{Cc}\p{Cf}]/u.test(context))
    throw new Error('Invalid owner registration');
  return context;
}

type SignInPurpose = 'session' | OwnerPurpose;
export type SignInResult = { secret: string; expires: number | null; canReadIdentity: boolean; revoke?: () => Promise<void> };
export type SetupIntent = { operation: string; displayName: string; expectedRevision: 0; expectedOwner: string };
/** The non-secret owner request that continues after its full-page redirect. It must never carry a credential. */
export type OwnerAction =
  { purpose: 'bootstrap'; principal: string; create: boolean; intent?: SetupIntent } |
  { purpose: 'exception'; workspace: string; grant: string; after?: string };
type PendingSignIn = { state: string; verifier: string; registration: string; purpose: SignInPurpose; returnTo: string; createdAt: number; ownerAction?: OwnerAction };
const pendingSignInKey = 'confluxor.portal.sign-in.v1';
const completedSignIns = new Map<SignInPurpose, SignInResult>();
// Only the one-use redirect transaction may use tab storage. Access tokens stay in memory.
// eslint-disable-next-line no-restricted-syntax
const transactionStore = () => sessionStorage;
const localIdentityPath = '/api/v1/local-identity';
export const isLocalIdentityOrigin = () => location.protocol === 'https:' && location.hostname === '127.0.0.1';

export function accountSessionBridge() {
  const nativeWindow = window as Window & {
    webkit?: { messageHandlers?: { confluxorAccount?: { postMessage(purpose: string): Promise<unknown> } } }
  };
  return isLocalIdentityOrigin() ? nativeWindow.webkit?.messageHandlers?.confluxorAccount : undefined;
}

export async function localIdentityProfile(signal: AbortSignal): Promise<'account' | 'presence' | null> {
  if (!isLocalIdentityOrigin()) return null;
  try {
    const {body} = await bounded(localIdentityPath, { signal }, 1024);
    const profile = record(parse(body));
    const fields = Object.keys(profile);
    if (profile.available === true && fields.length === 1) return 'presence';
    if (profile.available === true && profile.account === true && fields.length === 2) return 'account';
    throw new ApiError(0, 'The local identity profile could not be verified.');
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) return null;
    throw error;
  }
}

export async function localIdentityAvailable(signal: AbortSignal) {
  return (await localIdentityProfile(signal)) !== null;
}

async function localSignIn(signal: AbortSignal, purpose: SignInPurpose): Promise<SignInResult> {
  if (!isLocalIdentityOrigin()) throw new ApiError(0, 'Local sign-in requires a verified loopback connection.');
  let response: unknown;
  const bridge = accountSessionBridge();
  try {
    if (bridge) response = await bridge.postMessage(purpose);
    else {
      const {body} = await bounded(localIdentityPath, {
        signal, method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ purpose }),
      }, 16_384, 120_000);
      response = parse(body);
    }
  } catch (error) {
    if (signal.aborted) throw error;
    if (bridge) throw new ApiError(0, 'The personal session is unavailable. Check Local status and reopen the portal.');
    const status = error instanceof ApiError ? error.status : 0;
    const messages: Record<number, string> = {
      401: 'The Mac did not approve authentication. Try again and complete the macOS prompt with the account that enrolled Confluxor.',
      404: 'This Mac’s local enrollment is unavailable. Open the personal portal from the Confluxor application and try again.',
      429: 'Another Mac authentication request is running or just finished. Close any open authentication prompt, wait a moment, and try again.',
      503: 'Confluxor could not verify the local owner. Check the application’s Local status before trying again.',
    };
    throw new ApiError(status, messages[status] ?? 'The local authentication service did not respond. Check Local status and reopen the personal portal.');
  }
  const credential = record(response);
  signal.throwIfAborted();
  const { accessToken, expiresIn } = credential;
  if (Object.keys(credential).length !== 2 || typeof accessToken !== 'string' || accessToken.length > 8185 ||
      !/^[A-Za-z0-9._~+/-]+={0,8}$/.test(accessToken) || !version(expiresIn) || expiresIn === 0 ||
      expiresIn > (purpose === 'session' ? 600 : 60))
    throw new ApiError(0, 'The local identity service returned an invalid sign-in response.');
  let unrevoked = true;
  async function revoke() {
    if (!unrevoked) return;
    unrevoked = false;
    try {
      await bounded(localIdentityPath, {
        method: 'DELETE', headers: { Authorization: 'Bearer ' + accessToken }, keepalive: true,
      }, 1024, 3000);
    } catch { /* The local credential still expires if withdrawal cannot be reached. */ }
  }
  return { secret: accessToken, expires: Date.now() + expiresIn * 1000, canReadIdentity: purpose === 'session', revoke };
}

export async function ownerRegistrationAvailable(signal: AbortSignal, purpose: OwnerPurpose = 'bootstrap') {
  if (await localIdentityAvailable(signal)) return true;
  const response = await bounded(ownerPurposes[purpose].path, { signal }, 16_384);
  ownerContext(record(parse(response.body)), purpose);
  return false;
}

export function takeCompletedSignIn(purpose: SignInPurpose): SignInResult | undefined {
  const result = completedSignIns.get(purpose);
  completedSignIns.delete(purpose);
  return result && (result.expires === null || result.expires > Date.now()) ? result : undefined;
}

/** Ends every unused sign-in result, so later owner actions need a fresh owner sign-in. */
export function discardCompletedSignIns() {
  completedSignIns.clear();
}

function storedOwnerAction(purpose: OwnerPurpose, value: unknown): OwnerAction {
  const action = record(value);
  if (action.purpose !== purpose) throw new Error('Invalid owner action');
  if (purpose === 'exception') {
    const { workspace, grant, after } = action;
    if (!uuid(workspace) || !uuid(grant) || after !== undefined && (typeof after !== 'string' || after.length > 128))
      throw new Error('Invalid owner action');
    return { purpose, workspace, grant, after };
  }
  const { principal: owner, create } = action;
  if (!uuid(owner) || typeof create !== 'boolean' || create && action.intent === undefined) throw new Error('Invalid owner action');
  if (action.intent === undefined) return { purpose, principal: owner, create };
  const { operation, displayName, expectedRevision, expectedOwner } = record(action.intent);
  if (!uuid(operation) || typeof displayName !== 'string' || !displayName || displayName.length > 128 ||
      expectedRevision !== 0 || !sameId(expectedOwner, owner)) throw new Error('Invalid owner action');
  return { purpose, principal: owner, create, intent: { operation, displayName, expectedRevision, expectedOwner: owner } };
}

function returnTarget(value: unknown): string | null {
  if (typeof value !== 'string' || value.length > 4096 || !value.startsWith('/console/')) return null;
  try {
    const url = new URL(value, location.origin);
    if (url.origin !== location.origin || url.username || url.password || url.pathname === '/console/callback' ||
        !url.pathname.startsWith('/console/')) return null;
    return url.pathname + url.search + url.hash;
  } catch { return null; }
}

function registrationConfig(config: ReturnType<typeof record>) {
  const issuer = secureUrl(config.issuer);
  const discovery = secureUrl(config.discovery);
  const authorization = secureUrl(config.authorizationEndpoint);
  const token = secureUrl(config.tokenEndpoint);
  const redirect = secureUrl(config.redirectUri);
  const resourceParameter = text(config.resourceParameter);
  const clientId = text(config.clientId);
  const resource = text(config.resource);
  const scope = text(config.scope);
  if (redirect.href !== location.origin + '/console/callback' || discovery.origin !== issuer.origin ||
    !['resource', 'audience'].includes(resourceParameter) ||
    [clientId, resource, scope].some(value => !value.trim() || value.length > 2048 || /\p{Cc}/u.test(value))) throw new Error('Invalid registration');
  return { issuer, discovery, authorization, token, redirect, resourceParameter, clientId, resource, scope };
}

/** Identifies every value that decides where a code and its verifier may be sent, and for which authority. */
async function registrationFingerprint(selected: ReturnType<typeof registrationConfig>, context: string | null) {
  const { issuer, discovery, authorization, token, redirect, resourceParameter, clientId, resource, scope } = selected;
  const binding = JSON.stringify([issuer.href, discovery.href, authorization.href, token.href, redirect.href,
    resourceParameter, clientId, resource, scope, context]);
  return encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(binding))));
}

async function verifiedRegistration(signal: AbortSignal, purpose: SignInPurpose) {
  const config = record(parse((await bounded(purpose === 'session' ? '/console/registration' : ownerPurposes[purpose].path, { signal }, 16_384)).body));
  const context = purpose === 'session' ? null : ownerContext(config, purpose);
  const selected = registrationConfig(config);
  const metadata = record(parse((await bounded(selected.discovery, { signal }, 65_536)).body));
  if (metadata.issuer !== config.issuer || metadata.authorization_endpoint !== config.authorizationEndpoint ||
      metadata.token_endpoint !== config.tokenEndpoint || !Array.isArray(metadata.code_challenge_methods_supported) ||
      !metadata.code_challenge_methods_supported.includes('S256')) throw new Error('Invalid issuer metadata');
  return { ...selected, config, context, fingerprint: await registrationFingerprint(selected, context) };
}

async function exchangeCode(signal: AbortSignal, { purpose, verifier, registration: initiated }: PendingSignIn, code: string): Promise<SignInResult> {
  const registration = await verifiedRegistration(signal, purpose);
  // The code and verifier belong to the registration that started this redirect. Never send them to a replacement.
  if (registration.fingerprint !== initiated) throw new Error('Registration changed during sign-in');
  const result = record(parse((await bounded(registration.token, { signal, method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({ grant_type: 'authorization_code', client_id: registration.clientId,
      redirect_uri: registration.redirect.href, code, code_verifier: verifier }),
  }, 32_768)).body));
  if (text(result.token_type).toLowerCase() !== 'bearer' || typeof result.access_token !== 'string' ||
    !/^[A-Za-z0-9._~+/-]+={0,8}$/.test(result.access_token) || result.access_token.length > 8185) throw new Error('Invalid token response');
  if (purpose !== 'session' && result.scope !== undefined &&
    confluxorScopes(registration.config, result.scope) !== ownerPurposes[purpose].scope) throw new Error('Invalid owner scope');
  const expiry = result.expires_in;
  return { secret: result.access_token, canReadIdentity: confluxorScopes(registration.config, registration.scope).split(/\s+/).includes('identity:read'),
    expires: typeof expiry === 'number' && Number.isSafeInteger(expiry) && expiry >= 0
      ? Date.now() + Math.min(expiry, 86_400) * 1000 : null };
}

export async function callback(): Promise<{ ok: boolean; returnTo: string; ownerAction?: OwnerAction }> {
  const url = new URL(location.href);
  history.replaceState(null, '', '/console/callback');
  let pending: PendingSignIn | null = null;
  try {
    const serialized = transactionStore().getItem(pendingSignInKey);
    transactionStore().removeItem(pendingSignInKey);
    if (serialized) {
      const parsed: unknown = JSON.parse(serialized);
      if (parsed && typeof parsed === 'object' && !Array.isArray(parsed)) pending = parsed as PendingSignIn;
    }
  } catch { try { transactionStore().removeItem(pendingSignInKey); } catch { /* Storage may be unavailable. */ } }
  const returnTo = returnTarget(pending?.returnTo) ?? '/console';
  try {
    const code = url.searchParams.get('code');
    const state = url.searchParams.get('state');
    if (url.pathname !== '/console/callback' || url.hash || url.searchParams.getAll('state').length !== 1 ||
      url.searchParams.getAll('code').length !== 1 || url.searchParams.has('error') || !code || code.length > 4096 ||
      !state || !/^[\w-]{43}$/.test(state) || !pending || pending.state !== state ||
      !/^[\w-]{43}$/.test(pending.verifier) || !['session', 'bootstrap', 'exception'].includes(pending.purpose) ||
      !Number.isSafeInteger(pending.createdAt) || Date.now() - pending.createdAt > 600_000 || Date.now() < pending.createdAt)
      throw new Error('Invalid callback');
    const ownerAction = pending.purpose === 'session' ? undefined : storedOwnerAction(pending.purpose, pending.ownerAction);
    const result = await exchangeCode(new AbortController().signal, pending, code);
    // An already expired owner proof would immediately redirect again when its action continues.
    if (ownerAction && result.expires !== null && result.expires <= Date.now()) throw new Error('Expired owner proof');
    completedSignIns.set(pending.purpose, result);
    return { ok: true, returnTo, ownerAction };
  } catch {
    completedSignIns.clear();
    return { ok: false, returnTo };
  }
}

export async function signIn(signal: AbortSignal, purpose: SignInPurpose = 'session', native = false,
  redirect: (url: string) => void = url => location.assign(url), ownerAction?: OwnerAction): Promise<SignInResult | null> {
  if (native) return localSignIn(signal, purpose);
  const completed = takeCompletedSignIn(purpose);
  if (completed) return completed;
  let savedState: string | undefined;
  try {
    const registration = await verifiedRegistration(signal, purpose);

    const state = encode(crypto.getRandomValues(new Uint8Array(32)));
    const verifier = encode(crypto.getRandomValues(new Uint8Array(32)));
    const challenge = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))));
    const authorization = new URL(registration.authorization.href);
    authorization.search = new URLSearchParams({ response_type: 'code', client_id: registration.clientId,
      redirect_uri: registration.redirect.href, scope: registration.scope, [registration.resourceParameter]: registration.resource,
      state, code_challenge: challenge, code_challenge_method: 'S256' }).toString();
    if (registration.context) {
      authorization.searchParams.set('prompt', 'login');
      authorization.searchParams.set('max_age', '0');
      authorization.searchParams.set('acr_values', registration.context);
    }
    signal.throwIfAborted();
    const pending: PendingSignIn = { state, verifier, registration: registration.fingerprint, purpose,
      returnTo: returnTarget(location.pathname + location.search + location.hash) ?? '/console', createdAt: Date.now(),
      ...(ownerAction ? { ownerAction } : {}) };
    transactionStore().setItem(pendingSignInKey, JSON.stringify(pending));
    savedState = state;
    signal.throwIfAborted();
    redirect(authorization.href);
    return null;
  } catch (error) {
    if (savedState) {
      try {
        const stored = JSON.parse(transactionStore().getItem(pendingSignInKey) ?? 'null') as { state?: unknown } | null;
        if (stored?.state === savedState) transactionStore().removeItem(pendingSignInKey);
      } catch { /* The transaction remains tab-scoped if storage becomes unavailable. */ }
    }
    if (signal.aborted) throw error;
    throw new ApiError(0, 'Sign-in failed. Check the issuer registration or try signing in again.');
  }
}
