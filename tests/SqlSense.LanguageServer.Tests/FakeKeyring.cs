using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using SqlSense.Data.Connections;

namespace SqlSense.LanguageServer.Tests
{
    /// <summary>The tests' keyring: in memory, installed before any test runs, so none ever touches the real one.</summary>
    internal sealed class FakeKeyring : ISecretStore
    {
        public static readonly FakeKeyring Instance = new FakeKeyring();
        public readonly Dictionary<string, string> Secrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>When set, every call fails with this message, as a missing keyring does.</summary>
        public string Broken;

        [ModuleInitializer]
        internal static void Install() => SecretStore.Default = Instance;

        public string Get(string name)
        {
            Check();
            lock (Secrets) return Secrets.TryGetValue(name, out var secret) ? secret : null;
        }

        public void Set(string name, string secret)
        {
            Check();
            lock (Secrets) Secrets[name] = secret;
        }

        public void Remove(string name)
        {
            Check();
            lock (Secrets) Secrets.Remove(name);
        }

        private void Check()
        {
            if (Broken != null) throw new SecretStoreException(Broken);
        }
    }
}
