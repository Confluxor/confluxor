import { createHash } from 'node:crypto';

/** The registration binding that a redirect made with this public registration saves. Computed apart from the portal code. */
export function registrationBinding(config: { issuer: string; discovery: string; authorizationEndpoint: string; tokenEndpoint: string;
  redirectUri: string; resourceParameter: string; clientId: string; resource: string; scope: string; authenticationContext?: string }) {
  const url = (value: string) => new URL(value).href;
  return createHash('sha256').update(JSON.stringify([url(config.issuer), url(config.discovery), url(config.authorizationEndpoint),
    url(config.tokenEndpoint), url(config.redirectUri), config.resourceParameter, config.clientId, config.resource, config.scope,
    config.authenticationContext ?? null])).digest('base64url');
}
