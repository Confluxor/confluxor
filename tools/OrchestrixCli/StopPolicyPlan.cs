using System.Globalization;
using System.Text.Json;

namespace Orchestrix.Cli;

internal static class StopPolicyPlan
{
    private sealed record Controls(bool Admission, bool Dispatch, bool Publication, string[] Disabled);

    internal static byte[] Encode(string revision, string admission, string dispatch, string publication, string[] disabled)
    {
        CheckRevision(revision);
        var controls = Validate(admission, dispatch, publication, disabled);
        return Encode(writer =>
        {
            writer.WriteString("expectedRevision", revision);
            WriteProposed(writer, controls);
        });
    }

    internal static byte[] Transition(string operation, string expected, string revision, string source, string[]? proposed)
    {
        CheckRevision(revision);
        if (!Guid.TryParseExact(operation, "D", out var id) || id == Guid.Empty ||
            !long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
            !long.TryParse(source, NumberStyles.None, CultureInfo.InvariantCulture, out var sourceVersion))
            throw new ArgumentException("An operation UUID and nonnegative configuration versions are required.");
        var controls = proposed switch
        {
            null => null,
            [var admission, var dispatch, var publication, .. var disabled] => Validate(admission, dispatch, publication, disabled),
            _ => throw new ArgumentException("A staged policy requires all three startup switches.")
        };
        return Encode(writer =>
        {
            writer.WriteString("operation", id);
            writer.WriteNumber("expectedVersion", version);
            writer.WriteString("expectedBase", revision);
            writer.WriteNumber("sourceVersion", sourceVersion);
            if (controls == null) writer.WriteNull("proposed");
            else WriteProposed(writer, controls);
        });
    }

    internal static byte[] EngineeringGeneration(string action, string operation, string expected, string inventory, string target)
    {
        CheckRevision(inventory);
        if (!Guid.TryParseExact(operation,"D",out var id) || id == Guid.Empty ||
            !long.TryParse(expected,NumberStyles.None,CultureInfo.InvariantCulture,out var version))
            throw new ArgumentException("Expected an operation UUID and nonnegative inventory version.");
        var sourceVersion = 0L;
        Guid? generation = null;
        if (action == "stage")
        {
            if (!Guid.TryParseExact(target,"D",out var selected) || selected == Guid.Empty)
                throw new ArgumentException("An approved generation UUID is required.");
            generation = selected;
        }
        else if (action is not ("activate" or "rollback") ||
                 !long.TryParse(target,NumberStyles.None,CultureInfo.InvariantCulture,out sourceVersion))
            throw new ArgumentException("Expected an exact source version.");
        return Encode(writer =>
        {
            writer.WriteString("operation",id);
            writer.WriteNumber("expectedVersion",version);
            writer.WriteString("expectedInventory",inventory);
            writer.WriteNumber("sourceVersion",sourceVersion);
            if (generation.HasValue) writer.WriteString("generation",generation.Value);
            else writer.WriteNull("generation");
        });
    }

    internal static byte[] ProviderConfiguration(string? operation, string expected, string inventory, string target, string? plan)
    {
        CheckRevision(inventory);
        if (!long.TryParse(expected, NumberStyles.None, CultureInfo.InvariantCulture, out var version) ||
            !Guid.TryParseExact(target, "D", out var generation) || generation == Guid.Empty)
            throw new ArgumentException("An approved generation UUID and nonnegative inventory version are required.");
        var id = Guid.Empty;
        if (operation != null && (!Guid.TryParseExact(operation, "D", out id) || id == Guid.Empty || plan == null))
            throw new ArgumentException("An operation UUID and exact plan digest are required.");
        if (plan != null) CheckRevision(plan);
        return Encode(writer =>
        {
            writer.WriteNumber("expectedVersion", version);
            writer.WriteString("expectedInventory", inventory);
            writer.WriteString("generation", generation);
            if (operation != null)
            {
                writer.WriteString("operation", id);
                writer.WriteString("planDigest", plan);
            }
        });
    }

    private static byte[] Encode(Action<Utf8JsonWriter> fields)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", 1);
            fields(writer);
            writer.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void CheckRevision(string revision)
    {
        if (revision.Length != 64 || revision.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new ArgumentException("An exact lowercase SHA-256 declaration digest is required.");
    }

    private static Controls Validate(string admission, string dispatch, string publication, string[] disabled)
    {
        if (disabled.Length > 128 ||
            disabled.Any(id => !WorkspaceProviderCommand.QualifiedReference(id) &&
                (id.Length is < 1 or > 128 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))) ||
            disabled.Distinct(StringComparer.Ordinal).Count() != disabled.Length || string.Join(',', disabled).Length > 4096)
            throw new ArgumentException("Invalid disabled provider identifiers.");
        return new(Enabled(admission), Enabled(dispatch), Enabled(publication), disabled);
    }

    private static void WriteProposed(Utf8JsonWriter writer, Controls controls)
    {
        writer.WriteStartObject("proposed");
        writer.WriteBoolean("admissionEnabled", controls.Admission);
        writer.WriteBoolean("dispatchEnabled", controls.Dispatch);
        writer.WriteBoolean("publicationEnabled", controls.Publication);
        writer.WriteStartArray("disabledProviders");
        foreach (var provider in controls.Disabled) writer.WriteStringValue(provider);
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static bool Enabled(string text) => text switch
    {
        "enabled" => true, "disabled" => false, _ => throw new ArgumentException("Use enabled or disabled for each startup control.")
    };
}
