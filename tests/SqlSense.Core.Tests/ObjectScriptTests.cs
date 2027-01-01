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
            Assert.Contains("only computed columns", script);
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
                "DECLARE @Ids dbo.IdList;\n" +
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

            var count = 0;
            foreach (var schema in new[] { Shop, odd })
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
            Assert.True(count > 30);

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
