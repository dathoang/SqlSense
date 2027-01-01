using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SqlSense.Core.Completion;
using SqlSense.Core.Language;
using SqlSense.Core.Schema;

namespace SqlSense.Core.Scripting
{
    /// <summary>
    /// Scripts written from the metadata the suggestions hold (<see cref="DatabaseSchema"/>): nothing is read from
    /// the server. Each returns null when it doesn't apply to the object's kind. What the metadata lacks is said in
    /// a comment and never guessed into a statement: every script is valid T-SQL as it stands.
    /// </summary>
    public static class ObjectScripts
    {
        private const string Indent = "    ";
        private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

        // ------------------------------------------------------------------ names

        /// <summary>schema.name, bracketed only where needed: what one would type.</summary>
        public static string NameOf(DbObject obj) => Quote(obj.Schema) + "." + Quote(obj.Name);

        /// <summary>A name as an identifier, bracketed only when it has to be.</summary>
        public static string Quote(string name)
        {
            if (string.IsNullOrEmpty(name)) return "[]";
            // CompletionEngine.Quote leaves @x and #x alone (variables, temporary tables); as the name of a column
            // or an object in a script, @x would be read as a variable.
            return name[0] == '@' || name[0] == '#' ? Bracket(name) : CompletionEngine.Quote(name);
        }

        /// <summary>A name in brackets, always.</summary>
        public static string Bracket(string name) => "[" + (name ?? "").Replace("]", "]]") + "]";

        private static string Bracketed(DbObject obj) => Bracket(obj.Schema) + "." + Bracket(obj.Name);

        /// <summary>Text for a -- comment: a name with a line break in it must not end the comment.</summary>
        private static string Plain(string text) => (text ?? "").Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>
        /// A column's or parameter's type as written in a declaration: a built-in type as the metadata has it
        /// (nvarchar(100)), any other in brackets, with its schema when the metadata has that: a user-defined
        /// type can be called Key or [my type], and lives in a schema.
        /// </summary>
        private static string TypeOf(string dataType, string typeSchema)
        {
            var type = (dataType ?? "").Trim();
            if (type.Length == 0) return "sql_variant";
            if (!string.IsNullOrEmpty(typeSchema)) return Bracket(typeSchema) + "." + Bracket(type);
            return IsBuiltIn(type) ? type : Bracket(type);
        }

        private static bool IsBuiltIn(string type)
        {
            var paren = type.IndexOf('(');
            var word = paren > 0 && type.EndsWith(")", StringComparison.Ordinal) ? type.Substring(0, paren) : type;
            return SqlVocabulary.DataTypes.Contains(word) && !Ci.Equals(word, "table");
        }

        /// <summary>A vector column whose dimensions the metadata doesn't have can't be declared.</summary>
        private static bool LacksDimensions(DbColumn column) =>
            string.IsNullOrEmpty(column.TypeSchema) && Ci.Equals((column.DataType ?? "").Trim(), "vector");

        /// <summary>The built-in type: a user-defined type of that name (it has a schema) is written like any other column.</summary>
        private static bool IsRowVersion(DbColumn column) =>
            string.IsNullOrEmpty(column.TypeSchema) && (Ci.Equals(column.DataType, "timestamp") || Ci.Equals(column.DataType, "rowversion"));

        /// <summary>
        /// Columns an INSERT or UPDATE can give a value: not identity, computed, rowversion or GENERATED ALWAYS,
        /// and not hidden ones, which are the server's own.
        /// </summary>
        private static List<DbColumn> Writable(DbObject table) =>
            table.Columns.Where(c => !c.IsIdentity && !c.IsComputed && !IsRowVersion(c) && !c.IsGeneratedAlways && !c.IsHidden)
                .OrderBy(c => c.Ordinal).ToList();

        private static DbIndex PrimaryKey(DbObject table) =>
            table.Indexes.FirstOrDefault(i => i.IsPrimaryKey && i.KeyColumns.Count > 0);

        private static string Describe(DbColumn column) =>
            Plain(column.DataType) + (column.Nullable ? ", null" : ", not null");

        // ------------------------------------------------------------------ CREATE TABLE

