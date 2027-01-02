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

export function callback() {
  const url = new URL(location.href);
  history.replaceState(null, '', '/console/callback');
  const code = url.searchParams.get('code');
  const state = url.searchParams.get('state');
  if (!window.opener || url.pathname !== '/console/callback' || url.hash ||
    url.searchParams.getAll('state').length !== 1 || url.searchParams.getAll('code').length !== 1 ||
    url.searchParams.has('error') || !code || code.length > 4096 || !state || !/^[\w-]{43}$/.test(state)) return false;
  window.opener.postMessage({ kind: 'confluxor-console-code', code, state }, location.origin);
  window.close();
  return true;
}

export function callbackCode(event: MessageEvent, origin: string, popup: Window, state: string) {
  const data = event.data;
  return event.origin === origin && event.source === popup && data?.kind === 'confluxor-console-code' &&
    data.state === state && typeof data.code === 'string' && data.code.length > 0 && data.code.length <= 4096
    ? data.code as string : null;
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

export async function signIn(signal: AbortSignal, purpose: SignInPurpose = 'session', native = false): Promise<SignInResult> {
  if (native) return localSignIn(signal, purpose);
  const popup = window.open('about:blank', '_blank', 'popup,width=600,height=750');
  if (!popup) throw new ApiError(0, 'Allow the sign-in popup and try again.');
  try {
    const config = record(parse((await bounded(purpose === 'session' ? '/console/registration' : ownerPurposes[purpose].path, { signal }, 16_384)).body));
    const context = purpose === 'session' ? null : ownerContext(config, purpose);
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
      [clientId, resource, scope].some(value => !value.trim() || value.length > 2048 || /\p{Cc}/u.test(value))) throw new Error();
    const metadata = record(parse((await bounded(discovery, { signal }, 65_536)).body));
    if (metadata.issuer !== config.issuer || metadata.authorization_endpoint !== config.authorizationEndpoint ||
      metadata.token_endpoint !== config.tokenEndpoint || !Array.isArray(metadata.code_challenge_methods_supported) ||
      !metadata.code_challenge_methods_supported.includes('S256')) throw new Error();

    const state = encode(crypto.getRandomValues(new Uint8Array(32)));
    const verifier = encode(crypto.getRandomValues(new Uint8Array(32)));
    const challenge = encode(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))));
    authorization.search = new URLSearchParams({ response_type: 'code', client_id: clientId,
      redirect_uri: redirect.href, scope, [resourceParameter]: resource, state, code_challenge: challenge, code_challenge_method: 'S256' }).toString();
    if (context) {
      authorization.searchParams.set('prompt', 'login');
      authorization.searchParams.set('max_age', '0');
      authorization.searchParams.set('acr_values', context);
    }
    signal.throwIfAborted();
    const code = await new Promise<string>((resolve, reject) => {
      const deadline = AbortSignal.any([signal, AbortSignal.timeout(180_000)]);
      const cleanup = () => {
        window.removeEventListener('message', receive);
        deadline.removeEventListener('abort', abort);
        clearInterval(monitor);
      };
      const abort = () => { cleanup(); reject(deadline.reason); };
      const receive = (event: MessageEvent) => {
        const code = callbackCode(event, location.origin, popup, state);
        if (code !== null) { cleanup(); resolve(code); }
      };
      const monitor = setInterval(() => {
        if (popup.closed) { cleanup(); reject(new Error('Sign-in canceled')); }
      }, 500);
      window.addEventListener('message', receive);
      deadline.addEventListener('abort', abort, { once: true });
      popup.location.replace(authorization.href);
    });
    const result = record(parse((await bounded(token, { signal, method: 'POST',
      headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
      body: new URLSearchParams({ grant_type: 'authorization_code', client_id: clientId,
        redirect_uri: redirect.href, code, code_verifier: verifier }),
    }, 32_768)).body));
    if (text(result.token_type).toLowerCase() !== 'bearer' || typeof result.access_token !== 'string' ||
      !/^[A-Za-z0-9._~+/-]+={0,8}$/.test(result.access_token) || result.access_token.length > 8185) throw new Error();
    if (purpose !== 'session' && result.scope !== undefined && confluxorScopes(config, result.scope) !== ownerPurposes[purpose].scope) throw new Error();
    const expiry = result.expires_in;
    return { secret: result.access_token, canReadIdentity: confluxorScopes(config, scope).split(/\s+/).includes('identity:read'), expires: typeof expiry === 'number' && Number.isSafeInteger(expiry) && expiry >= 0
      ? Date.now() + Math.min(expiry, 86_400) * 1000 : null };
  } catch (error) {
    if (signal.aborted) throw error;
    throw new ApiError(0, 'Sign-in failed. Check the issuer registration or try signing in again.');
  } finally { popup.close(); }
}
