"""Verify the managed generation loader retains scoped personal subscription authority."""
import importlib.util
from pathlib import Path
import unittest
from unittest.mock import patch

source = Path(__file__).with_name("test_personal_subscription_workflow.py")
spec = importlib.util.spec_from_file_location("personal", source)
personal = importlib.util.module_from_spec(spec)
spec.loader.exec_module(personal)

class ManagedPersonalRuntime(personal.PersonalRuntime):
    @classmethod
    def prepare(cls, case):
        needle = "await using var registry = new ProviderRegistry();"
        assert personal.funded.DRIVER.count(needle) == 1
        generation = """
var generationId = Guid.NewGuid();
var generationDeployment = Guid.Parse(Env("FIXTURE_DEPLOYMENT"));
var generationCatalogBytes = File.ReadAllBytes(Management("ENGINEERING_FILE"));
var generationCatalog = Protect(generationId.ToString("N") + ".json", generationCatalogBytes);
var generationInventoryBytes = JsonSerializer.SerializeToUtf8Bytes(new { version = 1,
    deployment = generationDeployment, @default = generationId,
    generations = new[] { new { id = generationId, revision = Digest(generationCatalogBytes) } } });
var generationManifest = Protect("generation-inventory.json", generationInventoryBytes);
var managedRefused = false;
try
{
    await EngineeringGenerations.Load(generationManifest, Digest(generationInventoryBytes),
        generationDeployment, generationCatalog, store, store, false,
        Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"), custody, epoch.Current, ct);
}
catch (InvalidDataException)
{
    managedRefused = true;
}
Require(managedRefused, "managed generation refuses a personal subscription qualification");
var generations = await EngineeringGenerations.Load(generationManifest, Digest(generationInventoryBytes),
    generationDeployment, generationCatalog, store, store, false,
    Env("CONFLUXOR_ENGINEERING_GATEWAY_TRUST_KEY"), custody, epoch.Current, ct, personalInstallation: true);
Require(generations.RunningGeneration == generationId, "pinned managed personal generation loaded");
Console.WriteLine("PASS pinned managed personal generation loaded");
await using var registry = new ProviderRegistry();
"""
        with patch.object(personal.funded, "DRIVER", personal.funded.DRIVER.replace(needle, generation)):
            super().prepare(case)

class ManagedPersonalFirstPass(personal.PersonalFirstPass):
    Runtime = ManagedPersonalRuntime

if __name__ == "__main__":
    unittest.main(defaultTest=("ManagedPersonalFirstPass",))
