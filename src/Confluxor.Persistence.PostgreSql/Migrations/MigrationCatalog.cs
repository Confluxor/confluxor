using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Confluxor.Persistence.PostgreSql.Migrations;

public sealed class MigrationDefinition
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private MigrationDefinition(long id, string name, string sql, string checksum)
    {
        Id = id;
        Name = name;
        Sql = sql;
        Checksum = checksum;
    }

    public long Id { get; }
    public string Name { get; }
    public string Sql { get; }
    public string Checksum { get; }

    public static MigrationDefinition FromSql(long id, string name, ReadOnlySpan<byte> bytes, string? expectedChecksum = null)
    {
        if (id <= 0 || !MigrationCatalog.IsName(name))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Invalid migration identifier or name.");

        string sql;
        try
        {
            sql = Utf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Migration SQL must be valid UTF-8.");
        }

        if (string.IsNullOrWhiteSpace(sql) || sql[0] == '\uFEFF' || sql.Contains('\r') || sql.Contains('\0'))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Migration SQL must be nonempty UTF-8 without a BOM, NUL or CR.");

        var checksum = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (expectedChecksum is not null && checksum != expectedChecksum)
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Invalid migration checksum.");

        return new(id, name, sql, checksum);
    }
}

public sealed partial class MigrationCatalog
{
    internal const string ResourcePrefix = "Orchestrix.Persistence.PostgreSql.Migrations.Sql.";
    private const string PortableResourcePrefix = ResourcePrefix + "portable.";
    // Migration 51 declares its runtime role inline. The portable version assigns it in the block body.
    private const string LegacyEngineeringTaskExecutionChecksum = "5e6db70af00869c818b20ab8dff4db56b39b192b584b344020f1badcd6417f61";
    private static readonly Dictionary<long, (string Name, string Checksum)> PortableBaseline = new()
    {
        [1001] = ("initial_schemas", "66a6824688eb62456c9aa3edb289a3bf0a6a84839e62d81681c4b059e2d9964e"),
        [1002] = ("execution_persistence", "6cc6f38a19835af29d4fc2366bd587799372d5a9b5135dfd10e7c98b4be6bae3"),
        [1003] = ("durable_scheduling_accounting", "7fd3e8c76d4d62bac65ecdb5f2f712625786849f680cebe48c154af8f8ff68f6"),
        [1004] = ("clarification", "60c84ee93070548fd976aa291ac9dc20c9f56b31c30ca59ccd38972e29b338c3"),
        [1005] = ("workspace_membership", "8b50cc2ad1fef4e851c1695c85b14fffb242138a3b1e239e8d79590ca71a710e"),
        [1006] = ("work_sources", "0087e027f00c6cf33c38325bd2de8c6ec6caf722d4128e5466efabe58689c168"),
        [1007] = ("member_credits", "7fd3e72485397d554ff75facdf28f065daaa3186f278c595bd64686126de87dd"),
        [1008] = ("draft_publication", "ba32a107ad9a91f5ba2d2dd5f6e538884c0bb228ce874bf58d669786c93ac47e"),
        [1009] = ("draft_publication_events", "a6dd9540e2bcb5849fe1bcb24acb93dae16ac8907c19e5807a20d843ea2d9acc"),
        [1010] = ("reporting_events", "10830496cce61be5d659ab7f748e1535832b1281719b02e15b4b57b30796e531"),
        [1011] = ("operational_events", "5f5de83234340ff2658b3b207f600c26bca42f0c6685adb284f474f920fbca8c"),
        [1012] = ("operational_incidents", "c399da928b29e8d5831d066ad6eda65dff9aa9db6ab9ce50ae1d19799e38eb23"),
        [1013] = ("security_decisions", "2a733ed6d7d17df460340a3659bd851507d44fa56dbc50d69bdfc7d17602897f"),
        [1014] = ("stage_reference_index", "4037948dc2f7cd228be5c38717237dda6500ca833677632e51fbe8a9a0f3f96a"),
        [1015] = ("security_decision_retention", "7b93d0bf9959cbfb801eb5fea4b585e3ca53a2193e839b1795df1f2c56e7e583"),
        [1016] = ("guardrail_exception_events", "a8c44b57f9102888ab8851f4f56e7869bb25f347b99b90c4d99994ce26eb20b4"),
        [1017] = ("governance_archive", "1ae76fd1bbd25883db7f428e6d4214c86875ab24e3352290f534c350c0b4f3fe"),
        [1018] = ("governance_attribution", "57cf926d5b917c46fcad2b209a8719dd4b639d39f36f78d784a43912b6bce29b"),
        [1019] = ("draft_publication_continuations", "faad17c22fefc3dd74934ed90570121a1aa04b0e19a1e4641a7fe51acb49af6b"),
        [1020] = ("personal_workspace", "497e36ccbc6e333495f311f8ef1daf1138d59a76673dac9766cd152ee5916299"),
        [1021] = ("membership_directory_index", "f17b98dffc744bfec8b957bd6de11dad286fb455b98300524d70b1422915c2d4"),
        [1022] = ("installation_stop_policy", "dedc079b7c6978ad863aaf8e35cb831d4d28edadf90c7b9c5698ae3035aa8799"),
        [1023] = ("bootstrap_owner_fence", "f030bc3bc2691cde13d84199d1daafebd6dbe626d90c60fad4dca79e8116c749"),
        [1024] = ("engineering_generation", "d8f40511622a4c1283c4c61ad42a3d38e929001fb64cd76dfabdb71b9dbe862f"),
        [1025] = ("global_funding_ceilings", "440adcce49d0ce727e5995bfa151dbb250964b3f832c762a04ec41c054c8df64"),
        [1026] = ("funding_wake_progress", "0c41f42ad69cf5c57391ee450b5cefa0e9ec6e0c7bf395577d1aee960b29ec41"),
        [1027] = ("workspace_name_events", "71baa8d67bb4e92b9cac6eccaa1063500d1639576a3ca369c0e19bba909acc38"),
        [1028] = ("personal_governance_seek", "81ffbbd5bc17d24bb644686213974beecd654b9894e117cb36c79cf5b8ffdcda"),
        [1029] = ("workspace_provider_policy", "475858195ed7873c89673c7ab9e21c401860ade27c034a2a5dd8d69001e7d776"),
        [1030] = ("team_workspace_creation", "4f1a046cea08dc0a6beb383420daa52b27573159d0467ae25a2b2ac9888d4537"),
        [1031] = ("workspace_provider_read_delegations", "ccf71c2c01566d98730ce1e0fbf98e7abae7d6b3da509a02ef1857bae9dbb388"),
        [1032] = ("telemetry_profiles", "512df023a6aa26ffc29deaca61eab7a48b22bb8289485901bc429d8575526b28"),
        [1033] = ("workspace_delegated_policies", "7a349f0f62a3b37b3cc649be4001b28aac804abd2bc296380eeefc9fe1a2ebb2"),
        [1034] = ("funding_allocations", "e5162f6dc278251fd4047391c6da2febe29bfe64b4dc0a70ea918db558f6bd56"),
        [1035] = ("authority_allowed_evidence", "4313ffeefb7d3eda4d4b27d06617f366280f5dbb122aa11a78d9226e0db07f18"),
        [1036] = ("project_execution", "00d9c788146fd4c1707ac5c200141b11e8203ac645991475906d41265e3f136a"),
        [1037] = ("project_profiles", "c35f066e290af6d111fa76ca4c4818be81d54cd783e0091c0fa073ff54f6e922"),
        [1038] = ("engineering_run_intents", "9acb814a141bf5e0c632f5338e9598f00168f884a58a7e0e839eb7516ed11b07"),
        [1039] = ("engineering_source_baselines", "3e66ba3d58ea69034ff642565a4d824fa2858f09e35f49b00d480154bb306767"),
        [1040] = ("remote_build_verification", "b592c63dc48174a88fc99c098a6356f0915765ba569fc85405d3c1db4a791d5b"),
        [1041] = ("subscription_input_limits", "c08fbc5b613822f25b8bc63108367bc052aa0500bd4ed88c071c678c24535432"),
        [1042] = ("subscription_sender_authority", "bc97d1519fa8544e45c31ac96164dda42ebc65613d6dda5fa0bacf8d4a34d29e"),
        [1043] = ("subscription_sender_engineering_scope", "37723387c488ab1430d35399aeb2bc89d379dffb854876d4dda06d1084771622"),
        [1044] = ("subscription_sender_checkpoint_scalars", "dc7f9f9c7900f64afcadd26885533389f298caa26535c866972c37abed0d6925"),
        [1045] = ("metered_sender_authority", "09b275535734dcf7e2af5ee14e7174a91b8123b295466148c73a054bcffa1221"),
        [1046] = ("subscription_sender_author_recovery", "f795815db3d586ce31e63f7dc3243cb458675b5ac9015a8ed76f50a828419939"),
        [1047] = ("subscription_sender_recovery_continuity", "04b661b9a247b87729508a679304c5b7dc79079d8ebb83646e46df227223d541"),
        [1048] = ("subscription_sender_execution_budget", "ae3e86acbdf5611e7ce422fa415a25ac89fffc91dd5b9b8a63b8e31dbab3ed7c"),
        [1049] = ("stored_subscription_input_limits", "fb341cd057520ff57bb0ea0b488d68247cce074a24a6a4df63626ec505ea5042"),
        [1050] = ("subscription_sender_checkpoint_flag", "cc553cbcdfd7c4cee15b5af8fa214c8f2a5990e1986babae8a0726c8b3221645"),
        [1051] = ("engineering_task_execution", "e596a2bf8cc78eefcf37d26739eddef1d6ae882f108ed8c1dc9225c15754377c"),
        [1052] = ("build_execution_lifecycle", "e294c4d8410a221fbe7b473838b7d17b1375c46c6a0368525118e3761324a76e"),
        [1053] = ("typed_subscription_sender_authority", "f9afbc7d8fd8c5100a928f62d456a63122fabe026f11735f64eb83b83f9eb318"),
        [1054] = ("legacy_build_author_adoption", "cf0f9881bd2f8048c190c2db451c06acec11b9128aca354d2c8f23350fce0f4e"),
        [1055] = ("admitted_review_renewal", "5367a936b0a61596ace3ec8ff32de31c4559caad79715185d50d110fcb74eaa3"),
        [1056] = ("sender_authority_refusal_reasons", "2d814f1563ae2d8d9a38064c33c9cef4cf7e8a8153eff7b6ecf6397d03024618"),
        [1057] = ("sender_execution_window_bound", "f1936890fb589e1ec2e317fa4e3b9af3973316309d9af79b225fea62ed8c4e33"),
        [1058] = ("build_input_limit_reason", "93e29666028680040407e92afad873591c67693ef697d9ca49a66b822efc09c5"),
        [1059] = ("build_revision_rounds", "53374578e0b8149c1557820e4a1b09e5c70808a8caf2b0643c2e1ad61e741d1c"),
        [1060] = ("build_verification_failures", "26c2187a22eaaac4f167dd166e7fb4ea990215fa94bf20a253729da961d3a649"),
        [1061] = ("build_candidate_checks", "cdae364d5302ee9b05f1cbaa44fa335ad829638e0e90494d0ae00616d44d25ee")
    };
    public ImmutableArray<MigrationDefinition> Migrations { get; }
    public PostgreSqlMigrationLineage Lineage { get; }

