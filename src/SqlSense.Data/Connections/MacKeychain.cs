using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using static SqlSense.Data.Connections.MacKeychainItem;

namespace SqlSense.Data.Connections
{
    /// <summary>
    /// What <see cref="MacKeychain"/> decides without calling the system: how an item is named, how the password is
    /// written and what a failure is called. Apart from it so it is tested on every system.
    /// </summary>
    internal static class MacKeychainItem
    {
        internal const string Service = "SqlSense";

        // OSStatus values, SecBase.h (errSecUserCanceled: MacErrors.h's userCanceledErr).
        internal const int errSecSuccess = 0;
        internal const int errSecUserCanceled = -128;
        internal const int errSecNotAvailable = -25291;
        internal const int errSecAuthFailed = -25293;
        internal const int errSecDuplicateItem = -25299;
        internal const int errSecItemNotFound = -25300;
        internal const int errSecNoDefaultKeychain = -25307;
        internal const int errSecInteractionNotAllowed = -25308;
        internal const int errSecMissingEntitlement = -34018;

        /// <summary>
        /// The item's account. Keychain attributes compare case-sensitively while connection names don't, so the
        /// account is the name in lower case, as the other keyrings' entries are.
        /// </summary>
        internal static string AccountFor(string name) => SecretStore.KeyFor(name);

        internal static string LabelFor(string name) => "SqlSense: " + name;

        /// <summary>The password as the item holds it: UTF-8, which is what Keychain Access shows and edits.</summary>
        internal static byte[] Encode(string secret) => Encoding.UTF8.GetBytes(secret ?? string.Empty);

        internal static string Decode(ReadOnlySpan<byte> data) => Encoding.UTF8.GetString(data);

        /// <summary>Why a SecItem* call failed, in a few words. <paramref name="systemText"/> is the system's own message for the status.</summary>
        internal static string Describe(int status, string systemText)
        {
            switch (status)
            {
                case errSecUserCanceled:
                    return "the Keychain's prompt was dismissed";
                case errSecAuthFailed:
                    return "the Keychain denied access (it was not allowed at its prompt, or the keychain's password was wrong)";
                case errSecInteractionNotAllowed:
                    return "the Keychain is locked and can't ask to be unlocked here (there is no desktop session)";
                case errSecNoDefaultKeychain:
                case errSecNotAvailable:
                    return "there is no login Keychain to use";
                case errSecMissingEntitlement:
                    return "this build of the app is not allowed to use the Keychain (error -34018)";
                default:
                    systemText = (systemText ?? string.Empty).Trim().TrimEnd('.');
                    return systemText.Length == 0
                        ? $"the Keychain refused (error {status})"
                        : $"the Keychain refused: {systemText} (error {status})";
            }
        }
    }

    /// <summary>
    /// The macOS login Keychain (Security.framework's SecItem* functions): one generic password per connection,
    /// service "SqlSense", account = the connection's name, shown in Keychain Access as "SqlSense: name".
    /// It is the file-based login keychain (no kSecUseDataProtectionKeychain), which needs no entitlement, so an
    /// unsigned build can use it. Calls block (the system may ask to unlock the keychain or to allow access) and may
    /// run on any thread.
    ///
    /// Ownership follows CoreFoundation's rules: what a function with Create or Copy in its name returns is ours to
    /// CFRelease, everything else (the kSec*/kCF* constants) is not. A dictionary made with the kCFType callbacks
    /// retains its keys and values, so a value is released here right after it is put in.
    /// </summary>
    [SupportedOSPlatform("macos")]
    internal sealed unsafe partial class MacKeychain : ISecretStore
    {
        private const string Security = "/System/Library/Frameworks/Security.framework/Security";
        private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

        // Every signature below is blittable: CFTypeRef and friends are pointers (IntPtr), CFIndex is a signed
        // pointer-sized integer (nint), OSStatus is a 32-bit int, UniChar is a UTF-16 code unit (char).

        /// <summary>CFRange: { CFIndex location; CFIndex length; }, passed by value.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct CFRange
        {
            public nint Location;
            public nint Length;
        }

        [LibraryImport(CoreFoundation)]
        private static partial void CFRelease(IntPtr cf);

        /// <summary>Create rule: the caller owns the string.</summary>
        [LibraryImport(CoreFoundation)]
        private static partial IntPtr CFStringCreateWithCharacters(IntPtr allocator, char* chars, nint numChars);

        [LibraryImport(CoreFoundation)]
        private static partial nint CFStringGetLength(IntPtr theString);

        [LibraryImport(CoreFoundation)]
        private static partial void CFStringGetCharacters(IntPtr theString, CFRange range, char* buffer);

