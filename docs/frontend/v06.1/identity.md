# Identity setup for the portal and headless clients

Confluxor maps an issuer and external subject to a canonical application principal. The Worker validates signed access tokens, issuer, audience, selected client IDs, lifetime, token kind and withdrawal evidence. It independently owns application memberships and permission decisions. The same canonical identity applies to Admin, User, CLI and management API access. Recovery, financial and owner-only operations retain their distinct application checks.

The issuer instructions below are for shared and remote profiles, including managed owner bootstrap. The V09 personal target establishes its owner principal from the verified OS account and supplies protected transparent CLI and portal sessions. Ordinary access has no Confluxor sign-in or owner-presence challenge. Managed reauthentication and protected exact operation approvals retain their own authority. [ADR 0049](../../adr/0049-local-first-personal-identity-and-on-demand-privilege-elevation.md)

## Amazon Cognito reference setup

Use a separately provisioned user pool, managed-login domain, public app client and an API resource. Enable the authorization code grant with S256 PKCE and register the exact `https://<portal-origin>/console/callback`. Configure the public registration with the pool issuer, discovery URL, the managed-login authorization and token endpoints, client ID, `resourceParameter: "resource"`, and the exact qualified API resource and scopes. Use the Worker’s existing `cognito` verifier with explicit allowed client IDs, pinned signing keys, and canonical subject links. Separate browser and CLI registrations may share the canonical identity while using their respective callback mechanisms. [Cognito authorization endpoint](https://docs.aws.amazon.com/cognito/latest/developerguide/authorization-endpoint.html) · [Cognito token endpoint](https://docs.aws.amazon.com/cognito/latest/developerguide/token-endpoint.html)

Cognito resource-server scope strings normally include the resource identifier. The baseline Worker adapters verify the presented scope strings. Qualify an exact issuer-to-application scope mapping or an explicitly supported token issuance policy before declaring this reference setup operational. Application scope aliases require backend integration. [Cognito custom scope and resource guidance](https://docs.aws.amazon.com/cognito/latest/developerguide/cognito-user-pools-define-resource-servers.html)

## Auth0 and other issuers

For a separately provisioned Auth0 deployment, configure a public application, API audience, approved permissions and exact callback. Use the registration’s `audience` parameter and the Worker’s `auth0` adapter with pinned keys, explicit client IDs and trusted canonical links. Validate the issuer’s observed metadata, browser CORS policy, available scopes and token shape before qualification. A different compatible provider requires a qualified adapter or configured mapping. The baseline composition selects `cognito` or `auth0`. [Auth0 Authorization Code Flow with PKCE](https://auth0.com/docs/get-started/authentication-and-authorization-flow/authorization-code-flow-with-pkce)

For the CLI use the [public CLI registration and startup contract](../../../tools/ConfluxorCli/README.md). An approved headless client may provide an already-issued short-lived token via the supported credential stream. Protected machine and service authorization remain separate and purpose-limited. The current session capabilities restrict installation reads to individually granted operations. Configuration planning requires both the configuration read and configuration plan grants and OAuth scopes.

## Initial personal workspace in an explicitly authenticated managed deployment

Configure the Worker identity's canonical owner principal, pinned issuer, dedicated interactive client and audience, required authentication context, maximum authentication age and current revocation file. Enable workspaces with the migrated PostgreSQL store. Configure the separate public console declaration in `CONFLUXOR_MANAGEMENT_CONSOLE_OWNER_REGISTRATION` with scope `installation:bootstrap` and the same exact console callback. The Worker publishes its validated registration at `/console/owner-registration` and supplies the configured owner authentication context.

At the workspace chooser, select **Verify owner and check setup**. On an unclaimed installation, enter the workspace display name and select **Verify owner and create workspace**. Each action requests fresh PKCE login with the owner registration. The provider redirect ends the ordinary in-memory session, and the portal warns about this first. Only the submitted owner request continues afterwards, and the user then signs in again to return to their workspaces. Native owner verification keeps the ordinary session. The portal checks that both authentications map to the same canonical principal and submits that principal with the exact operation and expected revision. A retry checks the current state first. The confirmed workspace and receipt come from the Worker.

For headless operation, use `bootstrap status` and `bootstrap personal-workspace OPERATION_UUID OWNER_UUID DISPLAY_NAME` with the CLI's scoped `--token-stdin` mechanism. Use an ordinary workspace-scoped credential for subsequent `workspace list` and engineering operations. Deployment-specific identity provider support for issuing a fresh token with these claims requires independent qualification.

## Provider authentication

Configure provider authentication with the approved external flow or guarded secret store, then validate qualification through the Worker. Persist and expose only the eligible reference, recipient, status, expiry, rotation and qualification evidence. Keep bootstrap identity configuration, provider credentials and runtime application permissions distinct. [Backend authority proposal](backend-contracts.md)

## File custody at Worker startup

The stock Worker opens the configured issuer declaration and reopens its revocation declaration through the deployment file-custody checks. Use a trusted directory and a regular file with one hard link. On POSIX the service user or root must own the files, and group or other users must have no write access. Replace the revocation file atomically within its trusted directory. A revoked principal or a failed file-custody check prevents further authenticated use. Versioned identity mounts retain the additional epoch and byte-digest checks.
