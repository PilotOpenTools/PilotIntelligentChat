using System;
using System.Security.Cryptography;
using System.Text;
using PilotIntelligentChat.Core.Settings;

namespace PilotIntelligentChat.Plugin.Hosting
{
    /// <summary>Секреты настроек шифруются DPAPI на учётную запись Windows: файл settings.json не расшифровать на другом компьютере или под другим пользователем.</summary>
    internal sealed class DpapiProtector : ISecretProtector
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PilotIntelligentChat.settings.v1");

        public string Protect(string plain) =>
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));

        public string Unprotect(string protectedValue) =>
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), Entropy, DataProtectionScope.CurrentUser));
    }
}
