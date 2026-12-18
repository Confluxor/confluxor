#!/usr/bin/env dotnet
#:property PublishAot=false
#:include ../MacLocalInstallation.cs
#:include ../MacLocalPostgreSql.cs
#:project ../../../src/Confluxor.Persistence.PostgreSql/Confluxor.Persistence.PostgreSql.csproj

using Confluxor.Host;

const string prefix = "CONFLUXOR_MANAGEMENT_";
var before = Settings(new()
{
    ["LOCAL_IDENTITY_MODE"] = "account",
    ["LOCAL_ENGINEERING_PRE_SUBMIT"] = "enabled",
    ["LOCAL_QUALIFICATION_FILE"] = "/engineering/qualification.json",
    ["LOCAL_QUALIFICATION_SHA256"] = "qualification-pin",
    ["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = "receiver-pin",
    ["LOCAL_PROVISIONING_SHA256"] = "funding-pin",
    ["LOCAL_QUALIFICATION_QUARANTINE_SHA256"] = "quarantine-pin",
    ["GITHUB_PUBLICATION_SHA256"] = "publication-pin",
    ["DB_PORT"] = "60112",
    ["ADMISSION"] = "disabled",
    ["DISPATCH"] = "disabled",
    ["PUBLICATION"] = "disabled",
    ["PROFILE_POLICY_SHA256"] = "read-only-profile-pin",
});
var after = new Dictionary<string, string>(before);
after.Remove(prefix + "LOCAL_ENGINEERING_PRE_SUBMIT");
after.Remove(prefix + "LOCAL_QUALIFICATION_FILE");
after.Remove(prefix + "LOCAL_QUALIFICATION_SHA256");
after[prefix + "LOCAL_BUILD_FILE"] = "/engineering/build.json";
after[prefix + "LOCAL_BUILD_SHA256"] = "build-pin";
after[prefix + "PROFILE_POLICY_SHA256"] = "task-profile-pin";
after[prefix + "LOCAL_SOURCE_POLICY_DIR"] = "/engineering/sources";

int passed = 0;
Check("closed Build", before, after, true);
var funded = new Dictionary<string, string>(after)
{
    [prefix + "ADMISSION"] = "enabled",
    [prefix + "DISPATCH"] = "enabled",
};
Check("paired admission and dispatch", before, funded, true);
Check("Build cannot replace Build", after, after, false);
foreach (var (key, value) in new Dictionary<string, string>
{
    ["LOCAL_PERSONAL_CATALOGUE_SETTINGS_SHA256"] = "other-receiver",
    ["LOCAL_PROVISIONING_SHA256"] = "other-funding",
    ["LOCAL_QUALIFICATION_QUARANTINE_SHA256"] = "other-quarantine",
    ["LOCAL_QUALIFICATION_FILE"] = "/engineering/qualification.json",
    ["GITHUB_PUBLICATION_SHA256"] = "other-publisher",
    ["DB_PORT"] = "60113",
    ["DISPATCH"] = "enabled",
    ["PUBLICATION"] = "enabled",
    ["LOCAL_IDENTITY_MODE"] = "issuer",
})
{
    var changed = new Dictionary<string, string>(after) { [prefix + key] = value };
    Check(key, before, changed, false);
}
Console.WriteLine($"{passed} personal Build transition checks passed.");

static Dictionary<string, string> Settings(Dictionary<string, string> values) =>
    values.ToDictionary(pair => prefix + pair.Key, pair => pair.Value);

void Check(string name, Dictionary<string, string> oldSelection, Dictionary<string, string> newSelection, bool expected)
{
    if (MacLocalInstallation.PersonalBuildTransitionAllowed(oldSelection, newSelection) != expected)
        throw new InvalidOperationException($"Unexpected transition result for {name}.");
    passed++;
}
