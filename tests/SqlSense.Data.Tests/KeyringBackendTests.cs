using System;
using System.Runtime.InteropServices;
using SqlSense.Data.Connections;
using Xunit;

namespace SqlSense.Data.Tests
{
    /// <summary>
    /// The keyring of each system, as far as it can be tested without one: which is chosen, how entries are named,
    /// how a password is written, what a failure is called. No test here calls a real keyring.
    /// </summary>
    [Collection("keyring")]
    public class KeyringBackendTests
    {
        [Fact]
        public void Each_system_gets_its_own_keyring()
        {
            // Making the object calls nothing: no bus, no library is touched until a password is asked for.
            var store = SecretStore.Platform();
            if (OperatingSystem.IsLinux()) Assert.IsType<SecretService>(store);
            else if (OperatingSystem.IsWindows()) Assert.IsType<WindowsCredentials>(store);
            else if (OperatingSystem.IsMacOS()) Assert.Equal("MacKeychain", store.GetType().Name);
            else Assert.Null(store);

            // And the tests never see it: the fake is in its place.
            Assert.Same(FakeKeyring.Instance, SecretStore.Default);
        }

        [Fact]
        public void The_fake_answers_through_the_same_three_calls()
        {
            ISecretStore store = FakeKeyring.Instance;
            store.Set("Seam", "p1");
            Assert.Equal("p1", store.Get("SEAM"));   // names ignore case
            store.Set("seam", "p2");
            Assert.Equal("p2", store.Get("Seam"));
            store.Remove("sEam");
            Assert.Null(store.Get("seam"));
            store.Remove("seam");   // nothing there: not an error
        }

        // ------------------------------------------------------------------ Windows

        [Fact]
        public void Windows_entries_are_named_after_the_connection_whatever_its_case()
        {
            Assert.Equal("SqlSense:prod", WindowsCredentials.TargetFor("prod"));
            Assert.Equal("SqlSense:my server (uat)", WindowsCredentials.TargetFor("My Server (UAT)"));
            Assert.Equal(WindowsCredentials.TargetFor("PROD"), WindowsCredentials.TargetFor("Prod"));
            Assert.Equal("SqlSense:", WindowsCredentials.TargetFor(null));
        }

        [Theory]
        [InlineData("")]
        [InlineData("p@ss w0rd;'\"")]
        [InlineData("mật khẩu €")]
        [InlineData("😀 outside the basic plane")]
        public void Windows_blobs_are_utf16_and_come_back_the_same(string secret)
        {
            var blob = WindowsCredentials.EncodeBlob(secret);
            Assert.Equal(secret.Length * 2, blob.Length);   // UTF-16, no terminator, no byte order mark
            Assert.Equal(secret, WindowsCredentials.DecodeBlob(blob));
        }

        [Fact]
        public void Windows_blobs_are_little_endian_and_null_is_empty()
        {
            Assert.Equal(new byte[] { 0x61, 0x00, 0xAC, 0x20 }, WindowsCredentials.EncodeBlob("a€"));
            Assert.Empty(WindowsCredentials.EncodeBlob(null));
            Assert.Equal("", WindowsCredentials.DecodeBlob(ReadOnlySpan<byte>.Empty));
            // Every SQL Server password (128 characters at most) fits the limit of a credential.
            Assert.True(WindowsCredentials.EncodeBlob(new string('x', 128)).Length <= WindowsCredentials.MaxBlobBytes);
        }

        [Fact]
        public void Windows_failures_are_said_in_words()
        {
            Assert.Contains("no credential store", WindowsCredentials.Describe(WindowsCredentials.ERROR_NO_SUCH_LOGON_SESSION, "A specified logon session does not exist."));
            Assert.Equal("Windows Credential Manager denied access", WindowsCredentials.Describe(WindowsCredentials.ERROR_ACCESS_DENIED, "Access is denied."));
            Assert.Contains("did not accept", WindowsCredentials.Describe(WindowsCredentials.ERROR_INVALID_PARAMETER, null));
            Assert.Equal("Windows Credential Manager refused: The stub received bad data (error 1783)", WindowsCredentials.Describe(1783, "The stub received bad data.\r\n"));
            Assert.Equal("Windows Credential Manager refused (error 1783)", WindowsCredentials.Describe(1783, " "));
        }

