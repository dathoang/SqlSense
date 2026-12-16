using SqlSense.Core.Formatting;
using Xunit;
using Xunit.Abstractions;

namespace SqlSense.Core.Tests
{
    public class FormatterTests
    {
        private readonly ITestOutputHelper _out;
        private readonly SqlFormatter _f = new SqlFormatter(new FormatOptions { NewLine = "\n" });

        public FormatterTests(ITestOutputHelper output) => _out = output;

        private string Fmt(string sql)
        {
            var r = _f.Format(sql);
            _out.WriteLine(r.Text);
            Assert.True(r.Success, r.Error);
            return r.Text;
        }

        [Fact]
        public void Select_with_join_and_where()
        {
            var sql = "select c.CustomerID, c.Name, count(*) as n from dbo.Customers c inner join sales.Orders o on o.CustomerID = c.CustomerID and o.Total > 0 where c.Active = 1 and o.Date between '2024-01-01' and '2024-12-31' group by c.CustomerID, c.Name order by n desc";
            var expected =
                "SELECT c.CustomerID,\n" +
                "       c.Name,\n" +
                "       COUNT(*) AS n\n" +
                "FROM dbo.Customers c\n" +
                "    INNER JOIN sales.Orders o\n" +
                "        ON o.CustomerID = c.CustomerID\n" +
                "           AND o.Total > 0\n" +
                "WHERE c.Active = 1\n" +
                "      AND o.Date BETWEEN '2024-01-01' AND '2024-12-31'\n" +
                "GROUP BY c.CustomerID,\n" +
                "         c.Name\n" +
                "ORDER BY n DESC";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Subquery_is_indented()
        {
            var sql = "select * from dbo.A where id in (select id from dbo.B where x = 1)";
            var expected =
                "SELECT *\n" +
                "FROM dbo.A\n" +
                "WHERE id IN (\n" +
                "    SELECT id\n" +
                "    FROM dbo.B\n" +
                "    WHERE x = 1\n" +
                ")";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Case_expression()
        {
            var sql = "select case when a = 1 then 'one' when a = 2 then 'two' else 'many' end as label from t";
            var expected =
                "SELECT CASE\n" +
                "           WHEN a = 1 THEN 'one'\n" +
                "           WHEN a = 2 THEN 'two'\n" +
                "           ELSE 'many'\n" +
                "       END AS label\n" +
                "FROM t";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Blocks_if_else_and_try_catch()
        {
            var sql = "begin try begin tran; update dbo.t set a = 1, b = 2 where id = @id; if @@rowcount = 0 throw 50000, 'missing', 1; else print 'ok'; commit; end try begin catch rollback; throw; end catch";
            var expected =
                "BEGIN TRY\n" +
                "    BEGIN TRAN;\n" +
                "    UPDATE dbo.t\n" +
                "    SET a = 1,\n" +
                "        b = 2\n" +
                "    WHERE id = @id;\n" +
                "    IF @@rowcount = 0\n" +
                "        THROW 50000, 'missing', 1;\n" +
                "    ELSE\n" +
                "        PRINT 'ok';\n" +
                "    COMMIT;\n" +
                "END TRY\n" +
                "BEGIN CATCH\n" +
                "    ROLLBACK;\n" +
                "    THROW;\n" +
                "END CATCH";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Comments_are_preserved()
        {
            var sql = "-- header\nselect a, -- first\n b /* second */ from t -- tail\nwhere x = 1";
            var result = Fmt(sql);
            Assert.Contains("-- header", result);
            Assert.Contains("a, -- first", result);
            Assert.Contains("/* second */", result);
            Assert.Contains("-- tail", result);
            Assert.Null(SqlFormatter.Verify(sql, result));
        }

        [Fact]
        public void Insert_values_and_create_table()
        {
            var sql = "create table dbo.T (Id int not null primary key, Name nvarchar(50) null); insert into dbo.T (Id, Name) values (1, N'a'), (2, N'b');";
            var expected =
                "CREATE TABLE dbo.T (\n" +
                "    Id int NOT NULL PRIMARY KEY,\n" +
                "    Name nvarchar(50) NULL\n" +
                ");\n" +
                "INSERT INTO dbo.T (Id, Name)\n" +
                "VALUES (1, N'a'),\n" +
                "       (2, N'b');";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Cte_and_declare()
        {
            var sql = "declare @from date = getdate(), @n int = -1; with x as (select a from t) select a from x";
            var expected =
                "DECLARE @from date = GETDATE(),\n" +
                "        @n int = -1;\n" +
                "WITH x AS (\n" +
                "    SELECT a\n" +
                "    FROM t\n" +
                ")\n" +
                "SELECT a\n" +
                "FROM x";
            Assert.Equal(expected, Fmt(sql));
        }

        [Fact]
        public void Go_separates_batches_and_blank_lines_are_kept()
        {
            var sql = "select 1\ngo\n\nselect 2\n\n\n\nselect 3";
            Assert.Equal("SELECT 1\nGO\n\nSELECT 2\n\nSELECT 3", Fmt(sql));
        }

        [Theory]
        [InlineData("select object_definition(1)", "SELECT OBJECT_DEFINITION(1)")]
        [InlineData("select cast(a as char(2)), char(65)", "char(2)")]
        [InlineData("declare @a nchar(3)", "nchar(3)")]
        [InlineData("alter table T alter column Code char(2) not null", "Code char(2)")]
        [InlineData("insert into Log (a) values (1)", "INTO Log (a)")]
        [InlineData("create index IX on Log (a)", "Log (a)")]
        [InlineData("select a from t join u on len(t.a) = 1", "ON LEN")]
        [InlineData("select Log, Space from t", "Log,")]
        public void Function_casing_leaves_types_tables_and_columns_alone(string sql, string expected)
        {
            Assert.Contains(expected, Fmt(sql));
        }

        [Theory]
        [InlineData("grant select, insert on dbo.T to bob; alter role r drop member bob; revoke select on schema::s from bob")]
        [InlineData("select 1 backup database Shop to disk = N'a.bak' with compression, stats = 10 restore database Shop from disk = N'a.bak' with move N'x' to N'y', replace dbcc checkdb (Shop) with no_infomsgs checkpoint")]
        [InlineData("select a.b, [weird name], @v, N'x' + 'y' from [dbo].[t] with (nolock) where a.b <> 1 and c >= 2 or d != 3")]
        [InlineData("merge dbo.t as tgt using dbo.s as src on tgt.id = src.id when matched then update set tgt.v = src.v when not matched then insert (id, v) values (src.id, src.v);")]
        [InlineData("select row_number() over (partition by a order by b desc) rn, left(name, 3), cast(x as decimal(10, 2)) from t order by 1 offset 10 rows fetch next 5 rows only")]
        [InlineData("create or alter procedure dbo.p @a int, @b varchar(10) = null output as begin set nocount on; select @a; end")]
        [InlineData("while @i < 10 begin set @i += 1; end")]
        [InlineData("select * from a cross apply (select top (1) * from b where b.id = a.id order by b.d desc) x outer apply dbo.fn(a.id) f")]
        [InlineData("select x from t where exists (select 1 from u where u.id = t.id) and not exists (select 1 from v)")]
        [InlineData("SELECT 1 UNION ALL SELECT 2 EXCEPT SELECT 3")]
        [InlineData("select -1, - 2, 3 - 4, a*-b from t")]
        [InlineData("delete from t where id = 1; delete t from t join u on u.id = t.id")]
        [InlineData("if exists (select 1 from t) begin select 1 end else if 1 = 2 select 2 else begin select 3 end")]
        [InlineData("select a, b from t where c in (1, 2, 3) and d not in (select x from u)")]
        [InlineData("select case when a = 1 then 'one' else 'many' end as label, b bb, top1 from t -- c1\nwhere x = 1 -- c2")]
        [InlineData("create table dbo.T (Id int not null, Name nvarchar(50) null); declare @t table (a int)")]
        [InlineData("select top 10 a, top (5) b from t; select distinct a as x, (select max(b) from u where u.id = t.id) as m from t")]
        [InlineData("if @a = 1 select a from t else begin update t set a = 1 where b = 2; delete from t where c = 3 end")]
        [InlineData("with x as (select a from t) insert into u (a) select a from x")]
        [InlineData("select distinct top (10) percent with ties a, b from t; select top 5 * from t")]
        [InlineData("create table dbo.T (Id int not null constraint PK_T primary key clustered, Ref int null references dbo.U (Id), Code char(2) not null default 'x' check (Code <> ''), constraint UQ_T unique (Code, Ref), constraint FK_T foreign key (Ref, Id) references dbo.U (A, B), index IX_T nonclustered (Ref))")]
        [InlineData("if @@ROWCOUNT = 0 and @@trancount > 0 select case x when 1 then 'a' when 2 then 'b' end, case when y = 1 then 'c' else 'd' end from t")]
        [InlineData("select a /* one\n     two\n     three */ from t\ngo\n\n\nselect 1")]
        [InlineData("alter table dbo.T alter column Code varchar(10) not null; alter table dbo.T drop constraint DF_T, column Old; alter table dbo.T drop column if exists A, B")]
        [InlineData(LongInsert)]
        [InlineData("select * from ph81 where so_ct in ('K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079') and x not in (convert(int, 1), 22222222222, 33333333333, 44444444444, 55555555555, 66666666666)")]
        [InlineData("insert into dbo.SomeTable (col1, col2, col3, col4, col5, col21, col22, col23, col24, col25, col26, col27) select top (5) a.col1 as c1, col2, col3 x, col4, col5, col21, col22, col23, col24, col25, col26, col27 from tblB a where a.col1 = 1")]
        [InlineData("begin insert into dbo.SomeRatherLongTableName (FirstColumn, SecondColumn, ThirdColumn) values (case when @a = 1 then null else default end, (select max(x) from t), 3) -- note\nend")]
        [InlineData("select j.id, g.value, log(2), hashbytes('SHA2_256', x) from openjson(@j) with (id int '$.id', name nvarchar(50)) j cross join generate_series(1, 10) g cross apply string_split(j.name, ',') s")]
        [InlineData("insert into Log (Space, Sign) values (space(3), sign(-1)); create index IX on Log (Space); create table Log (Code char(2), N nchar(3))")]
        public void Formatting_never_changes_tokens_and_is_idempotent(string sql)
        {
            foreach (var f in new[] { _f, new SqlFormatter(PromptLike()) })
            {
                var once = f.Format(sql);
                _out.WriteLine(once.Text);
                Assert.True(once.Success, once.Error);
                Assert.Null(SqlFormatter.Verify(sql, once.Text));
                Assert.Equal(once.Text, f.Format(once.Text).Text);
            }
        }

        private static FormatOptions PromptLike() => new FormatOptions
        {
            NewLine = "\n",
            KeywordCase = KeywordCasing.Lower,
            FunctionCase = KeywordCasing.Lower,
            LeadingCommas = true,
            AlignAliases = true,
            AlignComments = true,
            CollapseStatementsShorterThan = 75,
            CollapseSubqueriesShorterThan = 75,
            CollapseCaseShorterThan = 75,
            CollapseDdlShorterThan = 75,
            DdlParenStyle = ParenthesisStyle.ExpandedToStatement,
            SpaceInsideInLists = true,
            BreakAfterDistinctTop = true,
            DdlConstraintsOnNewLines = true,
            ConstraintColumnsOnNewLines = ListWrap.IfMultipleItems,
            GlobalVariableCase = KeywordCasing.Lower,
            FirstWhenOnNewLine = CaseWhenPlacement.IfInputExpression,
            AlignMultilineComments = true,
            KeepBlankLinesAfterGo = false,
        };

        [Fact]
        public void New_line_after_distinct_and_top()
        {
            var o = new FormatOptions { NewLine = "\n", BreakAfterDistinctTop = true };
            Assert.Equal("SELECT DISTINCT TOP (10) PERCENT\n       a,\n       b\nFROM t", Fmt(o, "select distinct top (10) percent a, b from t"));
            Assert.Equal("SELECT a\nFROM t", Fmt(o, "select a from t"));
        }

        [Fact]
        public void Column_constraints_on_new_lines()
        {
            var o = new FormatOptions
            {
                NewLine = "\n",
                DdlConstraintsOnNewLines = true,
                ConstraintColumnsOnNewLines = ListWrap.IfMultipleItems,
                DdlParenStyle = ParenthesisStyle.ExpandedToStatement,
            };
            var expected =
                "CREATE TABLE dbo.T\n" +
                "(\n" +
                "    Id int NOT NULL\n" +
                "        CONSTRAINT PK_T PRIMARY KEY,\n" +
                "    Ref int NULL\n" +
                "        REFERENCES dbo.U (Id),\n" +
                "    CONSTRAINT FK_T FOREIGN KEY\n" +
                "    (\n" +
                "        Ref,\n" +
                "        Id\n" +
                "    ) REFERENCES dbo.U\n" +
                "    (\n" +
                "        A,\n" +
                "        B\n" +
                "    )\n" +
                ");";
            Assert.Equal(expected, Fmt(o, "create table dbo.T (Id int not null constraint PK_T primary key, Ref int null references dbo.U (Id), constraint FK_T foreign key (Ref, Id) references dbo.U (A, B));"));
        }

        private const string LongInsert =
            "insert into Archive.dbo.CustomerHistory with (tablock) (CustomerID, FirstName, LastName, Email, CreatedAt) " +
            "values (1, N'Ann', N'Lee', lower(@email), getdate());";

        [Fact]
        public void Long_insert_column_list_is_filled_line_by_line()
        {
            var expected =
                "INSERT INTO Archive.dbo.CustomerHistory WITH (TABLOCK) (\n" +
                "    CustomerID, FirstName, LastName, Email, CreatedAt\n" +
                ")\n" +
                "VALUES (\n" +
                "    1, N'Ann', N'Lee', LOWER(@email), GETDATE()\n" +
                ");";
            Assert.Equal(expected, Fmt(LongInsert));
        }

        [Fact]
        public void Values_and_select_break_after_the_same_columns()
        {
            var o = new FormatOptions { NewLine = "\n", WrapInsertColumnsLongerThan = 38 };
            Assert.Equal(
                "INSERT INTO Archive.dbo.CustomerHistory WITH (TABLOCK) (\n" +
                "    CustomerID, FirstName, LastName,\n" +
                "    Email, CreatedAt\n" +
                ")\n" +
                "VALUES (\n" +
                "    1, N'Ann', N'Lee',\n" +
                "    LOWER(@email), GETDATE()\n" +
                ");",
                Fmt(o, LongInsert));
            Assert.Equal(
                "INSERT INTO tblA (\n" +
                "    col1, col2, col3, col4, col5,\n" +
                "    col21, col22, col23, col24, col25\n" +
                ")\n" +
                "SELECT col1, col2, col3, col4, col5,\n" +
                "       col21, col22, col23, col24, col25\n" +
                "FROM tblB",
                Fmt(o, "insert into tblA (col1, col2, col3, col4, col5, col21, col22, col23, col24, col25) select col1, col2, col3, col4, col5, col21, col22, col23, col24, col25 from tblB"));
        }

        [Fact]
        public void Wrapped_insert_follows_paren_style_and_leading_commas()
        {
            var o = new FormatOptions { NewLine = "\n", DdlParenStyle = ParenthesisStyle.ExpandedToStatement, LeadingCommas = true, WrapInsertColumnsLongerThan = 38 };
            var expected =
                "INSERT INTO tblA\n" +
                "(\n" +
                "    col1, col2, col3, col4, col5\n" +
                "  , col21, col22, col23, col24, col25\n" +
                ")\n" +
                "SELECT col1, col2, col3, col4, col5\n" +
                "     , col21, col22, col23, col24, col25\n" +
                "FROM tblB";
            Assert.Equal(expected, Fmt(o, "insert into tblA (col1, col2, col3, col4, col5, col21, col22, col23, col24, col25) select col1, col2, col3, col4, col5, col21, col22, col23, col24, col25 from tblB"));
        }

        [Fact]
        public void Long_in_lists_are_filled_line_by_line()
        {
            var o = new FormatOptions { NewLine = "\n" };
            const string sql = "select * from ph81 where so_ct in ('K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079', 'K000226079')";
            Assert.Equal(
                "SELECT *\n" +
                "FROM ph81\n" +
                "WHERE so_ct IN ('K000226079', 'K000226079', 'K000226079', 'K000226079',\n" +
                "                'K000226079', 'K000226079', 'K000226079', 'K000226079',\n" +
                "                'K000226079')",
                Fmt(o, sql));
            // Space inside the parentheses: continuation lines line up with the first value.
            Assert.Equal(
                "SELECT *\n" +
                "FROM t\n" +
                "WHERE a IN ( 1111111111, 2222222222, 3333333333, 4444444444, 5555555555,\n" +
                "             6666666666, 7777777777 )",
                Fmt(new FormatOptions { NewLine = "\n", SpaceInsideInLists = true },
                    "select * from t where a in (1111111111, 2222222222, 3333333333, 4444444444, 5555555555, 6666666666, 7777777777)"));
            // Short lists, and the option off, stay on one line.
            Assert.Equal("SELECT *\nFROM t\nWHERE a IN (1, 2, 3)", Fmt(o, "select * from t where a in (1, 2, 3)"));
            Assert.DoesNotContain("\n ", Fmt(new FormatOptions { NewLine = "\n", WrapInListsLongerThan = 0 }, sql));
        }

        [Fact]
        public void Wrapped_insert_keeps_several_value_rows_on_their_lines()
        {
            var o = new FormatOptions { NewLine = "\n", WrapInsertColumnsLongerThan = 15 };
            Assert.Equal(
                "INSERT INTO dbo.T (\n    a, b\n)\nVALUES (1, NULL),\n       (2, DEFAULT);",
                Fmt(o, "insert into dbo.T (a, b) values (1, null), (2, default);"));
            // Width 1: one column per line.
            Assert.Equal(
                "INSERT dbo.T (\n    a,\n    b\n)\nSELECT x,\n       y\nFROM u",
                Fmt(new FormatOptions { NewLine = "\n", WrapInsertColumnsLongerThan = 1 }, "insert dbo.T (a, b) select x, y from u"));
            // One column, or the option off: stays on one line.
            Assert.Equal("INSERT INTO dbo.LongTableName (a)\nVALUES (1)", Fmt(o, "insert into dbo.LongTableName (a) values (1)"));
            Assert.Equal("INSERT INTO dbo.T (a, b)\nVALUES (1, 2)",
                Fmt(new FormatOptions { NewLine = "\n", WrapInsertColumnsLongerThan = 0 }, "insert into dbo.T (a, b) values (1, 2)"));
        }

        [Fact]
        public void Global_variable_case()
        {
            var o = new FormatOptions { NewLine = "\n", GlobalVariableCase = KeywordCasing.Lower };
            Assert.Equal("IF @@rowcount = 0\n    PRINT @MyVar", Fmt(o, "if @@ROWCOUNT = 0 print @MyVar"));
        }

        [Fact]
        public void Object_definition_case_uses_the_schema()
        {
            var o = new FormatOptions { NewLine = "\n", UseObjectDefinitionCase = true };
            var r = new SqlFormatter(o, TestSchema.Create()).Format("select c.customerid, c.NAME, x.whatever from DBO.customers c");
            Assert.True(r.Success, r.Error);
            Assert.Equal("SELECT c.CustomerID,\n       c.Name,\n       x.whatever\nFROM dbo.Customers c", r.Text);
        }

        [Fact]
        public void First_when_placement()
        {
            var o = new FormatOptions { NewLine = "\n", FirstWhenOnNewLine = CaseWhenPlacement.IfInputExpression };
            Assert.Equal(
                "SELECT CASE WHEN a = 1 THEN 'x'\n" +
                "            WHEN a = 2 THEN 'y'\n" +
                "            ELSE 'z'\n" +
                "       END,\n" +
                "       CASE a\n" +
                "           WHEN 1 THEN 'x'\n" +
                "       END\n" +
                "FROM t",
                Fmt(o, "select case when a = 1 then 'x' when a = 2 then 'y' else 'z' end, case a when 1 then 'x' end from t"));
        }

        [Fact]
        public void Multiline_comments_move_with_their_first_line()
        {
            var o = new FormatOptions { NewLine = "\n", AlignMultilineComments = true };
            Assert.Equal("BEGIN\n    /* one\n     * two\n     */\n    SELECT 1\nEND", Fmt(o, "begin\n/* one\n * two\n */\nselect 1 end"));
        }

        [Fact]
        public void Blank_lines_after_go_can_be_removed()
        {
            var o = new FormatOptions { NewLine = "\n", KeepBlankLinesAfterGo = false };
            Assert.Equal("SELECT 1\nGO\nSELECT 2\n\nSELECT 3", Fmt(o, "select 1\ngo\n\n\nselect 2\n\nselect 3"));
        }

        private static string Fmt(FormatOptions o, string sql)
        {
            var r = new SqlFormatter(o).Format(sql);
            Assert.True(r.Success, r.Error);
            return r.Text;
        }

        [Fact]
        public void Short_statements_collapse_to_one_line()
        {
            var o = new FormatOptions { NewLine = "\n", CollapseStatementsShorterThan = 75 };
            Assert.Equal("SELECT a, b FROM dbo.T t INNER JOIN u ON u.id = t.id WHERE a = 1;\nSELECT 1",
                Fmt(o, "select a, b from dbo.T t inner join u on u.id = t.id where a = 1; select 1"));
            Assert.Equal("SELECT a\nFROM dbo.SomeRatherLongTableName\nWHERE SomeColumn = 1\n      AND OtherColumn = 2",
                Fmt(o, "select a from dbo.SomeRatherLongTableName where SomeColumn = 1 and OtherColumn = 2"));
        }

        [Fact]
        public void Leading_commas_are_not_used_inside_a_collapsed_statement()
        {
            var o = new FormatOptions { NewLine = "\n", CollapseStatementsShorterThan = 75, LeadingCommas = true };
            Assert.Equal("SELECT a, b FROM t", Fmt(o, "select a, b from t"));
        }

        [Fact]
        public void Short_subqueries_collapse()
        {
            var o = new FormatOptions { NewLine = "\n", CollapseSubqueriesShorterThan = 40 };
            Assert.Equal("SELECT *\nFROM dbo.A\nWHERE id IN (SELECT id FROM dbo.B WHERE x = 1)",
                Fmt(o, "select * from dbo.A where id in (select id from dbo.B where x = 1)"));
        }

        [Fact]
        public void Short_case_collapses()
        {
            // The statement is too long to collapse; its CASE still is (ELSE inside CASE doesn't end the statement).
            var o = new FormatOptions { NewLine = "\n", CollapseCaseShorterThan = 75, CollapseStatementsShorterThan = 40 };
            Assert.Equal("SELECT CASE WHEN a = 1 THEN 'one' ELSE 'many' END AS label\nFROM t",
                Fmt(o, "select case when a = 1 then 'one' else 'many' end as label from t"));
        }

        [Fact]
        public void Statement_with_a_comment_is_not_collapsed()
        {
            var o = new FormatOptions { NewLine = "\n", CollapseStatementsShorterThan = 75 };
            Assert.Equal("SELECT a, -- note\n       b\nFROM t", Fmt(o, "select a, -- note\n b from t"));
        }

        [Fact]
        public void Aliases_are_aligned()
        {
            var o = new FormatOptions { NewLine = "\n", AlignAliases = true };
            var expected =
                "SELECT c.CustomerID AS id,\n" +
                "       c.Name       name,\n" +
                "       COUNT(*)     AS n,\n" +
                "       TOP1\n" +
                "FROM t";
            Assert.Equal(expected, Fmt(o, "select c.CustomerID as id, c.Name name, count(*) as n, TOP1 from t"));
        }

        [Fact]
        public void Top_is_not_mistaken_for_an_alias()
        {
            var o = new FormatOptions { NewLine = "\n", AlignAliases = true };
            Assert.Equal("SELECT TOP 10 a,\n       b AS bb\nFROM t", Fmt(o, "select top 10 a, b as bb from t"));
        }

        [Fact]
        public void Trailing_comments_are_aligned()
        {
            var o = new FormatOptions { NewLine = "\n", AlignComments = true };
            Assert.Equal("SELECT a,        -- first\n       bbbbbbbb, -- second\n       c\nFROM t",
                Fmt(o, "select a, -- first\n bbbbbbbb, -- second\n c from t"));
        }

        [Fact]
        public void Ddl_parentheses_expanded_to_statement()
        {
            var o = new FormatOptions { NewLine = "\n", DdlParenStyle = ParenthesisStyle.ExpandedToStatement };
            Assert.Equal("CREATE TABLE dbo.T\n(\n    Id int NOT NULL,\n    Name nvarchar(50) NULL\n);",
                Fmt(o, "create table dbo.T (Id int not null, Name nvarchar(50) null);"));
        }

        [Fact]
        public void Short_create_table_collapses()
        {
            var o = new FormatOptions { NewLine = "\n", CollapseDdlShorterThan = 75, DdlParenStyle = ParenthesisStyle.ExpandedToStatement };
            Assert.Equal("CREATE TABLE dbo.T (Id int NOT NULL, Name nvarchar(50) NULL);",
                Fmt(o, "create table dbo.T (Id int not null, Name nvarchar(50) null);"));
        }

        [Fact]
        public void Subquery_parentheses_expanded_to_statement()
        {
            var o = new FormatOptions { NewLine = "\n", SubqueryParenStyle = ParenthesisStyle.ExpandedToStatement };
            Assert.Equal("SELECT *\nFROM dbo.A\nWHERE id IN\n(\n    SELECT id\n    FROM dbo.B\n)",
                Fmt(o, "select * from dbo.A where id in (select id from dbo.B)"));
        }

        [Fact]
        public void In_lists_get_inner_spaces()
        {
            var o = new FormatOptions { NewLine = "\n", SpaceInsideInLists = true };
            Assert.Equal("SELECT a\nFROM t\nWHERE a IN ( 1, 2, 3 )\n      AND f(b) = 1", Fmt(o, "select a from t where a in (1,2,3) and f(b) = 1"));
        }

        [Fact]
        public void Unterminated_string_is_rejected_without_changes()
        {
            var r = _f.Format("select 'abc from t");
            Assert.False(r.Success);
            Assert.Equal("select 'abc from t", r.Text);
        }

        [Fact]
        public void Base_indent_is_applied_to_selection()
        {
            var r = _f.Format("select a from t where b = 1", "    ");
            Assert.Equal("    SELECT a\n    FROM t\n    WHERE b = 1", r.Text);
        }

        [Fact]
        public void Leading_commas_option()
        {
            var f = new SqlFormatter(new FormatOptions { NewLine = "\n", LeadingCommas = true });
            Assert.Equal("SELECT a\n     , b\nFROM t", f.Format("select a, b from t").Text);
        }
    }
}