        /// <summary>Create rule: the caller owns the data, which is a copy of the bytes.</summary>
        [LibraryImport(CoreFoundation)]
        private static partial IntPtr CFDataCreate(IntPtr allocator, byte* bytes, nint length);

        [LibraryImport(CoreFoundation)]
        private static partial nint CFDataGetLength(IntPtr theData);

        /// <summary>Get rule: a pointer into the data, valid while the data is.</summary>
        [LibraryImport(CoreFoundation)]
        private static partial byte* CFDataGetBytePtr(IntPtr theData);

        /// <summary>Create rule: the caller owns the dictionary. The callbacks are pointers to the exported structs.</summary>
        [LibraryImport(CoreFoundation)]
        private static partial IntPtr CFDictionaryCreateMutable(IntPtr allocator, nint capacity, IntPtr keyCallBacks, IntPtr valueCallBacks);

        [LibraryImport(CoreFoundation)]
        private static partial void CFDictionarySetValue(IntPtr theDict, IntPtr key, IntPtr value);

        /// <summary>OSStatus SecItemAdd(CFDictionaryRef attributes, CFTypeRef *result); result may be NULL.</summary>
        [LibraryImport(Security)]
        private static partial int SecItemAdd(IntPtr attributes, IntPtr* result);

        /// <summary>Copy rule: on success *result (a CFData when kSecReturnData is asked for) is the caller's.</summary>
        [LibraryImport(Security)]
        private static partial int SecItemCopyMatching(IntPtr query, IntPtr* result);

        [LibraryImport(Security)]
        private static partial int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

        [LibraryImport(Security)]
        private static partial int SecItemDelete(IntPtr query);

        /// <summary>Copy rule: the caller owns the string; NULL when the system has no text for the status.</summary>
        [LibraryImport(Security)]
        private static partial IntPtr SecCopyErrorMessageString(int status, IntPtr reserved);

        /// <summary>
        /// The frameworks' exported constants. kSec* and kCFBoolean* are variables that hold an object reference, so
        /// the export's address is read once; the two callback tables are structs, used by address.
        /// Loaded on first use (a failure surfaces as TypeInitializationException, which <see cref="Guarded{T}"/> turns
        /// into a message).
        /// </summary>
        private static class Symbols
        {
            public static readonly IntPtr KeyCallBacks, ValueCallBacks, True;
            public static readonly IntPtr Class, ClassGenericPassword, AttrService, AttrAccount, AttrLabel;
            public static readonly IntPtr ValueData, ReturnData, MatchLimit, MatchLimitOne;

            static Symbols()
            {
                var cf = NativeLibrary.Load(CoreFoundation);
                var security = NativeLibrary.Load(Security);
                KeyCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryKeyCallBacks");
                ValueCallBacks = NativeLibrary.GetExport(cf, "kCFTypeDictionaryValueCallBacks");
                True = Value(cf, "kCFBooleanTrue");
                Class = Value(security, "kSecClass");
                ClassGenericPassword = Value(security, "kSecClassGenericPassword");
                AttrService = Value(security, "kSecAttrService");
                AttrAccount = Value(security, "kSecAttrAccount");
                AttrLabel = Value(security, "kSecAttrLabel");
                ValueData = Value(security, "kSecValueData");
                ReturnData = Value(security, "kSecReturnData");
                MatchLimit = Value(security, "kSecMatchLimit");
                MatchLimitOne = Value(security, "kSecMatchLimitOne");
            }

            private static IntPtr Value(IntPtr library, string name)
            {
                var value = *(IntPtr*)NativeLibrary.GetExport(library, name);
                if (value == IntPtr.Zero) throw new EntryPointNotFoundException(name + " is empty");
                return value;
            }
        }

        // ------------------------------------------------------------------ the store

        public string Get(string name) => Guarded(() =>
        {
            var query = Query(name);
            try
            {
                CFDictionarySetValue(query, Symbols.ReturnData, Symbols.True);
                CFDictionarySetValue(query, Symbols.MatchLimit, Symbols.MatchLimitOne);
                IntPtr data = IntPtr.Zero;
                // An item's access list names the program that made it by its code signature. An unsigned (or ad-hoc
                // signed) build is a different program after every update, so the first read after one asks
                // "sqlsense-studio wants to use your confidential information…" again. Expected until releases are
                // signed with a stable identity; nothing here can avoid it.
                var status = SecItemCopyMatching(query, &data);
                if (status == errSecItemNotFound) return null;
                if (status != errSecSuccess) throw Failed(status);
                if (data == IntPtr.Zero) return string.Empty;
                try
                {
                    var length = CFDataGetLength(data);
                    var bytes = CFDataGetBytePtr(data);
                    if (length <= 0 || bytes == null) return string.Empty;
                    return Decode(new ReadOnlySpan<byte>(bytes, checked((int)length)));
                }
                finally
                {
                    CFRelease(data);
                }
            }
            finally
            {
                CFRelease(query);
            }
        });

