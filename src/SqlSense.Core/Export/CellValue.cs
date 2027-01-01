using System;
using System.Data.SqlTypes;
using System.Reflection;

namespace SqlSense.Core.Export
{
    /// <summary>Normalizes grid cell values: DBNull and null SqlTypes become null, SqlTypes become their CLR value.</summary>
    public static class CellValue
    {
        public static object Normalize(object value)
        {
            if (value == null || value is DBNull) return null;
            if (value is INullable nullable)
            {
                if (nullable.IsNull) return null;
                switch (value)
                {
                    case SqlBinary b: return b.Value;
                    case SqlBytes b: return b.Value;
                    case SqlChars c: return new string(c.Value);
                    case SqlString v: return v.Value;
                    case SqlBoolean v: return v.Value;
                    case SqlByte v: return v.Value;
                    case SqlInt16 v: return v.Value;
                    case SqlInt32 v: return v.Value;
                    case SqlInt64 v: return v.Value;
                    case SqlSingle v: return v.Value;
                    case SqlDouble v: return v.Value;
                    case SqlMoney v: return v.Value;
                    case SqlDateTime v: return v.Value;
                    case SqlGuid v: return v.Value;
                    case SqlXml v: return v.Value;
                    case SqlDecimal v:
                        // Value throws past decimal's range; the text form keeps every digit.
                        try
                        {
                            return v.Value;
                        }
                        catch (OverflowException)
                        {
                            return v.ToString();
                        }
                }
                return ValueByName(value) ?? value.ToString();
            }
            return value;
        }

        /// <summary>
        /// The Value of a nullable type this assembly doesn't know by name (a driver's own SqlTypes); UDTs (geography,
        /// hierarchyid) have none. Null when there is none to read, which is also what a trimmed build gives: the
        /// caller then uses the text form.
        /// </summary>
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075",
            Justification = "A missing property falls back to ToString(); the System.Data.SqlTypes are handled without reflection.")]
        private static object ValueByName(object value)
        {
            var prop = value.GetType().GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
            if (prop == null || prop.GetIndexParameters().Length != 0) return null;
            try
            {
                return prop.GetValue(value);
            }
            catch (TargetInvocationException)
            {
                return null;
            }
        }

        public static bool IsBinaryType(string sqlType) =>
            Is(sqlType, "binary", "varbinary", "image", "timestamp", "rowversion");

        public static bool IsNumericType(string sqlType) =>
            Is(sqlType, "bit", "tinyint", "smallint", "int", "bigint", "decimal", "numeric", "money", "smallmoney", "float", "real");

        public static bool IsUnicodeTextType(string sqlType) => Is(sqlType, "nchar", "nvarchar", "ntext", "xml", "sysname");

        public static bool IsAnsiTextType(string sqlType) => Is(sqlType, "char", "varchar", "text");

        public static bool Is(string sqlType, params string[] names)
        {
            if (string.IsNullOrEmpty(sqlType)) return false;
            var t = BaseType(sqlType);
            foreach (var n in names)
                if (string.Equals(t, n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>"nvarchar(50)" → "nvarchar"; "sys.geography" → "geography".</summary>
        public static string BaseType(string sqlType)
        {
            if (string.IsNullOrEmpty(sqlType)) return sqlType;
            var t = sqlType.Trim();
            var paren = t.IndexOf('(');
            if (paren >= 0) t = t.Substring(0, paren).TrimEnd();
            var dot = t.LastIndexOf('.');
            if (dot >= 0) t = t.Substring(dot + 1);
            return t.Trim('[', ']');
        }
    }
}

#if !NET
namespace System.Diagnostics.CodeAnalysis
{
    /// <summary>The trimmer knows this attribute by name; netstandard2.0 doesn't have it.</summary>
    [AttributeUsage(AttributeTargets.All, Inherited = false, AllowMultiple = true)]
    internal sealed class UnconditionalSuppressMessageAttribute : Attribute
    {
        public UnconditionalSuppressMessageAttribute(string category, string checkId)
        {
            Category = category;
            CheckId = checkId;
        }

        public string Category { get; }
        public string CheckId { get; }
        public string Justification { get; set; }
    }
}
#endif
