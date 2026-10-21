using System.Security.Cryptography;
using System.Text;
using Gcs.Transport.Settings;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Windows DPAPI (current user) protection for the MQTT password. The ciphertext is bound
/// to the signed-in Windows account, so copying appsettings.json to another user or PC
/// cannot recover the secret. The prefix marks values this implementation wrote; a value
/// without it is treated as legacy plaintext and encrypted on the next save.
/// </summary>
internal sealed class DpapiSecretProtector : ISecretProtector
{
    private const string Prefix = "dpapi:v1:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OmegaGCS.MQTT.Password.v1");

    public string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
            return string.Empty;

        byte[] protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(plaintext),
            Entropy,
            DataProtectionScope.CurrentUser);

        return Prefix + Convert.ToBase64String(protectedBytes);
    }

    public string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored))
            return string.Empty;

        // Files written before the password was protected remain readable and are
        // migrated by the next Save, so an upgrade never locks the operator out.
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            return stored;

        try
        {
            byte[] protectedBytes = Convert.FromBase64String(stored[Prefix.Length..]);
            byte[] plainBytes = ProtectedData.Unprotect(
                protectedBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("The stored MQTT password is not valid.", ex);
        }
    }
}
