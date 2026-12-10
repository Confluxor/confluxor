"""Extend the installed credential reference journey with current provider evidence."""
from datetime import datetime
import hashlib
import json
import os
import re
import uuid


GRANTS = ("installation.providers.discover", "installation.credentials.verify-custody")
SCOPES = ("platform:providers:discover", "platform:credentials:verify-custody")


def canonical(value):
    return json.dumps(value, separators=(",", ":"), ensure_ascii=True).encode("ascii")


def digest(value):
    return hashlib.sha256(value).hexdigest()


def round_trip_utc(value):
    # .NET's round-trip format uses seven fractional digits and an explicit UTC offset.
    if not isinstance(value, str) or not (match := re.fullmatch(
            r"(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(\d{1,7}))?(?:\+00:00|Z)", value)):
        raise ValueError("Fixture provider evidence must have an exact UTC timestamp.")
    try:
        datetime.fromisoformat(value)
    except ValueError:
        raise ValueError("Fixture provider evidence must have a valid UTC timestamp.") from None
    return match[1] + "." + (match[2] or "").ljust(7, "0") + "+00:00"


class ProviderEvidence:
    def __init__(self, private, deployment, signed_route, signed_payload):
        self.private, self.deployment = private, deployment
        self.provider, self.model = signed_route["provider"], signed_route["model"]
        self.model_revision = signed_route["modelRevision"]
        self.route_expiry = signed_route["statusExpiresAt"]
        self.catalogue_revision = str(uuid.uuid4())
        observed, expires = signed_route["verifiedAt"], self.route_expiry
        self.page = dict(provider=self.provider, models=[dict(id=self.model, model=self.model)], hasMore=False)
        self.catalogue = dict(version=1, deployment=deployment, revision=self.catalogue_revision,
            observedAtUtc=observed, expiresAtUtc=expires, catalogues=[dict(provider=self.provider, models=self.page["models"])])
        self.review_sha256 = digest(b"independent synthetic provider review")
        self.qualification = dict(version=1, deployment=deployment, qualifications=[dict(provider=self.provider,
            model=self.model, modelRevision=self.model_revision, gatewayQualificationSha256=digest(signed_payload),
            reviewSha256=self.review_sha256, qualifiedAtUtc=observed, expiresAtUtc=expires)])
        self.catalogue_file, catalogue_pin = private("model-catalogue.json", self.catalogue)
        self.qualification_file, qualification_pin = private("model-qualifications.json", self.qualification)
        self.settings = {
            "ORCHESTRIX_MANAGEMENT_MODEL_DISCOVERY": self.provider,
            "ORCHESTRIX_MANAGEMENT_MODEL_CATALOGUE_FILE": str(self.catalogue_file),
            "ORCHESTRIX_MANAGEMENT_MODEL_CATALOGUE_SHA256": catalogue_pin,
            "ORCHESTRIX_MANAGEMENT_MODEL_QUALIFICATIONS_FILE": str(self.qualification_file),
            "ORCHESTRIX_MANAGEMENT_MODEL_QUALIFICATIONS_SHA256": qualification_pin,
        }
        self.discovery_path = f"/api/v1/platform/providers/{self.provider}/models/receipt"
        self.qualification_path = f"/api/v1/platform/providers/model-qualification?provider={self.provider}"

    def check(self, app, cli, selection, browser, confidential):
        custody_path = "/api/v1/platform/credential-references/" + selection["ref"] + "/custody-verification"
        custody = browser["custodyVerification"]
        operation = str(uuid.UUID(custody["operation"]))
        self.custody_request = {"operation": operation, "action": "validate-custody",
            "expectedVersion": selection["version"], "expectedReceipt": selection["receipt"]}
        self.custody_path = custody_path
        expected_custody = dict(operation=operation, ref=selection["ref"], version=selection["version"],
            receipt=selection["receipt"], state="custody-verified", upstreamValidity="unknown")
        app.assertTrue(expected_custody == custody, "Browser proof differs from the exact selected version or public receipt")
        cli_custody = cli("verify-credential-custody", operation, selection["ref"], selection["version"], selection["receipt"])
        app.assertTrue(expected_custody == cli_custody, "CLI proof differs from the exact selected version or public receipt")
        app.assertTrue((200, expected_custody) == app.api("POST", custody_path, self.custody_request),
            "Installed Worker proof differs from the exact selected version or public receipt")
        conflicting = self.custody_request | {"expectedReceipt": digest(b"other synthetic selection")}
        app.assertTrue((409, None) == app.api("POST", custody_path, conflicting), "Stale custody receipt was not refused cleanly")

        discovery = browser["discoveryReceipt"]
        page_sha256 = digest(canonical(self.page))
        receipt_sha256 = digest("\n".join(("model-discovery-v1", self.deployment, "approved-catalogue", self.catalogue_revision,
            round_trip_utc(self.catalogue["observedAtUtc"]), round_trip_utc(self.catalogue["expiresAtUtc"]), page_sha256)).encode("ascii"))
        expected_discovery = {**self.page, "version": 1, "source": "approved-catalogue", "pageSha256": page_sha256,
            "receipt": receipt_sha256, "sourceRevision": self.catalogue_revision}
        app.assertTrue(expected_discovery == {key: value for key, value in discovery.items()
            if key not in ("observedAtUtc", "expiresAtUtc")}, "Versioned browser receipt differs from the approved public page")
        for key in ("observedAtUtc", "expiresAtUtc"):
            app.assertEqual(round_trip_utc(self.catalogue[key]), round_trip_utc(discovery[key]))
        cli_discovery = cli("models-receipt", self.provider)
        app.assertTrue(discovery == cli_discovery, "CLI discovery receipt differs from the browser's exact response")
        app.assertTrue((200, discovery) == app.api("POST", self.discovery_path), "Worker discovery receipt differs")
        app.assertTrue((200, self.page) == app.api("POST", self.discovery_path.removesuffix("/receipt")),
            "Legacy catalogue response differs from the independently sealed projection")

        qualification = browser["modelQualification"]
        cli_qualification = cli("model-qualification", self.provider)
        code, current = app.api("GET", self.qualification_path)
        app.assertEqual(200, code)
        for report in (qualification, cli_qualification, current):
            self.check_qualification(app, report, "current")

        # The outsider's token has the same scopes and a different linked principal.
        for method, path, command in self.requests():
            app.assertTrue((403, None) == app.api(method, path, command, subject="outsider"),
                "A linked principal without installation authority obtained provider evidence")

        # The owner-only archive records the three exact response byte digests observed by the browser.
        body_digests = browser["providerEvidenceDigests"]
        app.assertTrue(set(body_digests) == {"custodyVerification", "discoveryReceipt", "modelQualification"},
            "Browser did not report exactly three provider response digests")
        for archive_digest in body_digests.values():
            app.assertTrue(isinstance(archive_digest, str) and re.fullmatch(r"[0-9a-f]{64}", archive_digest),
                "Invalid provider response digest")
            resolved = app.sql("orchestrix_test", f"""SELECT count(*) FROM observability.governance_archive
                WHERE governance->>'deployment'='{self.deployment}' AND governance->>'actor'='{app.owner}'
                  AND governance->>'artifactDigest'='{archive_digest}' AND governance->>'outcome'='5'""").stdout.strip()
            app.assertGreaterEqual(int(resolved), 1, "Missing exact provider evidence disclosure in authorized archive")

        # No local or upstream secret material enters the browser report or headless payload.
        surfaces = json.dumps([browser, cli_custody, cli_discovery, cli_qualification, current])
        materials = (*confidential, self.review_sha256, str(self.catalogue_file), str(self.qualification_file))
        app.assertFalse(any(value in surfaces for value in materials), "Provider evidence disclosed protected fixture material")

        # These private declarations are superseded while the original Worker is still running.
        # The original catalogue and the independent qualification have separate expiry and custody.
        replacement = self.qualification | {"qualifications": [
            self.qualification["qualifications"][0] | {"reviewSha256": digest(b"new synthetic review")}]}
        path, _ = self.private("replacement-model-qualification.json", replacement)
        os.replace(path, self.qualification_file)
        code, current = app.api("GET", self.qualification_path)
        app.assertEqual(200, code)
        self.check_qualification(app, current, "unavailable")
        app.assertTrue((503, None) == app.api("POST", custody_path, self.custody_request),
            "A custody check affirmed a gateway after its required review was superseded")
        app.assertTrue((200, discovery) == app.api("POST", self.discovery_path),
            "Independent model review supersession changed the separate approved catalogue")
        path, _ = self.private("replacement-model-catalogue.json", self.catalogue | {"revision": str(uuid.uuid4())})
        os.replace(path, self.catalogue_file)
        app.assertTrue((503, None) == app.api("POST", self.discovery_path),
            "Superseding the catalogue yielded a response under the earlier approval")

    def check_qualification(self, app, body, status):
        stable = {key: value for key, value in body.items() if key not in ("observedAtUtc", "routeStatusExpiresAtUtc")}
        app.assertTrue(dict(version=1, provider=self.provider, model=self.model, modelRevision=self.model_revision,
            requirement="independent-review", status=status) == stable, "Qualification differs from the exact installed signed route")
        app.assertEqual(round_trip_utc(self.route_expiry), round_trip_utc(body["routeStatusExpiresAtUtc"]))
        observed = round_trip_utc(body["observedAtUtc"])
        app.assertGreaterEqual(observed, round_trip_utc(self.catalogue["observedAtUtc"]))
        if status == "current":
            app.assertLess(observed, round_trip_utc(self.route_expiry))

    def requests(self):
        return (("POST", self.custody_path, self.custody_request),
                ("POST", self.discovery_path, None), ("GET", self.qualification_path, None))

    def check_withdrawn_grant(self, app):
        for method, path, body in self.requests():
            app.assertTrue((403, None) == app.api(method, path, body), "Withdrawn installation authority disclosed provider evidence")
