using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Orchestrix.CryptoInventory;

internal static class Program
{
    private sealed record Finding(string Surface, string Location, string Mechanism, string InputSha256, int Line);
    private sealed record Decision(string FindingSha256, DateTimeOffset ExpiresAt);
    private sealed record Policy(int Version, Decision[] Exceptions);
    private sealed record CompilerManifest(int Version, string AssemblyName, string OutputType, string LanguageVersion,
        string Nullable, bool AllowUnsafe, bool CheckOverflow, string[] Define, string[] References);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    // A supervisor supplies an independent digest of the authorized policy and explicit build inputs.
    // No in-tree ignore file, source directive or symbol suppression affects this inventory.
    public static int Main(string[] args)
    {
        try
        {
            if (args.Length < 6) throw new InvalidDataException();
            var root = Path.GetFullPath(args[0]);
            var policyBytes = File.ReadAllBytes(args[1]);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(policyBytes), Convert.FromHexString(args[2])))
                throw new InvalidDataException();
            var policy = JsonSerializer.Deserialize<Policy>(policyBytes, Json);
            if (policy is not { Version: 1, Exceptions: not null } ||
                policy.Exceptions.Any(x => x is null || x.FindingSha256 is not { Length: 64 } ||
                    !x.FindingSha256.All(char.IsAsciiHexDigit))) throw new InvalidDataException();
            var now = DateTimeOffset.UtcNow;
            var approved = policy.Exceptions.Where(x => x.ExpiresAt > now).Select(x => x.FindingSha256)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var frameworkRoot = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar);
            var framework = Directory.GetFiles(frameworkRoot, "*.dll");
            var assemblies = new List<MetadataReference>();
            var knownTypes = FrameworkTypes(framework, assemblies);
            var findings = new HashSet<Finding>();
            var inputs = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var sources = new List<SyntaxTree>();
            var assets = 0;
            var binaries = 0;
            var inputsAt = 3;
            var compilationName = "CryptoInventoryInput";
            var parseOptions = CSharpParseOptions.Default;
            var compileOptions = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
            var exactCompilation = args[3] == "--compiler-manifest";
            if (exactCompilation)
            {
                var (manifestBytes, _, _) = ReadInput(args[4]);
                var compiler = JsonSerializer.Deserialize<CompilerManifest>(manifestBytes, Json);
                if (compiler is not { Version: 1, Define: not null, References.Length: > 0 } ||
                    string.IsNullOrEmpty(compiler.AssemblyName) ||
                    !LanguageVersionFacts.TryParse(compiler.LanguageVersion, out var language) ||
                    !Enum.TryParse<NullableContextOptions>(compiler.Nullable, ignoreCase: true, out var nullable) ||
                    !Enum.IsDefined(nullable))
                    throw new InvalidDataException();
                var output = compiler.OutputType switch
                {
                    "Library" => OutputKind.DynamicallyLinkedLibrary,
                    "Exe" => OutputKind.ConsoleApplication,
                    _ => throw new InvalidDataException()
                };
                compilationName = compiler.AssemblyName;
                parseOptions = parseOptions.WithLanguageVersion(language).WithPreprocessorSymbols(compiler.Define);
                compileOptions = new(output, allowUnsafe: compiler.AllowUnsafe, checkOverflow: compiler.CheckOverflow,
                    nullableContextOptions: nullable);
                assemblies.Clear();
                foreach (var reference in compiler.References)
                {
                    var (referenceBytes, _, _) = ReadInput(reference);
                    assemblies.Add(MetadataReference.CreateFromImage(referenceBytes));
                }
                inputsAt = 5;
            }
            foreach (var argument in args.Skip(inputsAt))
            {
                var (bytes, location, digest) = ReadInput(argument);
                var path = argument;
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    sources.Add(CSharpSyntaxTree.ParseText(Encoding.UTF8.GetString(bytes), parseOptions, path: location));
                else if (Path.GetFileName(path) == "project.assets.json" || path.EndsWith(".deps.json", StringComparison.Ordinal))
                {
                    using var document = JsonDocument.Parse(bytes);
                    foreach (var library in document.RootElement.GetProperty("libraries").EnumerateObject())
                        findings.Add(new("dependency", location, OpaqueId(library.Name), digest, 0));
                    assets++;
                }
                else if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = new PEReader(new MemoryStream(bytes, writable: false));
                    var metadata = reader.GetMetadataReader();
                    foreach (var handle in metadata.TypeReferences)
                    {
                        var type = metadata.GetTypeReference(handle);
                        var ns = metadata.GetString(type.Namespace);
                        if (!InScope(ns)) continue;
                        var name = ns + "." + metadata.GetString(type.Name);
                        findings.Add(new("artifact-type-reference", location, knownTypes.Contains(name) ? name : OpaqueId(name),
                            digest, 0));
                    }
                    if (!exactCompilation) assemblies.Add(MetadataReference.CreateFromImage(bytes));
                    binaries++;
                }
                else throw new InvalidDataException();
            }
            if (sources.Count == 0 || binaries == 0 || assets == 0) throw new InvalidDataException();
            var compilation = CSharpCompilation.Create(compilationName, sources, assemblies, compileOptions);

            (byte[] Bytes, string Location, string Digest) ReadInput(string argument)
            {
                var path = Path.GetFullPath(argument, root);
                var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
                if (relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathFullyQualified(relative))
                    throw new InvalidDataException();
                for (FileSystemInfo? item = new FileInfo(path); item is not null && item.FullName != root;
                    item = item is DirectoryInfo d ? d.Parent : ((FileInfo)item).Directory)
                    if (item.LinkTarget is not null) throw new InvalidDataException();
                var bytes = File.ReadAllBytes(path);
                var digest = Digest(bytes);
                var location = OpaqueId(relative);
                inputs.Add(location, digest);
                return (bytes, location, digest);
            }
            foreach (var tree in sources)
            {
                var model = compilation.GetSemanticModel(tree);
                foreach (var expression in tree.GetRoot().DescendantNodes().Where(node =>
                    node is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax or MemberAccessExpressionSyntax))
                {
                    var symbol = model.GetSymbolInfo(expression).Symbol;
                    var type = symbol?.ContainingType;
                    if (type is null || !InScope(type.ContainingNamespace.ToDisplayString())) continue;
                    var member = type.OriginalDefinition.ToDisplayString() + "." + symbol!.OriginalDefinition.Name;
                    var reference = compilation.GetMetadataReference(type.ContainingAssembly);
                    var trusted = reference is PortableExecutableReference { FilePath: { } path } &&
                        Path.GetDirectoryName(path) == frameworkRoot;
                    findings.Add(new("source-symbol", tree.FilePath, trusted ? member : OpaqueId(member),
                        inputs[tree.FilePath], expression.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                }
            }
            var unresolved = compilation.GetDiagnostics().Count(x => x.Severity == DiagnosticSeverity.Error);
            var runtime = RuntimeInformation.FrameworkDescription + "/" + RuntimeInformation.RuntimeIdentifier;
            // Observe the implementations selected by this runtime without persisting keys.
            using var rsa = RSA.Create();
            using var ecdsa = ECDsa.Create();
            foreach (var implementation in new AsymmetricAlgorithm[] { rsa, ecdsa })
            {
                var type = implementation.GetType();
                using var module = File.OpenRead(type.Assembly.Location);
                findings.Add(new("runtime-implementation", runtime, type.FullName ?? type.Name,
                    Convert.ToHexStringLower(SHA256.HashData(module)), 0));
            }
            foreach (var capability in new[] { ("AesGcm", AesGcm.IsSupported), ("MLKem", MLKem.IsSupported),
                ("MLDsa", MLDsa.IsSupported) })
                findings.Add(new("runtime-capability", runtime, capability.Item1 + "/" + capability.Item2, "", 0));
            var rows = findings.OrderBy(x => x.Surface, StringComparer.Ordinal).ThenBy(x => x.Location, StringComparer.Ordinal)
                .ThenBy(x => x.Line).ThenBy(x => x.Mechanism, StringComparer.Ordinal).Select(finding =>
                {
                    var id = Digest(JsonSerializer.SerializeToUtf8Bytes(finding, Json));
                    return new { finding, id, approved = approved.Contains(id) };
                }).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new { version = 1, inputs, unresolvedCompilerErrors = unresolved,
                findings = rows, limitations = new[] { "Explicit input set only", "Managed metadata only",
                    "Runtime capability does not establish negotiated transport", "Reflection, native calls, inactive compilation branches and experimental SLH-DSA need independent review" } }, Json));
            return unresolved == 0 && rows.All(row => row.approved) ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            ArgumentException or FormatException or CryptographicException or BadImageFormatException or
            InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            Console.Error.WriteLine("Inventory denied: invalid inputs, coverage or policy.");
            return 2;
        }
    }

    private static HashSet<string> FrameworkTypes(IEnumerable<string> paths, List<MetadataReference> assemblies)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in paths)
        {
            using var stream = File.OpenRead(file);
            using var reader = new PEReader(stream);
            if (!reader.HasMetadata) continue;
            assemblies.Add(MetadataReference.CreateFromFile(file));
            var metadata = reader.GetMetadataReader();
            foreach (var handle in metadata.TypeDefinitions)
            {
                var type = metadata.GetTypeDefinition(handle);
                var ns = metadata.GetString(type.Namespace);
                if (InScope(ns)) result.Add(ns + "." + metadata.GetString(type.Name));
            }
        }
        return result;
    }

    private static string OpaqueId(string value) => "sha256-" + Digest(Encoding.UTF8.GetBytes(value));
    private static string Digest(byte[] input) => Convert.ToHexStringLower(SHA256.HashData(input));
    private static bool InScope(string value) => value == "System.Net.Security" ||
        value == "System.Security.Authentication" || value == "System.Security.Cryptography" ||
        value.StartsWith("System.Security.Cryptography.", StringComparison.Ordinal);
}
