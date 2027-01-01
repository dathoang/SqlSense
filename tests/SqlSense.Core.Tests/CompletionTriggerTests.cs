using SqlSense.Core.Completion;
using Xunit;

namespace SqlSense.Core.Tests
{
    public class CompletionTriggerTests
    {
        /// <summary>"|" marks the caret, right after the typed character.</summary>
        private static bool Triggers(string textWithCaret)
        {
            var caret = textWithCaret.IndexOf('|');
            var text = textWithCaret.Remove(caret, 1);
            return CompletionTrigger.ShouldTrigger(text, caret, text[caret - 1]);
        }

        [Theory]
        [InlineData("SELECT * FROM |")]
        [InlineData("select * from dbo.Customers c\n    join |")]
        [InlineData("EXEC |")]
        [InlineData("USE |")]
        [InlineData("SELECT * FROM dbo.Customers c WHERE |")]
        [InlineData("SELECT * FROM dbo.Customers ORDER BY |")]
        [InlineData("SELECT * FROM dbo.Customers AS |")]
        [InlineData("SELECT CAST(1 AS |")]
        [InlineData("SELECT c.|")]
        [InlineData("SELECT @|")]
        [InlineData("SELECT * FROM #|")]
        [InlineData("SELECT * FROM [|")]
        [InlineData("S|")]
        [InlineData("SELECT 1;\nS|")]
        public void Opens_the_list(string sql) => Assert.True(Triggers(sql));

        [Theory]
        [InlineData("SELECT |")]
        [InlineData("SELECT * |")]
        [InlineData("SELECT 1 |")]
        [InlineData("SELECT a FROM dbo.Customers c |")]
        [InlineData("CREATE VIEW dbo.v AS |")]
        [InlineData("SELECT platform |")]    // ends with "FORM"-like letters, but no trigger word
        [InlineData("SELECT xFROM |")]
        [InlineData("SE|")]                  // only the first letter of a word
        [InlineData("SELECT c.N|")]
        [InlineData("SELECT 1|")]
        [InlineData("SELECT (|")]
        public void Stays_closed(string sql) => Assert.False(Triggers(sql));

        [Fact]
        public void Nothing_to_look_at()
        {
            Assert.False(CompletionTrigger.ShouldTrigger("", 0, 'a'));
            Assert.False(CompletionTrigger.ShouldTrigger(null, 0, 'a'));
            Assert.False(CompletionTrigger.ShouldTrigger("a", 5, 'a'));
        }
    }
}
