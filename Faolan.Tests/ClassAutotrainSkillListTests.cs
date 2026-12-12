using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Network.Codecs.Spawn;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     The class half of a player spawn's skill list, derived from the shipped auto-train schedule, against the lists
	///     retail's own spawns carried for the level 1-10 and 10-13 barbarian captures. The class-progression entry and the
	///     archetype ability are left out on both sides: <c>TryApplyFrom</c> derives them separately.
	/// </summary>
	public class ClassAutotrainSkillListTests
	{
		// Frames 1064 (level 1), 20029 (5), 63616 (6) of the 1-10 capture and 498 (10) of the 10-13 one, without 300 and
		// the 1244xx progression entry.
		[Theory]
		[InlineData(1, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8305,8400,13600,14600,318400,318800,328700,328900,331300")]
		[InlineData(5, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8400,13603,13700,14100,14400,14600,14900,16700,305101,318400,318800,328703,328900,330400,331300")]
		[InlineData(6, "1800,6000,6100,6200,6300,6600,6800,6900,7100,8100,8400,13603,13700,14100,14400,14600,14900,16700,305101,318400,318800,328703,328900,330400,331300")]
		[InlineData(10, "1800,6001,6101,6201,6301,6601,6801,6901,7101,8101,8401,13603,13701,14101,14401,14500,14601,14901,16702,305101,318401,318801,328703,328901,329300,330400,331300")]
		public async Task Barbarian_MatchesRetailsSpawn(ushort level, string retail)
		{
			var schedules = await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetClassAutotrainSchedules();

			var derived = PlayerSpawnScaffoldRows.WithClassAutotrain([], schedules[ConanClass.Barbarian], level).Select(s => s.Id).OrderBy(id => id);

			Assert.Equal(retail.Split(',').Select(uint.Parse), derived);
		}

		// A character reset to level 6 keeps its level-1 rows; the derivation adds what levels 2-6 grant and drops the
		// ranks they replace (8305 gives way to 305101 on base index 83), and leaves an id outside the schedule alone.
		[Fact]
		public async Task StoredLevelOneRows_AreBroughtUpToTheLevel()
		{
			var schedules = await new DatabaseRepository(new TestDb.ContextFactory(TestDb.ReadOnly(TestDb.GameDatabase))).GetClassAutotrainSchedules();
			ScaffoldSkill[] stored = [new(8305, 0), new(13600, 0), new(900100, 3)];

			var derived = PlayerSpawnScaffoldRows.WithClassAutotrain(stored, schedules[ConanClass.Barbarian], 6).ToList();

			Assert.DoesNotContain(derived, s => s.Id is 8305 or 13600);
			Assert.Contains(derived, s => s.Id == 305101);
			Assert.Contains(derived, s => s.Id == 13603);
			Assert.Contains(new ScaffoldSkill(900100, 3), derived);
		}
	}
}
