using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace MusicBeePlugin
{
    public class NavidromeSettings
    {
        internal const string DefaultServerUrl = "";


        public string ServerUrl { get; set; } = DefaultServerUrl;
        public string Username { get; set; } = "";
        public string EncryptedPassword { get; set; } = "";
        public Dictionary<string, string> EncryptedPasswordsByMachine { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool PortablePasswordMode { get; set; } = false;
        public string PortableEncryptedPassword { get; set; } = "";
        public string AuthMethod { get; set; } = "token"; // "token" or "hexPass"
        public string BrowseBy { get; set; } = "tags";     // kept for JSON compatibility
        public int TranscodeBitrate { get; set; } = 0;     // 0 = original
        public int ArtworkSize { get; set; } = 800;        // 0 = Original/Unscaled, 300, 800, 1200
        public int AudioCacheMaxMb { get; set; } = 2048;   // 0 = Disabled, 512, 2048, 5120, 10240, -1 = Unlimited
        public bool PrefetchNextTrack { get; set; } = true;
        public bool SyncServerStarsToLibrary { get; set; } = true;
        public bool PushPlaylistsToServer { get; set; } = false;
        public bool LinkLocalLibraryTracks { get; set; } = true;
        public bool EmbedNavidromeIdInLocalTag { get; set; } = true;
        public string LocalIdTagField { get; set; } = "Custom16"; // "Custom16" or "DatabaseOnly"
        public bool SyncPlayCountsToLibrary { get; set; } = true;
        public bool SkipDuplicatesOnImport { get; set; } = true;

        public bool TryGetPidMetaDataType(out MetaDataType field)
        {
            field = MetaDataType.Custom16;
            if (!EmbedNavidromeIdInLocalTag)
                return false;

            string raw = (LocalIdTagField ?? "Custom16").Trim();
            if (string.IsNullOrEmpty(raw) || string.Equals(raw, "DatabaseOnly", StringComparison.OrdinalIgnoreCase))
                return false;

            if (Enum.TryParse<MetaDataType>(raw, ignoreCase: true, out var parsed))
            {
                field = parsed;
                return true;
            }
            return true;
        }

        public MetaDataType GetPidMetaDataType()
        {
            return TryGetPidMetaDataType(out var field) ? field : MetaDataType.Custom16;
        }

        [ScriptIgnore]
        public string PlainPassword
        {
            get => GetPlainPasswordForMachine(CredentialCrypto.GetCurrentMachineKey());
            set => SetPlainPasswordForMachine(CredentialCrypto.GetCurrentMachineKey(), value);
        }

        public static string Encrypt(string plainText) => CredentialCrypto.EncryptDpapi(plainText);

        public static string Decrypt(string cipherText) => CredentialCrypto.DecryptDpapi(cipherText);

        private readonly object _credCacheLock = new object();
        private string _cachedMachineKey;
        private string _cachedSnapshot;
        private string _cachedPlain;
        private bool _hasCachedPlain;

        public void NormalizeMachinePasswords()
        {
            if (EncryptedPasswordsByMachine == null)
                EncryptedPasswordsByMachine = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            else if (EncryptedPasswordsByMachine.Comparer != StringComparer.OrdinalIgnoreCase)
                EncryptedPasswordsByMachine = new Dictionary<string, string>(EncryptedPasswordsByMachine, StringComparer.OrdinalIgnoreCase);

            lock (_credCacheLock)
            {
                _hasCachedPlain = false;
            }
        }

        public string GetPlainPasswordForMachine(string machineKey)
        {
            NormalizeMachinePasswords();
            string slot = null;
            if (!string.IsNullOrEmpty(machineKey))
                EncryptedPasswordsByMachine.TryGetValue(machineKey, out slot);

            string snapshot = PortablePasswordMode && !string.IsNullOrEmpty(PortableEncryptedPassword)
                ? "P|" + PortableEncryptedPassword
                : "D|" + (slot ?? "") + "|" + (EncryptedPassword ?? "");

            string normalizedMachineKey = machineKey ?? "";
            lock (_credCacheLock)
            {
                if (_hasCachedPlain &&
                    string.Equals(_cachedMachineKey, normalizedMachineKey, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_cachedSnapshot, snapshot, StringComparison.Ordinal))
                {
                    return _cachedPlain;
                }
            }

            string result;
            if (PortablePasswordMode && !string.IsNullOrEmpty(PortableEncryptedPassword))
            {
                result = CredentialCrypto.DecryptPortable(PortableEncryptedPassword);
            }
            else if (!string.IsNullOrEmpty(slot))
            {
                string dec = CredentialCrypto.DecryptDpapi(slot);
                result = !string.IsNullOrEmpty(dec)
                    ? dec
                    : (!string.IsNullOrEmpty(EncryptedPassword) ? CredentialCrypto.DecryptDpapi(EncryptedPassword) : "");
            }
            else if (!string.IsNullOrEmpty(EncryptedPassword))
            {
                result = CredentialCrypto.DecryptDpapi(EncryptedPassword);
            }
            else
            {
                result = "";
            }

            lock (_credCacheLock)
            {
                _cachedMachineKey = normalizedMachineKey;
                _cachedSnapshot = snapshot;
                _cachedPlain = result;
                _hasCachedPlain = true;
            }

            return result;
        }

        public void SetPlainPasswordForMachine(string machineKey, string value)
        {
            NormalizeMachinePasswords();
            lock (_credCacheLock)
            {
                _hasCachedPlain = false;
            }
            bool legacyBelongsToAnotherMachine = !string.IsNullOrEmpty(EncryptedPassword) &&
                                                 string.IsNullOrEmpty(CredentialCrypto.DecryptDpapi(EncryptedPassword));

            if (PortablePasswordMode)
            {
                if (string.IsNullOrEmpty(value))
                {
                    PortableEncryptedPassword = "";
                    if (!string.IsNullOrEmpty(machineKey))
                        EncryptedPasswordsByMachine.Remove(machineKey);
                    if (!legacyBelongsToAnotherMachine && EncryptedPasswordsByMachine.Count == 0)
                        EncryptedPassword = "";
                }
                else
                {
                    PortableEncryptedPassword = CredentialCrypto.EncryptPortable(value);
                    if (!string.IsNullOrEmpty(machineKey))
                        EncryptedPasswordsByMachine[machineKey] = CredentialCrypto.EncryptDpapi(value);
                }
            }
            else
            {
                PortableEncryptedPassword = "";
                if (!string.IsNullOrEmpty(value))
                {
                    string dpapi = CredentialCrypto.EncryptDpapi(value);
                    if (!string.IsNullOrEmpty(machineKey))
                        EncryptedPasswordsByMachine[machineKey] = dpapi;
                    if (!legacyBelongsToAnotherMachine)
                        EncryptedPassword = dpapi;
                }
                else
                {
                    if (!string.IsNullOrEmpty(machineKey))
                        EncryptedPasswordsByMachine.Remove(machineKey);
                    if (!legacyBelongsToAnotherMachine)
                        EncryptedPassword = "";
                }
            }
        }

        public bool IsPasswordUnreadableForMachine(string machineKey)
        {
            if (!string.IsNullOrEmpty(GetPlainPasswordForMachine(machineKey)))
                return false;

            if (PortablePasswordMode && !string.IsNullOrEmpty(PortableEncryptedPassword))
                return true;

            if (!string.IsNullOrEmpty(EncryptedPassword))
                return true;

            if (EncryptedPasswordsByMachine != null)
            {
                foreach (var val in EncryptedPasswordsByMachine.Values)
                {
                    if (!string.IsNullOrEmpty(val))
                        return true;
                }
            }

            return false;
        }

        public bool IsPasswordUnreadableOnThisMachine() =>
            IsPasswordUnreadableForMachine(CredentialCrypto.GetCurrentMachineKey());

        public bool HasValidCredentials() =>
            !string.IsNullOrWhiteSpace(ServerUrl) &&
            !string.IsNullOrWhiteSpace(Username) &&
            !string.IsNullOrEmpty(PlainPassword);

        public static NavidromeSettings Load(string filePath)
        {
            if (!File.Exists(filePath))
                return new NavidromeSettings();

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                var serializer = new JavaScriptSerializer();
                var settings = serializer.Deserialize<NavidromeSettings>(json) ?? new NavidromeSettings();
                settings.NormalizeMachinePasswords();
                return settings;
            }
            catch
            {
                return new NavidromeSettings();
            }
        }

        public bool Save(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                var serializer = new JavaScriptSerializer();
                string json = serializer.Serialize(this);
                tmp = filePath + ".tmp_" + Guid.NewGuid().ToString("N");
                File.WriteAllText(tmp, json, Encoding.UTF8);

                if (File.Exists(filePath))
                    File.Replace(tmp, filePath, null, ignoreMetadataErrors: true);
                else
                    File.Move(tmp, filePath);

                tmp = null;
                return true;
            }
            catch
            {
                try
                {
                    if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp))
                    {
                        if (File.Exists(filePath)) File.Delete(filePath);
                        File.Move(tmp, filePath);
                        return true;
                    }
                }
                catch { }
                try { if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }
    }
}
