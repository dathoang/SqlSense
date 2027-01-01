using System;
using System.IO;
using System.Text;

namespace SqlSense.Data.Connections
{
    /// <summary>
    /// Reads a script in the encoding it was saved in and says which, so saving doesn't change it: UTF-8/UTF-16/UTF-32
    /// by their byte order mark, else UTF-8 when the bytes are valid UTF-8, else Windows-1252 (what SSMS wrote for
    /// years), which maps every byte and so never loses one.
    /// </summary>
    internal static class TextFile
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string Read(string path, out Encoding encoding)
        {
            var bytes = File.ReadAllBytes(path);
            encoding = Detect(bytes, out var preamble);
            return encoding.GetString(bytes, preamble, bytes.Length - preamble);
        }

        public static string Read(string path) => Read(path, out _);

        /// <summary>Writes with the encoding <see cref="Read(string, out Encoding)"/> reported (its byte order mark included); null = UTF-8.</summary>
        public static void Write(string path, string text, Encoding encoding)
        {
            encoding = encoding ?? Utf8NoBom;
            var preamble = encoding.GetPreamble();
            var body = encoding.GetBytes(text);
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(preamble, 0, preamble.Length);
                file.Write(body, 0, body.Length);
            }
        }

        internal static Encoding Detect(byte[] bytes, out int preamble)
        {
            preamble = 0;
            if (Starts(bytes, 0xEF, 0xBB, 0xBF))
            {
                preamble = 3;
                return new UTF8Encoding(true);
            }
            if (Starts(bytes, 0xFF, 0xFE, 0x00, 0x00))
            {
                preamble = 4;
                return new UTF32Encoding(false, true);
            }
            if (Starts(bytes, 0xFF, 0xFE))
            {
                preamble = 2;
                return new UnicodeEncoding(false, true);
            }
            if (Starts(bytes, 0xFE, 0xFF))
            {
                preamble = 2;
                return new UnicodeEncoding(true, true);
            }
            try
            {
                StrictUtf8.GetCharCount(bytes);
                return Utf8NoBom;
            }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(1252);
            }
        }

        private static bool Starts(byte[] bytes, params byte[] mark)
        {
            if (bytes.Length < mark.Length) return false;
            for (var i = 0; i < mark.Length; i++)
                if (bytes[i] != mark[i]) return false;
            return true;
        }
    }
}
