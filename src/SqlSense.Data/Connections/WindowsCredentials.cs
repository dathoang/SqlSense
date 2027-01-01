using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SqlSense.Data.Connections
{
    /// <summary>
    /// Windows Credential Manager (advapi32's Cred* functions): one generic credential per connection, target
    /// "SqlSense:name", kept for this user (it roams with a roaming profile). They show in Control Panel ›
    /// Credential Manager › Windows Credentials › Generic Credentials.
    /// Calls are short, show no prompt and may run on any thread.
    /// </summary>
    internal sealed unsafe partial class WindowsCredentials : ISecretStore
    {
        // wincred.h
        internal const uint CRED_TYPE_GENERIC = 1;
        /// <summary>
        /// CRED_PERSIST_ENTERPRISE: the credential roams with a roaming profile, as connections.json (under the
        /// roaming application data) does. With CRED_PERSIST_LOCAL_MACHINE (2) a second PC would get the file's
        /// "${keyring:name}" and no password for it. Without a roaming profile the two behave the same.
        /// </summary>
        internal const uint CRED_PERSIST_ENTERPRISE = 3;
        /// <summary>CRED_MAX_CREDENTIAL_BLOB_SIZE (5 * 512 bytes): CredWriteW refuses a larger blob.</summary>
        internal const int MaxBlobBytes = 5 * 512;

        // winerror.h
        internal const int ERROR_ACCESS_DENIED = 5;
        internal const int ERROR_INVALID_PARAMETER = 87;
        internal const int ERROR_NOT_FOUND = 1168;
        internal const int ERROR_NO_SUCH_LOGON_SESSION = 1312;
        internal const int ERROR_BAD_USERNAME = 2202;

        /// <summary>
        /// CREDENTIALW as wincred.h declares it, field for field:
        /// <code>
        /// DWORD Flags; DWORD Type; LPWSTR TargetName; LPWSTR Comment; FILETIME LastWritten;
        /// DWORD CredentialBlobSize; LPBYTE CredentialBlob; DWORD Persist; DWORD AttributeCount;
        /// PCREDENTIAL_ATTRIBUTEW Attributes; LPWSTR TargetAlias; LPWSTR UserName;
        /// </code>
        /// FILETIME is two DWORDs (4-byte alignment), written here as two fields. Every field is blittable, so the
        /// struct is passed and read by pointer with no marshalling, and natural (sequential) alignment gives the C
        /// layout on each architecture: 80 bytes on x64 and arm64 (4 bytes of padding after CredentialBlobSize),
        /// 52 bytes on x86. A test pins the 64-bit offsets.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct CREDENTIALW
        {
            public uint Flags;
            public uint Type;
            public char* TargetName;
            public char* Comment;
            public uint LastWrittenLow;
            public uint LastWrittenHigh;
            public uint CredentialBlobSize;
            public byte* CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public void* Attributes;
            public char* TargetAlias;
            public char* UserName;
        }

        // SetLastError: the generated stub clears the thread's error before the call and captures it straight after,
        // for Marshal.GetLastPInvokeError(). BOOL is a 4-byte int (UnmanagedType.Bool).

        [SupportedOSPlatform("windows")]
        [LibraryImport("advapi32.dll", EntryPoint = "CredWriteW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredWriteW(CREDENTIALW* credential, uint flags);

        /// <summary>On success *credential is one block the system allocated; it is returned with CredFree.</summary>
        [SupportedOSPlatform("windows")]
        [LibraryImport("advapi32.dll", EntryPoint = "CredReadW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredReadW(char* targetName, uint type, uint flags, CREDENTIALW** credential);

        [SupportedOSPlatform("windows")]
        [LibraryImport("advapi32.dll", EntryPoint = "CredDeleteW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CredDeleteW(char* targetName, uint type, uint flags);

        [SupportedOSPlatform("windows")]
        [LibraryImport("advapi32.dll", EntryPoint = "CredFree")]
        private static partial void CredFree(void* buffer);

        /// <summary>
        /// The credential's target name. Lower case, as the other keyrings' entries are, so a connection is found
        /// whatever the case its name is written in.
        /// </summary>
        internal static string TargetFor(string name) => "SqlSense:" + SecretStore.KeyFor(name);

        /// <summary>The password as the blob holds it: UTF-16LE without a terminator, what Windows' own tools write.</summary>
        internal static byte[] EncodeBlob(string secret) => Encoding.Unicode.GetBytes(secret ?? string.Empty);

        internal static string DecodeBlob(ReadOnlySpan<byte> blob) => Encoding.Unicode.GetString(blob);

        /// <summary>Why a Cred* call failed, in a few words. <paramref name="systemText"/> is Windows' own message for the code.</summary>
        internal static string Describe(int error, string systemText)
        {
            switch (error)
            {
                case ERROR_NO_SUCH_LOGON_SESSION:
                    return "this Windows session has no credential store (a service or a network sign-in has none)";
                case ERROR_ACCESS_DENIED:
                    return "Windows Credential Manager denied access";
                case ERROR_INVALID_PARAMETER:
                case ERROR_BAD_USERNAME:
                    return "Windows Credential Manager did not accept the entry (is the connection's name very long?)";
                default:
                    systemText = (systemText ?? string.Empty).Trim().TrimEnd('.');
                    return systemText.Length == 0
                        ? $"Windows Credential Manager refused (error {error})"
                        : $"Windows Credential Manager refused: {systemText} (error {error})";
            }
        }

        private static SecretStoreException Failed(int error) =>
            new SecretStoreException(Describe(error, new Win32Exception(error).Message));

        public string Get(string name)
        {
            if (!OperatingSystem.IsWindows()) throw NotHere();
            fixed (char* target = TargetFor(name))
            {
                CREDENTIALW* credential = null;
                if (!CredReadW(target, CRED_TYPE_GENERIC, 0, &credential))
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == ERROR_NOT_FOUND) return null;
                    throw Failed(error);
                }
                if (credential == null) return null;
                try
                {
                    var size = credential->CredentialBlobSize;
                    if (size == 0 || credential->CredentialBlob == null) return string.Empty;
                    return DecodeBlob(new ReadOnlySpan<byte>(credential->CredentialBlob, checked((int)size)));
                }
                finally
                {
                    // The block is ours until it is freed: the password does not stay behind in freed memory.
                    if (credential->CredentialBlob != null && credential->CredentialBlobSize != 0)
                        new Span<byte>(credential->CredentialBlob, checked((int)credential->CredentialBlobSize)).Clear();
                    CredFree(credential);
                }
            }
        }

        public void Set(string name, string secret)
        {
            if (!OperatingSystem.IsWindows()) throw NotHere();
            var blob = EncodeBlob(secret);
            if (blob.Length > MaxBlobBytes)
                throw new SecretStoreException("the password is too long for Windows Credential Manager");
            try
            {
                // A fixed string is null-terminated; a fixed empty array is a null pointer, which a size of 0 allows.
                fixed (char* target = TargetFor(name))
                fixed (byte* bytes = blob)
                {
                    // CredWriteW replaces a credential with the same target name and type. It copies what it is
                    // given, so nothing has to outlive the call. UserName stays null: Credential Manager ignores it
                    // for generic credentials.
                    var credential = new CREDENTIALW
                    {
                        Type = CRED_TYPE_GENERIC,
                        TargetName = target,
                        CredentialBlobSize = (uint)blob.Length,
                        CredentialBlob = bytes,
                        Persist = CRED_PERSIST_ENTERPRISE,
                    };
                    if (!CredWriteW(&credential, 0)) throw Failed(Marshal.GetLastPInvokeError());
                }
            }
            finally
            {
                Array.Clear(blob, 0, blob.Length);
            }
        }

        public void Remove(string name)
        {
            if (!OperatingSystem.IsWindows()) throw NotHere();
            fixed (char* target = TargetFor(name))
            {
                if (CredDeleteW(target, CRED_TYPE_GENERIC, 0)) return;
                var error = Marshal.GetLastPInvokeError();
                if (error != ERROR_NOT_FOUND) throw Failed(error);
            }
        }

        private static SecretStoreException NotHere() => new SecretStoreException("Windows Credential Manager is only on Windows");
    }
}
