using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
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

        /// <summary>A keyring that counts its reads and holds each read of "slow" until the gate opens.</summary>
        private sealed class GatedKeyring : ISecretStore
        {
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
            public readonly SemaphoreSlim Entered = new SemaphoreSlim(0);
            public int Reads;

            public string Get(string name)
            {
                Interlocked.Increment(ref Reads);
                if (!name.Equals("slow", StringComparison.OrdinalIgnoreCase)) return "other";
                Entered.Release();
                Gate.Wait();
                return "secret";
            }

            public void Set(string name, string secret) { }
            public void Remove(string name) { }
        }

        [Fact]
        public void Readers_of_one_name_at_once_ask_the_keyring_once()
        {
            var keyring = new GatedKeyring();
            var cached = SecretStore.Cached(keyring);
            var previous = SecretStore.Default;
            SecretStore.Default = cached;
            try
            {
                var answers = new string[6];
                var threads = new List<Thread>();
                for (var i = 0; i < answers.Length; i++)
                {
                    var n = i;
                    threads.Add(new Thread(() => answers[n] = cached.Get(n % 2 == 0 ? "slow" : "SLOW")));
                }
                threads[0].Start();
                keyring.Entered.Wait();   // the first reader is inside the keyring, at its "prompt"
                for (var i = 1; i < threads.Count; i++) threads[i].Start();
                // Every other reader has come to rest: waiting for the first one, or (the bug) inside the keyring too.
                foreach (var thread in threads)
                    SpinWait.SpinUntil(() => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0);

                // Meanwhile another name is not held up, and neither is forgetting what was read.
                Assert.Equal("other", cached.Get("fast"));
                SecretStore.Invalidate();

                keyring.Gate.Set();
                foreach (var thread in threads) thread.Join();
                Assert.All(answers, a => Assert.Equal("secret", a));
                Assert.Equal(2, keyring.Reads);   // one for "slow", one for "fast" (read again below: forgotten)
                Assert.Equal("secret", cached.Get("Slow"));
                Assert.Equal("other", cached.Get("fast"));
                Assert.Equal(3, keyring.Reads);
            }
            finally
            {
                keyring.Gate.Set();
                SecretStore.Default = previous;
            }
        }

        /// <summary>A keyring whose read of a password takes until the gate opens, and answers what was there when it began.</summary>
        private sealed class SlowReadKeyring : ISecretStore
        {
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(false);
            public readonly SemaphoreSlim Entered = new SemaphoreSlim(0);
            private readonly object _sync = new object();
            private string _secret = "old";

            public string Get(string name)
            {
                string read;
                lock (_sync) read = _secret;
                Entered.Release();
                Gate.Wait();
                return read;
            }

            public void Set(string name, string secret) { lock (_sync) _secret = secret; }
            public void Remove(string name) { lock (_sync) _secret = null; }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_read_in_flight_does_not_bring_back_a_password_changed_meanwhile(bool set)
        {
            var keyring = new SlowReadKeyring();
            var cached = SecretStore.Cached(keyring);
            try
            {
                string first = null;
                var reader = new Thread(() => first = cached.Get("Prod"));
                reader.Start();
                keyring.Entered.Wait();   // the reader has the old password in hand and is not back yet

                var writer = new Thread(() =>
                {
                    if (set) cached.Set("PROD", "new");
                    else cached.Remove("PROD");
                });
                writer.Start();
                // The writer waits for the reader (or, the bug, is done already).
                SpinWait.SpinUntil(() => (writer.ThreadState & (ThreadState.WaitSleepJoin | ThreadState.Stopped)) != 0);
                Assert.True(writer.IsAlive, "the change went ahead of a read in flight");

                keyring.Gate.Set();
                reader.Join();
                writer.Join();
                Assert.Equal("old", first);
                Assert.Equal(set ? "new" : null, cached.Get("prod"));
            }
            finally
            {
                keyring.Gate.Set();
            }
        }

        [Fact]
        public void Every_keyring_and_the_cache_spell_a_name_the_same_way()
        {
            Assert.Equal("my server (uat)", SecretStore.KeyFor("My Server (UAT)"));
            Assert.Equal("", SecretStore.KeyFor(null));
            Assert.Equal("SqlSense:" + SecretStore.KeyFor("Prod É"), WindowsCredentials.TargetFor("Prod É"));
            Assert.Equal(SecretStore.KeyFor("Prod É"), MacKeychainItem.AccountFor("Prod É"));
        }

        // ------------------------------------------------------------------ Windows

        [Fact]
        public void Windows_entries_are_named_after_the_connection_whatever_its_case()
        {
            Assert.Equal("SqlSense:prod", WindowsCredentials.TargetFor("prod"));
            Assert.Equal("SqlSense:my server (uat)", WindowsCredentials.TargetFor("My Server (UAT)"));
            Assert.Equal(WindowsCredentials.TargetFor("PROD"), WindowsCredentials.TargetFor("Prod"));
            Assert.Equal("SqlSense:", WindowsCredentials.TargetFor(null));
            Assert.Equal(3u, WindowsCredentials.CRED_PERSIST_ENTERPRISE);   // roams with the profile, as the connections file does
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
