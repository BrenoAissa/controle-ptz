using System;
using System.Security.Cryptography;
using System.Text;

namespace ControlePTZ.Nucleo
{
    /// <summary>Guarda a senha do OBS cifrada pelo Windows. Só este usuário, neste computador, consegue abrir.</summary>
    internal static class Cofre
    {
        public static string Fechar(string segredo) =>
            string.IsNullOrEmpty(segredo) ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(segredo), null, DataProtectionScope.CurrentUser));

        /// <summary>Vazio quando não há segredo ou quando o arquivo veio de outro computador.</summary>
        public static string Abrir(string fechado)
        {
            if (string.IsNullOrEmpty(fechado)) return "";
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(fechado), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException || e is FormatException) { return ""; }
        }
    }
}
