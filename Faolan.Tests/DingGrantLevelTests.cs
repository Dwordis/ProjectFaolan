using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Faolan.Tests
{
	// What retail grants in the burst right after a NewLevelIIR, against the levels the shipped data gates on. A ding
	// burst is the exact unlock level, which a character merely holding the grant cannot state.
	//   - Barbarian 1-10 and Priest of Mitra 1-5: Rest (0x2052) at the level-2 ding, Path of Asura at the level-4 ding.
	//     Neither create burst carries Rest, and the Priest's level-5 relog holds neither Hide nor Search.
	//   - Barbarian 1-10: the Tortage starter combos on the combo book at the level-2 and level-4 dings. The Priest's
	//     dings carry no combo book.
	//   - Ranger 1-5: the same Tortage starter combos at 2 and 4, and Hide, Tracking, Fire Trap and Combat Mastery at the
	//     level-5 ding. No class spell is learned through level 5: the dings at 2-5 teach only the race dance.
	//   - Barbarian 1-10 and Priest of Mitra 1-5: the race's dance (Cimmerian, Aquilonian) at the level-5 ding, granted
	//     per race by StartingData.RaceDance rather than per class.
	public class DingGrantLevelTests
	{
		private const uint Rest = 269272;
		private const uint PathOfAsura = 202480;

		[Theory]
		[InlineData(Rest, 2)]
		[InlineData(PathOfAsura, 4)]
		public async Task EveryClass_EarnsTheUniversalDingAbility_AtItsCapturedLevel(uint ability, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var rows = await db.ClassAbilities.Where(ca => ca.AbilityId == ability).ToListAsync(TestContext.Current.CancellationToken);

			Assert.Equal(12, rows.Count);
			Assert.All(rows, r => Assert.Equal(level, r.Level));
		}

		[Theory]
		[InlineData(3536574u, 2)] // Slave_1_AOE_Polearm_Sweep_2
		[InlineData(137414u, 2)] // Oar_Special
		[InlineData(3536865u, 2)] // Slave_1_AOE_2hb_Sweep_2
		[InlineData(3536565u, 2)] // Slave_1_AOE_1he_Sweep_2
		[InlineData(3537182u, 4)] // Slave_2_knockback_1he_Slam_4
		[InlineData(3537175u, 4)] // Slave_2_knockback_Polearm_Slam_4
		[InlineData(3537181u, 4)] // Slave_2_knockback_2hb_Slam_4
		[InlineData(137877u, 4)] // 1h_Blunt/Oar_Special_Fancymove
		public async Task ABarbarianAndARanger_GetTheTortageStarterCombos_AtTheirCapturedDing(uint combo, byte level)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			foreach (var @class in (ConanClass[])[ConanClass.Barbarian, ConanClass.Ranger])
			{
				var row = await db.ClassCombos.SingleAsync(cc => cc.Class == @class && cc.ComboId == combo, TestContext.Current.CancellationToken);
				Assert.Equal(level, row.Level);
			}
		}

		[Theory]
		[InlineData(146587u)] // Hide
		[InlineData(3728830u)] // Tracking
		[InlineData(3512108u)] // Fire Trap
		[InlineData(4653809u)] // Combat Mastery
		public async Task ARanger_EarnsItsLevelFiveAbilities_AtTheLevelFiveDing(uint ability)
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var row = await db.ClassAbilities.SingleAsync(ca => ca.Class == ConanClass.Ranger && ca.AbilityId == ability, TestContext.Current.CancellationToken);

			Assert.Equal(5, row.Level);
		}

		// The ranger's dings at 2-5 carry no class spell (the level-5 burst's one DispatchLearnSpell is Dance: Cimmerian),
		// and its create burst none either: neither the ding path nor the relog catch-up may teach one through level 5.
		// Leghold Trap is the one ranger spell whose record says a level in that band (3); its row holds GrantLevel 6.
		[Fact]
		public async Task ARanger_LearnsNoClassSpell_ThroughLevelFive()
		{
			var repo = new DatabaseRepository(new Factory(TestDb.ReadOnly(TestDb.GameDatabase)));

			Assert.Empty(await repo.GetClassSpellsUnlockedBetween(ConanClass.Ranger, 0, 5));
			Assert.Empty(await repo.GetStartingSpells(5, ConanClass.Ranger));
		}

		// The barbarian 10-13 capture's level-13 ding puts Whirlwind I on the combo book and not the Reaver's Savage Rage I,
		// which the client names `_UNUSED`, as it does every rank of that line.
		[Fact]
		public async Task NoClass_OwnsAnUnusedCombo()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var unused = await db.ClassCombos.Where(cc => cc.Combo.Name.EndsWith("_UNUSED")).Select(cc => cc.Combo.Name)
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(unused);
		}

		// A dance is the race's, never the class's: a class row would teach a Stygian necromancer the Aquilonian dance.
		[Fact]
		public async Task NoClass_OwnsARaceDance()
		{
			await using var db = new DatabaseContext(TestDb.ReadOnly(TestDb.GameDatabase));

			var dances = await db.ClassSpells.Join(db.Spells, cs => cs.SpellId, s => s.Id, (cs, s) => s.Name)
				.Where(n => n.StartsWith("Dance:"))
				.ToListAsync(TestContext.Current.CancellationToken);

			Assert.Empty(dances);
		}

		private sealed class Factory(DbContextOptions<DatabaseContext> options) : IDbContextFactory<DatabaseContext>
		{
			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(options);
			}

			public Task<DatabaseContext> CreateDbContextAsync(CancellationToken ct = default)
			{
				return Task.FromResult(new DatabaseContext(options));
			}
		}
	}
}
