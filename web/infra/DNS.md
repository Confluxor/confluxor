# Confluxor DNS discovery and adoption

GoDaddy is the owner-reported registrar. Cloudflare is the intended authoritative provider. CloudFront terminates HTTPS for `confluxor.io` and redirects `www.confluxor.io` to the apex. Keep the website records DNS-only.

At 14:43 GMT on 9 December 2026, the owner verified the existing delegation through Cloudflare and Google public resolvers, an authoritative trace, and registry and GoDaddy WHOIS. All four .io parent nameservers also returned `hugh.ns.cloudflare.com` and `pearl.ns.cloudflare.com` in the website agent's read-only check. Both delegated servers returned the zone SOA. The domain expires on 9 December 2028 per the owner’s registry check. DNSSEC is unsigned and no DS was observed. The previous NXDOMAIN state is resolved. Use the existing Cloudflare zone. No registrar or nameserver change is in the publication sequence.

## Existing token and zone

Run in a private Bash terminal from `web/infra`. Set `PRIVATE` to the approved operator directory from the deployment runbook. Paste the existing token into the silent local prompt or have the owner's secret store inject the same environment variable for this shell. Keep tracing and Terraform debug logging off.

```bash
set +x
umask 077
if [[ -z "${CLOUDFLARE_API_TOKEN:-}" ]]; then
  read -rsp 'Existing Cloudflare zone token: ' CLOUDFLARE_API_TOKEN
  printf '\n'
fi
export CLOUDFLARE_API_TOKEN
python3 -B tools/cloudflare_preflight.py --out "$PRIVATE/cloudflare-zone.json"
```

The preflight verifies a Cloudflare user token is active, finds exactly one active full zone for the domain, verifies DNS-read access and compares the assigned nameservers to the parent and each authoritative server. It saves only the verified zone and account identifiers and nameservers, using a private new file. Production and discovery plan commands repeat the checks against the reviewed inputs. Confirm the token is restricted to this single zone in Cloudflare's token settings. A successful read proves access to this zone. Check the configured permission grant in the dashboard before applying, since these reads cannot establish write permission or exclusive scope.

| Operation                                                                                | Minimum zone token permissions                     |
| ---------------------------------------------------------------------------------------- | -------------------------------------------------- |
| Verify active user token and discover existing zone                                      | Zone Read for the zone list                        |
| Read DNS records and export current inventory                                            | DNS Read or DNS Edit                               |
| Create or update ACM validation CNAMEs and execute approved apex/WWW cutover or rollback | DNS Edit                                           |
| Separately authorised DNSSEC change, if applicable                                       | Zone DNSSEC Edit in addition to the required reads |

Reuse the existing token if the permissions and scope match. Add only the verified missing permission through the owner's token controls. Unset `CLOUDFLARE_API_TOKEN` when the private session finishes. [Verify user token](https://developers.cloudflare.com/api/user/tokens/methods/verify/) · [List zones](https://developers.cloudflare.com/api/zones/methods/list/) · [DNS records](https://developers.cloudflare.com/api/dns/records/methods/list/)

## Preserve and adopt records

With verified IDs, privately export the complete zone and inventory mail, TXT, CAA, aliases, wildcards, subdelegations, proxy flags and DS. Review CAA and ensure validation record names can use DNS-only unflattened CNAMEs.

```bash
CF_ZONE=$(jq -er '.zone_id' "$PRIVATE/cloudflare-zone.json")
printf 'Authorization: Bearer %s\n' "$CLOUDFLARE_API_TOKEN" |
  curl -fsS --header @- "https://api.cloudflare.com/client/v4/zones/$CF_ZONE/dns_records/export" \
  > "$PRIVATE/cloudflare.bind"
```

Terraform references the existing zone as a data source. Existing unrelated records remain outside its ownership. Review exact record IDs before importing existing ACM CNAMEs or existing DNSSEC state. Adopt the two resulting website record IDs only after approved staged activation and independent traffic verification. Keep the pre-cutover RRsets for the separately approved rollback. [Deployment and rollback](../docs/operator-sequence.md)

## DNS rollback

Use the [approved traffic rollback](../docs/operator-sequence.md#9-roll-back-the-affected-layer) to restore the exact pre-cutover apex and WWW RRsets. Preserve unrelated records and verify normal DNS and both hostnames after rollback. If the issue is outside those two records, stop the website transaction and review it with the owner. The website cutover and rollback operate only on the two website records.
