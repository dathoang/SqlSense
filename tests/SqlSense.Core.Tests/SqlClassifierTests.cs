using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using SqlSense.Core.Language;
using SqlSense.Core.Lexing;
using Xunit;
using Xunit.Abstractions;

namespace SqlSense.Core.Tests
{
    public class SqlClassifierTests
    {
        private readonly ITestOutputHelper _output;

        public SqlClassifierTests(ITestOutputHelper output) => _output = output;

        /// <summary>The class of the first span whose text is <paramref name="text"/>.</summary>
        private static SqlClass Of(string line, string text, int state = SqlClassifier.Code)
        {
            var spans = new List<ClassifiedSpan>();
            SqlClassifier.ClassifyLine(line, state, spans);
            foreach (var s in spans)
                if (line.Substring(s.Start, s.Length) == text) return s.Class;
            throw new InvalidOperationException($"no span '{text}' in: {string.Join(" ", spans.Select(s => line.Substring(s.Start, s.Length)))}");
        }

        /// <summary>Every span as text=Class, names and punctuation left out.</summary>
        private static string Show(string line, int state = SqlClassifier.Code)
        {
            var spans = new List<ClassifiedSpan>();
            SqlClassifier.ClassifyLine(line, state, spans);
            return string.Join(" ", spans.Where(s => s.Class != SqlClass.Identifier && s.Class != SqlClass.Punctuation)
                .Select(s => line.Substring(s.Start, s.Length) + "=" + s.Class));
        }

        private static int EndState(string line, int state = SqlClassifier.Code) => SqlClassifier.ClassifyLine(line, state, new List<ClassifiedSpan>());

        [Fact]
        public void A_plain_query()
        {
            Assert.Equal(
                "SELECT=Keyword TOP=Keyword 10=Number COUNT=Function *=Operator FROM=Keyword WHERE=Keyword >==Operator @min=Variable AND=OperatorKeyword IS=OperatorKeyword NOT=OperatorKeyword NULL=OperatorKeyword",
                Show("SELECT TOP (10) c.Name, COUNT(*) FROM dbo.Customers c WHERE c.Total >= @min AND c.City IS NOT NULL"));
        }

        [Fact]
        public void Spans_are_in_order_and_inside_the_line()
        {
            var line = "SELECT a.[b c], N'x''y', 0x1F + $1.5 -- done";
            var spans = SqlClassifier.Classify(line);
            var at = 0;
            foreach (var s in spans)
            {
                Assert.True(s.Start >= at && s.Length > 0 && s.End <= line.Length, s.ToString());
                at = s.End;
            }
        }

        // ------------------------------------------------------------------ names that look like keywords

        [Theory]
        [InlineData("SELECT output, name FROM t", "output")]
        [InlineData("SELECT t.output FROM t", "output")]
        [InlineData("SELECT a, output, b FROM t", "output")]
        [InlineData("SELECT (a + b) output FROM t", "output")]
        [InlineData("WHERE output = 1", "output")]
        [InlineData("SELECT name, value, status, type, level FROM t", "name")]
        [InlineData("SELECT name, value, status, type, level FROM t", "type")]
        [InlineData("SELECT name, value, status, type, level FROM t", "level")]
        [InlineData("SELECT try, catch FROM t", "try")]
        [InlineData("SELECT apply FROM t", "apply")]
        [InlineData("SELECT rows, first, next, only FROM t", "rows")]
        [InlineData("SELECT rows, first, next, only FROM t", "next")]
        [InlineData("SELECT offset FROM t", "offset")]
        [InlineData("SELECT throw FROM t", "throw")]
        [InlineData("SELECT t.partition, source, target FROM t", "source")]
        [InlineData("SELECT t.[select], t.date, t.time FROM t", "date")]
        [InlineData("SELECT date, time, text FROM t", "date")]
        [InlineData("WHERE date > @d AND time < @t", "time")]
        [InlineData("SELECT x.key, x.value FROM OPENJSON(@j) x", "key")]
        [InlineData("SELECT max FROM t", "max")]
        [InlineData("SELECT local, static FROM t", "static")]
        [InlineData("INSERT INTO log (a, b) VALUES (1, 2)", "log")]
        [InlineData("SELECT using FROM t", "using")]
        [InlineData("SELECT p.xp_total, sp_id FROM dbo.Players p WHERE xp_level > 3", "xp_total")]
        [InlineData("SELECT p.xp_total, sp_id FROM dbo.Players p WHERE xp_level > 3", "sp_id")]
        [InlineData("SELECT p.xp_total, sp_id FROM dbo.Players p WHERE xp_level > 3", "xp_level")]
        [InlineData("    xp_total,", "xp_total")]
        [InlineData("    sp_id", "sp_id")]
        [InlineData("    p.xp_total > 3", "xp_total")]
        [InlineData("SELECT Id, RowVersion FROM dbo.Orders WHERE RowVersion = @rv", "RowVersion")]
        [InlineData("SELECT datetime, bit, float FROM t WHERE uniqueidentifier = @u", "datetime")]
        [InlineData("SELECT datetime, bit, float FROM t WHERE uniqueidentifier = @u", "bit")]
        [InlineData("SELECT datetime, bit, float FROM t WHERE uniqueidentifier = @u", "float")]
        [InlineData("SELECT datetime, bit, float FROM t WHERE uniqueidentifier = @u", "uniqueidentifier")]
        [InlineData("    AND int = 1", "int")]
        [InlineData("CREATE INDEX ix ON log (a)", "log")]
        [InlineData("CREATE INDEX ix ON log (a) INCLUDE (b) WHERE a > 1", "log")]
        [InlineData("SELECT * FROM log (NOLOCK)", "log")]
        [InlineData("JOIN rank (INDEX(ix_rank), NOLOCK) r ON r.id = t.id", "rank")]
        [InlineData("JOIN rank (INDEX = ix_rank) r ON r.id = t.id", "rank")]
        [InlineData("SELECT COUNT(*) rows, SUM(x) row FROM t", "rows")]
        [InlineData("SELECT COUNT(*) rows, SUM(x) row FROM t", "row")]
        [InlineData("SELECT @x rows", "rows")]
        [InlineData("WHERE range BETWEEN @lo AND @hi", "range")]
        [InlineData("SELECT * FROM sys.partitions p WHERE rows BETWEEN 1 AND 5", "rows")]
        [InlineData("CASE WHEN matched = 1 THEN 1 END", "matched")]
        [InlineData("SELECT SUM(r.Qty) returns FROM dbo.R r", "returns")]
        [InlineData("SELECT followers, following FROM dbo.Users ORDER BY following DESC", "following")]
        [InlineData("SELECT COUNT(*) following, preceding, unbounded FROM t", "following")]
        [InlineData("SELECT COUNT(*) following, preceding, unbounded FROM t", "preceding")]
        [InlineData("SELECT COUNT(*) following, preceding, unbounded FROM t", "unbounded")]
        [InlineData("SELECT @today AS date, @amount AS money", "date")]
        [InlineData("SELECT @today AS date, @amount AS money", "money")]
        [InlineData("SELECT total money, created date FROM t", "money")]
        [InlineData("SELECT total money, created date FROM t", "date")]
        [InlineData("SELECT a date, b time", "date")]
        [InlineData("SELECT a date, b time", "time")]
        [InlineData("SELECT @amount money", "money")]
        [InlineData("SELECT x, (SELECT MAX(d) FROM u) date FROM t", "date")]
        [InlineData("SELECT a, throw, b FROM t", "throw")]
        [InlineData("SELECT a, offset, rows FROM t", "offset")]
        [InlineData("SELECT a output, inserted.b FROM t", "output")]
        public void A_name_is_not_painted_as_a_keyword(string line, string word)
        {
            Assert.Equal(SqlClass.Identifier, Of(line, word));
        }

