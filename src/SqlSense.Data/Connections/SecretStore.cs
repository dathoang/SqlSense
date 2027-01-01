using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Tmds.DBus.Protocol;

namespace SqlSense.Data.Connections
{
    /// <summary>
    /// Where passwords are kept: the desktop's keyring, so connections.json holds none. One implementation per system
    /// (<see cref="SecretService"/>, <see cref="WindowsCredentials"/>, <see cref="MacKeychain"/>) and the tests' fake.
    /// Names ignore case. A failure is a <see cref="SecretStoreException"/>; <see cref="SecretStore.Check"/> tries
    /// all three calls.
    /// </summary>
    internal interface ISecretStore
    {
        /// <summary>The password saved for a connection, or null when there is none.</summary>
        string Get(string name);
        void Set(string name, string secret);
        void Remove(string name);
    }

    /// <summary>The keyring could not be used; the message says why in words a person can act on.</summary>
    internal sealed class SecretStoreException : Exception
    {
        public SecretStoreException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// Passwords of saved connections. A connection string keeps "Password=${keyring:name}" and the password itself
    /// lives in the keyring under that name; it is looked up when the connection is used.
    /// </summary>
    internal static class SecretStore
    {
        private static readonly Regex Reference = new Regex(@"^\$\{keyring:(?<name>[^}]+)\}$", RegexOptions.CultureInvariant);

        /// <summary>The platform's keyring; null where there is none. Tests replace it.</summary>
        public static ISecretStore Default { get; set; } = Cached(Platform());

        /// <summary>
        /// This system's keyring, or null where none is supported: the Secret Service on Linux, Credential Manager on
        /// Windows, the login Keychain on macOS. Only makes the object; nothing is called until it is used.
        /// </summary>
        internal static ISecretStore Platform()
        {
            if (OperatingSystem.IsLinux()) return new SecretService();
            if (OperatingSystem.IsWindows()) return new WindowsCredentials();
            if (OperatingSystem.IsMacOS()) return new MacKeychain();
            return null;
        }

        /// <summary>A keyring with what was read from it remembered for a minute; null stays null.</summary>
        internal static ISecretStore Cached(ISecretStore store) => store == null ? null : new CachedSecrets(store);

        /// <summary>
        /// The one spelling of a connection's name that every keyring stores its entry under and the cache keys by,
        /// so a name finds its entry whatever case it is written in and the stores cannot disagree about it.
        /// (It is what the Secret Service entries have always been stored under: don't change it.)
        /// </summary>
        internal static string KeyFor(string name) => (name ?? string.Empty).ToLowerInvariant();

        public static string ReferenceTo(string name) => "${keyring:" + name + "}";

        /// <summary>The connection name in "${keyring:name}", or null when the text is anything else.</summary>
        public static string NameIn(string password)
        {
            var match = Reference.Match(password ?? string.Empty);
            return match.Success ? match.Groups["name"].Value : null;
        }

        private static readonly Regex EnvReference = new Regex(@"\$\{env:[A-Za-z_][A-Za-z0-9_]*\}", RegexOptions.CultureInvariant);

        /// <summary>
        /// True for a password written out in the connection string: not empty, not "${keyring:name}" and without an
        /// "${env:NAME}" in it. (A password that merely contains "${" is a password.)
        /// </summary>
        public static bool IsPlain(string password) =>
            !string.IsNullOrEmpty(password) && NameIn(password) == null && !EnvReference.IsMatch(password);

        /// <summary>Forgets what was read from the keyring, so the next use asks it again.</summary>
        public static void Invalidate() => (Default as CachedSecrets)?.Clear();