        /// <summary>
        /// CREATE TABLE with the primary key, then the indexes and foreign keys, from what the metadata holds.
        /// The header comment names what it doesn't hold; a part that can't be written correctly (a computed
        /// column, an index on one, an XML index) becomes a comment line instead of a wrong statement.
        /// </summary>
        public static string CreateTable(DbObject table, DatabaseSchema schema)
        {
            if (table == null || table.Kind != DbObjectKind.Table) return null;
            var name = Bracketed(table);
            var sb = new StringBuilder();
            sb.Append("-- ").Append(Plain(name)).Append(" from the metadata SqlSense holds, not the server's own script. Not included:\n");
            sb.Append("-- column defaults, check constraints, computed column expressions, collations, identity seed and\n");
            sb.Append("-- increment (1, 1 is assumed), index sort order, filters and options, unique constraints (written as\n");
            sb.Append("-- unique indexes), foreign key ON DELETE / ON UPDATE actions (and a disabled or NOCHECK key is written\n");
            sb.Append("-- as enabled), sparse columns and column sets, temporal and ledger features (GENERATED ALWAYS, PERIOD,\n");
            sb.Append("-- versioning), memory-optimized, external and graph tables, partitioning, triggers, permissions and\n");
            sb.Append("-- storage options. A vector column's dimensions assume 4-byte floats.\n");

            var columns = table.Columns.OrderBy(c => c.Ordinal).ToList();
            var real = new HashSet<string>(columns.Where(c => !c.IsComputed && !LacksDimensions(c)).Select(c => c.Name), Ci);
            if (real.Count == 0)
            {
                sb.Append("-- ").Append(Plain(name)).Append(columns.Count == 0
                    ? " has no columns in the metadata: nothing to script.\n"
                    : " has no column in the metadata that can be written out: nothing to script.\n");
                return sb.ToString();
            }

            // Definitions take a comma between them; comment lines stand between without one.
            var lines = new List<KeyValuePair<string, bool>>();
            foreach (var column in columns)
            {
                if (column.IsComputed)
                {
                    lines.Add(Comment($"{Bracket(column.Name)} is a computed column ({column.DataType}): its expression is not in the metadata."));
                    continue;
                }
                if (LacksDimensions(column))
                {
                    lines.Add(Comment($"{Bracket(column.Name)} is a vector column: its dimensions are not in the metadata."));
                    continue;
                }
                lines.Add(Definition(Bracket(column.Name) + " " + TypeOf(column.DataType, column.TypeSchema)
                                     + (column.IsIdentity ? " IDENTITY(1, 1)" : "")
                                     + (column.Nullable && !column.IsIdentity ? " NULL" : " NOT NULL")));
            }

            foreach (var key in table.Indexes.Where(i => i.IsPrimaryKey))
            {
                var type = (key.TypeDescription ?? "").Trim().ToUpperInvariant();
                if (key.KeyColumns.Count > 0 && key.KeyColumns.All(real.Contains) && (type == "CLUSTERED" || type == "NONCLUSTERED"))
                    lines.Add(Definition($"CONSTRAINT {Bracket(key.Name)} PRIMARY KEY {type} ({Columns(key.KeyColumns)})"));
                else
                    lines.Add(Comment($"Primary key {Bracket(key.Name)} ({key.Describe()}) is not scripted."));
            }

            sb.Append("CREATE TABLE ").Append(name).Append("\n(\n");
            var last = lines.FindLastIndex(l => l.Value);
            for (var i = 0; i < lines.Count; i++)
            {
                sb.Append(Indent);
                if (lines[i].Value) sb.Append(lines[i].Key).Append(i < last ? "," : "");
                else sb.Append("-- ").Append(Plain(lines[i].Key));
                sb.Append('\n');
            }
            sb.Append(");\n");

            var indexes = table.Indexes.Where(i => !i.IsPrimaryKey).ToList();
            if (indexes.Count > 0) sb.Append('\n');
            foreach (var index in indexes)
            {
                var statement = CreateIndex(index, name, real);
                if (statement == null)
                {
                    sb.Append("-- Index ").Append(Plain(Bracket(index.Name))).Append(" (").Append(Plain(index.Describe())).Append(") is not scripted.\n");
                    continue;
                }
                sb.Append(statement).Append('\n');
                if (index.IsDisabled) sb.Append("ALTER INDEX ").Append(Bracket(index.Name)).Append(" ON ").Append(name).Append(" DISABLE;\n");
            }

            var keys = schema == null
                ? new List<DbForeignKey>()
                : schema.ForeignKeys.Where(k => Ci.Equals(k.FromSchema, table.Schema) && Ci.Equals(k.FromTable, table.Name)).ToList();
            if (keys.Count > 0) sb.Append('\n');
            foreach (var key in keys)
            {
                var complete = key.FromColumns != null && key.ToColumns != null && key.FromColumns.Count > 0
                               && key.FromColumns.Count == key.ToColumns.Count && key.FromColumns.All(real.Contains);
                if (!complete)
                {
                    sb.Append("-- Foreign key ").Append(Plain(Bracket(key.Name))).Append(" to ")
                        .Append(Plain(Bracket(key.ToSchema) + "." + Bracket(key.ToTable))).Append(" is not scripted.\n");
                    continue;
                }
                sb.Append("ALTER TABLE ").Append(name).Append(" ADD CONSTRAINT ").Append(Bracket(key.Name))
                    .Append(" FOREIGN KEY (").Append(Columns(key.FromColumns)).Append(")\n")
                    .Append(Indent).Append("REFERENCES ").Append(Bracket(key.ToSchema)).Append('.').Append(Bracket(key.ToTable))
                    .Append(" (").Append(Columns(key.ToColumns)).Append(");\n");
            }
            return sb.ToString();
        }

