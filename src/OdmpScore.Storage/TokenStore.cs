using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace OdmpScore.Storage;

/// <summary>What <see cref="ITokenStore.Load"/> found.</summary>
public enum TokenStatus
{
    Ok,

    /// <summary>No token has been saved.</summary>
    Missing,

    /// <summary>A file is there but cannot be read (damaged, or written by another user); it was set aside.</summary>
    Unreadable,
}

/// <summary>The outcome of loading the token. It never prints the token.</summary>
public sealed class TokenLoad
{
    public TokenLoad(TokenStatus status, string? token = null)
    {
        Status = status;
        Token = token;
    }

    public TokenStatus Status { get; }

    /// <summary>The token; <c>null</c> unless <see cref="Status"/> is <see cref="TokenStatus.Ok"/>.</summary>
    public string? Token { get; }

    /// <inheritdoc/>
    public override string ToString() => $"TokenLoad {{ Status = {Status}, Token = {(Token is null ? "none" : "***")} }}";
}

/// <summary>Keeps the token of the receiver. It is a secret: never in settings, logs, messages or test output.</summary>
public interface ITokenStore
{
    TokenLoad Load();

    /// <summary>Saves the token; refuses one that could not be used in a header.</summary>
    SaveResult Save(string token);

    /// <summary>Forgets the token; returns whether there was one.</summary>
    bool Delete();
}

/// <summary>Rules for a token that goes into an <c>Authorization</c> header.</summary>
public static class TokenRules
{
    public const int MaxLength = 4096;

    /// <summary>Why a token cannot be used, or <c>null</c>: not empty, at most 4096 characters, no blanks or control characters inside (they would break the header).</summary>
    public static string? Problem(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return "The token is empty.";
        }

        if (token.Length > MaxLength)
        {
            return $"The token is longer than {MaxLength} characters.";
        }

        return token.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c > '~')
            ? "The token contains blanks, control or non-ASCII characters."
            : null;
    }
}

/// <summary>A token store in memory, for tests and for the time before a token is saved.</summary>
public sealed class InMemoryTokenStore : ITokenStore
{
    private readonly object _gate = new();
    private string? _token;

    public TokenLoad Load()
    {
        lock (_gate)
        {
            return _token is null ? new TokenLoad(TokenStatus.Missing) : new TokenLoad(TokenStatus.Ok, _token);
        }
    }

    public SaveResult Save(string token)
    {
        if (TokenRules.Problem(token) is { } problem)
        {
            return new SaveResult(SaveStatus.Failed, problem);
        }

        lock (_gate)
        {
            _token = token;
        }

        return new SaveResult(SaveStatus.Saved);
    }

    public bool Delete()
    {
        lock (_gate)
        {
            var had = _token is not null;
            _token = null;
            return had;
        }
    }
}

/// <summary>Protects bytes so that only the same user on the same machine can read them again.</summary>
public interface IDataProtector
{
    byte[] Protect(byte[] data);

    /// <summary>Throws <see cref="CryptographicException"/> if the data was not protected for this user or is damaged.</summary>
    byte[] Unprotect(byte[] protectedData);
}

/// <summary>Windows DPAPI, scope current user.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiDataProtector : IDataProtector
{
    // Ties the data to this program: another program of the same user cannot unprotect it without knowing this.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OdmpScore.token.v1");

    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedData) => ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary><c>token.bin</c>: the token protected by an <see cref="IDataProtector"/>, written atomically, never in clear text.</summary>
public sealed class ProtectedFileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly IDataProtector _protector;
    private readonly object _gate = new();

    public ProtectedFileTokenStore(string path, IDataProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(protector);
        _path = path;
        _protector = protector;
    }

    public TokenLoad Load()
    {
        lock (_gate)
        {
            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(_path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return new TokenLoad(TokenStatus.Missing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new TokenLoad(TokenStatus.Unreadable);
            }

            try
            {
                var token = Encoding.UTF8.GetString(_protector.Unprotect(bytes));
                if (TokenRules.Problem(token) is null)
                {
                    return new TokenLoad(TokenStatus.Ok, token);
                }
            }
            catch (CryptographicException)
            {
                // Falls through: damaged, or protected for another user.
            }

            SetAside();
            return new TokenLoad(TokenStatus.Unreadable);
        }
    }

    public SaveResult Save(string token)
    {
        if (TokenRules.Problem(token) is { } problem)
        {
            return new SaveResult(SaveStatus.Failed, problem);
        }

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                AtomicFile.Write(_path, _protector.Protect(Encoding.UTF8.GetBytes(token)));
                return new SaveResult(SaveStatus.Saved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                // The message of the exception does not contain the token.
                return new SaveResult(SaveStatus.Failed, ex.Message);
            }
        }
    }

    public bool Delete()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return false;
                }

                File.Delete(_path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private void SetAside()
    {
        var target = _path + ".corrupt";
        for (var n = 2; File.Exists(target); n++)
        {
            target = $"{_path}.corrupt{n}";
        }

        try
        {
            File.Move(_path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left where it is; the next save replaces it.
        }
    }
}