        public void Set(string name, string secret) => Guarded<object>(() =>
        {
            IntPtr query = IntPtr.Zero, data = IntPtr.Zero, change = IntPtr.Zero, item = IntPtr.Zero;
            try
            {
                query = Query(name);
                data = NewData(Encode(secret));

                // An item that is there keeps its place and its access list; only the password changes.
                change = NewDictionary();
                CFDictionarySetValue(change, Symbols.ValueData, data);
                var status = SecItemUpdate(query, change);
                if (status == errSecItemNotFound)
                {
                    item = Query(name);
                    CFDictionarySetValue(item, Symbols.ValueData, data);
                    SetString(item, Symbols.AttrLabel, LabelFor(name));
                    status = SecItemAdd(item, null);
                    // Another window of the app saved the same connection in between.
                    if (status == errSecDuplicateItem) status = SecItemUpdate(query, change);
                }
                if (status != errSecSuccess) throw Failed(status);
                return null;
            }
            finally
            {
                Release(item);
                Release(change);
                Release(data);
                Release(query);
            }
        });

        public void Remove(string name) => Guarded<object>(() =>
        {
            var query = Query(name);
            try
            {
                var status = SecItemDelete(query);
                if (status != errSecSuccess && status != errSecItemNotFound) throw Failed(status);
                return null;
            }
            finally
            {
                CFRelease(query);
            }
        });

        // ------------------------------------------------------------------ CoreFoundation helpers

        private static T Guarded<T>(Func<T> work)
        {
            try
            {
                return work();
            }
            catch (Exception ex) when (ex is TypeInitializationException || ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                throw new SecretStoreException("the Keychain could not be reached: " + (ex.InnerException ?? ex).Message, ex);
            }
        }

        /// <summary>{ class: generic password, service: SqlSense, account: name }: what finds a connection's item. The caller releases it.</summary>
        private static IntPtr Query(string name)
        {
            var query = NewDictionary();
            try
            {
                CFDictionarySetValue(query, Symbols.Class, Symbols.ClassGenericPassword);
                SetString(query, Symbols.AttrService, Service);
                SetString(query, Symbols.AttrAccount, AccountFor(name));
                return query;
            }
            catch
            {
                CFRelease(query);
                throw;
            }
        }

        private static IntPtr NewDictionary()
        {
            var dictionary = CFDictionaryCreateMutable(IntPtr.Zero, 0, Symbols.KeyCallBacks, Symbols.ValueCallBacks);
            if (dictionary == IntPtr.Zero) throw new SecretStoreException("the Keychain could not be reached: out of memory");
            return dictionary;
        }

        private static IntPtr NewData(byte[] bytes)
        {
            try
            {
                // A fixed empty array is a null pointer, which a length of 0 allows.
                fixed (byte* p = bytes)
                {
                    var data = CFDataCreate(IntPtr.Zero, p, bytes.Length);
                    if (data == IntPtr.Zero) throw new SecretStoreException("the Keychain could not be reached: out of memory");
                    return data;
                }
            }
            finally
            {
                Array.Clear(bytes, 0, bytes.Length);
            }
        }

        /// <summary>Puts a string in a dictionary, which keeps its own reference to it.</summary>
        private static void SetString(IntPtr dictionary, IntPtr key, string value)
        {
            IntPtr text;
            fixed (char* chars = value)
                text = CFStringCreateWithCharacters(IntPtr.Zero, chars, value.Length);
            if (text == IntPtr.Zero) throw new SecretStoreException("the Keychain could not be reached: out of memory");
            try
            {
                CFDictionarySetValue(dictionary, key, text);
            }
            finally
            {
                CFRelease(text);
            }
        }

        /// <summary>CFRelease of NULL crashes, so only what was made is released.</summary>
        private static void Release(IntPtr cf)
        {
            if (cf != IntPtr.Zero) CFRelease(cf);
        }

        private static SecretStoreException Failed(int status)
        {
            string text = null;
            var message = SecCopyErrorMessageString(status, IntPtr.Zero);
            if (message != IntPtr.Zero)
            {
                try
                {
                    var length = CFStringGetLength(message);
                    if (length > 0 && length < 4096)
                    {
                        var buffer = new char[(int)length];
                        fixed (char* p = buffer)
                            CFStringGetCharacters(message, new CFRange { Location = 0, Length = length }, p);
                        text = new string(buffer);
                    }
                }
                finally
                {
                    CFRelease(message);
                }
            }
            return new SecretStoreException(Describe(status, text));
        }
    }
}
