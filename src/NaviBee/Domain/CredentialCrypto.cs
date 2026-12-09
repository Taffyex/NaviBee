using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace MusicBeePlugin
{
    public static class CredentialCrypto
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NavidromePluginEntropy_MusicBee_v1");
        private const string PortableSecret = "NaviBee_PortableCredKey_MusicBee_v1";

        private const string DpapiPrefix = "dpapi:";
        private const string Base64Prefix = "b64:";
        private const string PortablePrefix = "port:";

        private static readonly string CachedMachineKey = ComputeCurrentMachineKey();
        private static readonly byte[] PortableEncKey = DeriveKey("enc:" + PortableSecret);
        private static readonly byte[] PortableMacKey = DeriveKey("mac:" + PortableSecret);

        public static string GetCurrentMachineKey() => CachedMachineKey;

        private static string ComputeCurrentMachineKey()
        {
            string raw = ((Environment.MachineName ?? "") + "|" + (Environment.UserName ?? "")).ToUpperInvariant();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string EncryptDpapi(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return "";

            try
            {
                byte[] data = Encoding.UTF8.GetBytes(plainText);
                byte[] encrypted = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
                return DpapiPrefix + Convert.ToBase64String(encrypted);
            }
            catch
            {
                return Base64Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
            }
        }

        public static string DecryptDpapi(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText))
                return "";

            if (cipherText.StartsWith(Base64Prefix, StringComparison.Ordinal))
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(cipherText.Substring(Base64Prefix.Length));
                    return Encoding.UTF8.GetString(raw);
                }
                catch { return ""; }
            }

            string payload = cipherText.StartsWith(DpapiPrefix, StringComparison.Ordinal)
                ? cipherText.Substring(DpapiPrefix.Length)
                : cipherText;

            try
            {
                byte[] data = Convert.FromBase64String(payload);
                byte[] decrypted = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(decrypted);
            }
            catch
            {
                return "";
            }
        }

        public static string EncryptPortable(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return "";

            byte[] iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(iv);

            byte[] cipherBytes;
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.Key = PortableEncKey;
                aes.IV = iv;

                using (var ms = new MemoryStream())
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                    cipherBytes = ms.ToArray();
                }
            }

            int ivAndCipherLen = 16 + cipherBytes.Length;
            byte[] combined = new byte[ivAndCipherLen + 32];
            Buffer.BlockCopy(iv, 0, combined, 0, 16);
            Buffer.BlockCopy(cipherBytes, 0, combined, 16, cipherBytes.Length);

            byte[] mac;
            using (var hmac = new HMACSHA256(PortableMacKey))
                mac = hmac.ComputeHash(combined, 0, ivAndCipherLen);

            Buffer.BlockCopy(mac, 0, combined, ivAndCipherLen, 32);

            return PortablePrefix + Convert.ToBase64String(combined);
        }

        public static string DecryptPortable(string cipherText)
        {
            if (string.IsNullOrEmpty(cipherText) || !cipherText.StartsWith(PortablePrefix, StringComparison.Ordinal))
                return "";

            try
            {
                byte[] combined = Convert.FromBase64String(cipherText.Substring(PortablePrefix.Length));
                int len = combined.Length;
                if (len < 64 || (len - 48) % 16 != 0)
                    return "";

                int ivAndCipherLen = len - 32;

                byte[] expectedMac;
                using (var hmac = new HMACSHA256(PortableMacKey))
                    expectedMac = hmac.ComputeHash(combined, 0, ivAndCipherLen);

                int diff = 0;
                for (int i = 0; i < 32; i++)
                    diff |= combined[ivAndCipherLen + i] ^ expectedMac[i];

                if (diff != 0)
                    return "";

                byte[] iv = new byte[16];
                Buffer.BlockCopy(combined, 0, iv, 0, 16);

                using (var aes = Aes.Create())
                {
                    aes.KeySize = 256;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = PortableEncKey;
                    aes.IV = iv;

                    using (var ms = new MemoryStream(combined, 16, ivAndCipherLen - 16))
                    using (var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read))
                    using (var reader = new StreamReader(cs, Encoding.UTF8))
                    {
                        return reader.ReadToEnd();
                    }
                }
            }
            catch
            {
                return "";
            }
        }

        private static byte[] DeriveKey(string input)
        {
            using (var sha = SHA256.Create())
                return sha.ComputeHash(Encoding.UTF8.GetBytes(input));
        }
    }
}
