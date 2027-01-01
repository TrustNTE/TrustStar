using TrustStar.Models;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class UnstableSpaceFilterPolicyTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void HasEnoughDungeons_LessThanTwo_ReturnsFalse(int selectedCount)
        {
            Assert.False(UnstableSpaceFilterPolicy.HasEnoughDungeons(selectedCount));
        }

        [Theory]
        [InlineData(2)]
        [InlineData(9)]
        public void HasEnoughDungeons_TwoOrMore_ReturnsTrue(int selectedCount)
        {
            Assert.True(UnstableSpaceFilterPolicy.HasEnoughDungeons(selectedCount));
        }
    }
}
