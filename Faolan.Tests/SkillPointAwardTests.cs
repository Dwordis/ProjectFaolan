using System;
using Faolan.Core.Progression;
using Faolan.GameServer.Progression;
using Xunit;

namespace Faolan.Tests
{
	// The skill points a level-up earns, and the pool record that restates them. The fit is SkillPointAward's, measured
	// over every dump that carries a pool before and after a NewLevelIIR.
	public class SkillPointAwardTests
	{
		[Theory]
		[InlineData(1u, 0u)]
		[InlineData(2u, 20u)]
		[InlineData(5u, 20u)]
		[InlineData(6u, 110u)]
		[InlineData(7u, 36u)]
		[InlineData(80u, 36u)]
		public void EachLevel_AddsItsAward(uint level, uint award)
		{
			Assert.Equal(award, SkillPointAward.For(level));
		}

		// A character that never spends holds 80 at level 5 and 190 at level 6, as a level 1-10 barbarian capture shows
		// (the level-6 pool at frame 39582).
		[Fact]
		public void ACharacterThatNeverSpends_HoldsRetailsPool()
		{
			Assert.Equal(80u, SkillPointAward.Between(1, 5));
			Assert.Equal(190u, SkillPointAward.Between(1, 6));
			Assert.Equal(0u, SkillPointAward.Between(6, 6));
		}

		// f39582 - the pool restated at 190 in the level-6 ding's own frame.
		[Fact]
		public void ThePoolRecord_MatchesTheCapture()
		{
			Assert.Equal("f98e10b30000c3500131b54f01000000f3000000be", Convert.ToHexStringLower(SkillPointService.BuildPool(0x0131B54F, 190)));
		}
	}
}
