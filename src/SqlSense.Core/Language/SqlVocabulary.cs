using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SqlSense.Core.Language
{
    public sealed class BuiltInFunction
    {
        public BuiltInFunction(string name, string signature, string description, bool needsParens = true)
        {
            Name = name;
            Signature = signature;
            Description = description;
            NeedsParens = needsParens;
        }

        public string Name { get; }
        public string Signature { get; }
        public string Description { get; }
        public bool NeedsParens { get; }

        /// <summary>For a table function: the columns it always returns (null when they depend on the arguments).</summary>
        public string[] Columns { get; set; }
    }

    /// <summary>Static T-SQL vocabulary: keywords, data types, built-in functions.</summary>
    public static class SqlVocabulary
    {
        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        /// <summary>Keywords offered by completion (reserved and common non-reserved).</summary>
        public static readonly string[] Keywords =
        {
            "ADD", "ALL", "ALTER", "AND", "ANY", "APPLY", "AS", "ASC", "AUTHORIZATION", "BACKUP", "BEGIN",
            "BETWEEN", "BREAK", "BY", "CASCADE", "CASE", "CATCH", "CHECK", "CHECKPOINT", "CLOSE", "CLUSTERED",
            "COLLATE", "COLUMN", "COMMIT", "COMPUTE", "CONSTRAINT", "CONTINUE", "CREATE", "CROSS", "CURRENT",
            "CURSOR", "DATABASE", "DEALLOCATE", "DECLARE", "DEFAULT", "DELETE", "DENY", "DESC", "DISTINCT",
            "DROP", "ELSE", "END", "EXCEPT", "EXEC", "EXECUTE", "EXISTS", "FETCH", "FOR", "FOREIGN", "FROM",
            "FULL", "FUNCTION", "GO", "GOTO", "GRANT", "GROUP", "HAVING", "IDENTITY", "IF", "IN", "INDEX",
            "INNER", "INSERT", "INTERSECT", "INTO", "IS", "JOIN", "KEY", "LEFT", "LIKE", "MERGE", "NOCOUNT",
            "NOLOCK", "NONCLUSTERED", "NOT", "NULL", "OF", "OFF", "OFFSET", "ON", "OPEN", "OPTION", "OR",
            "ORDER", "OUTER", "OUTPUT", "OVER", "PARTITION", "PERCENT", "PIVOT", "PRIMARY", "PRINT", "PROC",
            "PROCEDURE", "RAISERROR", "READONLY", "REFERENCES", "RETURN", "RETURNS", "REVOKE", "RIGHT",
            "ROLLBACK", "ROWS", "SCHEMA", "SELECT", "SET", "TABLE", "THEN", "THROW", "TIES", "TO", "TOP",
            "TRAN", "TRANSACTION", "TRIGGER", "TRUNCATE", "TRY", "UNION", "UNIQUE", "UNPIVOT", "UPDATE",
            "USE", "USING", "VALUES", "VIEW", "WAITFOR", "WHEN", "WHERE", "WHILE", "WITH", "XACT_ABORT",
        };

        public static readonly HashSet<string> DataTypes = new HashSet<string>(Ci)
        {
            "bigint", "binary", "bit", "char", "cursor", "date", "datetime", "datetime2", "datetimeoffset",
            "decimal", "float", "geography", "geometry", "hierarchyid", "image", "int", "money", "nchar",
            "ntext", "numeric", "nvarchar", "real", "rowversion", "smalldatetime", "smallint", "smallmoney",
            "sql_variant", "sysname", "table", "text", "time", "timestamp", "tinyint", "uniqueidentifier",
            "varbinary", "varchar", "xml", "json", "vector",
        };

        /// <summary>The functions written most often; suggested before keywords.</summary>
        public static readonly BuiltInFunction[] Functions =
        {
            new BuiltInFunction("ABS", "ABS(numeric_expression)", "Absolute value"),
            new BuiltInFunction("AVG", "AVG([ALL | DISTINCT] expression)", "Average of values"),
            new BuiltInFunction("CAST", "CAST(expression AS data_type)", "Convert to a data type"),
            new BuiltInFunction("CEILING", "CEILING(numeric_expression)", "Smallest integer >= value"),
            new BuiltInFunction("CHARINDEX", "CHARINDEX(find, search [, start])", "Position of a substring"),
            new BuiltInFunction("COALESCE", "COALESCE(expression [, ...n])", "First non-NULL argument"),
            new BuiltInFunction("CONCAT", "CONCAT(value1, value2 [, ...n])", "Concatenate strings"),
            new BuiltInFunction("CONCAT_WS", "CONCAT_WS(separator, value1, value2 [, ...n])", "Concatenate with separator"),
            new BuiltInFunction("CONVERT", "CONVERT(data_type, expression [, style])", "Convert with style"),
            new BuiltInFunction("COUNT", "COUNT({* | [ALL | DISTINCT] expression})", "Number of rows"),
            new BuiltInFunction("COUNT_BIG", "COUNT_BIG({* | [ALL | DISTINCT] expression})", "Number of rows (bigint)"),
            new BuiltInFunction("CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP", "Current date and time", false),
            new BuiltInFunction("DATEADD", "DATEADD(datepart, number, date)", "Add an interval to a date"),
            new BuiltInFunction("DATEDIFF", "DATEDIFF(datepart, startdate, enddate)", "Difference between dates"),
            new BuiltInFunction("DATEFROMPARTS", "DATEFROMPARTS(year, month, day)", "Build a date"),
            new BuiltInFunction("DATENAME", "DATENAME(datepart, date)", "Name of a date part"),
            new BuiltInFunction("DATEPART", "DATEPART(datepart, date)", "Integer date part"),
            new BuiltInFunction("DATETRUNC", "DATETRUNC(datepart, date)", "Truncate a date"),
            new BuiltInFunction("DAY", "DAY(date)", "Day of month"),
            new BuiltInFunction("DB_NAME", "DB_NAME([database_id])", "Database name"),
            new BuiltInFunction("DENSE_RANK", "DENSE_RANK() OVER (...)", "Rank without gaps"),
            new BuiltInFunction("EOMONTH", "EOMONTH(start_date [, month_to_add])", "Last day of month"),
            new BuiltInFunction("ERROR_MESSAGE", "ERROR_MESSAGE()", "Message of the caught error"),
            new BuiltInFunction("ERROR_NUMBER", "ERROR_NUMBER()", "Number of the caught error"),
            new BuiltInFunction("FIRST_VALUE", "FIRST_VALUE(expression) OVER (...)", "First value in window"),
            new BuiltInFunction("FLOOR", "FLOOR(numeric_expression)", "Largest integer <= value"),
            new BuiltInFunction("FORMAT", "FORMAT(value, format [, culture])", "Format a value"),
            new BuiltInFunction("GETDATE", "GETDATE()", "Current date and time"),
            new BuiltInFunction("GETUTCDATE", "GETUTCDATE()", "Current UTC date and time"),
            new BuiltInFunction("GREATEST", "GREATEST(expression1 [, ...n])", "Maximum of arguments"),
            new BuiltInFunction("IIF", "IIF(condition, true_value, false_value)", "Inline IF"),
            new BuiltInFunction("ISNULL", "ISNULL(check_expression, replacement)", "Replace NULL"),
            new BuiltInFunction("ISNUMERIC", "ISNUMERIC(expression)", "1 if numeric"),
            new BuiltInFunction("JSON_QUERY", "JSON_QUERY(expression [, path])", "Extract JSON object/array"),
            new BuiltInFunction("JSON_VALUE", "JSON_VALUE(expression, path)", "Extract JSON scalar"),
            new BuiltInFunction("LAG", "LAG(expression [, offset [, default]]) OVER (...)", "Previous row value"),
            new BuiltInFunction("LEAD", "LEAD(expression [, offset [, default]]) OVER (...)", "Next row value"),
            new BuiltInFunction("LEAST", "LEAST(expression1 [, ...n])", "Minimum of arguments"),
            new BuiltInFunction("LEFT", "LEFT(string, count)", "Leftmost characters"),
            new BuiltInFunction("LEN", "LEN(string)", "String length (no trailing spaces)"),
            new BuiltInFunction("LOWER", "LOWER(string)", "Lower case"),
            new BuiltInFunction("LTRIM", "LTRIM(string)", "Trim leading spaces"),
            new BuiltInFunction("MAX", "MAX(expression)", "Maximum value"),
            new BuiltInFunction("MIN", "MIN(expression)", "Minimum value"),
            new BuiltInFunction("MONTH", "MONTH(date)", "Month number"),
            new BuiltInFunction("NEWID", "NEWID()", "New uniqueidentifier"),
            new BuiltInFunction("NULLIF", "NULLIF(expression1, expression2)", "NULL if equal"),
            new BuiltInFunction("OBJECT_ID", "OBJECT_ID('name' [, 'type'])", "Object id"),
            new BuiltInFunction("OBJECT_NAME", "OBJECT_NAME(object_id [, database_id])", "Object name"),
            new BuiltInFunction("PATINDEX", "PATINDEX('%pattern%', expression)", "Position of a pattern"),
            new BuiltInFunction("RANK", "RANK() OVER (...)", "Rank with gaps"),
            new BuiltInFunction("REPLACE", "REPLACE(string, find, replacement)", "Replace substring"),
            new BuiltInFunction("REPLICATE", "REPLICATE(string, count)", "Repeat a string"),
            new BuiltInFunction("REVERSE", "REVERSE(string)", "Reverse a string"),
            new BuiltInFunction("RIGHT", "RIGHT(string, count)", "Rightmost characters"),
            new BuiltInFunction("ROUND", "ROUND(numeric, length [, function])", "Round a number"),
            new BuiltInFunction("ROW_NUMBER", "ROW_NUMBER() OVER ([PARTITION BY ...] ORDER BY ...)", "Sequential row number"),
            new BuiltInFunction("RTRIM", "RTRIM(string)", "Trim trailing spaces"),
            new BuiltInFunction("SCOPE_IDENTITY", "SCOPE_IDENTITY()", "Last identity in scope"),
            new BuiltInFunction("STRING_AGG", "STRING_AGG(expression, separator) [WITHIN GROUP (ORDER BY ...)]", "Aggregate strings"),
            new BuiltInFunction("STUFF", "STUFF(string, start, length, replace)", "Delete and insert"),
            new BuiltInFunction("SUBSTRING", "SUBSTRING(expression, start, length)", "Part of a string"),
            new BuiltInFunction("SUM", "SUM([ALL | DISTINCT] expression)", "Sum of values"),
            new BuiltInFunction("SYSDATETIME", "SYSDATETIME()", "Current datetime2"),
            new BuiltInFunction("TRIM", "TRIM([characters FROM] string)", "Trim both ends"),
            new BuiltInFunction("TRY_CAST", "TRY_CAST(expression AS data_type)", "Cast or NULL"),
            new BuiltInFunction("TRY_CONVERT", "TRY_CONVERT(data_type, expression [, style])", "Convert or NULL"),
            new BuiltInFunction("UPPER", "UPPER(string)", "Upper case"),
            new BuiltInFunction("YEAR", "YEAR(date)", "Year number"),
            new BuiltInFunction("@@ROWCOUNT", "@@ROWCOUNT", "Rows affected by last statement", false),
            new BuiltInFunction("@@ERROR", "@@ERROR", "Error number of last statement", false),
            new BuiltInFunction("@@IDENTITY", "@@IDENTITY", "Last inserted identity", false),
            new BuiltInFunction("@@TRANCOUNT", "@@TRANCOUNT", "Open transaction count", false),
            new BuiltInFunction("@@SPID", "@@SPID", "Session id", false),
            new BuiltInFunction("@@VERSION", "@@VERSION", "Server version", false),
        };

        /// <summary>
        /// The other scalar functions. Suggested after keywords, so "SE" still means SELECT rather than SERVERPROPERTY.
        /// </summary>
        public static readonly BuiltInFunction[] MoreFunctions =
        {
            new BuiltInFunction("ACOS", "ACOS(float)", "Arc cosine in radians"),
            new BuiltInFunction("APP_NAME", "APP_NAME()", "Application name of the session"),
            new BuiltInFunction("APPROX_COUNT_DISTINCT", "APPROX_COUNT_DISTINCT(expression)", "Approximate number of distinct values"),
            new BuiltInFunction("ASCII", "ASCII(string)", "ASCII code of the first character"),
            new BuiltInFunction("ASIN", "ASIN(float)", "Arc sine in radians"),
            new BuiltInFunction("ATAN", "ATAN(float)", "Arc tangent in radians"),
            new BuiltInFunction("ATN2", "ATN2(y, x)", "Angle of the point (x, y) in radians"),
            new BuiltInFunction("BINARY_CHECKSUM", "BINARY_CHECKSUM({* | expression [, ...n]})", "Binary checksum of a row or list"),
            new BuiltInFunction("CHAR", "CHAR(integer)", "Character of an ASCII code"),
            new BuiltInFunction("CHECKSUM", "CHECKSUM({* | expression [, ...n]})", "Hash of a row or list"),
            new BuiltInFunction("CHECKSUM_AGG", "CHECKSUM_AGG([ALL | DISTINCT] expression)", "Checksum of a group"),
            new BuiltInFunction("CHOOSE", "CHOOSE(index, value1 [, ...n])", "Value at a 1-based index"),
            new BuiltInFunction("COL_LENGTH", "COL_LENGTH('table', 'column')", "Defined length of a column in bytes"),
            new BuiltInFunction("COL_NAME", "COL_NAME(table_id, column_id)", "Column name"),
            new BuiltInFunction("COLUMNPROPERTY", "COLUMNPROPERTY(object_id, 'column', 'property')", "Property of a column or parameter"),
            new BuiltInFunction("COMPRESS", "COMPRESS(expression)", "GZIP-compress a value"),
            new BuiltInFunction("CONNECTIONPROPERTY", "CONNECTIONPROPERTY('property')", "Property of the current connection"),
            new BuiltInFunction("CONTEXT_INFO", "CONTEXT_INFO()", "Session context_info value"),
            new BuiltInFunction("COS", "COS(float)", "Cosine"),
            new BuiltInFunction("COT", "COT(float)", "Cotangent"),
            new BuiltInFunction("CUME_DIST", "CUME_DIST() OVER (...)", "Cumulative distribution"),
            new BuiltInFunction("CURRENT_TIMEZONE", "CURRENT_TIMEZONE()", "Time zone of the server"),
            new BuiltInFunction("CURRENT_TRANSACTION_ID", "CURRENT_TRANSACTION_ID()", "Id of the current transaction"),
            new BuiltInFunction("CURRENT_USER", "CURRENT_USER", "Name of the current user", false),
            new BuiltInFunction("CURSOR_STATUS", "CURSOR_STATUS('local' | 'global' | 'variable', 'cursor')", "State of a cursor"),
            new BuiltInFunction("DATABASE_PRINCIPAL_ID", "DATABASE_PRINCIPAL_ID(['principal'])", "Id of a database principal"),
            new BuiltInFunction("DATABASEPROPERTYEX", "DATABASEPROPERTYEX('database', 'property')", "Property of a database"),
            new BuiltInFunction("DATALENGTH", "DATALENGTH(expression)", "Size in bytes"),
            new BuiltInFunction("DATE_BUCKET", "DATE_BUCKET(datepart, number, date [, origin])", "Start of the date's bucket"),
            new BuiltInFunction("DATEDIFF_BIG", "DATEDIFF_BIG(datepart, startdate, enddate)", "Difference between dates (bigint)"),
            new BuiltInFunction("DATETIME2FROMPARTS", "DATETIME2FROMPARTS(year, month, day, hour, minute, seconds, fractions, precision)", "Build a datetime2"),
            new BuiltInFunction("DATETIMEFROMPARTS", "DATETIMEFROMPARTS(year, month, day, hour, minute, seconds, milliseconds)", "Build a datetime"),
            new BuiltInFunction("DATETIMEOFFSETFROMPARTS", "DATETIMEOFFSETFROMPARTS(year, month, day, hour, minute, seconds, fractions, hour_offset, minute_offset, precision)", "Build a datetimeoffset"),
            new BuiltInFunction("DB_ID", "DB_ID(['database'])", "Database id"),
            new BuiltInFunction("DECOMPRESS", "DECOMPRESS(expression)", "Decompress a GZIP value"),
            new BuiltInFunction("DEGREES", "DEGREES(numeric_expression)", "Radians to degrees"),
            new BuiltInFunction("DIFFERENCE", "DIFFERENCE(string1, string2)", "Similarity of two SOUNDEX values (0-4)"),
            new BuiltInFunction("ERROR_LINE", "ERROR_LINE()", "Line of the caught error"),
            new BuiltInFunction("ERROR_PROCEDURE", "ERROR_PROCEDURE()", "Procedure or trigger of the caught error"),
            new BuiltInFunction("ERROR_SEVERITY", "ERROR_SEVERITY()", "Severity of the caught error"),
            new BuiltInFunction("ERROR_STATE", "ERROR_STATE()", "State of the caught error"),
            new BuiltInFunction("EVENTDATA", "EVENTDATA()", "Event details in a DDL or logon trigger (xml)"),
            new BuiltInFunction("EXP", "EXP(float)", "e raised to a power"),
            new BuiltInFunction("FILE_ID", "FILE_ID('logical_name')", "Id of a database file"),
            new BuiltInFunction("FILE_NAME", "FILE_NAME(file_id)", "Logical name of a database file"),
            new BuiltInFunction("FILEGROUP_ID", "FILEGROUP_ID('filegroup')", "Filegroup id"),
            new BuiltInFunction("FILEGROUP_NAME", "FILEGROUP_NAME(filegroup_id)", "Filegroup name"),
            new BuiltInFunction("FILEPROPERTY", "FILEPROPERTY('logical_name', 'property')", "Property of a database file"),
            new BuiltInFunction("FORMATMESSAGE", "FORMATMESSAGE({msg_number | 'msg_string'} [, param [, ...n]])", "Build a message like RAISERROR does"),
            new BuiltInFunction("GET_FILESTREAM_TRANSACTION_CONTEXT", "GET_FILESTREAM_TRANSACTION_CONTEXT()", "Token of the FILESTREAM transaction"),
            new BuiltInFunction("GETANSINULL", "GETANSINULL(['database'])", "Default nullability of new columns"),
            new BuiltInFunction("GROUPING", "GROUPING(column)", "1 if the column is aggregated in this row"),
            new BuiltInFunction("GROUPING_ID", "GROUPING_ID(column [, ...n])", "Level of grouping"),
            new BuiltInFunction("HAS_DBACCESS", "HAS_DBACCESS('database')", "1 if the user can access the database"),
            new BuiltInFunction("HAS_PERMS_BY_NAME", "HAS_PERMS_BY_NAME(securable, securable_class, permission)", "1 if the user has the permission"),
            new BuiltInFunction("HASHBYTES", "HASHBYTES('SHA2_256' | 'SHA2_512' | ..., input)", "Hash of a value"),
            new BuiltInFunction("HOST_ID", "HOST_ID()", "Workstation id"),
            new BuiltInFunction("HOST_NAME", "HOST_NAME()", "Workstation name"),
            new BuiltInFunction("IDENT_CURRENT", "IDENT_CURRENT('table')", "Last identity of a table, any session"),
            new BuiltInFunction("IDENT_INCR", "IDENT_INCR('table')", "Identity increment"),
            new BuiltInFunction("IDENT_SEED", "IDENT_SEED('table')", "Identity seed"),
            new BuiltInFunction("INDEX_COL", "INDEX_COL('table', index_id, key_id)", "Name of an index key column"),
            new BuiltInFunction("INDEXKEY_PROPERTY", "INDEXKEY_PROPERTY(object_id, index_id, key_id, 'property')", "Property of an index key"),
            new BuiltInFunction("INDEXPROPERTY", "INDEXPROPERTY(object_id, 'index', 'property')", "Property of an index"),
            new BuiltInFunction("IS_MEMBER", "IS_MEMBER('group' | 'role')", "1 if the user is in the role or group"),
            new BuiltInFunction("IS_ROLEMEMBER", "IS_ROLEMEMBER('role' [, 'principal'])", "1 if in the database role"),
            new BuiltInFunction("IS_SRVROLEMEMBER", "IS_SRVROLEMEMBER('role' [, 'login'])", "1 if in the server role"),
            new BuiltInFunction("ISDATE", "ISDATE(expression)", "1 if a valid date"),
            new BuiltInFunction("ISJSON", "ISJSON(expression [, json_type])", "1 if valid JSON"),
            new BuiltInFunction("JSON_ARRAY", "JSON_ARRAY(value [, ...n] [NULL ON NULL | ABSENT ON NULL])", "Build a JSON array"),
            new BuiltInFunction("JSON_ARRAYAGG", "JSON_ARRAYAGG(value [ORDER BY ...])", "Aggregate rows to a JSON array"),
            new BuiltInFunction("JSON_MODIFY", "JSON_MODIFY(expression, path, new_value)", "Change a JSON property"),
            new BuiltInFunction("JSON_OBJECT", "JSON_OBJECT(key: value [, ...n])", "Build a JSON object"),
            new BuiltInFunction("JSON_OBJECTAGG", "JSON_OBJECTAGG(key: value)", "Aggregate rows to a JSON object"),
            new BuiltInFunction("JSON_PATH_EXISTS", "JSON_PATH_EXISTS(expression, path)", "1 if the JSON path exists"),
            new BuiltInFunction("LAST_VALUE", "LAST_VALUE(expression) OVER (...)", "Last value in window"),
            new BuiltInFunction("LOG", "LOG(float [, base])", "Logarithm (natural by default)"),
            new BuiltInFunction("LOG10", "LOG10(float)", "Base-10 logarithm"),
            new BuiltInFunction("MIN_ACTIVE_ROWVERSION", "MIN_ACTIVE_ROWVERSION()", "Lowest active rowversion"),
            new BuiltInFunction("NCHAR", "NCHAR(integer)", "Unicode character of a code"),
            new BuiltInFunction("NEWSEQUENTIALID", "NEWSEQUENTIALID()", "Sequential uniqueidentifier (DEFAULT constraints only)"),
            new BuiltInFunction("NTILE", "NTILE(buckets) OVER (...)", "Bucket number"),
            new BuiltInFunction("OBJECT_DEFINITION", "OBJECT_DEFINITION(object_id)", "Source text of a module"),
            new BuiltInFunction("OBJECT_SCHEMA_NAME", "OBJECT_SCHEMA_NAME(object_id [, database_id])", "Schema name of an object"),
            new BuiltInFunction("OBJECTPROPERTY", "OBJECTPROPERTY(object_id, 'property')", "Property of an object"),
            new BuiltInFunction("OBJECTPROPERTYEX", "OBJECTPROPERTYEX(object_id, 'property')", "Property of an object (sql_variant)"),
            new BuiltInFunction("ORIGINAL_DB_NAME", "ORIGINAL_DB_NAME()", "Database named in the connection string"),
            new BuiltInFunction("ORIGINAL_LOGIN", "ORIGINAL_LOGIN()", "Login that first connected"),
            new BuiltInFunction("PARSE", "PARSE(string AS data_type [USING culture])", "Parse a string"),
            new BuiltInFunction("PARSENAME", "PARSENAME('object_name', part)", "Part of a four-part name (1 = object)"),
            new BuiltInFunction("PERCENT_RANK", "PERCENT_RANK() OVER (...)", "Relative rank"),
            new BuiltInFunction("PERCENTILE_CONT", "PERCENTILE_CONT(number) WITHIN GROUP (ORDER BY ...) OVER (...)", "Interpolated percentile"),
            new BuiltInFunction("PERCENTILE_DISC", "PERCENTILE_DISC(number) WITHIN GROUP (ORDER BY ...) OVER (...)", "Percentile from existing values"),
            new BuiltInFunction("PI", "PI()", "The constant pi"),
            new BuiltInFunction("POWER", "POWER(numeric_expression, power)", "Raise to a power"),
            new BuiltInFunction("PWDCOMPARE", "PWDCOMPARE('password', password_hash)", "1 if the password matches the hash"),
            new BuiltInFunction("PWDENCRYPT", "PWDENCRYPT('password')", "Password hash"),
            new BuiltInFunction("QUOTENAME", "QUOTENAME(string [, quote_character])", "Delimited identifier"),
            new BuiltInFunction("RADIANS", "RADIANS(numeric_expression)", "Degrees to radians"),
            new BuiltInFunction("RAND", "RAND([seed])", "Random float from 0 to 1"),
            new BuiltInFunction("ROWCOUNT_BIG", "ROWCOUNT_BIG()", "Rows affected by last statement (bigint)"),
            new BuiltInFunction("SCHEMA_ID", "SCHEMA_ID(['schema'])", "Schema id"),
            new BuiltInFunction("SCHEMA_NAME", "SCHEMA_NAME([schema_id])", "Schema name"),
            new BuiltInFunction("SERVERPROPERTY", "SERVERPROPERTY('property')", "Property of the instance (Edition, ProductVersion, ...)"),
            new BuiltInFunction("SESSION_CONTEXT", "SESSION_CONTEXT(N'key')", "Value set by sp_set_session_context"),
            new BuiltInFunction("SESSION_USER", "SESSION_USER", "Name of the session's user", false),
            new BuiltInFunction("SESSIONPROPERTY", "SESSIONPROPERTY('option')", "SET option of the session"),
            new BuiltInFunction("SIGN", "SIGN(numeric_expression)", "-1, 0 or 1"),
            new BuiltInFunction("SIN", "SIN(float)", "Sine"),
            new BuiltInFunction("SMALLDATETIMEFROMPARTS", "SMALLDATETIMEFROMPARTS(year, month, day, hour, minute)", "Build a smalldatetime"),
            new BuiltInFunction("SOUNDEX", "SOUNDEX(string)", "Phonetic code"),
            new BuiltInFunction("SPACE", "SPACE(count)", "String of spaces"),
            new BuiltInFunction("SQL_VARIANT_PROPERTY", "SQL_VARIANT_PROPERTY(expression, 'property')", "Base type and other properties of a value"),
            new BuiltInFunction("SQRT", "SQRT(float)", "Square root"),
            new BuiltInFunction("SQUARE", "SQUARE(float)", "Square"),
            new BuiltInFunction("STATS_DATE", "STATS_DATE(object_id, stats_id)", "Last update of statistics"),
            new BuiltInFunction("STDEV", "STDEV([ALL | DISTINCT] expression)", "Standard deviation (sample)"),
            new BuiltInFunction("STDEVP", "STDEVP([ALL | DISTINCT] expression)", "Standard deviation (population)"),
            new BuiltInFunction("STR", "STR(float [, length [, decimals]])", "Number to string"),
            new BuiltInFunction("STRING_ESCAPE", "STRING_ESCAPE(text, 'json')", "Escape special characters"),
            new BuiltInFunction("SUSER_ID", "SUSER_ID(['login'])", "Login id"),
            new BuiltInFunction("SUSER_NAME", "SUSER_NAME([server_user_id])", "Login name"),
            new BuiltInFunction("SUSER_SID", "SUSER_SID(['login'])", "Login SID"),
            new BuiltInFunction("SUSER_SNAME", "SUSER_SNAME([server_user_sid])", "Login name of a SID"),
            new BuiltInFunction("SWITCHOFFSET", "SWITCHOFFSET(datetimeoffset, time_zone_offset)", "Change the time zone offset"),
            new BuiltInFunction("SYSDATETIMEOFFSET", "SYSDATETIMEOFFSET()", "Current datetimeoffset"),
            new BuiltInFunction("SYSTEM_USER", "SYSTEM_USER", "Login name", false),
            new BuiltInFunction("SYSUTCDATETIME", "SYSUTCDATETIME()", "Current UTC datetime2"),
            new BuiltInFunction("TAN", "TAN(float)", "Tangent"),
            new BuiltInFunction("TEXTPTR", "TEXTPTR(column)", "Pointer to a text/image value"),
            new BuiltInFunction("TIMEFROMPARTS", "TIMEFROMPARTS(hour, minute, seconds, fractions, precision)", "Build a time"),
            new BuiltInFunction("TODATETIMEOFFSET", "TODATETIMEOFFSET(datetime, time_zone_offset)", "Add a time zone offset"),
            new BuiltInFunction("TRANSLATE", "TRANSLATE(string, characters, translations)", "Replace characters one by one"),
            new BuiltInFunction("TRIGGER_NESTLEVEL", "TRIGGER_NESTLEVEL([object_id [, 'type' [, 'category']]])", "Nesting level of triggers"),
            new BuiltInFunction("TRY_PARSE", "TRY_PARSE(string AS data_type [USING culture])", "Parse or NULL"),
            new BuiltInFunction("TYPE_ID", "TYPE_ID('type')", "Data type id"),
            new BuiltInFunction("TYPE_NAME", "TYPE_NAME(type_id)", "Data type name"),
            new BuiltInFunction("TYPEPROPERTY", "TYPEPROPERTY('type', 'property')", "Property of a data type"),
            new BuiltInFunction("UNICODE", "UNICODE(string)", "Unicode code of the first character"),
            new BuiltInFunction("USER_ID", "USER_ID(['user'])", "User id"),
            new BuiltInFunction("USER_NAME", "USER_NAME([user_id])", "User name"),
            new BuiltInFunction("VAR", "VAR([ALL | DISTINCT] expression)", "Variance (sample)"),
            new BuiltInFunction("VARP", "VARP([ALL | DISTINCT] expression)", "Variance (population)"),
            new BuiltInFunction("XACT_STATE", "XACT_STATE()", "1 active, 0 none, -1 uncommittable transaction"),
            new BuiltInFunction("@@CONNECTIONS", "@@CONNECTIONS", "Connection attempts since startup", false),
            new BuiltInFunction("@@CURSOR_ROWS", "@@CURSOR_ROWS", "Rows in the last opened cursor", false),
            new BuiltInFunction("@@DATEFIRST", "@@DATEFIRST", "First day of the week", false),
            new BuiltInFunction("@@DBTS", "@@DBTS", "Last used rowversion of the database", false),
            new BuiltInFunction("@@FETCH_STATUS", "@@FETCH_STATUS", "0 if the last FETCH succeeded", false),
            new BuiltInFunction("@@LANGID", "@@LANGID", "Language id of the session", false),
            new BuiltInFunction("@@LANGUAGE", "@@LANGUAGE", "Language of the session", false),
            new BuiltInFunction("@@LOCK_TIMEOUT", "@@LOCK_TIMEOUT", "Lock timeout in ms (-1 = none)", false),
            new BuiltInFunction("@@MAX_CONNECTIONS", "@@MAX_CONNECTIONS", "Maximum user connections", false),
            new BuiltInFunction("@@MAX_PRECISION", "@@MAX_PRECISION", "Maximum precision of decimal", false),
            new BuiltInFunction("@@NESTLEVEL", "@@NESTLEVEL", "Nesting level of the procedure", false),
            new BuiltInFunction("@@OPTIONS", "@@OPTIONS", "SET options as a bit mask", false),
            new BuiltInFunction("@@PROCID", "@@PROCID", "Object id of the current module", false),
            new BuiltInFunction("@@SERVERNAME", "@@SERVERNAME", "Server name", false),
            new BuiltInFunction("@@SERVICENAME", "@@SERVICENAME", "Instance name", false),
            new BuiltInFunction("@@TEXTSIZE", "@@TEXTSIZE", "TEXTSIZE of the session", false),
        };

        /// <summary>Built-in functions used as a table source (FROM / JOIN / APPLY).</summary>
        public static readonly BuiltInFunction[] TableFunctions =
        {
            new BuiltInFunction("CHANGETABLE", "CHANGETABLE({CHANGES table, last_sync_version | VERSION table, (key), (value)}) AS alias", "Change tracking rows"),
            new BuiltInFunction("CONTAINSTABLE", "CONTAINSTABLE(table, {column | (columns) | *}, 'condition' [, top_n])", "Full-text matches with rank") { Columns = new[] { "KEY", "RANK" } },
            new BuiltInFunction("FREETEXTTABLE", "FREETEXTTABLE(table, {column | (columns) | *}, 'text' [, top_n])", "Full-text matches by meaning") { Columns = new[] { "KEY", "RANK" } },
            new BuiltInFunction("GENERATE_SERIES", "GENERATE_SERIES(start, stop [, step])", "Series of numbers (SQL Server 2022+)") { Columns = new[] { "value" } },
            new BuiltInFunction("OPENDATASOURCE", "OPENDATASOURCE('provider', 'connection_string').database.schema.object", "Ad hoc remote object"),
            new BuiltInFunction("OPENJSON", "OPENJSON(json [, path]) [WITH (...)]", "Rowset from JSON") { Columns = new[] { "key", "value", "type" } },
            new BuiltInFunction("OPENQUERY", "OPENQUERY(linked_server, 'query')", "Pass-through query on a linked server"),
            new BuiltInFunction("OPENROWSET", "OPENROWSET({BULK 'file', ... | 'provider', 'connection', 'query'})", "Rows from a file or remote source"),
            new BuiltInFunction("OPENXML", "OPENXML(document_handle, row_pattern [, flags]) [WITH (...)]", "Rowset from XML"),
            new BuiltInFunction("STRING_SPLIT", "STRING_SPLIT(string, separator [, enable_ordinal])", "Split a string") { Columns = new[] { "value" } },
        };

        public static BuiltInFunction FindFunction(string name) =>
            Functions.Concat(MoreFunctions).Concat(TableFunctions).FirstOrDefault(f => Ci.Equals(f.Name, name));

        public static BuiltInFunction FindTableFunction(string name) => TableFunctions.FirstOrDefault(f => Ci.Equals(f.Name, name));

        /// <summary>Names the formatter cases as functions before "(". Not CHAR and NCHAR: "char(10)" is nearly always the type.</summary>
        public static readonly HashSet<string> FunctionNames = BuildFunctionNames();

        /// <summary>Clause keywords that begin a new line when formatting.</summary>
        public static readonly HashSet<string> ClauseStarters = new HashSet<string>(Ci)
        {
            "SELECT", "FROM", "WHERE", "GROUP", "HAVING", "ORDER", "UNION", "EXCEPT", "INTERSECT",
            "INSERT", "UPDATE", "DELETE", "SET", "VALUES", "OUTPUT", "OPTION", "MERGE", "USING", "WHEN",
            "INTO", "OFFSET", "FETCH", "WINDOW",
        };

        /// <summary>Statement-starting keywords used to find the current statement.</summary>
        public static readonly HashSet<string> StatementStarters = new HashSet<string>(Ci)
        {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "DECLARE", "SET", "IF", "WHILE", "BEGIN", "END",
            "EXEC", "EXECUTE", "CREATE", "ALTER", "DROP", "TRUNCATE", "USE", "PRINT", "RETURN", "WITH",
            "GRANT", "REVOKE", "DENY", "THROW", "RAISERROR", "COMMIT", "ROLLBACK", "OPEN", "CLOSE", "FETCH",
            "DEALLOCATE", "GOTO", "BREAK", "CONTINUE", "WAITFOR", "BACKUP", "RESTORE", "DBCC", "CHECKPOINT",
        };

        public static bool IsDataType(string word) => DataTypes.Contains(word);

        /// <summary>
        /// True for every word the lexer reads as a keyword and for SQL Server's documented reserved words: what
        /// cannot be a name without brackets.
        /// </summary>
        public static bool IsReservedWord(string word) => word != null && LexerKeywords.Value.Contains(word);

        /// <summary>
        /// Builds the reserved-word set now instead of at the first word that asks: it costs some tens of
        /// milliseconds when it is the process's first use of the lexer. Safe from any thread, and to call twice;
        /// meant for a background thread at start-up.
        /// </summary>
        public static void Warm() => IsReservedWord("SELECT");

        /// <summary>
        /// The words the lexer reads as keywords, asked of the lexer itself, once: completion quotes thousands of
        /// names per list and the editor colours every word it draws, so lexing each would be felt. Every keyword token type is named after its word
        /// (CurrentUser is CURRENT_USER), so the type names, with and without the underscores, are the candidates;
        /// those that come back as keyword tokens are the set, together with the documented reserved words.
        /// </summary>
        private static readonly Lazy<HashSet<string>> LexerKeywords = new Lazy<HashSet<string>>(() =>
        {
            var candidates = new List<string>();
            foreach (var type in Enum.GetNames(typeof(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType)))
            {
                candidates.Add(type);
                var split = new StringBuilder();
                for (var i = 0; i < type.Length; i++)
                {
                    if (i > 0 && char.IsUpper(type[i]) && char.IsLower(type[i - 1])) split.Append('_');
                    split.Append(type[i]);
                }
                if (split.Length != type.Length) candidates.Add(split.ToString());
            }
            var words = new HashSet<string>(DocumentedReservedWords.Split(' '), Ci) { "GO" };
            foreach (var token in Lexing.SqlLexer.Tokenize(string.Join("\n ", candidates)))
                if (token.Kind == Lexing.TokenKind.Keyword || token.Kind == Lexing.TokenKind.Go) words.Add(token.Text);
            return words;
        });

        /// <summary>SQL Server's documented reserved keywords: a few of them this lexer reads as identifiers.</summary>
        private const string DocumentedReservedWords =
            "ADD ALL ALTER AND ANY AS ASC AUTHORIZATION BACKUP BEGIN BETWEEN BREAK BROWSE BULK BY CASCADE CASE CHECK " +
            "CHECKPOINT CLOSE CLUSTERED COALESCE COLLATE COLUMN COMMIT COMPUTE CONSTRAINT CONTAINS CONTAINSTABLE CONTINUE " +
            "CONVERT CREATE CROSS CURRENT CURRENT_DATE CURRENT_TIME CURRENT_TIMESTAMP CURRENT_USER CURSOR DATABASE DBCC " +
            "DEALLOCATE DECLARE DEFAULT DELETE DENY DESC DISK DISTINCT DISTRIBUTED DOUBLE DROP DUMP ELSE END ERRLVL ESCAPE " +
            "EXCEPT EXEC EXECUTE EXISTS EXIT EXTERNAL FETCH FILE FILLFACTOR FOR FOREIGN FREETEXT FREETEXTTABLE FROM FULL " +
            "FUNCTION GOTO GRANT GROUP HAVING HOLDLOCK IDENTITY IDENTITY_INSERT IDENTITYCOL IF IN INDEX INNER INSERT " +
            "INTERSECT INTO IS JOIN KEY KILL LEFT LIKE LINENO LOAD MERGE NATIONAL NOCHECK NONCLUSTERED NOT NULL NULLIF OF " +
            "OFF OFFSETS ON OPEN OPENDATASOURCE OPENQUERY OPENROWSET OPENXML OPTION OR ORDER OUTER OVER PERCENT PIVOT PLAN " +
            "PRECISION PRIMARY PRINT PROC PROCEDURE PUBLIC RAISERROR READ READTEXT RECONFIGURE REFERENCES REPLICATION " +
            "RESTORE RESTRICT RETURN REVERT REVOKE RIGHT ROLLBACK ROWCOUNT ROWGUIDCOL RULE SAVE SCHEMA SECURITYAUDIT SELECT " +
            "SEMANTICKEYPHRASETABLE SEMANTICSIMILARITYDETAILSTABLE SEMANTICSIMILARITYTABLE SESSION_USER SET SETUSER " +
            "SHUTDOWN SOME STATISTICS SYSTEM_USER TABLE TABLESAMPLE TEXTSIZE THEN TO TOP TRAN TRANSACTION TRIGGER TRUNCATE " +
            "TRY_CONVERT TSEQUAL UNION UNIQUE UNPIVOT UPDATE UPDATETEXT USE USER VALUES VARYING VIEW WAITFOR WHEN WHERE " +
            "WHILE WITH WITHIN WRITETEXT";

        private static HashSet<string> BuildFunctionNames()
        {
            var set = new HashSet<string>(Ci);
            foreach (var f in Functions.Concat(MoreFunctions).Concat(TableFunctions)) set.Add(f.Name);
            set.ExceptWith(DataTypes);
            return set;
        }
    }
}