        [Theory]
        [InlineData("BEGIN TRY", "TRY", SqlClass.Keyword)]
        [InlineData("END CATCH", "CATCH", SqlClass.Keyword)]
        [InlineData("THROW;", "THROW", SqlClass.Keyword)]
        [InlineData("    THROW 50001, 'no', 1;", "THROW", SqlClass.Keyword)]
        [InlineData("CROSS APPLY dbo.f(t.id) x", "APPLY", SqlClass.OperatorKeyword)]
        [InlineData("OUTER APPLY (SELECT 1) x", "APPLY", SqlClass.OperatorKeyword)]
        [InlineData("ROW_NUMBER() OVER (PARTITION BY a ORDER BY b)", "PARTITION", SqlClass.Keyword)]
        [InlineData("OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", "OFFSET", SqlClass.Keyword)]
        [InlineData("OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", "ROWS", SqlClass.Keyword)]
        [InlineData("OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", "NEXT", SqlClass.Keyword)]
        [InlineData("OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY", "ONLY", SqlClass.Keyword)]
        [InlineData("SELECT TOP 5 WITH TIES a FROM t", "TIES", SqlClass.Keyword)]
        [InlineData("WHEN NOT MATCHED BY SOURCE THEN DELETE", "MATCHED", SqlClass.Keyword)]
        [InlineData("WHEN NOT MATCHED BY SOURCE THEN DELETE", "SOURCE", SqlClass.Keyword)]
        [InlineData("CREATE PROC p @total int OUTPUT, @n varchar(50) = NULL OUT AS", "OUTPUT", SqlClass.Keyword)]
        [InlineData("CREATE PROC p @total int OUTPUT, @n varchar(50) = NULL OUT AS", "OUT", SqlClass.Keyword)]
        [InlineData("EXEC p @a, @b OUTPUT;", "OUTPUT", SqlClass.Keyword)]
        [InlineData("OUTPUT inserted.Id, deleted.Name INTO @t", "OUTPUT", SqlClass.Keyword)]
        [InlineData("@rows dbo.IdList READONLY", "READONLY", SqlClass.Keyword)]
        [InlineData("    @c tt READONLY,", "READONLY", SqlClass.Keyword)]
        [InlineData("CREATE PROC p @c dbo.tt READONLY AS", "READONLY", SqlClass.Keyword)]
        [InlineData("BEGIN CATCH THROW; END CATCH", "THROW", SqlClass.Keyword)]
        [InlineData("IF @x = 1 THROW 50001, 'a', 1", "THROW", SqlClass.Keyword)]
        [InlineData("ORDER BY id OFFSET (@p - 1) * @n ROWS", "OFFSET", SqlClass.Keyword)]
        [InlineData("ORDER BY id OFFSET (@p - 1) * @n ROWS", "ROWS", SqlClass.Keyword)]
        [InlineData("FETCH NEXT @n ROWS ONLY", "ROWS", SqlClass.Keyword)]
        [InlineData("OUTPUT s.Id, inserted.Id INTO @map;", "OUTPUT", SqlClass.Keyword)]
        [InlineData("OUTPUT i.id", "OUTPUT", SqlClass.Keyword)]
        [InlineData("UPDATE t SET a = 1 OUTPUT s.Id, deleted.a INTO @map", "OUTPUT", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING)", "ROWS", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING)", "PRECEDING", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS BETWEEN 1 PRECEDING AND 1 FOLLOWING)", "FOLLOWING", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "RANGE", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "UNBOUNDED", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "PRECEDING", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS 2 PRECEDING)", "ROWS", SqlClass.Keyword)]
        [InlineData("WHEN MATCHED THEN UPDATE SET a = 1", "MATCHED", SqlClass.Keyword)]
        [InlineData("WHEN MATCHED AND s.x > 1 THEN", "MATCHED", SqlClass.Keyword)]
        [InlineData("WHEN NOT MATCHED", "MATCHED", SqlClass.Keyword)]
        [InlineData(") RETURNS int", "RETURNS", SqlClass.Keyword)]
        [InlineData("RETURNS @t TABLE (id int)", "RETURNS", SqlClass.Keyword)]
        [InlineData("RETURNS TABLE", "RETURNS", SqlClass.Keyword)]
        [InlineData("@rows IdList READONLY,", "IdList", SqlClass.Identifier)]
        [InlineData("MERGE dbo.T AS t USING dbo.S AS s ON t.id = s.id", "USING", SqlClass.Keyword)]
        [InlineData("SET NOCOUNT ON;", "NOCOUNT", SqlClass.Keyword)]
        [InlineData("FROM t WITH (NOLOCK)", "NOLOCK", SqlClass.Keyword)]
        [InlineData("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED", "UNCOMMITTED", SqlClass.Keyword)]
        [InlineData("SET TRANSACTION ISOLATION LEVEL SNAPSHOT", "SNAPSHOT", SqlClass.Keyword)]
        [InlineData("SELECT d AT TIME ZONE 'UTC'", "ZONE", SqlClass.Keyword)]
        [InlineData("FOR XML PATH('')", "PATH", SqlClass.Keyword)]
        [InlineData("FOR JSON AUTO", "JSON", SqlClass.Keyword)]
        [InlineData("CREATE SEQUENCE dbo.s", "SEQUENCE", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "ROWS", SqlClass.Keyword)]
        [InlineData("SUM(x) OVER (ORDER BY d ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)", "ROW", SqlClass.Keyword)]
        [InlineData("DECLARE c CURSOR LOCAL FAST_FORWARD FOR", "LOCAL", SqlClass.Keyword)]
        [InlineData("GO", "GO", SqlClass.Keyword)]
        [InlineData("OUTPUT $action, inserted.Id", "$action", SqlClass.Keyword)]
        public void A_soft_keyword_is_one_where_the_line_says_so(string line, string word, SqlClass expected)
        {
            Assert.Equal(expected, Of(line, word));
        }

        // ------------------------------------------------------------------ functions, types, system objects

        [Theory]
        [InlineData("SELECT GETDATE(), ISNULL(a, 0)", "GETDATE", SqlClass.Function)]
        [InlineData("SELECT LEFT(name, 1)", "LEFT", SqlClass.Function)]
        [InlineData("LEFT JOIN t ON 1 = 1", "LEFT", SqlClass.OperatorKeyword)]
        [InlineData("SELECT COALESCE(a, b), CONVERT(int, c)", "COALESCE", SqlClass.Function)]
        [InlineData("SELECT CURRENT_TIMESTAMP", "CURRENT_TIMESTAMP", SqlClass.Function)]
        [InlineData("SELECT @@ROWCOUNT, @@spid", "@@ROWCOUNT", SqlClass.Function)]
        [InlineData("SELECT t.count, len FROM t", "len", SqlClass.Identifier)]
        [InlineData("SELECT dbo.len(a)", "len", SqlClass.Identifier)]
        [InlineData("FROM OPENJSON(@j) WITH (id int)", "OPENJSON", SqlClass.Function)]
        [InlineData("INSERT INTO OPENROWSET('p', 'c', 'q') VALUES (1)", "OPENROWSET", SqlClass.Function)]
        [InlineData("INSERT INTO OPENQUERY(srv, 'SELECT a FROM t') VALUES (1)", "OPENQUERY", SqlClass.Function)]
        [InlineData("SELECT value FROM STRING_SPLIT(@s, ',')", "STRING_SPLIT", SqlClass.Function)]
        [InlineData("JOIN t ON ISNULL(a.x, 0) = b.x", "ISNULL", SqlClass.Function)]
        [InlineData("JOIN t ON LEFT(a.x, 2) IN ('ab', 'cd')", "LEFT", SqlClass.Function)]
        [InlineData("CROSS APPLY (SELECT MAX(x) m FROM u) q", "MAX", SqlClass.Function)]
        public void Functions(string line, string word, SqlClass expected) => Assert.Equal(expected, Of(line, word));

        [Theory]
        [InlineData("DECLARE @a int, @b nvarchar(max), @c date", "int", SqlClass.DataType)]
        [InlineData("DECLARE @a int, @b nvarchar(max), @c date", "nvarchar", SqlClass.DataType)]
        [InlineData("DECLARE @a int, @b nvarchar(max), @c date", "max", SqlClass.Keyword)]
        [InlineData("DECLARE @a int, @b nvarchar(max), @c date", "date", SqlClass.DataType)]
        [InlineData("DECLARE @t TABLE (id int)", "TABLE", SqlClass.DataType)]
        [InlineData("CREATE TABLE t (id int)", "TABLE", SqlClass.Keyword)]
        [InlineData("    created date NOT NULL,", "date", SqlClass.DataType)]
        [InlineData("    body xml,", "xml", SqlClass.DataType)]
        [InlineData("SELECT CAST(a AS date), CONVERT(time, b)", "date", SqlClass.DataType)]
        [InlineData("SELECT CAST(a AS date), CONVERT(time, b)", "time", SqlClass.DataType)]
        [InlineData("SELECT t.int FROM t", "int", SqlClass.Identifier)]
        [InlineData("SELECT t.created date FROM t", "date", SqlClass.Identifier)]
        [InlineData("SELECT * FROM OPENJSON(@j) WITH (id int '$.id', created date)", "int", SqlClass.DataType)]
        [InlineData("SELECT * FROM OPENJSON(@j) WITH (id int '$.id', created date)", "date", SqlClass.DataType)]
        [InlineData("CREATE TABLE t (RowVersion rowversion NOT NULL, d datetime)", "rowversion", SqlClass.DataType)]
        [InlineData("CREATE TABLE t (RowVersion rowversion NOT NULL, d datetime)", "RowVersion", SqlClass.Identifier)]
        [InlineData("CREATE TABLE t (RowVersion rowversion NOT NULL, d datetime)", "datetime", SqlClass.DataType)]
        [InlineData("    @d AS date,", "date", SqlClass.DataType)]
        [InlineData("DECLARE @d AS date = GETDATE()", "date", SqlClass.DataType)]
        [InlineData("CREATE PROC p @a int, @d date AS SELECT 1", "date", SqlClass.DataType)]
        [InlineData("CREATE TYPE dbo.Code FROM varchar(10) NOT NULL", "varchar", SqlClass.DataType)]
        [InlineData("ALTER TABLE t ADD c bit NOT NULL", "bit", SqlClass.DataType)]
        [InlineData("SELECT CONVERT(varchar(10), x), CAST(y AS float)", "varchar", SqlClass.DataType)]
        [InlineData("SELECT CONVERT(varchar(10), x), CAST(y AS float)", "float", SqlClass.DataType)]
        [InlineData("DECLARE @t TABLE (a date); SELECT 1", "date", SqlClass.DataType)]
        public void Data_types(string line, string word, SqlClass expected) => Assert.Equal(expected, Of(line, word));

        [Theory]
        // The type in CAST(@variable AS …), and the later parameters of a line of a parameter list.
        [InlineData("SET @n = CAST(@s AS int);", "int", SqlClass.DataType)]
        [InlineData("WHERE Id = TRY_CAST(@id AS bigint)", "bigint", SqlClass.DataType)]
        [InlineData("SELECT CAST(@d AS date)", "date", SqlClass.DataType)]
        [InlineData("CASE WHEN @z IS NULL THEN 0 ELSE CAST(@z AS bigint) END", "bigint", SqlClass.DataType)]
        [InlineData("SELECT CAST(@d AS date) AS date", "date", SqlClass.DataType)]
        [InlineData("    @a AS int, @b AS date", "int", SqlClass.DataType)]
        [InlineData("    @a AS int, @b AS date", "date", SqlClass.DataType)]
        [InlineData("    @a AS varchar(10) = NULL, @b AS date, @c AS bit", "bit", SqlClass.DataType)]
        [InlineData("    @a int, @b AS date", "date", SqlClass.DataType)]
        [InlineData("CREATE PROC p (@a AS int, @b AS date) AS", "date", SqlClass.DataType)]
        // Column lists after a SELECT that ended earlier on the line.
        [InlineData("IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE name = 'Flag') ALTER TABLE dbo.T ADD Flag bit NOT NULL DEFAULT 0;", "bit", SqlClass.DataType)]
        [InlineData("IF NOT EXISTS (SELECT 1 FROM t) ALTER TABLE t ADD a int NOT NULL DEFAULT (0), b date", "date", SqlClass.DataType)]
        [InlineData("IF EXISTS (SELECT 1 FROM t) ALTER TABLE t ALTER COLUMN a date NOT NULL", "date", SqlClass.DataType)]
        [InlineData("IF NOT EXISTS (SELECT 1 FROM t) CREATE TABLE t (id int NOT NULL, name varchar(50))", "int", SqlClass.DataType)]
        [InlineData("IF NOT EXISTS (SELECT 1 FROM t) CREATE TABLE t (id int NOT NULL, name varchar(50))", "varchar", SqlClass.DataType)]
        [InlineData("IF OBJECT_ID('x') IS NULL AND NOT EXISTS (SELECT 1) CREATE TABLE [dbo].[t] (created date)", "date", SqlClass.DataType)]
        [InlineData("IF NOT EXISTS (SELECT 1) CREATE TABLE tempdb..#t (created date)", "date", SqlClass.DataType)]
        // What may follow a declared type.
        [InlineData("    CustomerId int FOREIGN KEY REFERENCES dbo.Customers (Id),", "int", SqlClass.DataType)]
        [InlineData("    Total money INDEX ix_total,", "money", SqlClass.DataType)]
        [InlineData("    Card varchar(20) ENCRYPTED WITH (COLUMN_ENCRYPTION_KEY = k),", "varchar", SqlClass.DataType)]
        [InlineData("    Secret date HIDDEN,", "date", SqlClass.DataType)]
        [InlineData("    Email varchar(100) MASKED WITH (FUNCTION = 'email()') NULL,", "varchar", SqlClass.DataType)]
        [InlineData("    a int SPARSE, b uniqueidentifier ROWGUIDCOL, c date GENERATED ALWAYS AS ROW START,", "int", SqlClass.DataType)]
        [InlineData("    a int SPARSE, b uniqueidentifier ROWGUIDCOL, c date GENERATED ALWAYS AS ROW START,", "uniqueidentifier", SqlClass.DataType)]
        [InlineData("    a int SPARSE, b uniqueidentifier ROWGUIDCOL, c date GENERATED ALWAYS AS ROW START,", "date", SqlClass.DataType)]
        [InlineData("    a int CONSTRAINT pk PRIMARY KEY, b int UNIQUE, c int CHECK (c > 0), d bit DEFAULT 0, e int IDENTITY,", "bit", SqlClass.DataType)]
        [InlineData("CREATE SEQUENCE dbo.Seq AS bigint START WITH 1", "bigint", SqlClass.DataType)]
        [InlineData("ALTER SEQUENCE [Seq] AS int", "int", SqlClass.DataType)]
        [InlineData("SELECT IDENTITY(int, 1, 1) AS id INTO #t", "int", SqlClass.DataType)]
        // CHAR and NCHAR are functions too.
        [InlineData("SET @crlf = CHAR(13) + CHAR(10);", "CHAR", SqlClass.Function)]
        [InlineData("SELECT REPLACE(x, CHAR(9), ' '), NCHAR(160)", "CHAR", SqlClass.Function)]
        [InlineData("SELECT REPLACE(x, CHAR(9), ' '), NCHAR(160)", "NCHAR", SqlClass.Function)]
        [InlineData("DECLARE @c char(3), @n nchar(1)", "char", SqlClass.DataType)]
        [InlineData("DECLARE @c char(3), @n nchar(1)", "nchar", SqlClass.DataType)]
        [InlineData("    code char(3) NOT NULL,", "char", SqlClass.DataType)]
        [InlineData("SELECT CAST(x AS char(10)), CONVERT(nchar(2), y)", "char", SqlClass.DataType)]
        [InlineData("SELECT CAST(x AS char(10)), CONVERT(nchar(2), y)", "nchar", SqlClass.DataType)]
        [InlineData("SELECT t.char, nchar FROM t", "char", SqlClass.Identifier)]
        [InlineData("SELECT t.char, nchar FROM t", "nchar", SqlClass.Identifier)]
        [InlineData("INSERT INTO char (a) VALUES (1)", "char", SqlClass.Identifier)]
        // A function after ON whose comparison, or whose other arguments, are on the next line.
        [InlineData("    ON ISNULL(a.x, 0)", "ISNULL", SqlClass.Function)]
        [InlineData("JOIN b ON COALESCE(a.Id,", "COALESCE", SqlClass.Function)]
        [InlineData("JOIN b ON ISNULL(a.Id,", "ISNULL", SqlClass.Function)]
        [InlineData("JOIN b ON LEFT(name, 3)", "LEFT", SqlClass.Function)]
        [InlineData("JOIN b WITH (INDEX(ix)) ON UPPER(a.Code)", "UPPER", SqlClass.Function)]
        // Frames and samples.
        [InlineData("FROM dbo.Big TABLESAMPLE (1000 ROWS)", "ROWS", SqlClass.Keyword)]
        [InlineData("FROM dbo.Big TABLESAMPLE (10 PERCENT)", "PERCENT", SqlClass.Keyword)]
        [InlineData("    SUM(x) OVER (ORDER BY d ROWS BETWEEN", "ROWS", SqlClass.Keyword)]
        [InlineData("    SUM(x) OVER (PARTITION BY a ORDER BY t.d DESC, e RANGE BETWEEN", "RANGE", SqlClass.Keyword)]
        [InlineData("        ORDER BY d ROWS BETWEEN", "ROWS", SqlClass.Keyword)]
        public void What_the_review_found(string line, string word, SqlClass expected) => Assert.Equal(expected, Of(line, word));

        [Theory]
        // The parameters of a routine named like a built-in function.
        [InlineData("CREATE FUNCTION dbo.Trim (@s AS varchar(100)) RETURNS varchar(100)", "varchar", SqlClass.DataType)]
        [InlineData("CREATE FUNCTION dbo.Concat (@a AS int, @b AS date)", "int", SqlClass.DataType)]
        [InlineData("CREATE FUNCTION dbo.Concat (@a AS int, @b AS date)", "date", SqlClass.DataType)]
        [InlineData("CREATE OR ALTER FUNCTION dbo.Format(@s AS nvarchar(50))", "nvarchar", SqlClass.DataType)]
        [InlineData("ALTER FUNCTION dbo.Left (@s AS varchar(10), @n AS int)", "int", SqlClass.DataType)]
        [InlineData("CREATE PROCEDURE dbo.Format (@s AS varchar(100), @n int)", "varchar", SqlClass.DataType)]
        [InlineData("CREATE PROCEDURE dbo.Format (@s AS varchar(100), @n int)", "int", SqlClass.DataType)]
        [InlineData("CREATE FUNCTION Trim (@s AS varchar(100))", "varchar", SqlClass.DataType)]
        [InlineData("CREATE PROC Format (@s AS date)", "date", SqlClass.DataType)]
        [InlineData("CREATE FUNCTION [dbo].Trim (@s AS date)", "date", SqlClass.DataType)]
        // … while in a call of the built-in one it is still a value and its alias.
        [InlineData("DECLARE @x int = TRIM(@a AS date)", "date", SqlClass.Identifier)]
        [InlineData("CREATE PROC p AS SELECT CONCAT(@a AS date)", "date", SqlClass.Identifier)]
        // In a partition function it can only be the type.
        [InlineData("CREATE PARTITION FUNCTION pf (char(3)) AS RANGE LEFT FOR VALUES ('a')", "char", SqlClass.DataType)]
        [InlineData("CREATE PARTITION FUNCTION dbo.[pf] (nchar(3))", "nchar", SqlClass.DataType)]
        [InlineData("CREATE PARTITION FUNCTION pf (int) AS RANGE RIGHT FOR VALUES (1, 100)", "int", SqlClass.DataType)]
        [InlineData("CREATE PARTITION FUNCTION pf (datetime2(3)) AS RANGE RIGHT", "datetime2", SqlClass.DataType)]
        [InlineData("SELECT $PARTITION.pf(date) FROM t", "date", SqlClass.Identifier)]
        [InlineData("SELECT dbo.fn(date), function pf (int) FROM t", "date", SqlClass.Identifier)]
        [InlineData("CREATE FUNCTION dbo.pf (date) RETURNS int", "date", SqlClass.Identifier)]
        // char( where the type cannot be told from the function on this line: plain.
        [InlineData("        nchar(max)", "nchar", SqlClass.Identifier)]
        [InlineData("        NCHAR(160),", "NCHAR", SqlClass.Identifier)]
        [InlineData("        char(8) NOT NULL,", "char", SqlClass.Identifier)]
        [InlineData("        AS char(10) COLLATE Latin1_General_CI_AS)", "char", SqlClass.Identifier)]
        // … but a call that starts a line is a call when its argument, or what follows it, says so.
        [InlineData("    CHAR(13) + CHAR(10) AS crlf,", "CHAR", SqlClass.Function)]
        [InlineData("    CHAR(13) + 'x'", "CHAR", SqlClass.Function)]
        [InlineData("    AS char(", "char", SqlClass.Identifier)] // while it is typed: not a call yet
        [InlineData("    AS char(10", "char", SqlClass.Identifier)]
        [InlineData("    char(", "char", SqlClass.Identifier)]
        [InlineData("    CHAR(13", "CHAR", SqlClass.Identifier)]
        [InlineData("SET @x = CHAR(13", "CHAR", SqlClass.Function)]
        [InlineData("    CHAR(@code)", "CHAR", SqlClass.Function)]
        [InlineData("    CHAR(65 + n)", "CHAR", SqlClass.Function)]
        [InlineData("    AS CHAR(65) + 'x'", "CHAR", SqlClass.Function)]
        [InlineData("    NCHAR(160) AS nbsp,", "NCHAR", SqlClass.Function)]
        [InlineData("    CHAR(n),", "CHAR", SqlClass.Function)]
        [InlineData("    AS NCHAR(@c))", "NCHAR", SqlClass.Function)]
        [InlineData("        AS char(10))", "char", SqlClass.Identifier)]
        [InlineData("        char(8), d, 112)", "char", SqlClass.Identifier)]
        [InlineData("    nchar(2)", "nchar", SqlClass.Identifier)]
        // … and where it can, as before.
        [InlineData("    + CHAR(13)", "CHAR", SqlClass.Function)]
        [InlineData("    , CHAR(13) AS cr", "CHAR", SqlClass.Function)]
        [InlineData("SELECT x AS y, CHAR(10)", "CHAR", SqlClass.Function)]
        [InlineData("SELECT dbo.pf(CHAR(65))", "CHAR", SqlClass.Function)]
        [InlineData("CREATE FUNCTION f (@a int) RETURNS int AS BEGIN RETURN (ASCII(CHAR(@a))) END", "CHAR", SqlClass.Function)]
        [InlineData("    AS char(10),", "char", SqlClass.Identifier)]
        [InlineData("SELECT CAST(x AS char(10))", "char", SqlClass.DataType)]
        // A full-text index's column and its language are no expression.
        [InlineData("    ON log (a LANGUAGE 1033)", "log", SqlClass.Identifier)]
        [InlineData("    ON log (a LANGUAGE 1033, b LANGUAGE 0x0409)", "log", SqlClass.Identifier)]
        [InlineData("    ON log (a LANGUAGE 'English')", "log", SqlClass.Identifier)]
        [InlineData("    ON log (a LANGUAGE 1033, b LANGUAGE 'English')", "log", SqlClass.Identifier)]
        [InlineData("    ON LOG(a.x, 'English')", "LOG", SqlClass.Function)]
        [InlineData("    ON ISNULL(language, 'English')", "ISNULL", SqlClass.Function)]
        [InlineData("    ON LOG(a.x + 1033)", "LOG", SqlClass.Function)]
        [InlineData("    ON ISNULL(a.language, 1033)", "ISNULL", SqlClass.Function)]
        // TABLESAMPLE in its other forms.
        [InlineData("FROM dbo.Big TABLESAMPLE SYSTEM (50 ROWS)", "ROWS", SqlClass.Keyword)]
        [InlineData("FROM dbo.Big TABLESAMPLE (CAST(@n AS int) ROWS)", "ROWS", SqlClass.Keyword)]
        [InlineData("FROM dbo.Big TABLESAMPLE SYSTEM (@n ROWS) REPEATABLE (1)", "ROWS", SqlClass.Keyword)]
        [InlineData("SELECT system (50 rows)", "rows", SqlClass.Identifier)]
        [InlineData("SELECT f(COUNT(*) rows)", "rows", SqlClass.Identifier)]
        [InlineData("FROM dbo.Big TABLESAMPLE (10 PERCENT) rows", "rows", SqlClass.Identifier)]
        public void What_the_second_review_found(string line, string word, SqlClass expected) => Assert.Equal(expected, Of(line, word));

        [Theory]
        [InlineData("SELECT offset, COUNT(*) rows FROM t", "rows")]
        [InlineData("SELECT offset, COUNT(*) rows FROM t", "offset")]
        [InlineData("SELECT x offset, 5 rows, @n row FROM t", "rows")]
        [InlineData("SELECT x offset, 5 rows, @n row FROM t", "row")]
        [InlineData("SELECT SUM(x) OVER (ORDER BY d) s FROM t WHERE rows BETWEEN", "rows")]
        [InlineData("    AND rows BETWEEN", "rows")]
        [InlineData("ORDER BY a, rows BETWEEN", "rows")]
        [InlineData("    AND t.range BETWEEN", "range")]
        [InlineData("SELECT (1000) rows", "rows")]
        [InlineData("SELECT f(1000 rows)", "rows")]
        [InlineData("CREATE INDEX ix ON log (a)", "log")]
        [InlineData("CREATE UNIQUE NONCLUSTERED INDEX ix ON log (a,", "log")]
        [InlineData("CREATE INDEX ix ON log (a DESC, b)", "log")]
        [InlineData("CREATE INDEX ix ON log (a); -- then", "log")]
        [InlineData("CREATE STATISTICS st ON log (a, b)", "log")]
        [InlineData("    ON log (a, b)", "log")]
        [InlineData("    ON log (a) WITH (ONLINE = ON)", "log")]
        [InlineData("SELECT @today AS date, @amount AS money", "money")]
        [InlineData("    @a AS total, @b AS date", "date")]
        [InlineData("DECLARE @x int = (SELECT @today AS date)", "date")]
        [InlineData("SELECT ISNULL(@a AS date)", "date")]
        [InlineData("SELECT sequence AS date", "date")]
        [InlineData("SELECT s.sequence AS date", "date")]
        [InlineData("SELECT (identity) int", "int")]
        [InlineData("SELECT total money, created date FROM (SELECT 1) t", "date")]
        [InlineData("IF EXISTS (SELECT 1) SELECT total money, created date FROM t", "date")]
        [InlineData("SELECT total money index, created date hidden FROM t", "money")]
        [InlineData("SELECT total money index, created date hidden FROM t", "date")]
        [InlineData("SELECT x FROM mytable (created date)", "date")]
        [InlineData("SELECT t.add, created date FROM t", "date")]
        public void The_fixes_paint_no_name(string line, string word) => Assert.Equal(SqlClass.Identifier, Of(line, word));

        [Fact]
        public void The_new_looks_along_a_line_are_bounded_too()
        {
            var piece = "ON ISNULL ( a , ORDER BY d ROWS BETWEEN offset , x AS date , ( CHAR ( 1 TABLESAMPLE ( 5 ROWS ) dbo . Seq AS int , ADD c date , ";
            var line = string.Concat(Enumerable.Repeat(piece, 10000)) + "ORDER BY d ROWS BETWEEN";
            var spans = new List<ClassifiedSpan>();
            SqlClassifier.ClassifyLine(piece, SqlClassifier.Code, spans);
            spans.Clear();
            var watch = Stopwatch.StartNew();
            var state = SqlClassifier.ClassifyLine(line, SqlClassifier.Code, spans);
            _output.WriteLine($"one line of {line.Length / 1024} KB, {spans.Count} spans: {watch.Elapsed.TotalMilliseconds:F0} ms");
            Assert.Equal(SqlClassifier.ScanLine(line, 0, line.Length, SqlClassifier.Code), state);
            Assert.True(watch.Elapsed.TotalSeconds < 10, watch.Elapsed.ToString());
        }

        [Fact]
        public void The_reserved_words_can_be_made_ready_ahead()
        {
            SqlVocabulary.Warm();
            SqlVocabulary.Warm();
            Assert.True(SqlVocabulary.IsReservedWord("select"));
            Assert.False(SqlVocabulary.IsReservedWord("customers"));
        }

        [Theory]
        [InlineData("SELECT * FROM sys.objects o", "sys", SqlClass.SystemObject)]
        [InlineData("SELECT * FROM sys.objects o", "objects", SqlClass.SystemObject)]
        [InlineData("FROM master.sys.databases", "databases", SqlClass.SystemObject)]
        [InlineData("FROM master.sys.databases", "master", SqlClass.Identifier)]
        [InlineData("FROM INFORMATION_SCHEMA.COLUMNS", "COLUMNS", SqlClass.SystemObject)]
        [InlineData("EXEC sp_executesql @sql", "sp_executesql", SqlClass.SystemObject)]
        [InlineData("EXEC master.dbo.xp_cmdshell 'dir'", "xp_cmdshell", SqlClass.SystemObject)]
        [InlineData("SELECT sys FROM t", "sys", SqlClass.Identifier)]
        [InlineData("EXEC @rc = master.dbo.sp_addmessage @n", "sp_addmessage", SqlClass.SystemObject)]
        [InlineData("EXECUTE master..xp_cmdshell 'dir'", "xp_cmdshell", SqlClass.SystemObject)]
        [InlineData("sp_who2", "sp_who2", SqlClass.SystemObject)]
        [InlineData("sp_helptext 'dbo.p'", "sp_helptext", SqlClass.SystemObject)]
        [InlineData("sp_help Orders", "sp_help", SqlClass.SystemObject)]
        [InlineData("SET NOCOUNT ON; sp_rename 'a', 'b';", "sp_rename", SqlClass.SystemObject)]
        [InlineData("SELECT o.name FROM sys.objects o", "name", SqlClass.Identifier)]
        public void System_objects(string line, string word, SqlClass expected) => Assert.Equal(expected, Of(line, word));

        // ------------------------------------------------------------------ literals, names, operators

        [Fact]
        public void Strings_with_doubled_quotes_and_the_N_prefix()
        {
            Assert.Equal("SELECT=Keyword 'it''s'=String N'xin chào'=String ''=String", Show("SELECT 'it''s', N'xin chào', ''"));
            Assert.Equal("SELECT=Keyword n'a'=String", Show("SELECT n'a'"));
            Assert.Equal(SqlClass.Identifier, Of("SELECT Name FROM t", "Name"));
        }

        [Fact]
        public void A_keyword_inside_a_delimited_name_is_the_name()
        {
            Assert.Equal("SELECT=Keyword [select]=QuotedIdentifier [from]] where]=QuotedIdentifier \"order by\"=QuotedIdentifier FROM=Keyword [my table]=QuotedIdentifier",
                Show("SELECT [select], [from]] where], \"order by\" FROM [my table]"));
        }

        [Fact]
        public void An_open_bracket_ends_with_its_line()
        {
            Assert.Equal("SELECT=Keyword [abc FROM t=QuotedIdentifier", Show("SELECT [abc FROM t"));
            Assert.Equal(SqlClassifier.Code, EndState("SELECT [abc FROM t"));
            Assert.Equal(SqlClassifier.Code, EndState("SELECT \"abc"));
        }

        [Theory]
        [InlineData("1")]
        [InlineData("12.5")]
        [InlineData(".5")]
        [InlineData("1.")]
        [InlineData("1e5")]
        [InlineData("1.5E-3")]
        [InlineData("0x1F")]
        [InlineData("0x")]
        [InlineData("$1.5")]
        [InlineData("$100")]
        public void Numbers(string number)
        {
            Assert.Equal("SELECT=Keyword " + number + "=Number +=Operator 2=Number", Show("SELECT " + number + " + 2"));
            // What the engine's lexer calls one number is one number here too.
            var tokens = SqlLexer.Tokenize(number);
            Assert.True(tokens.Count == 1 && tokens[0].Kind == TokenKind.NumberLiteral, number);
        }

        [Fact]
        public void Variables_temp_tables_and_operators()
        {
            Assert.Equal("SET=Keyword @total=Variable +==Operator 1=Number", Show("SET @total += 1;"));
            Assert.Equal("SELECT=Keyword *=Operator INTO=Keyword #tmp=TempTable FROM=Keyword ##all=TempTable WHERE=Keyword <>=Operator 2=Number",
                Show("SELECT * INTO #tmp FROM ##all WHERE a <> 2"));
            Assert.Equal(SqlClass.Punctuation, Of("SELECT f(a), b;", "),"));
            Assert.Equal(SqlClass.Variable, Of("DECLARE @t TABLE (id int)", "@t"));
        }

        // ------------------------------------------------------------------ comments and the state between lines

        [Fact]
        public void Line_and_block_comments()
        {
            Assert.Equal("SELECT=Keyword 1=Number -- SELECT 'x' /* y=Comment", Show("SELECT 1 -- SELECT 'x' /* y"));
            Assert.Equal(SqlClassifier.Code, EndState("SELECT 1 -- SELECT 'x' /* y"));
            Assert.Equal("SELECT=Keyword /* a */=Comment 1=Number /*b*/=Comment", Show("SELECT /* a */ 1 /*b*/"));
            Assert.Equal("SELECT=Keyword '--'=String '/*'=String", Show("SELECT '--', '/*'"));
            Assert.Equal("SELECT=Keyword 1=Number -=Operator 2=Number /=Operator 3=Number", Show("SELECT 1 - 2 / 3"));
        }

        [Fact]
        public void Block_comments_nest_and_carry_over_lines()
        {
            Assert.Equal(1, EndState("SELECT 1 /* open"));
            Assert.Equal(2, EndState("SELECT 1 /* open /* deeper"));
            Assert.Equal(1, EndState("still */ one left", 2));
            Assert.Equal("still */ one left=Comment", Show("still */ one left", 2));
            Assert.Equal("end */=Comment SELECT=Keyword 2=Number", Show("end */ SELECT 2", 1));
            Assert.Equal(SqlClassifier.Code, EndState("end */ SELECT 2", 1));
            Assert.Equal("/* a /* b */ c */=Comment SELECT=Keyword", Show("/* a /* b */ c */ SELECT"));
            Assert.Equal("SELECT 'not a string=Comment", Show("SELECT 'not a string", 1));
            Assert.Equal(3, EndState("", 3));
        }

        [Fact]
        public void An_open_string_carries_over_lines()
        {
            Assert.Equal(SqlClassifier.InString, EndState("SET @s = 'first line"));
            Assert.Equal("SET=Keyword @s=Variable ==Operator N'first line=String", Show("SET @s = N'first line"));
            Assert.Equal("SELECT -- not code /* nor this=String", Show("SELECT -- not code /* nor this", SqlClassifier.InString));
            Assert.Equal(SqlClassifier.InString, EndState("SELECT -- not code /* nor this", SqlClassifier.InString));
            Assert.Equal("it''s the end'=String +=Operator @x=Variable", Show("it''s the end' + @x", SqlClassifier.InString));
            Assert.Equal(SqlClassifier.Code, EndState("it''s the end' + @x", SqlClassifier.InString));
            Assert.Equal(SqlClassifier.InString, EndState("SELECT 'a', 'b"));
        }

        [Fact]
        public void Scanning_a_line_gives_the_state_classifying_gives()
        {
            var lines = new[]
            {
                "SELECT 1 /* a", "/* b */ still", "done */ SELECT 'x", "y' + N'z", "''' -- c", "[a'b] 'q' \"w'\" /*", "*/", "",
                "SELECT $1.5, 0x1F, 1e5, @@ROWCOUNT, #t.[a]]b] FROM sys.objects -- 'no /*",
            };
            var all = string.Join("\n", lines);
            int a = SqlClassifier.Code, b = SqlClassifier.Code, offset = 0;
            var spans = new List<ClassifiedSpan>();
            foreach (var line in lines)
            {
                a = SqlClassifier.ClassifyLine(line, a, spans);
                b = SqlClassifier.ScanLine(all, offset, line.Length, b);
                Assert.Equal(a, b);
                offset += line.Length + 1;
            }
            Assert.Equal(SqlClassifier.Code, a);
        }

        [Fact]
        public void Comments_and_strings_are_where_the_engine_lexer_puts_them()
        {
            var script = string.Join("\n",
                "/* header /* nested */ still",
                "   comment */ SELECT a, 'text -- not a comment', N'multi",
                "line ''quoted'' /* not a comment */ end' AS [x -- y], \"z /* \" -- tail 'q'",
                "FROM t /* c1 */ WHERE a = 'b' /* c2",
                "*/ AND c = 0x1F;");
            var expected = new char[script.Length];
            foreach (var t in SqlLexer.Tokenize(script))
            {
                // "name" is a delimited name here (QUOTED_IDENTIFIER is on wherever SSMS connects); the lexer leaves that open.
                var mark = t.Kind == TokenKind.Comment ? 'C' : t.Kind == TokenKind.QuotedIdentifier || t.Text[0] == '"' ? 'Q' : t.Kind == TokenKind.StringLiteral ? 'S' : '.';
                for (var i = t.Start; i < t.End; i++) expected[i] = script[i] == '\n' ? '\n' : mark;
            }

            var actual = new StringBuilder();
            var state = SqlClassifier.Code;
            var spans = new List<ClassifiedSpan>();
            foreach (var line in script.Split('\n'))
            {
                spans.Clear();
                state = SqlClassifier.ClassifyLine(line, state, spans);
                var marks = new string('.', line.Length).ToCharArray();
                foreach (var s in spans)
                {
                    var mark = s.Class == SqlClass.Comment ? 'C' : s.Class == SqlClass.String ? 'S' : s.Class == SqlClass.QuotedIdentifier ? 'Q' : '.';
                    for (var i = s.Start; i < s.End; i++) marks[i] = mark;
                }
                if (actual.Length > 0) actual.Append('\n');
                actual.Append(marks);
            }
            Assert.Equal(new string(expected), actual.ToString());
        }

        [Fact]
        public void Odd_input_does_not_throw()
        {
            foreach (var line in new[] { "", " ", "'", "N'", "[", "\"", "/*", "*/", "--", "@", "@@", "$", "#", ".", "1e", "0x", "a.", ".a", "((", "é ñ 日本", "\t\r", "sys.", ".sys.", "OUTPUT", "x'" })
            {
                foreach (var state in new[] { SqlClassifier.Code, SqlClassifier.InString, 1, 5 })
                {
                    var spans = new List<ClassifiedSpan>();
                    var end = SqlClassifier.ClassifyLine(line, state, spans);
                    Assert.Equal(end, SqlClassifier.ScanLine(line, 0, line.Length, state));
                    Assert.All(spans, s => Assert.True(s.Start >= 0 && s.End <= line.Length && s.Length > 0));
                }
            }
            Assert.Equal(SqlClassifier.Code, SqlClassifier.ClassifyLine(null, SqlClassifier.Code, new List<ClassifiedSpan>()));
        }

        [Fact]
        public void A_very_long_line_costs_no_more_than_its_length()
        {
            // Every word here looks along the line for what decides it; the looking is bounded.
            var piece = "OFFSET ( a date ( rows output returns log ( NOLOCK x AS money CAST ( y AS throw 1 , ";
            var line = string.Concat(Enumerable.Repeat(piece, 20000));
            var spans = new List<ClassifiedSpan>();
            SqlClassifier.ClassifyLine(piece, SqlClassifier.Code, spans);
            spans.Clear();
            var watch = Stopwatch.StartNew();
            var state = SqlClassifier.ClassifyLine(line, SqlClassifier.Code, spans);
            _output.WriteLine($"one line of {line.Length / 1024} KB, {spans.Count} spans: {watch.Elapsed.TotalMilliseconds:F0} ms");
            Assert.Equal(SqlClassifier.ScanLine(line, 0, line.Length, SqlClassifier.Code), state);
            Assert.True(watch.Elapsed.TotalSeconds < 10, watch.Elapsed.ToString());
        }

        // ------------------------------------------------------------------ speed

        /// <summary>A script of about 50,000 lines like the ones people open: procedures, comments, strings, a long comment now and then.</summary>
        internal static string LargeScript(int procedures = 2500)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < procedures; i++)
            {
                sb.Append("-- Procedure ").Append(i).Append(": loads the orders of one customer\n");
                sb.Append("CREATE OR ALTER PROCEDURE dbo.LoadOrders_").Append(i).Append(" @CustomerId int, @From date = NULL, @Total money OUTPUT\n");
                sb.Append("AS\nBEGIN\n    SET NOCOUNT ON;\n");
                sb.Append("    /* Step ").Append(i).Append("\n       a comment over\n       three lines */\n");
                sb.Append("    DECLARE @msg nvarchar(200) = N'Customer ' + CAST(@CustomerId AS nvarchar(10)) + ' has no orders';\n");
                sb.Append("    BEGIN TRY\n");
                sb.Append("        SELECT o.OrderId, o.OrderDate, c.[Customer Name], SUM(l.Quantity * l.UnitPrice) AS Total, COUNT(*) AS Lines\n");
                sb.Append("        FROM dbo.Orders AS o\n");
                sb.Append("        INNER JOIN dbo.Customers AS c ON c.CustomerId = o.CustomerId\n");
                sb.Append("        LEFT JOIN dbo.OrderLines AS l ON l.OrderId = o.OrderId\n");
                sb.Append("        WHERE o.CustomerId = @CustomerId AND o.OrderDate >= ISNULL(@From, '19000101') AND o.Status IN (1, 2, 0x1F)\n");
                sb.Append("        GROUP BY o.OrderId, o.OrderDate, c.[Customer Name]\n");
                sb.Append("        ORDER BY o.OrderDate DESC OFFSET 0 ROWS FETCH NEXT 50 ROWS ONLY;\n");
                sb.Append("        SET @Total = @@ROWCOUNT * 1.5e0;\n");
                sb.Append("    END TRY\n    BEGIN CATCH\n        THROW;\n    END CATCH\nEND\nGO\n");
            }
            return sb.ToString();
        }

        [Fact]
        public void A_large_script_is_scanned_and_classified_quickly()
        {
            var script = LargeScript();
            var starts = new List<int> { 0 };
            for (var i = 0; i < script.Length; i++) if (script[i] == '\n') starts.Add(i + 1);
            var lineCount = starts.Count;
            starts.Add(script.Length + 1);
            Assert.True(lineCount > 50000, lineCount.ToString());

            // Warm up (JIT, and the reserved-word answers).
            var spans = new List<ClassifiedSpan>();
            for (var i = 0; i < 200; i++) SqlClassifier.ClassifyLine(script.Substring(starts[i], starts[i + 1] - 1 - starts[i]), 0, spans);
            for (var i = 0; i < 200; i++) SqlClassifier.ScanLine(script, starts[i], starts[i + 1] - 1 - starts[i], 0);

            // What opening the script and jumping to its end costs: the state of every line.
            var watch = Stopwatch.StartNew();
            var state = SqlClassifier.Code;
            for (var i = 0; i < lineCount; i++) state = SqlClassifier.ScanLine(script, starts[i], starts[i + 1] - 1 - starts[i], state);
            var scan = watch.Elapsed.TotalMilliseconds;
            Assert.Equal(SqlClassifier.Code, state);

            // What is never done at once in the editor (it classifies the lines on screen): every line in full.
            watch.Restart();
            state = SqlClassifier.Code;
            var total = 0;
            for (var i = 0; i < lineCount; i++)
            {
                spans.Clear();
                state = SqlClassifier.ClassifyLine(script.Substring(starts[i], starts[i + 1] - 1 - starts[i]), state, spans);
                total += spans.Count;
            }
            var classify = watch.Elapsed.TotalMilliseconds;

            // The engine's lexer over the same text, for comparison: what "lex it all again on each key" would cost.
            watch.Restart();
            var tokens = SqlLexer.Tokenize(script).Count;
            var lexer = watch.Elapsed.TotalMilliseconds;

            _output.WriteLine($"{lineCount} lines, {script.Length / 1024} KB: state scan {scan:F1} ms; classify all {classify:F1} ms " +
                              $"({classify * 1000 / lineCount:F2} µs a line, {total} spans); ScriptDom lexer {lexer:F1} ms ({tokens} tokens)");
            Assert.True(scan < 2000, $"state scan took {scan:F0} ms");
            Assert.True(classify < 10000, $"classifying took {classify:F0} ms");
        }
    }
}
