using System.Globalization;

namespace Confluxor.SenderSetup;

/// <summary>Runs one macOS tool with fixed arguments and returns its exit code and its output.</summary>
internal delegate (int Code, string Output) MacTool(string program, params string[] arguments);

/// <summary>The two hidden accounts. They have no password, no home folder and no shell, and are found again by their mark.</summary>
internal sealed class MacAccounts(MacTool run)
{
    private const string Directory = "/usr/bin/dscl";
    private const int NoSuchEntry = 56; // What dscl answers for a name that does not exist.
    private static readonly string[] Kinds = ["/Users", "/Groups"];

    internal IReadOnlyDictionary<string, long> Users() => List("/Users", "UniqueID");
    internal IReadOnlyDictionary<string, long> Groups() => List("/Groups", "PrimaryGroupID");

    internal static string Mark(Guid setup) => $"Confluxor ChatGPT {setup:D}";

    internal string? Home(uint user)
    {
        var name = Users().FirstOrDefault(entry => entry.Value == user).Key;
        if (name is null) return null;
        return Value("/Users", name, "NFSHomeDirectory") is { } home && Path.IsPathFullyQualified(home) && System.IO.Directory.Exists(home) ? home : null;
    }

    internal void Create(string name, uint id, Guid setup)
    {
        var number = id.ToString(CultureInfo.InvariantCulture);
        foreach (var (key, value) in new[] { ("RealName", Mark(setup)), ("PrimaryGroupID", number) })
            Do(".", "-create", "/Groups/" + name, key, value);
        foreach (var (key, value) in new[] { ("RealName", Mark(setup)), ("UniqueID", number), ("PrimaryGroupID", number),
            ("UserShell", "/usr/bin/false"), ("NFSHomeDirectory", "/var/empty"), ("IsHidden", "1"), ("Password", "*") })
            Do(".", "-create", "/Users/" + name, key, value);
    }

    /// <summary>Whether this setup's account still has its number. Throws when an entry of this name is not ours, or when
    /// the number is not only ours, because programs and folders are found by the number.</summary>
    internal bool Owns(string name, uint id, Guid setup)
    {
        foreach (var kind in Kinds)
            if (Has(kind, name)) RequireOurs(kind, name, setup);
        var users = Users();
        if (!users.TryGetValue(name, out var number)) return false; // Gone, or stopped before it got a number.
        if (number != id) throw new SetupException($"The account {name} does not have its number any more, so nothing was removed.");
        var other = users.FirstOrDefault(user => user.Value == id && !user.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Key;
        return other is null ? true : throw new SetupException($"The account {other} has the same number as {name}, so nothing was removed.");
    }

    internal void Remove(string name, Guid setup)
    {
        foreach (var kind in Kinds)
        {
            if (!Has(kind, name)) continue;
            RequireOurs(kind, name, setup);
            Do(".", "-delete", kind + "/" + name);
        }
    }

    private void RequireOurs(string kind, string name, Guid setup)
    {
        // macOS makes an entry first and writes the mark afterwards. A sudden stop in between leaves an empty entry. The name
        // was free when the setup began, so an entry with neither a mark nor a number is that one.
        if (Value(kind, name, "RealName") is { } mark ? mark != Mark(setup) : Value(kind, name, kind == "/Users" ? "UniqueID" : "PrimaryGroupID") is not null)
            throw new SetupException($"{kind}/{name} was not made by this setup, so it was not changed.");
    }

    /// <summary>Asks for the entry itself, because a list does not show an account's other names.</summary>
    internal bool Has(string kind, string name) => run(Directory, ".", "-read", kind + "/" + name, "RecordName").Code switch
    {
        0 => true,
        NoSuchEntry => false,
        _ => throw Unanswered()
    };

    private string? Value(string kind, string name, string key)
    {
        // For a missing value dscl writes nothing here, and still answers 0. Every entry has a RecordName, so that line shows
        // that dscl did answer.
        var (code, output) = run(Directory, ".", "-read", kind + "/" + name, "RecordName", key);
        var lines = output.Split('\n');
        if (code != 0 || !lines.Any(line => line.StartsWith("RecordName:", StringComparison.Ordinal))) throw Unanswered();
        var first = Array.FindIndex(lines, line => line.StartsWith(key + ":", StringComparison.Ordinal));
        if (first < 0) return null;
        // dscl puts a value with spaces on its own line, after one space.
        var rest = lines.Skip(first + 1).TakeWhile(line => line.StartsWith(' '));
        return string.Join('\n', rest.Prepend(lines[first][(key.Length + 1)..])).Trim();
    }

    private static SetupException Unanswered() => new("macOS did not answer about its accounts.");

    private Dictionary<string, long> List(string kind, string number)
    {
        var (code, output) = run(Directory, ".", "-list", kind, number);
        var found = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2 || !long.TryParse(words[^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id)) continue;
            found[string.Join(' ', words[..^1])] = id;
        }
        return code == 0 && found.Count > 0 ? found : throw Unanswered();
    }

    private void Do(params string[] arguments)
    {
        if (run(Directory, arguments).Code != 0) throw new SetupException("macOS refused a change to its accounts.");
    }
}
