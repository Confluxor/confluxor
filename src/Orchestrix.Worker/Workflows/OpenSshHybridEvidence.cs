namespace Orchestrix.Worker.Workflows;

internal static class OpenSshHybridEvidence
{
    internal const string Group = "mlkem768x25519-sha256";
    internal enum Result { Pending, Verified, Refused }

    internal static Result Read(string log)
    {
        const string algorithm = "debug1: kex: algorithm: ";
        bool pending = false, completed = false, authenticated = false;
        var lines = log.Split('\n');
        // OpenSSH writes to its private -E log. Ignore an incomplete final line while it still owns the log.
        foreach (var raw in lines.AsSpan(0, lines.Length - 1))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith(algorithm, StringComparison.Ordinal))
            {
                if (pending || line[algorithm.Length..] != Group)
                    return Result.Refused;
                pending = true;
            }
            else if (line == "debug1: SSH2_MSG_NEWKEYS received")
            {
                if (!pending) return Result.Refused;
                completed = true;
                pending = false;
            }
            else if (line.StartsWith("Authenticated to ", StringComparison.Ordinal) &&
                line.EndsWith(" using \"publickey\".", StringComparison.Ordinal))
            {
                if (!completed || pending) return Result.Refused;
                authenticated = true;
            }
        }
        return authenticated && !pending ? Result.Verified : Result.Pending;
    }
}