        private static KeyValuePair<string, bool> Definition(string text) => new KeyValuePair<string, bool>(text, true);
        private static KeyValuePair<string, bool> Comment(string text) => new KeyValuePair<string, bool>(text, false);
        private static string Columns(IEnumerable<string> names) => string.Join(", ", names.Select(Bracket));

        /// <summary>CREATE INDEX for a rowstore or columnstore index; null for what the metadata can't describe.</summary>
        private static string CreateIndex(DbIndex index, string table, HashSet<string> real)
        {
            if (string.IsNullOrEmpty(index.Name)) return null;
            if (!index.KeyColumns.All(real.Contains) || !index.IncludedColumns.All(real.Contains)) return null;
            var head = " INDEX " + Bracket(index.Name) + " ON " + table;
            switch ((index.TypeDescription ?? "").Trim().ToUpperInvariant())
            {
                case "CLUSTERED":
                case "NONCLUSTERED":
                    if (index.KeyColumns.Count == 0) return null;
                    var clustered = Ci.Equals(index.TypeDescription.Trim(), "CLUSTERED");
                    // A clustered index has no INCLUDE; the metadata shouldn't list any, and none is written.
                    return "CREATE " + (index.IsUnique ? "UNIQUE " : "") + (clustered ? "CLUSTERED" : "NONCLUSTERED") + head
                           + " (" + Columns(index.KeyColumns) + ")"
                           + (!clustered && index.IncludedColumns.Count > 0 ? " INCLUDE (" + Columns(index.IncludedColumns) + ")" : "") + ";";
                case "CLUSTERED COLUMNSTORE":
                    return "CREATE CLUSTERED COLUMNSTORE" + head + ";";
                case "NONCLUSTERED COLUMNSTORE":
                    // Its columns come from the catalog as included columns.
                    var columns = index.KeyColumns.Concat(index.IncludedColumns).Distinct(Ci).ToList();
                    return columns.Count == 0 ? null : "CREATE NONCLUSTERED COLUMNSTORE" + head + " (" + Columns(columns) + ");";
                default:
                    return null; // XML, spatial, hash …
            }
        }

        // ------------------------------------------------------------------ procedures and functions

        /// <summary>
        /// EXEC with one parameter per line and its type as a comment. An OUTPUT parameter can't take a constant
        /// and a table-valued one can't take NULL, so those get a declared variable.
        /// </summary>
        public static string Execute(DbObject procedure, DatabaseSchema schema)
        {
            if (procedure == null || procedure.Kind != DbObjectKind.Procedure) return null;
            var parameters = Parameters(procedure);
            var sb = new StringBuilder();
            var declared = Declare(sb, parameters, schema, outputs: true);
            sb.Append("EXEC ").Append(NameOf(procedure));
            if (parameters.Count == 0) return sb.Append(";\n").ToString();
            sb.Append('\n');
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var value = declared.Contains(p.Name) ? p.Name : "NULL";
                sb.Append(Indent).Append(p.Name).Append(" = ").Append(value).Append(p.IsOutput ? " OUTPUT" : "")
                    .Append(i < parameters.Count - 1 ? "," : ";").Append(" -- ").Append(Describe(p)).Append('\n');
            }
            var results = parameters.Where(p => p.IsOutput && !IsCursor(p)).ToList();
            if (results.Count > 0)
                sb.Append("\nSELECT ").Append(string.Join(", ", results.Select(p => p.Name + " AS " + Bracket(p.Name.TrimStart('@'))))).Append(";\n");
            return sb.ToString();
        }

