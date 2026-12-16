using System.Linq;
using SqlSense.Core.Completion;
using SqlSense.Core.Schema;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class SystemProcedureTests
    {
        private readonly CompletionEngine _engine = new CompletionEngine { NewLine = "\n" };

        private static DatabaseSchema Schema()
        {
            var s = TestSchema.Create();
            s.Schemas.Add("sys");
            s.Add(new DbObject("sys", "tables", DbObjectKind.View) { IsSystem = true });
            var rename = s.Add(new DbObject("sys", "sp_rename", DbObjectKind.Procedure) { IsSystem = true });
            rename.Parameters.Add(new DbParameter("@objname", "nvarchar(1035)", false, false, 1));
            rename.Parameters.Add(new DbParameter("@newname", "sysname", false, false, 2));
            rename.Parameters.Add(new DbParameter("@objtype", "varchar(13)", false, false, 3));
            s.Add(new DbObject("sys", "sp_executesql", DbObjectKind.Procedure) { IsSystem = true });
            s.Add(new DbObject("dbo", "sp_report", DbObjectKind.Procedure));
            return s;
        }

        /// <summary>"|" marks the caret.</summary>
        private CompletionResult Complete(string textWithCaret)
        {
            var caret = textWithCaret.IndexOf('|');
            return _engine.GetCompletions(textWithCaret.Remove(caret, 1), caret, Schema());
        }

        [Theory]
        [InlineData("EXEC sys.sp_ren|", "sp_rename")]
        [InlineData("EXEC sys.|", "sp_executesql")]
        [InlineData("EXEC sp_ren|", "sys.sp_rename")]
        [InlineData("EXECUTE sp_exec|", "sys.sp_executesql")]
        [InlineData("EXEC Shop.sys.sp_ren|", "sp_rename")]
        public void Exec_suggests_system_procedures_by_name_only(string sql, string expected)
        {
            Assert.Equal(expected, Complete(sql).Items[0].InsertText);
        }

        [Fact]
        public void The_description_lists_the_parameters()
        {
            Assert.Contains("@newname sysname", Complete("EXEC sys.sp_ren|").Items[0].Description);
        }

        [Fact]
        public void User_procedures_come_first()
        {
            Assert.Equal("dbo.sp_report", Complete("EXEC sp_|").Items[0].DisplayText);
            var all = Complete("EXEC |").Items;
            Assert.True(all.FindIndex(i => i.DisplayText == "sys.sp_rename") > all.FindIndex(i => i.DisplayText == "master"));
        }

        [Theory]
        [InlineData("ALTER PROCEDURE |")]
        [InlineData("DROP PROCEDURE sys.|")]
        [InlineData("SELECT * FROM sys.|")]
        public void Not_suggested_where_they_do_not_fit(string sql)
        {
            Assert.DoesNotContain(Complete(sql).Items, i => i.DisplayText.EndsWith("sp_rename"));
        }
    }
}