        [Fact]
        public void The_windows_keyring_says_so_elsewhere_instead_of_calling_anything()
        {
            if (OperatingSystem.IsWindows()) return;
            var store = new WindowsCredentials();
            Assert.Throws<SecretStoreException>(() => store.Get("x"));
            Assert.Throws<SecretStoreException>(() => store.Set("x", "y"));
            Assert.Throws<SecretStoreException>(() => store.Remove("x"));
        }

        [Fact]
        public void The_credential_struct_is_laid_out_as_wincred_declares_it()
        {
            if (IntPtr.Size != 8) return;
            // x64 and arm64 (LLP64): DWORD 4, pointers 8, FILETIME 8 with 4-byte alignment.
            Assert.Equal(80, Marshal.SizeOf<WindowsCredentials.CREDENTIALW>());
            Assert.Equal(0, Offset("Flags"));
            Assert.Equal(4, Offset("Type"));
            Assert.Equal(8, Offset("TargetName"));
            Assert.Equal(16, Offset("Comment"));
            Assert.Equal(24, Offset("LastWrittenLow"));
            Assert.Equal(28, Offset("LastWrittenHigh"));
            Assert.Equal(32, Offset("CredentialBlobSize"));
            Assert.Equal(40, Offset("CredentialBlob"));
            Assert.Equal(48, Offset("Persist"));
            Assert.Equal(52, Offset("AttributeCount"));
            Assert.Equal(56, Offset("Attributes"));
            Assert.Equal(64, Offset("TargetAlias"));
            Assert.Equal(72, Offset("UserName"));
        }

        private static int Offset(string field) => (int)Marshal.OffsetOf<WindowsCredentials.CREDENTIALW>(field);

        // ------------------------------------------------------------------ macOS

        [Fact]
        public void Keychain_items_are_named_after_the_connection_whatever_its_case()
        {
            Assert.Equal("SqlSense", MacKeychainItem.Service);
            Assert.Equal("my server (uat)", MacKeychainItem.AccountFor("My Server (UAT)"));
            Assert.Equal(MacKeychainItem.AccountFor("PROD"), MacKeychainItem.AccountFor("Prod"));
            Assert.Equal("", MacKeychainItem.AccountFor(null));
            Assert.Equal("SqlSense: My Server", MacKeychainItem.LabelFor("My Server"));   // what Keychain Access lists
        }

        [Theory]
        [InlineData("")]
        [InlineData("p@ss w0rd;'\"")]
        [InlineData("mật khẩu €")]
        [InlineData("😀 outside the basic plane")]
        public void Keychain_passwords_are_utf8_and_come_back_the_same(string secret)
        {
            Assert.Equal(secret, MacKeychainItem.Decode(MacKeychainItem.Encode(secret)));
            Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(secret), MacKeychainItem.Encode(secret).Length);   // no byte order mark
            Assert.Empty(MacKeychainItem.Encode(null));
        }

        [Fact]
        public void Keychain_failures_are_said_in_words()
        {
            Assert.Equal("the Keychain's prompt was dismissed", MacKeychainItem.Describe(MacKeychainItem.errSecUserCanceled, "User canceled the operation."));
            Assert.Contains("denied access", MacKeychainItem.Describe(MacKeychainItem.errSecAuthFailed, null));
            Assert.Contains("locked", MacKeychainItem.Describe(MacKeychainItem.errSecInteractionNotAllowed, null));
            Assert.Contains("no login Keychain", MacKeychainItem.Describe(MacKeychainItem.errSecNoDefaultKeychain, null));
            Assert.Contains("not allowed", MacKeychainItem.Describe(MacKeychainItem.errSecMissingEntitlement, null));
            Assert.Equal("the Keychain refused: One or more parameters passed to a function were not valid (error -50)",
                MacKeychainItem.Describe(-50, "One or more parameters passed to a function were not valid."));
            Assert.Equal("the Keychain refused (error -50)", MacKeychainItem.Describe(-50, null));
        }
    }
}
