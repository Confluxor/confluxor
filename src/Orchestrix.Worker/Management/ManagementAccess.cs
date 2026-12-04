using System.Security.Cryptography;

namespace Orchestrix.Worker.Management;

public sealed class ManagementAccess
{
    private readonly byte[] reader;
    private readonly byte[] submitter;

    public ManagementAccess(string? reader, string? submitter)
    {
        this.reader = Decode(reader) ?? throw InvalidCredential();
        this.submitter = Decode(submitter) ?? throw InvalidCredential();
        if (CryptographicOperations.FixedTimeEquals(this.reader, this.submitter))
            throw InvalidCredential();
    }

    // Grant codes are consumed by the HTTP boundary. Submit includes status access.
    public int Authorize(string? header, bool submit)
    {
        if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            Decode(header[7..]) is not { } candidate)
            return 401;
        try
        {
            bool reads = CryptographicOperations.FixedTimeEquals(candidate, reader);
            bool writes = CryptographicOperations.FixedTimeEquals(candidate, submitter);
            if (!reads && !writes) return 401;
            return submit && !writes ? 403 : 200;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(candidate);
        }
    }

    public static ManagementAccess Load(string? backend, Func<string, string?> environment, TextReader input)
    {
        return backend switch
        {
            "environment" => new(environment("ORCHESTRIX_MANAGEMENT_READ_TOKEN"),
                environment("ORCHESTRIX_MANAGEMENT_SUBMIT_TOKEN")),
            "stdin" => new(ReadFrame(input), ReadFrame(input)),
            _ => throw InvalidCredential()
        };
    }

    private static string ReadFrame(TextReader input)
    {
        var frame = new char[65];
        try
        {
            if (input.ReadBlock(frame, 0, frame.Length) != frame.Length || frame[^1] != '\n')
                throw InvalidCredential();
            return new string(frame, 0, 64);
        }
        finally
        {
            Array.Clear(frame);
        }
    }

    private static byte[]? Decode(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit) ? Convert.FromHexString(value) : null;

    private static InvalidOperationException InvalidCredential() =>
        new("Management credentials are unavailable or invalid.");
}
