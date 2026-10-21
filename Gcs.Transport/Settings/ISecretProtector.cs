namespace Gcs.Transport.Settings;

/// <summary>
/// Protects a secret before it is written to appsettings.json and recovers it on load.
/// The app supplies a Windows user-scoped implementation; tests use a reversible fake.
/// Implementations may throw <see cref="System.Security.Cryptography.CryptographicException"/>
/// when a stored value cannot be recovered (wrong user, moved file, corrupt payload).
/// </summary>
public interface ISecretProtector
{
    /// <summary>Returns the persisted form of <paramref name="plaintext"/> (empty stays empty).</summary>
    string Protect(string plaintext);

    /// <summary>
    /// Recovers the plaintext. Values written before encryption was introduced are returned
    /// unchanged so the next save can migrate them.
    /// </summary>
    string Unprotect(string stored);
}
