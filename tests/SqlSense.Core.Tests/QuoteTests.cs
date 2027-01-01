using System.Linq;
using SqlSense.Core.Completion;
using SqlSense.Core.Lexing;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class QuoteTests
    {
        /// <summary>SQL Server's reserved keywords (the documented list).</summary>
        private const string ReservedWords =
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

        [Fact]
        public void Reserved_words_are_bracketed_in_any_case()
        {
            foreach (var word in ReservedWords.Split(' '))
            {
                var title = word.Substring(0, 1) + word.Substring(1).ToLowerInvariant();
                Assert.Equal("[" + word + "]", CompletionEngine.Quote(word));
                Assert.Equal("[" + title + "]", CompletionEngine.Quote(title));
                Assert.Equal("[" + word.ToLowerInvariant() + "]", CompletionEngine.Quote(word.ToLowerInvariant()));
            }
            Assert.Equal("[GO]", CompletionEngine.Quote("GO"));
        }

        [Fact]
        public void A_name_left_bare_is_one_identifier_to_the_lexer()
        {
            var names = ReservedWords.Split(' ')
                .Concat(SqlSense.Core.Language.SqlVocabulary.Keywords)
                .Concat(System.Enum.GetNames(typeof(Microsoft.SqlServer.TransactSql.ScriptDom.TSqlTokenType)))
                .Concat(new[] { "Customers", "OrderID", "_x", "a$b", "a#b", "a@b", "Ünïcode", "Output", "Partition", "Rows", "Offset", "Throw", "Nocount", "x1" });
            var bare = 0;
            foreach (var name in names.Distinct())
            {
                var quoted = CompletionEngine.Quote(name);
                if (quoted != name) continue;
                bare++;
                var tokens = SqlLexer.Tokenize(quoted);
                Assert.True(tokens.Count == 1 && tokens[0].Kind == TokenKind.Identifier, name);
            }
            Assert.True(bare >= 14);
        }

        [Fact]
        public void Other_names_are_bracketed_only_when_they_have_to_be()
        {
            Assert.Equal("Customers", CompletionEngine.Quote("Customers"));
            Assert.Equal("[Order Details]", CompletionEngine.Quote("Order Details"));
            Assert.Equal("[a]]b]", CompletionEngine.Quote("a]b"));
            Assert.Equal("[1st]", CompletionEngine.Quote("1st"));
            Assert.Equal("#temp", CompletionEngine.Quote("#temp"));
            Assert.Equal("@var", CompletionEngine.Quote("@var"));
            // Names to the parser wherever a name goes, though completion offers them as keywords.
            foreach (var soft in new[] { "Output", "Partition", "Rows", "Offset", "Throw", "Nocount", "Using" })
                Assert.Equal(soft, CompletionEngine.Quote(soft));
        }
    }
}
