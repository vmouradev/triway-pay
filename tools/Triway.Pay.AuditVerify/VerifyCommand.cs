using System.Security.Cryptography;
using System.Text.Json;
using Triway.Pay.Modules.Audit;

namespace Triway.Pay.AuditVerify;

public static class VerifyCommand
{
    private enum Result
    {
        Valid = 0, UsageError = 2, InvalidInput = 3, InputTooLarge = 4, InternalError = 70,
        InvalidEventEncoding = 10, InclusionFailed = 11, SignatureInvalid = 12, UnknownKey = 13,
        LogMismatch = 14, CheckpointRollback = 15, ConsistencyFailed = 16
    }

    public static int Run(string[] args, Stream stdin, TextWriter output)
    {
        Result result;
        try
        {
            result = Parse(args) is { } paths ? Verify(paths, stdin) : Result.UsageError;
        }
        catch (InputTooLargeException)
        {
            result = Result.InputTooLarge;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or FormatException or JsonException or CryptographicException or NotSupportedException)
        {
            result = Result.InvalidInput;
        }
        catch (Exception)
        {
            result = Result.InternalError; // fail-closed: nunca Valid, sem imprimir a mensagem
        }
        output.WriteLine(result);
        return (int)result;
    }

    private static Dictionary<string, string>? Parse(string[] args)
    {
        var paths = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i += 2)
        {
            string option = args[i];
            if (option is not ("--proof" or "--event" or "--public-key" or "--previous" or "--consistency")
                || i + 1 == args.Length || string.IsNullOrWhiteSpace(args[i + 1])
                || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                || args[i + 1] == "-" && option != "--event" || !paths.TryAdd(option, args[i + 1]))
                return null;
        }
        return paths.ContainsKey("--proof") && paths.ContainsKey("--event") && paths.ContainsKey("--public-key")
            ? paths : null;
    }

    private static Result Verify(Dictionary<string, string> paths, Stream stdin)
    {
        var response = Inputs.Response(ReadFile(paths["--proof"]));
        var keyPath = paths["--public-key"];
        var keys = Inputs.Keys(ReadFile(keyPath), keyPath);
        var previous = paths.TryGetValue("--previous", out var checkpoint)
            ? Inputs.Previous(ReadFile(checkpoint)) : null;
        Proof? consistency = null;
        if (paths.TryGetValue("--consistency", out var path)
            && !Proof.TryRead(ReadFile(path, 8192), out consistency))
            throw new InvalidDataException();

        var bytes = paths["--event"] == "-" ? Read(stdin, 8192) : ReadFile(paths["--event"], 8192);
        var result = OfflineVerifier.Verify(bytes, response.Proof, response.Checkpoint, keys, previous, consistency);
        if (result == VerificationResult.Valid && !response.Matches(bytes))
            return Result.InclusionFailed;
        return result switch
        {
            VerificationResult.Valid => Result.Valid,
            VerificationResult.InvalidEventEncoding => Result.InvalidEventEncoding,
            VerificationResult.InclusionFailed => Result.InclusionFailed,
            VerificationResult.SignatureInvalid => Result.SignatureInvalid,
            VerificationResult.UnknownKey => Result.UnknownKey,
            VerificationResult.LogMismatch => Result.LogMismatch,
            VerificationResult.CheckpointRollback => Result.CheckpointRollback,
            VerificationResult.ConsistencyFailed => Result.ConsistencyFailed,
            _ => throw new InvalidDataException()
        };
    }

    private static byte[] ReadFile(string path, int limit = 65536)
    {
        if (OperatingSystem.IsWindows() && Path.GetFullPath(path).StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException();
        using var file = File.OpenRead(path);
        return Read(file, limit);
    }

    private static byte[] Read(Stream stream, int limit)
    {
        var buffer = new byte[limit + 1];
        int count = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        return count > limit ? throw new InputTooLargeException() : buffer[..count];
    }

    private sealed class InputTooLargeException : Exception;
}
