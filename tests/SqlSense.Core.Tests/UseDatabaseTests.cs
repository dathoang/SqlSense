using SqlSense.Core.Analysis;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class UseDatabaseTests
    {
        private static string DbAt(string marked)
        {
            var caret = marked.IndexOf('|');
            return ScriptText.DatabaseFromUse(marked.Remove(caret, 1), caret);
        }

        [Theory]
        [InlineData("USE Sales;\nSELECT * FROM |", "Sales")]
        [InlineData("use [My Db]\nGO\nSELECT |", "My Db")]
        [InlineData("USE A;\nUSE B;\nSELECT |", "B")]
        [InlineData("USE A;\nSELECT |\nUSE B;", "A")]
        [InlineData("USE Sal|", null)]
        [InlineData("SELECT 1 |", null)]
        public void Finds_the_last_use_before_the_caret(string script, string expected)
        {
            Assert.Equal(expected, DbAt(script));
        }

        [Theory]
        [InlineData("exec sp_addlinkedsrvlogin @locallogin = null -- All logins use this remote login\n, @rmtuser = '';\n|")]
        [InlineData("/* we use this server */ SELECT |")]
        [InlineData("SELECT 'use master' |")]
        public void Ignores_use_in_comments_and_strings(string script)
        {
            Assert.Null(DbAt(script));
        }

        [Fact]
        public void Comment_does_not_override_an_earlier_use()
        {
            Assert.Equal("Sales", DbAt("USE Sales;\n-- then use this one\nSELECT |"));
        }
    }
}
