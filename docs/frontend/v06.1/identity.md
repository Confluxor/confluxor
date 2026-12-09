# Identity setup for the portal and headless clients

Orchestrix maps an issuer and external subject to a canonical application principal. The Worker validates signed access tokens, issuer, audience, selected client IDs, lifetime, token kind and withdrawal evidence. It independently owns application memberships and permission decisions. The same canonical identity applies to Admin, User, CLI and management API access. Recovery, financial and owner-only operations retain their distinct application checks.

## Amazon Cognito reference setup

Use a separately provisioned user pool, managed-login domain, public app client and an API resource. Enable the authorization code grant with S256 PKCE and register the exact `https://<portal-origin>/console/callback`. Configure the public registration with the pool issuer, discovery URL, the managed-login authorization and token endpoints, client ID, `resourceParameter: "resource"`, and the exact qualified API resource and scopes. Use the Worker’s existing `cognito` verifier with explicit allowed client IDs, pinned signing keys, and canonical subject links. Separate browser and CLI registrations may share the canonical identity while using their respective callback mechanisms. [Cognito authorization endpoint](https://docs.aws.amazon.com/cognito/latest/developerguide/authorization-endpoint.html) · [Cognito token endpoint](https://docs.aws.amazon.com/cognito/latest/developerguide/token-endpoint.html)

Cognito resource-server scope strings normally include the resource identifier. The baseline Worker adapters verify the presented scope strings. Qualify an exact issuer-to-application scope mapping or an explicitly supported token issuance policy before declaring this reference setup operational. Application scope aliases require backend integration. [Cognito custom scope and resource guidance](https://docs.aws.amazon.com/cognito/latest/developerguide/cognito-user-pools-define-resource-servers.html)

## Auth0 and other issuers

For a separately provisioned Auth0 deployment, configure a public application, API audience, approved permissions and exact callback. Use the registration’s `audience` parameter and the Worker’s `auth0` adapter with pinned keys, explicit client IDs and trusted canonical links. Validate the issuer’s observed metadata, browser CORS policy, available scopes and token shape before qualification. A different compatible provider requires a qualified adapter or configured mapping. The baseline composition selects `cognito` or `auth0`. [Auth0 Authorization Code Flow with PKCE](https://auth0.com/docs/get-started/authentication-and-authorization-flow/authorization-code-flow-with-pkce)

For the CLI use the [public CLI registration and startup contract](../../../tools/OrchestrixCli/README.md). An approved headless client may provide an already-issued short-lived token via the supported credential stream. Protected machine and service authorization remain separate and purpose-limited. Installation-wide browser grants and separate fresh owner authentication require authoritative backend integration.

## Provider authentication

Configure provider authentication with the approved external flow or guarded secret store, then validate qualification through the Worker. Persist and expose only the eligible reference, recipient, status, expiry, rotation and qualification evidence. Keep bootstrap identity configuration, provider credentials and runtime application permissions distinct. [Backend authority proposal](backend-contracts.md)