        /// <summary>SELECT * FROM a table-valued function, or SELECT of a scalar function's value; NULL for each argument.</summary>
        public static string SelectFunction(DbObject function, DatabaseSchema schema)
        {
            if (function == null || (function.Kind != DbObjectKind.TableFunction && function.Kind != DbObjectKind.ScalarFunction)) return null;
            var parameters = Parameters(function);
            var sb = new StringBuilder();
            var declared = Declare(sb, parameters, schema, outputs: false);
            sb.Append(function.Kind == DbObjectKind.TableFunction ? "SELECT *\nFROM " : "SELECT ").Append(NameOf(function)).Append('(');
            if (parameters.Count > 0) sb.Append('\n');
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                sb.Append(Indent).Append(declared.Contains(p.Name) ? p.Name : "NULL").Append(i < parameters.Count - 1 ? "," : "")
                    .Append(" -- ").Append(Plain(p.Name)).Append(' ').Append(Describe(p)).Append('\n');
            }
            return sb.Append(");\n").ToString();
        }

        private static List<DbParameter> Parameters(DbObject obj) =>
            obj.Parameters.Where(p => !string.IsNullOrEmpty(p.Name) && p.Name[0] == '@' && IsVariableName(p.Name)).OrderBy(p => p.Ordinal).ToList();

        /// <summary>A parameter's name is written as it is; one that isn't a plain @name (never seen) is left out.</summary>
        private static bool IsVariableName(string name) =>
            name.Length > 1 && name.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$');

        private static bool IsCursor(DbParameter parameter) =>
            string.IsNullOrEmpty(parameter.TypeSchema) && Ci.Equals(parameter.DataType, "cursor");

        private static string Describe(DbParameter parameter) =>
            Plain(parameter.DataType) + (parameter.IsOutput ? ", output" : "") + (parameter.HasDefault ? ", optional" : "");

        /// <summary>
        /// The table type a parameter is of: the one with its type's schema and name. Metadata without the type's
        /// schema (none loaded) is matched by name, and only when one table type has that name and no built-in
        /// type does: a table type can be called dbo.Json or dbo.[Date], and then the metadata has its schema.
        /// </summary>
        private static DbObject TableTypeOf(DbParameter parameter, DatabaseSchema schema)
        {
            if (schema == null) return null;
            if (string.IsNullOrEmpty(parameter.TypeSchema) && IsBuiltIn((parameter.DataType ?? "").Trim())) return null;
            var types = schema.Objects.Where(o => o.Kind == DbObjectKind.TableType && Ci.Equals(o.Name, parameter.DataType)).ToList();
            if (!string.IsNullOrEmpty(parameter.TypeSchema)) return types.FirstOrDefault(t => Ci.Equals(t.Schema, parameter.TypeSchema));
            return types.Count == 1 ? types[0] : null;
        }

        /// <summary>Writes DECLARE for the parameters that need a variable and returns their names.</summary>
        private static HashSet<string> Declare(StringBuilder sb, List<DbParameter> parameters, DatabaseSchema schema, bool outputs)
        {
            var declared = new HashSet<string>(Ci);
            foreach (var p in parameters)
            {
                var tableType = TableTypeOf(p, schema);
                if (tableType == null && !(outputs && p.IsOutput)) continue;
                if (!declared.Add(p.Name)) continue;
                sb.Append("DECLARE ").Append(p.Name).Append(' ')
                    .Append(tableType != null ? Bracketed(tableType) : IsCursor(p) ? "CURSOR" : TypeOf(p.DataType, p.TypeSchema)).Append(";\n");
            }
            if (declared.Count > 0) sb.Append('\n');
            return declared;
        }

        // ------------------------------------------------------------------ INSERT, UPDATE, DELETE

        /// <summary>INSERT with the columns that can be given a value (no identity, computed or rowversion ones).</summary>
        public static string Insert(DbObject table)
        {
            if (table == null || table.Kind != DbObjectKind.Table) return null;
            var columns = Writable(table);
            if (columns.Count == 0) return "INSERT INTO " + NameOf(table) + " DEFAULT VALUES;\n";
            var sb = new StringBuilder();
            sb.Append("INSERT INTO ").Append(NameOf(table)).Append(" (").Append(string.Join(", ", columns.Select(c => Quote(c.Name)))).Append(")\nVALUES (\n");
            for (var i = 0; i < columns.Count; i++)
                sb.Append(Indent).Append("NULL").Append(i < columns.Count - 1 ? "," : "")
                    .Append(" -- ").Append(Plain(columns[i].Name)).Append(' ').Append(Describe(columns[i])).Append('\n');
            return sb.Append(");\n").ToString();
        }

        /// <summary>
        /// UPDATE of the columns that can be written, for the row with a primary key value. Without a primary key
        /// the WHERE matches no row until it is rewritten: a template must never update a whole table.
        /// </summary>
        public static string Update(DbObject table)
        {
            if (table == null || table.Kind != DbObjectKind.Table) return null;
            var key = PrimaryKey(table);
            var columns = Writable(table);
            // The key's columns are what the row is found by; they are set only when there is nothing else.
            if (key != null)
            {
                var others = columns.Where(c => !key.KeyColumns.Contains(c.Name, Ci)).ToList();
                if (others.Count > 0) columns = others;
            }
            if (columns.Count == 0) return "-- " + Plain(NameOf(table)) + " has no columns that can be updated (identity, computed and rowversion columns can't).\n";
            var sb = new StringBuilder();
            sb.Append("UPDATE ").Append(NameOf(table)).Append('\n');
            for (var i = 0; i < columns.Count; i++)
                sb.Append(i == 0 ? "SET " : Indent).Append(Quote(columns[i].Name)).Append(" = NULL").Append(i < columns.Count - 1 ? "," : "")
                    .Append(" -- ").Append(Describe(columns[i])).Append('\n');
            Where(sb, table, key, "update");
            return sb.ToString();
        }

        /// <summary>DELETE of the row with a primary key value; without a key, of no row until the WHERE is rewritten.</summary>
        public static string Delete(DbObject table)
        {
            if (table == null || table.Kind != DbObjectKind.Table) return null;
            var sb = new StringBuilder();
            sb.Append("DELETE FROM ").Append(NameOf(table)).Append('\n');
            Where(sb, table, PrimaryKey(table), "delete");
            return sb.ToString();
        }

        private static void Where(StringBuilder sb, DbObject table, DbIndex key, string verb)
        {
            if (key == null)
            {
                sb.Append("WHERE 1 = 0; -- no primary key in the metadata: replace 1 = 0 with the condition for the rows to ").Append(verb).Append('\n');
                return;
            }
            for (var i = 0; i < key.KeyColumns.Count; i++)
            {
                var column = table.Columns.FirstOrDefault(c => Ci.Equals(c.Name, key.KeyColumns[i]));
                // "= NULL" is true for no row: the statement does nothing until a value is written.
                sb.Append(i == 0 ? "WHERE " : "  AND ").Append(Quote(key.KeyColumns[i])).Append(" = NULL")
                    .Append(i == key.KeyColumns.Count - 1 ? ";" : "")
                    .Append(column != null ? " -- " + Plain(column.DataType) : "").Append('\n');
            }
        }

        // ------------------------------------------------------------------ DROP

        /// <summary>DROP … IF EXISTS (SQL Server 2016 and later) for any kind of object.</summary>
        public static string Drop(DbObject obj)
        {
            if (obj == null) return null;
            string kind;
            switch (obj.Kind)
            {
                case DbObjectKind.Table: kind = "TABLE"; break;
                case DbObjectKind.View: kind = "VIEW"; break;
                case DbObjectKind.Procedure: kind = "PROCEDURE"; break;
                case DbObjectKind.ScalarFunction:
                case DbObjectKind.TableFunction: kind = "FUNCTION"; break;
                case DbObjectKind.Synonym: kind = "SYNONYM"; break;
                case DbObjectKind.TableType: kind = "TYPE"; break;
                case DbObjectKind.Trigger: kind = "TRIGGER"; break;
                default: return null;
            }
            return "DROP " + kind + " IF EXISTS " + NameOf(obj) + ";\n";
        }
    }
}
