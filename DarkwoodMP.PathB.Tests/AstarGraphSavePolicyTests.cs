using System.Collections.Generic;
using DWMPHorde;
using Xunit;

namespace DarkwoodMP.PathB.Tests
{
    public sealed class AstarGraphSavePolicyTests
    {
        [Fact]
        public void CompactNonNull_ReturnsOriginalReferenceWhenNoNulls()
        {
            string[] graphs = { "g0", "g1", "g2" };
            string[] result = AstarGraphSavePolicy.CompactNonNull(graphs);
            Assert.Same(graphs, result);
        }

        [Fact]
        public void CompactNonNull_StripsLeadingMiddleAndTrailingHolesInOrder()
        {
            string[] graphs = { null, "g1", null, "g2", "g3", null };
            string[] result = AstarGraphSavePolicy.CompactNonNull(graphs);
            Assert.Equal(new[] { "g1", "g2", "g3" }, result);
        }

        [Fact]
        public void CompactNonNull_AllNullsReturnsEmptyArray()
        {
            string[] graphs = { null, null };
            string[] result = AstarGraphSavePolicy.CompactNonNull(graphs);
            Assert.Empty(result);
        }

        [Fact]
        public void RepairMetaStringList_RemovesSpuriousEmptyStringsAfterNullHoles()
        {
            // Mirrors TinyJsonDeserializer reading [null, "guid1", null, "guid2"] with meta.graphs=4:
            // each "null," fails to consume the comma, so the next EatField() yields "".
            var guids = new List<string> { null, "", "guid1", null, "", "guid2" };
            int removed = AstarGraphSavePolicy.RepairMetaStringList(guids, expectedGraphCount: 4);

            Assert.Equal(2, removed);
            Assert.Equal(new string[] { null, "guid1", null, "guid2" }, guids);
        }

        [Fact]
        public void RepairMetaStringList_NoOpWhenCountMatchesExpected()
        {
            var types = new List<string> { "Pathfinding.GridGraph", null };
            int removed = AstarGraphSavePolicy.RepairMetaStringList(types, expectedGraphCount: 2);

            Assert.Equal(0, removed);
            Assert.Equal(new string[] { "Pathfinding.GridGraph", null }, types);
        }

        [Theory]
        [InlineData(true, true, 0, true)]
        [InlineData(true, true, 1, false)]
        [InlineData(true, false, 0, false)]
        [InlineData(false, true, 0, false)]
        public void ShouldBlockEmptyGraphStaticSave_OnlyBlocksOverwritingExistingWorldWithZeroGraphs(
            bool isRandomGen, bool existsOnDisk, int nonNullCount, bool expectedBlock)
        {
            Assert.Equal(expectedBlock,
                AstarGraphSavePolicy.ShouldBlockEmptyGraphStaticSave(isRandomGen, existsOnDisk, nonNullCount));
        }

        [Theory]
        [InlineData(true, true, 0, true)]
        [InlineData(true, true, 9, false)]
        [InlineData(false, true, 0, false)]
        [InlineData(true, false, 0, false)]
        public void ShouldRebuildMissingGraphsOnLoad_OnlyTriggersDuringSaveLoadWithZeroGraphs(
            bool loadingGame, bool hasWorldGen, int nonNullCount, bool expectedRebuild)
        {
            Assert.Equal(expectedRebuild,
                AstarGraphSavePolicy.ShouldRebuildMissingGraphsOnLoad(loadingGame, hasWorldGen, nonNullCount));
        }
    }
}
