using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Frc6147.Pdm.Core.Auth
{
    public sealed class TokenSet
    {
        public string Login { get; set; } = "";
        public string FullName { get; set; } = "";
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; }
        // UTC. Null for tokens that do not expire (pdm.exe login --token-stdin).
        public DateTimeOffset? ExpiresAt { get; set; }

        public string DisplayName => string.IsNullOrWhiteSpace(FullName) ? Login : FullName;
    }

    public interface ITokenStore
    {
        TokenSet Load();
        void Save(TokenSet tokens);
        void Delete();
    }

    public sealed class MemoryTokenStore : ITokenStore
    {
        private TokenSet _t;
        public MemoryTokenStore(TokenSet t = null) { _t = t; }
        public TokenSet Load() => _t;
        public void Save(TokenSet tokens) => _t = tokens;
        public void Delete() => _t = null;
    }

    // Windows Credential Manager, one generic credential per profile and server. Only this user can read it.
    public sealed class WindowsTokenStore : ITokenStore
    {
        private readonly string _target;

        public WindowsTokenStore(string profile, string host)
        {
            _target = "6147 PDM:" + (string.IsNullOrEmpty(profile) ? "default" : profile) + "@" + host;
        }

        public string Target => _target;

        public TokenSet Load()
        {
            var main = Read(_target);
            if (main == null) return null;
            try
            {
                var t = JsonSerializer.Deserialize<TokenSet>(main, PdmSettings.Json);
                if (t == null) return null;
                t.RefreshToken = Read(_target + ":refresh");
                return t;
            }
            catch (JsonException) { return null; }
        }

        public void Save(TokenSet tokens)
        {
            var refresh = tokens.RefreshToken;
            var copy = new TokenSet { Login = tokens.Login, FullName = tokens.FullName, AccessToken = tokens.AccessToken, ExpiresAt = tokens.ExpiresAt };
            Write(_target, tokens.Login, JsonSerializer.Serialize(copy, PdmSettings.Json));
            if (string.IsNullOrEmpty(refresh)) Remove(_target + ":refresh");
            else Write(_target + ":refresh", tokens.Login, refresh);
        }

        public void Delete()
        {
            Remove(_target);
            Remove(_target + ":refresh");
        }

        private const int CRED_TYPE_GENERIC = 1;
        private const int CRED_PERSIST_LOCAL_MACHINE = 2;
        private const int CRED_MAX_BLOB = 5 * 512;
        private const int ERROR_NOT_FOUND = 1168;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string target, int type, int flags, out IntPtr cred);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref CREDENTIAL cred, int flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string target, int type, int flags);

        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr buffer);

        private static string Read(string target)
        {
            if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr))
            {
                var err = Marshal.GetLastWin32Error();
                if (err == ERROR_NOT_FOUND) return null;
                throw new PdmException("Could not read your sign in from Windows Credential Manager (error " + err + ").");
            }
            try
            {
                var c = (CREDENTIAL)Marshal.PtrToStructure(ptr, typeof(CREDENTIAL));
                if (c.CredentialBlobSize == 0) return "";
                var bytes = new byte[c.CredentialBlobSize];
                Marshal.Copy(c.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { CredFree(ptr); }
        }

        private static void Write(string target, string user, string secret)
        {
            var bytes = Encoding.UTF8.GetBytes(secret);
            if (bytes.Length > CRED_MAX_BLOB) throw new PdmException("The sign in token is too long to store. Tell an admin.");
            var blob = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var c = new CREDENTIAL
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = target,
                    UserName = user,
                    CredentialBlob = blob,
                    CredentialBlobSize = bytes.Length,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    Comment = "6147 PDM sign in",
                };
                if (!CredWrite(ref c, 0))
                    throw new PdmException("Could not save your sign in to Windows Credential Manager (error " + Marshal.GetLastWin32Error() + ").");
            }
            finally { Marshal.FreeHGlobal(blob); }
        }

        private static void Remove(string target)
        {
            if (!CredDelete(target, CRED_TYPE_GENERIC, 0) && Marshal.GetLastWin32Error() != ERROR_NOT_FOUND)
                Log.Warn("Could not remove credential " + target);
        }
    }
}