    public MigrationCatalog(IEnumerable<MigrationDefinition> migrations) : this(migrations, PostgreSqlMigrationLineage.Legacy) { }

    private MigrationCatalog(IEnumerable<MigrationDefinition> migrations, PostgreSqlMigrationLineage lineage)
    {
        Lineage = lineage;
        Migrations = migrations.OrderBy(migration => migration.Id).ToImmutableArray();
        if (Migrations.Select(migration => migration.Id).Distinct().Count() != Migrations.Length)
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "Duplicate migration identifier.");
    }

    public static MigrationCatalog LoadEmbedded() => LoadEmbedded(PostgreSqlMigrationLineage.Legacy);

    public static MigrationCatalog LoadEmbedded(PostgreSqlMigrationLineage lineage)
    {
        var assembly = typeof(MigrationCatalog).Assembly;
        var names = assembly.GetManifestResourceNames();
        var catalog = lineage switch
        {
            PostgreSqlMigrationLineage.Legacy => LoadResources(
                names.Where(name => !name.StartsWith(PortableResourcePrefix, StringComparison.Ordinal)), assembly.GetManifestResourceStream),
            PostgreSqlMigrationLineage.PortableV1 => LoadResources(names, assembly.GetManifestResourceStream, PortableResourcePrefix, lineage),
            _ => throw new MigrationValidationException(MigrationError.InvalidCatalog, "Unsupported migration lineage.")
        };
        if (catalog.Migrations.IsEmpty ||
            (lineage == PostgreSqlMigrationLineage.PortableV1 && catalog.Migrations.Length != PortableBaseline.Count))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "The embedded migration lineage is empty.");
        if (lineage == PostgreSqlMigrationLineage.Legacy &&
            !catalog.Migrations.Any(m => m.Id == 3 && m.Name == "durable_scheduling_accounting" &&
                m.Checksum == "7c09ec3f0f1f7a17e97bfc20ce2ecb68b1e2845f4c01140bcc3c0c46829c1405"))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "The embedded scheduling migration is invalid.");
        if (lineage == PostgreSqlMigrationLineage.Legacy &&
            !catalog.Migrations.Any(m => m.Id == 4 && m.Name == "clarification" &&
                m.Checksum == "c7d9dbd45aaafbc46c65bf40dafbc3586008cbbac1b39a2f6719f52b2a29107e"))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "The embedded clarification migration is invalid.");
        if (lineage == PostgreSqlMigrationLineage.Legacy &&
            (!catalog.Migrations.Select(m => m.Id).SequenceEqual(Enumerable.Range(1, PortableBaseline.Count).Select(id => (long)id)) ||
                catalog.Migrations.Where(m => m.Id >= 36).Any(m =>
                    !PortableBaseline.TryGetValue(m.Id + 1000, out var expected) ||
                    m.Name != expected.Name ||
                    m.Checksum != (m.Id == 51 ? LegacyEngineeringTaskExecutionChecksum : expected.Checksum))))
            throw new MigrationValidationException(MigrationError.InvalidCatalog, "The embedded project migration lineage is invalid.");
        return catalog;
    }

    internal static MigrationCatalog LoadResources(IEnumerable<string> resourceNames, Func<string, Stream?> open) =>
        LoadResources(resourceNames, open, ResourcePrefix, PostgreSqlMigrationLineage.Legacy);

    private static MigrationCatalog LoadResources(IEnumerable<string> resourceNames, Func<string, Stream?> open,
        string prefix, PostgreSqlMigrationLineage lineage)
    {
        var definitions = new List<MigrationDefinition>();
        foreach (var resource in resourceNames)
        {
            if (!resource.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var filename = Filename().Match(resource[prefix.Length..]);
            if (!filename.Success || !long.TryParse(filename.Groups["id"].Value, NumberStyles.None,
                    CultureInfo.InvariantCulture, out var id))
                throw new MigrationValidationException(MigrationError.InvalidCatalog, "Unexpected embedded migration resource format.");

            using var stream = open(resource)
                ?? throw new MigrationValidationException(MigrationError.InvalidCatalog, "Embedded migration resource is unavailable.");
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var name = filename.Groups["name"].Value;
            string? expectedChecksum = null;
            if (lineage == PostgreSqlMigrationLineage.PortableV1)
            {
                if (!PortableBaseline.TryGetValue(id, out var expected) || name != expected.Name)
                    throw new MigrationValidationException(MigrationError.InvalidCatalog, "Unexpected embedded portable migration.");
                expectedChecksum = expected.Checksum;
            }
            definitions.Add(MigrationDefinition.FromSql(id, name, buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length)), expectedChecksum));
        }

        return new(definitions, lineage);
    }

    internal static bool IsName(string? name) => name is not null && Name().IsMatch(name);
    internal static bool IsChecksum(string? checksum) => checksum is not null && Checksum().IsMatch(checksum);

    [GeneratedRegex(@"\A(?<id>[1-9][0-9]{0,18})__(?<name>[a-z][a-z0-9_]{0,62})\.sql\z")]
    private static partial Regex Filename();

    [GeneratedRegex(@"\A[a-z][a-z0-9_]{0,62}\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z")]
    private static partial Regex Checksum();
}
