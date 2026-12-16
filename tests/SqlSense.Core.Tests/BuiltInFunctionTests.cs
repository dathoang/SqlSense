using System;
using System.Linq;
using SqlSense.Core.Completion;
using SqlSense.Core.Language;
using SqlSense.Core.Schema;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class BuiltInFunctionTests
    {
        private readonly CompletionEngine _engine = new CompletionEngine { NewLine = "\n" };

        /// <summary>"|" marks the caret.</summary>
        private CompletionResult Complete(string textWithCaret, DatabaseSchema schema = null)
        {
            var caret = textWithCaret.IndexOf('|');
            return _engine.GetCompletions(textWithCaret.Remove(caret, 1), caret, schema);
        }

        [Fact]
        public void Names_are_unique()
        {
            var names = SqlVocabulary.Functions.Concat(SqlVocabulary.MoreFunctions).Concat(SqlVocabulary.TableFunctions).Select(f => f.Name).ToList();
            Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Theory]
        [InlineData("SELECT object_def|", "OBJECT_DEFINITION()")]
        [InlineData("SELECT serverp|", "SERVERPROPERTY()")]
        [InlineData("SELECT suser_sn|", "SUSER_SNAME()")]
        [InlineData("SELECT system_u|", "SYSTEM_USER")]
        [InlineData("SELECT @@proc|", "@@PROCID")]
        [InlineData("SELECT * FROM t WHERE x = hashb|", "HASHBYTES()")]
        public void Scalar_functions_are_suggested(string sql, string expected)
        {
            Assert.Equal(expected, Complete(sql).Items[0].InsertText);
        }

        [Theory]
        [InlineData("SELECT * FROM t WHERE x IN (se|", "SELECT")]
        [InlineData("SELECT a FROM t GROUP BY a ha|", "HAVING")]
        [InlineData("SELECT * FROM t WHERE exi|", "EXISTS")]
        public void Keywords_come_before_less_common_functions(string sql, string expected)
        {
            Assert.Equal(expected, Complete(sql).Items.First(i => i.Kind != CompletionItemKind.Snippet).DisplayText);
        }

        [Theory]
        [InlineData("SELECT * FROM string_s|", "STRING_SPLIT() ss")]
        [InlineData("SELECT * FROM t CROSS APPLY openj|", "OPENJSON() o")]
        [InlineData("SELECT * FROM t JOIN generate_s|", "GENERATE_SERIES() gs")]
        [InlineData("SELECT * FROM openrow|", "OPENROWSET() o")]
        public void Table_functions_are_suggested_as_table_sources(string sql, string expected)
        {
            _engine.Options.AutoAlias = true;
            var item = Complete(sql).Items[0];
            Assert.Equal(expected, item.InsertText);
            Assert.Equal(expected.IndexOf(')'), item.CaretOffset);
        }

        [Theory]
        [InlineData("INSERT INTO string_s|")]
        [InlineData("UPDATE string_s|")]
        [InlineData("SELECT string_s|")]
        public void Table_functions_are_not_suggested_elsewhere(string sql)
        {
            Assert.DoesNotContain(Complete(sql).Items, i => i.DisplayText == "STRING_SPLIT");
        }

        [Theory]
        [InlineData("SELECT s.| FROM STRING_SPLIT('a,b', ',') s", "value")]
        [InlineData("SELECT s.| FROM t CROSS APPLY STRING_SPLIT(t.a, ',') AS s", "value")]
        [InlineData("SELECT j.| FROM OPENJSON(@j) j", "key,type,value")]
        [InlineData("SELECT j.| FROM OPENJSON(@j, '$.a') WITH (id int '$.id', price decimal(10, 2), name nvarchar(50)) AS j", "id,name,price")]
        [InlineData("SELECT k.| FROM CONTAINSTABLE(dbo.Docs, *, 'x') k", "KEY,RANK")]
        public void Columns_of_table_functions_are_known(string sql, string expected)
        {
            Assert.Equal(expected, string.Join(",", Complete(sql).Items.Select(i => i.DisplayText).OrderBy(n => n)));
        }

        [Fact]
        public void System_scalar_functions_are_listed_but_not_for_alter()
        {
            var s = TestSchema.Create();
            s.Schemas.Add("sys");
            s.Add(new DbObject("sys", "fn_varbintohexstr", DbObjectKind.ScalarFunction) { IsSystem = true });
            s.Add(new DbObject("sys", "objects", DbObjectKind.View) { IsSystem = true });
            Assert.Equal("fn_varbintohexstr()", Complete("SELECT sys.fn_var|", s).Items[0].InsertText);
            Assert.Equal("dbo.fn_Tax()", Complete("SELECT fn_|", s).Items[0].InsertText);
            Assert.DoesNotContain(Complete("ALTER FUNCTION |", s).Items, i => i.DisplayText.Contains("varbin"));
            Assert.DoesNotContain(Complete("DROP VIEW |", s).Items, i => i.DisplayText == "sys.objects");
        }
    }
}