        /// <summary>
        /// Moves a connection string's password into the keyring under <paramref name="name"/> and returns the string
        /// with a reference in its place. A string without a written-out password comes back unchanged, with one
        /// exception: when the connection was renamed from <paramref name="renamedFrom"/> and refers to that name's
        /// entry, the entry moves to the new name. A reference to any other entry is left alone: it may be shared.
        /// </summary>
        /// <exception cref="SecretStoreException">No keyring, or it refused.</exception>
        public static string Protect(string name, string connectionString, string renamedFrom = null)
        {
            SqlConnectionStringBuilder b;
            try
            {
                b = new SqlConnectionStringBuilder(connectionString);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                return connectionString;
            }
            var password = b.Password;
            var other = NameIn(password);
            if (other != null)
            {
                if (renamedFrom == null || !string.Equals(other, renamedFrom, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                    return connectionString;
                var store = Require();
                var secret = store.Get(other);
                if (secret == null) return connectionString;
                store.Set(name, secret);
                store.Remove(other);
            }
            else if (IsPlain(password))
            {
                Require().Set(name, password);
            }
            else
            {
                return connectionString;
            }
            b.Password = ReferenceTo(name);
            return b.ConnectionString;
        }

        /// <summary>
        /// After a connection's string was replaced: removes the keyring entry the old one referred to when the new
        /// one no longer does and no other saved connection uses it, so no password is left behind. Never throws.
        /// </summary>
        public static void ForgetIfDropped(string oldConnectionString, string newConnectionString, ConnectionStore store)
        {
            var old = ReferenceIn(oldConnectionString);
            if (old == null || string.Equals(old, ReferenceIn(newConnectionString), StringComparison.OrdinalIgnoreCase)) return;
            foreach (var other in store.Connections.Values)
                if (string.Equals(ReferenceIn(other), old, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                Default?.Remove(old);
            }
            catch (SecretStoreException ex)
            {
                SqlSense.Diagnostics.Log.Info("Keyring entry not removed: " + ex.Message);
            }
        }

        /// <summary>The keyring entry a connection string's password refers to, or null.</summary>
        private static string ReferenceIn(string connectionString)
        {
            if (string.IsNullOrEmpty(connectionString)) return null;
            try
            {
                return NameIn(new SqlConnectionStringBuilder(connectionString).Password);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>
        /// Moves every written-out password of the saved connections into the keyring and returns how many moved;
        /// the caller saves the store when that is more than none.
        /// </summary>
        /// <exception cref="SecretStoreException">No keyring, or it refused; connections before the failing one are already changed.</exception>
        public static int ProtectAll(ConnectionStore store)
        {
            var moved = 0;
            foreach (var name in new List<string>(store.Connections.Keys))
            {
                var current = store.Connections[name];
                var secured = Protect(name, current);
                if (secured == current) continue;
                store.Connections[name] = secured;
                moved++;
            }
            return moved;
        }

        /// <summary>True when some saved connection still has its password written out in the file.</summary>
        public static bool AnyPlain(ConnectionStore store)
        {
            foreach (var connectionString in store.Connections.Values)
            {
                try
                {
                    if (IsPlain(new SqlConnectionStringBuilder(connectionString).Password)) return true;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
                {
                    // Not a string we can read; nothing to move.
                }
            }
            return false;
        }

        /// <summary>Stores, reads back and removes a test entry; returns null when the keyring works, else why not.</summary>
        public static string Check()
        {
            const string name = "sqlsense-keyring-check";
            try
            {
                var store = Require();
                store.Set(name, "check");
                var back = store.Get(name);
                store.Remove(name);
                return back == "check" ? null : "the keyring did not return what was stored";
            }
            catch (SecretStoreException ex)
            {
                return ex.Message;
            }
        }

        /// <summary>"${keyring:name}" → the password. <paramref name="problem"/> says why when it can't be had.</summary>
        public static string Resolve(string password, out string problem)
        {
            problem = null;
            var name = NameIn(password);
            if (name == null) return password;
            try
            {
                var secret = Require().Get(name);
                if (secret == null) problem = $"the keyring has no password for '{name}' (save the connection again to store it)";
                return secret ?? string.Empty;
            }
            catch (SecretStoreException ex)
            {
                problem = ex.Message;
                return string.Empty;
            }
        }

        private static ISecretStore Require() =>
            Default ?? throw new SecretStoreException("no keyring is supported on this system");

        /// <summary>
        /// Remembers what was read for a minute, so a connection isn't a keyring call every time, yet a password changed
        /// by another program is picked up without a restart. Misses and
        /// failures are not remembered.
        /// </summary>
        private sealed class CachedSecrets : ISecretStore
        {
            private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);
            private readonly ISecretStore _inner;
            // Both keyed by SecretStore.KeyFor(name).
            private readonly ConcurrentDictionary<string, (string Secret, DateTime ReadUtc)> _known =
                new ConcurrentDictionary<string, (string, DateTime)>(StringComparer.Ordinal);
            private readonly ConcurrentDictionary<string, object> _reading = new ConcurrentDictionary<string, object>(StringComparer.Ordinal);

            public CachedSecrets(ISecretStore inner) => _inner = inner;

            /// <summary>Takes no lock, so it never waits for a read that is at the keyring's prompt.</summary>
            public void Clear() => _known.Clear();

            private bool TryKnown(string key, out string secret)
            {
                var found = _known.TryGetValue(key, out var known) && DateTime.UtcNow - known.ReadUtc < Lifetime;
                secret = found ? known.Secret : null;
                return found;
            }

            public string Get(string name)
            {
                var key = KeyFor(name);
                if (TryKnown(key, out var secret)) return secret;
                // One read per name at a time: a connect asks from two threads at once (the query's connection and
                // the schema load), and each call to the keyring can be a prompt. The second waits for the first
                // and takes its answer. Other names are not held up. (One small object per name ever asked for.)
                lock (LockFor(key))
                {
                    if (TryKnown(key, out secret)) return secret;
                    secret = _inner.Get(name);
                    if (secret != null) _known[key] = (secret, DateTime.UtcNow);
                    else _known.TryRemove(key, out _);
                    return secret;
                }
            }

            private object LockFor(string key) => _reading.GetOrAdd(key, _ => new object());

            // Set and Remove take the name's lock too: a read that began before them would otherwise finish after
            // and remember the password they replaced. (They wait for a read at the keyring's prompt, which the
            // keyring would make them do anyway. One lock at a time, and nothing under it calls back here.)
            public void Set(string name, string secret)
            {
                var key = KeyFor(name);
                lock (LockFor(key))
                {
                    _inner.Set(name, secret);
                    _known[key] = (secret, DateTime.UtcNow);
                }
            }

            public void Remove(string name)
            {
                var key = KeyFor(name);
                lock (LockFor(key))
                {
                    _known.TryRemove(key, out _);
                    _inner.Remove(name);
                }
            }
        }
    }

    /// <summary>
    /// The freedesktop Secret Service (org.freedesktop.secrets on the session bus): the interface KWallet, GNOME Keyring
    /// and KeePassXC all offer, so whichever keyring the desktop runs stores the password. Items are labelled
    /// "SqlSense: name" and found by the attributes application=sqlsense, connection=name.
    /// Calls block (they are short; unlocking a locked keyring waits for its prompt) and may run on any thread.
    /// </summary>
    internal sealed class SecretService : ISecretStore
    {
        private const string Bus = "org.freedesktop.secrets";
        private const string ServicePath = "/org/freedesktop/secrets";
        private const string DefaultCollection = "/org/freedesktop/secrets/aliases/default";
        private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan PromptTimeout = TimeSpan.FromMinutes(2);

        public string Get(string name) => Run(async bus =>
        {
            var item = await FindAsync(bus, name).ConfigureAwait(false);
            if (item == null) return null;
            var session = await OpenSessionAsync(bus).ConfigureAwait(false);
            return await bus.CallMethodAsync(Call(bus, item, "org.freedesktop.Secret.Item", "GetSecret", "o", (ref MessageWriter w) => w.WriteObjectPath(session)),
                (Message m, object s) =>
                {
                    var reader = m.GetBodyReader();
                    reader.AlignStruct();
                    reader.ReadObjectPathAsString();
                    reader.ReadArrayOfByte();
                    return Encoding.UTF8.GetString(reader.ReadArrayOfByte());
                }).ConfigureAwait(false);
        });

        public void Set(string name, string secret) => Run<object>(async bus =>
        {
            var session = await OpenSessionAsync(bus).ConfigureAwait(false);
            await UnlockAsync(bus, DefaultCollection).ConfigureAwait(false);
            var prompt = await bus.CallMethodAsync(Call(bus, DefaultCollection, "org.freedesktop.Secret.Collection", "CreateItem", "a{sv}(oayays)b", (ref MessageWriter w) =>
                {
                    var properties = w.WriteDictionaryStart();
                    w.WriteDictionaryEntryStart();
                    w.WriteString("org.freedesktop.Secret.Item.Label");
                    w.WriteVariantString("SqlSense: " + name);
                    w.WriteDictionaryEntryStart();
                    w.WriteString("org.freedesktop.Secret.Item.Attributes");
                    w.WriteSignature("a{ss}");
                    WriteAttributes(ref w, name);
                    w.WriteDictionaryEnd(properties);

                    w.WriteStructureStart();
                    w.WriteObjectPath(session);
                    w.WriteArray(Array.Empty<byte>());
                    w.WriteArray(Encoding.UTF8.GetBytes(secret ?? string.Empty));
                    w.WriteString("text/plain; charset=utf8");
                    w.WriteBool(true); // replace the item with the same attributes
                }),
                (Message m, object s) =>
                {
                    var reader = m.GetBodyReader();
                    reader.ReadObjectPathAsString();
                    return reader.ReadObjectPathAsString();
                }).ConfigureAwait(false);
            await PromptAsync(bus, prompt).ConfigureAwait(false);
            return null;
        });

        public void Remove(string name) => Run<object>(async bus =>
        {
            var item = await FindAsync(bus, name).ConfigureAwait(false);
            if (item == null) return null;
            var prompt = await bus.CallMethodAsync(Call(bus, item, "org.freedesktop.Secret.Item", "Delete", null, null),
                (Message m, object s) => m.GetBodyReader().ReadObjectPathAsString()).ConfigureAwait(false);
            await PromptAsync(bus, prompt).ConfigureAwait(false);
            return null;
        });

        // ------------------------------------------------------------------ protocol

        private static T Run<T>(Func<DBusConnection, Task<T>> work)
        {
            try
            {
                // On the thread pool: the caller may be a UI thread whose context the awaits must not come back to.
                return Task.Run(async () =>
                {
                    var address = DBusAddress.Session;
                    if (string.IsNullOrEmpty(address)) throw new SecretStoreException("there is no desktop session bus, so no keyring");
                    for (var attempt = 1; ; attempt++)
                    {
                        try
                        {
                            using (var bus = new DBusConnection(address))
                            {
                                await bus.ConnectAsync().AsTask().WaitAsync(CallTimeout).ConfigureAwait(false);
                                return await work(bus).WaitAsync(PromptTimeout).ConfigureAwait(false);
                            }
                        }
                        catch (DBusErrorReplyException ex) when (attempt < 4 && StillStarting(ex))
                        {
                            // A keyring daemon the bus has just started owns its name before it can answer: the
                            // first calls find no such method or object. It is there a moment later.
                            await Task.Delay(300 * attempt).ConfigureAwait(false);
                        }
                    }
                }).GetAwaiter().GetResult();
            }
            catch (SecretStoreException)
            {
                throw;
            }
            catch (TimeoutException ex)
            {
                throw new SecretStoreException("the keyring did not answer in time", ex);
            }
            catch (DBusErrorReplyException ex)
            {
                throw new SecretStoreException(ex.ErrorName == "org.freedesktop.DBus.Error.ServiceUnknown"
                    ? "no keyring service is running (KWallet, GNOME Keyring or KeePassXC provide one)"
                    : "the keyring refused: " + ex.ErrorMessage, ex);
            }
            catch (Exception ex) when (ex is DBusConnectionException || ex is DBusMessageException || ex is InvalidOperationException || ex is System.IO.IOException)
            {
                throw new SecretStoreException("the keyring could not be reached: " + ex.Message, ex);
            }
        }

        private static bool StillStarting(DBusErrorReplyException ex) =>
            ex.ErrorName == "org.freedesktop.DBus.Error.UnknownMethod" || ex.ErrorName == "org.freedesktop.DBus.Error.UnknownObject"
            || ex.ErrorName == "org.freedesktop.DBus.Error.UnknownInterface";

        private delegate void Body(ref MessageWriter writer);

        private static MessageBuffer Call(DBusConnection bus, string path, string @interface, string member, string signature, Body body)
        {
            var writer = bus.GetMessageWriter();
            try
            {
                writer.WriteMethodCallHeader(Bus, path, @interface, member, signature);
                body?.Invoke(ref writer);
                return writer.CreateMessage();
            }
            finally
            {
                writer.Dispose();
            }
        }

        private static void WriteAttributes(ref MessageWriter w, string name)
        {
            var attributes = w.WriteDictionaryStart();
            w.WriteDictionaryEntryStart();
            w.WriteString("application");
            w.WriteString("sqlsense");
            w.WriteDictionaryEntryStart();
            w.WriteString("connection");
            w.WriteString(SecretStore.KeyFor(name));
            w.WriteDictionaryEnd(attributes);
        }

        /// <summary>An unencrypted session: the bus is local to the user's session, which is what every client relies on.</summary>
        private static Task<string> OpenSessionAsync(DBusConnection bus) =>
            bus.CallMethodAsync(Call(bus, ServicePath, "org.freedesktop.Secret.Service", "OpenSession", "sv", (ref MessageWriter w) =>
                {
                    w.WriteString("plain");
                    w.WriteVariantString("");
                }),
                (Message m, object s) =>
                {
                    var reader = m.GetBodyReader();
                    reader.ReadVariantValue();
                    return reader.ReadObjectPathAsString();
                });

        /// <summary>The item for a connection, unlocked; null when there is none.</summary>
        private static async Task<string> FindAsync(DBusConnection bus, string name)
        {
            (List<string> unlocked, List<string> locked) = await bus.CallMethodAsync(Call(bus, ServicePath, "org.freedesktop.Secret.Service", "SearchItems", "a{ss}", (ref MessageWriter w) => WriteAttributes(ref w, name)),
                (Message m, object s) =>
                {
                    var reader = m.GetBodyReader();
                    return (ReadPaths(ref reader), ReadPaths(ref reader));
                }).ConfigureAwait(false);
            if (unlocked.Count > 0) return unlocked[0];
            if (locked.Count == 0) return null;
            await UnlockAsync(bus, locked[0]).ConfigureAwait(false);
            return locked[0];
        }

        private static List<string> ReadPaths(ref Reader reader)
        {
            var paths = new List<string>();
            var end = reader.ReadArrayStart(DBusType.ObjectPath);
            while (reader.HasNext(end)) paths.Add(reader.ReadObjectPathAsString());
            return paths;
        }

        private static async Task UnlockAsync(DBusConnection bus, string path)
        {
            var prompt = await bus.CallMethodAsync(Call(bus, ServicePath, "org.freedesktop.Secret.Service", "Unlock", "ao", (ref MessageWriter w) =>
                {
                    var array = w.WriteArrayStart(DBusType.ObjectPath);
                    w.WriteObjectPath(path);
                    w.WriteArrayEnd(array);
                }),
                (Message m, object s) =>
                {
                    var reader = m.GetBodyReader();
                    ReadPaths(ref reader);
                    return reader.ReadObjectPathAsString();
                }).ConfigureAwait(false);
            await PromptAsync(bus, prompt).ConfigureAwait(false);
        }

        /// <summary>"/" means nothing to ask. Otherwise the keyring shows its own dialog (unlock, create) and we wait.</summary>
        private static async Task PromptAsync(DBusConnection bus, string prompt)
        {
            if (string.IsNullOrEmpty(prompt) || prompt == "/") return;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (await bus.WatchSignalAsync(Bus, prompt, "org.freedesktop.Secret.Prompt", "Completed",
                       (Message m, object s) => m.GetBodyReader().ReadBool(),
                       (Notification<bool> n) =>
                       {
                           if (n.Exception != null) done.TrySetException(n.Exception);
                           else if (n.HasValue) done.TrySetResult(n.Value);
                       }, ObserverFlags.None, false, null).ConfigureAwait(false))
            {
                await bus.CallMethodAsync(Call(bus, prompt, "org.freedesktop.Secret.Prompt", "Prompt", "s", (ref MessageWriter w) => w.WriteString(""))).ConfigureAwait(false);
                if (await done.Task.ConfigureAwait(false)) throw new SecretStoreException("the keyring's prompt was dismissed");
            }
        }
    }
}
