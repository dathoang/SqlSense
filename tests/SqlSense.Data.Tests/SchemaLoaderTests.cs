using System.IO;
using System.Linq;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlSense.Schema;
using Xunit;

namespace SqlSense.Data.Tests
{
    /// <summary>What can be checked of the metadata load without a server.</summary>
    public class SchemaLoaderTests
    {
        [Fact]
        public void The_metadata_query_parses_and_has_the_columns_the_reader_takes()
        {
            var parser = new TSql170Parser(true);
            var script = (TSqlScript)parser.Parse(new StringReader(SchemaLoader.Query), out var errors);
            Assert.Empty(errors.Select(e => $"{e.Line}:{e.Column} {e.Message}"));

            // The result sets in the order Load reads them, each with the number of columns it takes by ordinal.
            var selects = script.Batches.SelectMany(b => b.Statements).OfType<SelectStatement>().ToList();
            int Columns(SelectStatement select)
            {
                var query = select.QueryExpression;
                while (query is BinaryQueryExpression union) query = union.FirstQueryExpression;
                return ((QuerySpecification)query).SelectElements.Count;
            }
            Assert.Equal(new[] { 2, 1, 5, 6, 11, 10, 9, 7, 4, 4 }, selects.Select(Columns));
            // Both halves of a UNION ALL have the same columns.
            foreach (var union in selects.Select(s => s.QueryExpression).OfType<BinaryQueryExpression>())
                Assert.Equal(((QuerySpecification)union.FirstQueryExpression).SelectElements.Count, ((QuerySpecification)union.SecondQueryExpression).SelectElements.Count);
        }

        [Theory]
        [InlineData("vector", 20, "vector(3)")]
        [InlineData("vector", 6152, "vector(1536)")]
        [InlineData("vector", 8, "vector")]
        [InlineData("vector", -1, "vector")]
        [InlineData("nvarchar", 200, "nvarchar(100)")]
        [InlineData("cursor", 0, "cursor")]
        [InlineData("Money", 8, "Money")]
        public void Type_text_carries_the_length(string name, short maxLength, string expected)
        {
            Assert.Equal(expected, SchemaLoader.TypeText(name, maxLength, 0, 0));
        }
    }
}
