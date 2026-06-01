using System;
using System.Security.Cryptography;
using System.Text;

namespace DeskTool.Services;

public sealed class PasswordProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DeskLink.RemoteDesktop.Password.v1");

    public string Protect(string plainText)
    {
        if (string.IsNullOrWhiteSpace(plainText))
        {
            return string.Empty;
        }

        var data = Encoding.UTF8.GetBytes(plainText);
        var protectedData = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedData);
    }

    public string Unprotect(string encryptedText)
    {
        if (string.IsNullOrWhiteSpace(encryptedText))
        {
            return string.Empty;
        }

        var data = Convert.FromBase64String(encryptedText);
        var plainData = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(plainData);
    }
}
