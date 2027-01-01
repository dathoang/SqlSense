using System;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlSense.Schema
{
    /// <summary>
    /// A document's connection, in the shape SchemaService (shared with the SSMS extension, hence the name) expects.
    /// Here it comes from a connection string the client sends.
    /// </summary>
    internal sealed class SsmsConnectionInfo
    {
        public string Server { get; set; }
        public string Database { get; set; }
        public string User { get; set; }
        public int AuthenticationType { get; set; }
        private string _connectionString;
        private string _keyringName;

        /// <summary>
        /// The string to connect with. When the saved one says "Password=${keyring:name}" the password is fetched from
        /// the desktop keyring here, on every read (SecretStore remembers it for a minute): a short D-Bus call that
        /// can wait for the keyring's unlock prompt, so read this on background threads only.
        /// </summary>
        /// <exception cref="InvalidOperationException">The keyring has no such password or can't be reached.</exception>
        public string ConnectionString
        {
            get
            {
                if (_keyringName == null) return _connectionString;
                var password = SqlSense.Data.Connections.SecretStore.Resolve(SqlSense.Data.Connections.SecretStore.ReferenceTo(_keyringName), out var problem);
                if (problem != null) throw new InvalidOperationException(problem);
                return new SqlConnectionStringBuilder(_connectionString) { Password = password }.ConnectionString;
            }
            set
            {
                _connectionString = value;
                _keyringName = null;
            }
        }

        /// <summary>Why the connection can't be used (null when it can).</summary>
        public string Unsupported { get; set; }

        public string CacheKey => $"{Server}|{Database}|{User}|{AuthenticationType}".ToLowerInvariant();

        /// <summary>Same server, database and login, so the cached metadata is the same.</summary>
        public bool SameAs(SsmsConnectionInfo other) =>
            other != null && CacheKey == other.CacheKey && _connectionString == other._connectionString && Unsupported == other.Unsupported;

        private static readonly Regex EnvReference = new Regex(@"\$\{env:(?<name>[A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.CultureInvariant);

        /// <summary>"${env:NAME}" → the environment variable, so passwords needn't be written into settings files.</summary>
        internal static string ExpandEnvironment(string text) =>
            string.IsNullOrEmpty(text) || text.IndexOf("${env:", StringComparison.Ordinal) < 0
                ? text ?? string.Empty
                : EnvReference.Replace(text, m => Environment.GetEnvironmentVariable(m.Groups["name"].Value) ?? string.Empty);

        /// <param name="database">The editor's current database when it differs from the connection string's; may be null.</param>
        public static SsmsConnectionInfo FromConnectionString(string connectionString, string database)
        {
            var info = new SsmsConnectionInfo { Server = "?", Database = database ?? string.Empty };
            SqlConnectionStringBuilder b;
            try
            {
                b = new SqlConnectionStringBuilder(connectionString);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FormatException || ex is InvalidOperationException)
            {
                info.Unsupported = "the connection string could not be read (" + ex.Message + ")";
                return info;
            }

            // After parsing, so a password with ';' or quotes in its variable can't break the string apart.
            b.DataSource = ExpandEnvironment(b.DataSource);
            b.InitialCatalog = ExpandEnvironment(b.InitialCatalog);
            b.UserID = ExpandEnvironment(b.UserID);
            // "${keyring:name}" stays as it is: the password is in the desktop keyring and is fetched when the string is
            // used (see ConnectionString), never here, where the caller may be a UI or request thread.
            b.Password = ExpandEnvironment(b.Password);
            var keyringName = SqlSense.Data.Connections.SecretStore.NameIn(b.Password);
            if (!string.IsNullOrEmpty(database)) b.InitialCatalog = database;
            info.Server = b.DataSource;
            info.Database = b.InitialCatalog;
            info.User = b.IntegratedSecurity ? Environment.UserName : b.UserID;
            info.AuthenticationType = (int)b.Authentication;
            if (string.IsNullOrWhiteSpace(b.DataSource))
            {
                info.Unsupported = "the connection string names no server";
                return info;
            }
            // Only Windows (Kerberos off Windows) and SQL logins, as in SSMS: a token or an interactive sign-in
            // can't be repeated from a background process.
            if (b.Authentication != SqlAuthenticationMethod.NotSpecified && b.Authentication != SqlAuthenticationMethod.SqlPassword
                || !b.IntegratedSecurity && string.IsNullOrEmpty(b.UserID))
            {
                info.Unsupported = "Microsoft Entra authentication is not supported yet";
                return info;
            }
            b.ApplicationName = "SqlSense";
            info.ConnectionString = b.ConnectionString;
            info._keyringName = keyringName;
            return info;
        }
    }
}
