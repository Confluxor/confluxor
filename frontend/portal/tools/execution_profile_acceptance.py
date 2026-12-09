"""Verify the stock portal, CLI, restarted Worker and independent physical database agree."""
import hashlib
import uuid

from engineering_generation_acceptance import prepare


def ledger_operation(operation):
    data = bytearray(hashlib.sha256(f"engineering-execution/v1\n{operation}".encode()).digest()[:16])
    data[6] = (data[6] & 0x0f) | 0x80
    data[8] = (data[8] & 0x3f) | 0x80
    return uuid.UUID(bytes=bytes(data))


def exercise(app):
    app.portal_scopes += " platform:execution:read platform:execution:manage"
    app.generation_environment, material = prepare(app, execution=True)
    app.generation_material = material
    identity = app.root / "identity.json"
    original = identity.read_bytes()

    def browser(name):
        identity.write_bytes(original)
        return app.browser_journey("engineering-execution-" + name, "auth0")

    def cli(*command):
        return app.cli("platform", "execution", *command)

    declaration = browser("declare")
    actor, primary, variant = app.owner, material["primary"], material["alternate"]
    app.assertEqual((actor, variant, 1), (declaration["actor"], declaration["generation"], declaration["generationVersion"]))
    before = cli()
    app.assertEqual((1, primary, primary), (before["expectedVersion"], before["runningGeneration"], before["selectedGeneration"]))
    operation = str(uuid.uuid4())
    arguments = ("activate", operation, "1", material["inventory"], primary, variant, declaration["operation"], "1")
    activation = cli(*arguments)
    app.assertEqual(activation, cli(*arguments))
    app.assertTrue(activation["restartRequired"])
    pending = cli()
    app.assertEqual((2, primary, variant), (pending["expectedVersion"], pending["runningGeneration"], pending["selectedGeneration"]))
    status = app.api("GET", "/api/v1/configuration/installation/execution/engineering", subject="outsider")[0]
    app.assertIn(status, (403, 404))
    app.stop()
    observed = browser("loaded")
    app.assertEqual((variant, variant, 2, 1), (observed["selectedGeneration"], observed["runningGeneration"],
                    observed["loadedVersion"], observed["running"]["partitionSize"]))
    app.assertEqual(observed, cli())
    deployment = str(uuid.UUID(material["deployment"]))
    rows = app.sql("orchestrix_test", f"""
        SELECT version, actor_id, operation_id, source_version, generation_id
          FROM orchestration.engineering_generation
         WHERE deployment_id='{deployment}' ORDER BY version
    """).stdout.strip().splitlines()
    app.assertEqual([f"1|{actor}|{ledger_operation(declaration['operation'])}|0|{variant}",
                     f"2|{actor}|{ledger_operation(operation)}|1|{variant}"], rows)
