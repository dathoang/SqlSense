using System.Linq;
using SqlSense.Core.Lexing;
using SqlSense.Core.Schema;
using SqlSense.Core.Scripting;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class ObjectScriptTests
    {
        private static readonly DatabaseSchema Shop = TestSchema.Create();

        private static DbObject Table(string name, params DbColumn[] columns)
        {
            var table = new DbObject("dbo", name, DbObjectKind.Table);
            table.Columns.AddRange(columns);
            return table;
        }

        private static DbColumn Column(string name, string type, int ordinal, bool nullable = false, bool identity = false, bool computed = false) =>
            new DbColumn(name, type, nullable, identity, computed, ordinal);

        private static DbIndex Index(string name, string type, bool unique, bool primaryKey, params string[] keys)
        {
            var index = new DbIndex(name, type, unique, primaryKey);
            index.KeyColumns.AddRange(keys);
            return index;
        }

        /// <summary>The script without its comments, which is what would run.</summary>
        private static string Code(string script) =>
            string.Concat(SqlLexer.Tokenize(script).Where(t => t.Kind != TokenKind.Comment).Select(t => t.Text));

        [Fact]
        public void Create_table_has_columns_primary_key_and_a_header_saying_what_is_missing()
        {
            var script = ObjectScripts.CreateTable(Shop.Find("dbo", "Customers"), Shop);
            Assert.StartsWith("-- [dbo].[Customers] from the metadata", script);
            Assert.Contains("column defaults, check constraints, computed column expressions", script);
            Assert.Contains("identity seed", script);
            Assert.EndsWith(
                "CREATE TABLE [dbo].[Customers]\n" +
                "(\n" +
                "    [CustomerID] int IDENTITY(1, 1) NOT NULL,\n" +
                "    [Name] nvarchar(100) NOT NULL,\n" +
                "    [Email] varchar(200) NULL,\n" +
                "    CONSTRAINT [PK_Customers] PRIMARY KEY CLUSTERED ([CustomerID])\n" +
                ");\n", script);
        }

        [Fact]
        public void Create_table_writes_indexes_and_foreign_keys_after_the_table()
        {
            var script = ObjectScripts.CreateTable(Shop.Find("sales", "SalesOrderHeader"), Shop);
            Assert.EndsWith(
                "    [Total] money NOT NULL\n" +
                ");\n" +
                "\n" +
                "CREATE NONCLUSTERED INDEX [IX_Orders_Customer] ON [sales].[SalesOrderHeader] ([CustomerID]) INCLUDE ([Total]);\n" +
                "\n" +
                "ALTER TABLE [sales].[SalesOrderHeader] ADD CONSTRAINT [FK_Orders_Customers] FOREIGN KEY ([CustomerID])\n" +
                "    REFERENCES [dbo].[Customers] ([CustomerID]);\n", script);
            // The key from another table to this one is not this table's.
            Assert.DoesNotContain("FOREIGN KEY", ObjectScripts.CreateTable(Shop.Find("dbo", "Customers"), Shop));
        }

        [Fact]
        public void Create_table_comments_out_what_it_cannot_write()
        {
            var table = Table("Odd ]Name",
                Column("Id", "int", 1),
                Column("Total", "money", 2, computed: true),
                Column("my col", "my type", 3, nullable: true),
                Column("Doc", "xml", 4, nullable: true),
                Column("Stamp", "timestamp", 5));
            table.Indexes.Add(Index("PK", "NONCLUSTERED HASH", true, true, "Id"));
            table.Indexes.Add(Index("IX_Total", "NONCLUSTERED", false, false, "Total"));
            table.Indexes.Add(Index("IX_Doc", "XML", false, false, "Doc"));
            table.Indexes.Add(Index("UX", "CLUSTERED", true, false, "Id", "my col"));
            var disabled = Index("IX_Off", "NONCLUSTERED", false, false, "Id");
            disabled.IsDisabled = true;
            table.Indexes.Add(disabled);
            table.Indexes.Add(Index("CCI", "CLUSTERED COLUMNSTORE", false, false));
            var ncci = Index("NCCI", "NONCLUSTERED COLUMNSTORE", false, false);
            ncci.IncludedColumns.AddRange(new[] { "Id", "my col" });
            table.Indexes.Add(ncci);
            var schema = new DatabaseSchema("Db");
            schema.Add(table);
            schema.ForeignKeys.Add(new DbForeignKey("FK_Computed", "dbo", "Odd ]Name", "dbo", "Other", new[] { "Total" }, new[] { "Id" }));

            var script = ObjectScripts.CreateTable(table, schema);
            Assert.Contains(
                "CREATE TABLE [dbo].[Odd ]]Name]\n" +
                "(\n" +
                "    [Id] int NOT NULL,\n" +
                "    -- [Total] is a computed column (money): its expression is not in the metadata.\n" +
                "    [my col] [my type] NULL,\n" +
                "    [Doc] xml NULL,\n" +
                "    [Stamp] timestamp NOT NULL\n" +
                "    -- Primary key [PK] (primary key nonclustered hash index (Id)) is not scripted.\n" +
                ");\n", script);
            Assert.Contains("-- Index [IX_Total] (nonclustered index (Total)) is not scripted.\n", script);
            Assert.Contains("-- Index [IX_Doc] (xml index (Doc)) is not scripted.\n", script);
            Assert.Contains("CREATE UNIQUE CLUSTERED INDEX [UX] ON [dbo].[Odd ]]Name] ([Id], [my col]);\n", script);
            Assert.Contains("CREATE NONCLUSTERED INDEX [IX_Off] ON [dbo].[Odd ]]Name] ([Id]);\nALTER INDEX [IX_Off] ON [dbo].[Odd ]]Name] DISABLE;\n", script);
            Assert.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [CCI] ON [dbo].[Odd ]]Name];\n", script);
            Assert.Contains("CREATE NONCLUSTERED COLUMNSTORE INDEX [NCCI] ON [dbo].[Odd ]]Name] ([Id], [my col]);\n", script);
            Assert.Contains("-- Foreign key [FK_Computed] to [dbo].[Other] is not scripted.\n", script);
            // Nothing that runs mentions the computed column.
            Assert.DoesNotContain("Total", Code(script));
        }

        [Fact]
        public void Create_table_without_real_columns_is_only_comments()
        {
            var script = ObjectScripts.CreateTable(Table("Empty"), null);
            Assert.Contains("no columns in the metadata", script);
            Assert.Equal("", Code(script).Trim());
            script = ObjectScripts.CreateTable(Table("Computed", Column("A", "int", 1, computed: true)), null);
            Assert.Contains("no column in the metadata that can be written out", script);
            Assert.Equal("", Code(script).Trim());

            Assert.Null(ObjectScripts.CreateTable(Shop.Find("dbo", "ActiveCustomers"), Shop));
            Assert.Null(ObjectScripts.CreateTable(null, Shop));
        }

        [Fact]
        public void A_name_with_a_line_break_stays_inside_its_comment()
        {
            var table = Table("T", Column("Id", "int", 1), Column("x\nDROP TABLE T", "int", 2, computed: true));
            table.Indexes.Add(Index("i\r\nDROP TABLE T", "XML", false, false, "Id"));
            var code = Code(ObjectScripts.CreateTable(table, null));
            Assert.DoesNotContain("DROP", code);
            Assert.DoesNotContain("DROP", Code(ObjectScripts.Insert(Table("T", Column("a\nDROP TABLE T", "int", 1)))).Replace("[a\nDROP TABLE T]", ""));
        }

        [Fact]
        public void Execute_lists_parameters_one_per_line_with_their_types()
        {
            Assert.Equal(
                "EXEC dbo.usp_GetOrders\n" +
                "    @CustomerID = NULL, -- int\n" +
                "    @From = NULL; -- date, optional\n", ObjectScripts.Execute(Shop.Find("dbo", "usp_GetOrders"), Shop));

            Assert.Equal("EXEC dbo.[my proc];\n", ObjectScripts.Execute(new DbObject("dbo", "my proc", DbObjectKind.Procedure), Shop));
            Assert.Null(ObjectScripts.Execute(Shop.Find("dbo", "fn_Tax"), Shop));
        }

        [Fact]
        public void Execute_declares_variables_for_output_and_table_valued_parameters()
        {
            var schema = new DatabaseSchema("Db");
            schema.Add(new DbObject("dbo", "IdList", DbObjectKind.TableType));
            var proc = schema.Add(new DbObject("dbo", "usp_Count", DbObjectKind.Procedure));
            proc.Parameters.Add(new DbParameter("@Ids", "IdList", false, false, 1));
            proc.Parameters.Add(new DbParameter("@Name", "nvarchar(50)", false, false, 2));
            proc.Parameters.Add(new DbParameter("@Count", "int", true, false, 3));
            Assert.Equal(
                "DECLARE @Ids [dbo].[IdList];\n" +
                "DECLARE @Count int;\n" +
                "\n" +
                "EXEC dbo.usp_Count\n" +
                "    @Ids = @Ids, -- IdList\n" +
                "    @Name = NULL, -- nvarchar(50)\n" +
                "    @Count = @Count OUTPUT; -- int, output\n" +
                "\n" +
                "SELECT @Count AS [Count];\n", ObjectScripts.Execute(proc, schema));
        }

        [Fact]
        public void Functions_are_selected_with_null_arguments()
        {
            var tvf = new DbObject("dbo", "fn_OrdersOf", DbObjectKind.TableFunction);
            tvf.Parameters.Add(new DbParameter("@CustomerID", "int", false, false, 1));
            tvf.Parameters.Add(new DbParameter("@From", "date", false, false, 2));
            Assert.Equal(
                "SELECT *\n" +
                "FROM dbo.fn_OrdersOf(\n" +
                "    NULL, -- @CustomerID int\n" +
                "    NULL -- @From date\n" +
                ");\n", ObjectScripts.SelectFunction(tvf, Shop));

            Assert.Equal("SELECT dbo.fn_Tax();\n", ObjectScripts.SelectFunction(Shop.Find("dbo", "fn_Tax"), Shop));
            var scalar = new DbObject("dbo", "fn_Add", DbObjectKind.ScalarFunction);
            scalar.Parameters.Add(new DbParameter("@a", "int", false, false, 1));
            Assert.Equal("SELECT dbo.fn_Add(\n    NULL -- @a int\n);\n", ObjectScripts.SelectFunction(scalar, null));
            Assert.Null(ObjectScripts.SelectFunction(Shop.Find("dbo", "usp_GetOrders"), Shop));
        }

        [Fact]
        public void Insert_leaves_out_columns_that_cannot_be_written()
        {
            Assert.Equal(
                "INSERT INTO dbo.Customers (Name, Email)\n" +
                "VALUES (\n" +
                "    NULL, -- Name nvarchar(100), not null\n" +
                "    NULL -- Email varchar(200), null\n" +
                ");\n", ObjectScripts.Insert(Shop.Find("dbo", "Customers")));

            var table = Table("T", Column("Id", "int", 1, identity: true), Column("Sum", "int", 2, computed: true), Column("Stamp", "timestamp", 3));
            Assert.Equal("INSERT INTO dbo.T DEFAULT VALUES;\n", ObjectScripts.Insert(table));
            table.Columns.Add(Column("Order", "int", 4));
            table.Columns.Add(Column("@x", "int", 5));
            Assert.StartsWith("INSERT INTO dbo.T ([Order], [@x])\n", ObjectScripts.Insert(table));
            Assert.Null(ObjectScripts.Insert(Shop.Find("dbo", "ActiveCustomers")));
        }

        [Fact]
        public void Update_and_delete_are_filtered_on_the_primary_key()
        {
            var customers = Shop.Find("dbo", "Customers");
            Assert.Equal(
                "UPDATE dbo.Customers\n" +
                "SET Name = NULL, -- nvarchar(100), not null\n" +
                "    Email = NULL -- varchar(200), null\n" +
                "WHERE CustomerID = NULL; -- int\n", ObjectScripts.Update(customers));
            Assert.Equal("DELETE FROM dbo.Customers\nWHERE CustomerID = NULL; -- int\n", ObjectScripts.Delete(customers));

            var link = Table("Link", Column("A", "int", 1), Column("B", "int", 2));
            link.Indexes.Add(Index("PK_Link", "CLUSTERED", true, true, "A", "B"));
            // Only key columns: they are what there is to set.
            Assert.Equal(
                "UPDATE dbo.Link\n" +
                "SET A = NULL, -- int, not null\n" +
                "    B = NULL -- int, not null\n" +
                "WHERE A = NULL -- int\n" +
                "  AND B = NULL; -- int\n", ObjectScripts.Update(link));
            Assert.Equal("DELETE FROM dbo.Link\nWHERE A = NULL -- int\n  AND B = NULL; -- int\n", ObjectScripts.Delete(link));
        }

        [Fact]
        public void Update_and_delete_without_a_key_match_no_row_until_rewritten()
        {
            var orders = Shop.Find("sales", "SalesOrderHeader"); // its only index is not a primary key
            var update = ObjectScripts.Update(orders);
            Assert.StartsWith("UPDATE sales.SalesOrderHeader\nSET CustomerID = NULL, -- int, not null\n", update);
            Assert.EndsWith("WHERE 1 = 0; -- no primary key in the metadata: replace 1 = 0 with the condition for the rows to update\n", update);
            Assert.DoesNotContain("OrderID =", update); // identity
            var delete = ObjectScripts.Delete(orders);
            Assert.Equal("DELETE FROM sales.SalesOrderHeader\nWHERE 1 = 0;", Code(delete).TrimEnd());

            var nothing = ObjectScripts.Update(Table("T", Column("Id", "int", 1, identity: true)));
            Assert.Equal("", Code(nothing).Trim());
            Assert.Contains("no columns that can be updated", nothing);
            Assert.Null(ObjectScripts.Update(Shop.Find("dbo", "ActiveCustomers")));
            Assert.Null(ObjectScripts.Delete(Shop.Find("dbo", "ActiveCustomers")));
        }

        [Fact]
        public void A_user_defined_type_is_written_with_its_schema()
        {
            var schema = new DatabaseSchema("Db");
            schema.Add(new DbObject("dbo", "Ids", DbObjectKind.TableType));
            schema.Add(new DbObject("types", "Ids", DbObjectKind.TableType));
            var table = schema.Add(Table("Prices", Column("Id", "int", 1)));
            table.Columns.Add(new DbColumn("Amount", "Money", false, false, false, 2) { TypeSchema = "types" });
            table.Columns.Add(new DbColumn("Old", "Legacy", true, false, false, 3));
            var script = ObjectScripts.CreateTable(table, schema);
            Assert.Contains("    [Amount] [types].[Money] NOT NULL,\n    [Old] [Legacy] NULL\n", script);

            // The table type is the one in the parameter's type's schema, not the first of that name.
            var proc = schema.Add(new DbObject("dbo", "usp_Set", DbObjectKind.Procedure));
            proc.Parameters.Add(new DbParameter("@Ids", "Ids", false, false, 1) { TypeSchema = "types" });
            proc.Parameters.Add(new DbParameter("@Price", "Money", true, false, 2) { TypeSchema = "types" });
            proc.Parameters.Add(new DbParameter("@Rows", "cursor", true, false, 3));
            Assert.Equal(
                "DECLARE @Ids [types].[Ids];\n" +
                "DECLARE @Price [types].[Money];\n" +
                "DECLARE @Rows CURSOR;\n" +
                "\n" +
                "EXEC dbo.usp_Set\n" +
                "    @Ids = @Ids, -- Ids\n" +
                "    @Price = @Price OUTPUT, -- Money, output\n" +
                "    @Rows = @Rows OUTPUT; -- cursor, output\n" +
                "\n" +
                "SELECT @Price AS [Price];\n", ObjectScripts.Execute(proc, schema));

            // Metadata without the type's schema: two table types of that name are not guessed between.
            var loose = schema.Add(new DbObject("dbo", "usp_Loose", DbObjectKind.Procedure));
            loose.Parameters.Add(new DbParameter("@Ids", "Ids", false, false, 1));
            Assert.Equal("EXEC dbo.usp_Loose\n    @Ids = NULL; -- Ids\n", ObjectScripts.Execute(loose, schema));
        }

        [Fact]
        public void A_user_defined_type_named_like_a_built_in_one_is_still_the_users()
        {
            var schema = new DatabaseSchema("db");
            schema.Add(new DbObject("dbo", "Json", DbObjectKind.TableType));
            var proc = schema.Add(new DbObject("dbo", "Proc", DbObjectKind.Procedure));
            proc.Parameters.Add(new DbParameter("@j", "Json", false, false, 1) { TypeSchema = "dbo" });
            proc.Parameters.Add(new DbParameter("@d", "Date", true, false, 2) { TypeSchema = "dbo" });
            proc.Parameters.Add(new DbParameter("@c", "Cursor", true, false, 3) { TypeSchema = "dbo" });
            proc.Parameters.Add(new DbParameter("@x", "json", false, false, 4));
            Assert.Equal(
                "DECLARE @j [dbo].[Json];\n" +
                "DECLARE @d [dbo].[Date];\n" +
                "DECLARE @c [dbo].[Cursor];\n" +
                "\n" +
                "EXEC dbo.[Proc]\n" +
                "    @j = @j, -- Json\n" +
                "    @d = @d OUTPUT, -- Date, output\n" +
                "    @c = @c OUTPUT, -- Cursor, output\n" +
                "    @x = NULL; -- json\n" +
                "\n" +
                "SELECT @d AS [d], @c AS [c];\n", ObjectScripts.Execute(proc, schema));

            var fn = schema.Add(new DbObject("dbo", "Fn", DbObjectKind.TableFunction));
            fn.Parameters.Add(new DbParameter("@j", "JSON", false, false, 1) { TypeSchema = "dbo" });
            Assert.StartsWith("DECLARE @j [dbo].[Json];\n\nSELECT *\nFROM dbo.Fn(\n    @j -- @j JSON\n", ObjectScripts.SelectFunction(fn, schema));

            // A column of an alias type called timestamp is an ordinary column: it is written to.
            var table = Table("T", Column("Id", "int", 1), Column("Stamp", "timestamp", 2), Column("Version", "rowversion", 3));
            table.Columns[1].TypeSchema = "dbo";
            Assert.Equal("INSERT INTO dbo.T (Id, Stamp)\nVALUES (\n", ObjectScripts.Insert(table).Substring(0, 39));
            Assert.Contains("[Stamp] [dbo].[timestamp] NOT NULL", ObjectScripts.CreateTable(table, schema));
            Assert.Equal("", Errors(ObjectScripts.Execute(proc, schema)));
            Assert.Equal("", Errors(ObjectScripts.CreateTable(table, schema)));
        }

        [Fact]
        public void Generated_and_hidden_columns_are_not_written_to()
        {
            var table = Table("Accounts", Column("Id", "int", 1), Column("Balance", "money", 2));
            table.Columns.Add(new DbColumn("ValidFrom", "datetime2", false, false, false, 3) { IsGeneratedAlways = true });
            table.Columns.Add(new DbColumn("ValidTo", "datetime2", false, false, false, 4) { IsGeneratedAlways = true, IsHidden = true });
            table.Columns.Add(new DbColumn("Shadow", "int", true, false, false, 5) { IsHidden = true });
            table.Indexes.Add(Index("PK_Accounts", "CLUSTERED", true, true, "Id"));
            Assert.StartsWith("INSERT INTO dbo.Accounts (Id, Balance)\n", ObjectScripts.Insert(table));
            Assert.Equal("UPDATE dbo.Accounts\nSET Balance = NULL -- money, not null\nWHERE Id = NULL; -- int\n", ObjectScripts.Update(table));
            Assert.Contains("temporal and ledger features (GENERATED ALWAYS, PERIOD,", ObjectScripts.CreateTable(table, null));
        }

        [Fact]
        public void A_vector_column_needs_its_dimensions()
        {
            var table = Table("Docs", Column("Id", "int", 1), Column("Embedding", "vector(1536)", 2), Column("Unknown", "vector", 3, nullable: true));
            var script = ObjectScripts.CreateTable(table, null);
            Assert.Contains(
                "    [Id] int NOT NULL,\n" +
                "    [Embedding] vector(1536) NOT NULL\n" +
                "    -- [Unknown] is a vector column: its dimensions are not in the metadata.\n" +
                ");\n", script);
        }

        [Fact]
        public void The_header_names_what_the_metadata_lacks()
        {
            var header = string.Join(" ", ObjectScripts.CreateTable(Shop.Find("dbo", "Customers"), Shop).Split('\n').Where(l => l.StartsWith("--")).Select(l => l.Substring(3)));
            foreach (var part in new[] { "column defaults", "check constraints", "computed column expressions", "identity seed", "index sort order",
                         "a disabled or NOCHECK key is written as enabled", "sparse columns and column sets", "GENERATED ALWAYS", "memory-optimized, external and graph tables",
                         "partitioning", "vector column's dimensions" })
                Assert.Contains(part, header);
        }

        [Theory]
        [InlineData(DbObjectKind.Table, "TABLE")]
        [InlineData(DbObjectKind.View, "VIEW")]
        [InlineData(DbObjectKind.Procedure, "PROCEDURE")]
        [InlineData(DbObjectKind.ScalarFunction, "FUNCTION")]
        [InlineData(DbObjectKind.TableFunction, "FUNCTION")]
        [InlineData(DbObjectKind.Synonym, "SYNONYM")]
        [InlineData(DbObjectKind.TableType, "TYPE")]
        [InlineData(DbObjectKind.Trigger, "TRIGGER")]
        public void Drop_names_the_kind(DbObjectKind kind, string word)
        {
            Assert.Equal($"DROP {word} IF EXISTS sales.[Order Details];\n", ObjectScripts.Drop(new DbObject("sales", "Order Details", kind)));
        }

        /// <summary>Parse errors of a script, by the full parser: a script is only worth opening if it would run.</summary>
        private static string Errors(string script)
        {
            var parser = new Microsoft.SqlServer.TransactSql.ScriptDom.TSql170Parser(true);
            using (var reader = new System.IO.StringReader(script))
            {
                parser.Parse(reader, out var errors);
                return string.Join("; ", errors.Select(e => $"{e.Line}:{e.Column} {e.Message}"));
            }
        }

        private static string[] All(DbObject obj, DatabaseSchema schema) => new[]
        {
            ObjectScripts.CreateTable(obj, schema), ObjectScripts.Execute(obj, schema), ObjectScripts.SelectFunction(obj, schema),
            ObjectScripts.Insert(obj), ObjectScripts.Update(obj), ObjectScripts.Delete(obj), ObjectScripts.Drop(obj),
        };

        [Fact]
        public void Every_script_is_valid_sql()
        {
            var odd = new DatabaseSchema("Db");
            odd.Add(new DbObject("my schema", "Id]List", DbObjectKind.TableType));
            var table = odd.Add(Table("Select",
                Column("Id", "int", 1, identity: true),
                Column("Total", "money", 2, computed: true),
                Column("from", "my type", 3, nullable: true),
                Column("@at", "decimal(18, 2)", 4),
                Column("Stamp", "timestamp", 5),
                Column("line\nbreak", "nvarchar(max)", 6, nullable: true)));
            table.Indexes.Add(Index("PK Select", "NONCLUSTERED", true, true, "Id", "@at"));
            table.Indexes.Add(Index("IX_Total", "NONCLUSTERED", false, false, "Total"));
            table.Indexes.Add(Index("CCI", "CLUSTERED COLUMNSTORE", false, false));
            var wide = Index("IX Wide", "NONCLUSTERED", true, false, "from");
            wide.IncludedColumns.Add("line\nbreak");
            wide.IsDisabled = true;
            table.Indexes.Add(wide);
            odd.ForeignKeys.Add(new DbForeignKey("FK 1", "dbo", "Select", "my schema", "Other", new[] { "Id", "from" }, new[] { "A", "B" }));
            odd.ForeignKeys.Add(new DbForeignKey("FK 2", "dbo", "Select", "dbo", "Other", new[] { "Total" }, new[] { "A" }));
            odd.Add(Table("NoKey", Column("Id", "int", 1, identity: true), Column("Sum", "int", 2, computed: true)));
            odd.Add(Table("Nothing"));
            var proc = odd.Add(new DbObject("my schema", "do it", DbObjectKind.Procedure));
            proc.Parameters.Add(new DbParameter("@Ids", "Id]List", false, false, 1));
            proc.Parameters.Add(new DbParameter("@Out", "my type", true, false, 2));
            proc.Parameters.Add(new DbParameter("@Rows", "cursor", true, false, 3));
            proc.Parameters.Add(new DbParameter("@N", "int", false, true, 4));
            var tvf = odd.Add(new DbObject("dbo", "fn", DbObjectKind.TableFunction));
            tvf.Parameters.Add(new DbParameter("@Ids", "Id]List", false, false, 1));
            tvf.Parameters.Add(new DbParameter("@N", "int", false, false, 2));
            foreach (var kind in new[] { DbObjectKind.View, DbObjectKind.ScalarFunction, DbObjectKind.Synonym, DbObjectKind.Trigger })
                odd.Add(new DbObject("dbo", "a " + kind, kind));

            // Names that are keywords: every one of these came out bare once, and the script didn't parse.
            var reserved = new DatabaseSchema("Plan");
            reserved.Add(new DbObject("Public", "Key", DbObjectKind.TableType));
            var user = reserved.Add(new DbObject("dbo", "User", DbObjectKind.Table));
            var n = 0;
            foreach (var word in new[] { "Plan", "File", "Public", "Rowcount", "Convert", "Read", "Rule", "Save", "External", "Statistics", "Double", "National", "Some", "Exit", "Kill", "Coalesce", "Nullif", "Current_User", "Contains", "Bulk", "Restore", "Openquery" })
                user.Columns.Add(Column(word, n % 2 == 0 ? "Key" : "int", ++n));
            user.Columns.Add(new DbColumn("Amount", "Index", false, false, false, ++n) { TypeSchema = "File" });
            user.Indexes.Add(Index("Primary", "CLUSTERED", true, true, "Plan", "File"));
            user.Indexes.Add(Index("Index", "NONCLUSTERED", false, false, "Public"));
            reserved.ForeignKeys.Add(new DbForeignKey("Foreign", "dbo", "User", "Public", "Table", new[] { "Rowcount" }, new[] { "Key" }));
            foreach (var kind in new[] { DbObjectKind.View, DbObjectKind.Procedure, DbObjectKind.ScalarFunction, DbObjectKind.TableFunction, DbObjectKind.Synonym, DbObjectKind.Trigger })
                foreach (var word in new[] { "File", "Convert" })
                {
                    var obj = reserved.Add(new DbObject(word == "File" ? "Public" : "dbo", word + (kind == DbObjectKind.View ? "" : kind.ToString()), kind));
                    if (kind == DbObjectKind.View || kind == DbObjectKind.Synonym || kind == DbObjectKind.Trigger) continue;
                    obj.Parameters.Add(new DbParameter("@Table", "Key", false, false, 1) { TypeSchema = "Public" });
                    obj.Parameters.Add(new DbParameter("@Alias", "Key", kind == DbObjectKind.Procedure, false, 2));
                    obj.Parameters.Add(new DbParameter("@Typed", "Table", kind == DbObjectKind.Procedure, false, 3) { TypeSchema = "User" });
                }
            foreach (var kind in new[] { DbObjectKind.Table, DbObjectKind.View, DbObjectKind.Procedure, DbObjectKind.ScalarFunction, DbObjectKind.Synonym, DbObjectKind.TableType, DbObjectKind.Trigger })
                foreach (var word in new[] { "User", "Plan", "File", "Public", "Rowcount", "Convert" })
                    reserved.Add(new DbObject(word, word, kind)).Columns.Add(Column(word, "int", 1));

            Assert.Equal("DROP TABLE IF EXISTS dbo.[User];\n", ObjectScripts.Drop(user));
            Assert.StartsWith("INSERT INTO dbo.[User] ([Plan], [File], [Public], [Rowcount], [Convert],", ObjectScripts.Insert(user));
            Assert.StartsWith("DELETE FROM dbo.[User]\nWHERE [Plan] = NULL -- Key\n  AND [File] = NULL; -- int\n", ObjectScripts.Delete(user));
            Assert.Contains("    [Plan] [Key] NOT NULL,\n    [File] int NOT NULL,\n", ObjectScripts.CreateTable(user, reserved));
            Assert.Contains("    [Amount] [File].[Index] NOT NULL,\n", ObjectScripts.CreateTable(user, reserved));

            var count = 0;
            foreach (var schema in new[] { Shop, odd, reserved })
                foreach (var obj in schema.Objects)
                {
                    var scripts = All(obj, schema);
                    Assert.NotNull(scripts[6]);
                    foreach (var script in scripts.Where(s => s != null))
                    {
                        Assert.Equal("", Errors(script));
                        Assert.EndsWith("\n", script);
                        Assert.DoesNotContain("\r", script);
                        count++;
                    }
                }
            Assert.True(count > 100, count.ToString());

            // The odd procedure in full: the cursor is declared and passed, and not selected.
            Assert.Equal(
                "DECLARE @Ids [my schema].[Id]]List];\n" +
                "DECLARE @Out [my type];\n" +
                "DECLARE @Rows CURSOR;\n" +
                "\n" +
                "EXEC [my schema].[do it]\n" +
                "    @Ids = @Ids, -- Id]List\n" +
                "    @Out = @Out OUTPUT, -- my type, output\n" +
                "    @Rows = @Rows OUTPUT, -- cursor, output\n" +
                "    @N = NULL; -- int, optional\n" +
                "\n" +
                "SELECT @Out AS [Out];\n", ObjectScripts.Execute(proc, odd));
            Assert.StartsWith("DECLARE @Ids [my schema].[Id]]List];\n\nSELECT *\nFROM dbo.fn(\n    @Ids, -- @Ids Id]List\n", ObjectScripts.SelectFunction(tvf, odd));
        }
    }
}
