namespace Faolan.Core.Progression
{
	/// <summary>
	///     The skill points a level-up adds to the pool (<see cref="Enums.CharacterStatId.SkillPoints" />, stat
	///     <c>0x0F3</c>), by the level reached. Provisional: the closest fit the captures allow, to be tightened as
	///     captures of more level-ups come in.
	/// </summary>
	/// <remarks>
	///     Retail restates the pool in a <c>StatIIR</c> within a few frames of each <c>NewLevelIIR</c>, so the award is
	///     the pool after the ding less the last pool restated before it. Measured over every dump that carries both:
	///     <list type="bullet">
	///         <item>
	///             Levels 2-5: +20, on all 21 level-ups across eight characters of six classes, one exception (a dark
	///             templar's level 5, +76).
	///         </item>
	///         <item>Level 6: +110 (a barbarian, 80 to 190; a necromancer reaches the same 190).</item>
	///         <item>
	///             Levels 7-20: +20 to +52, with no trend by level or class across 12 level-ups; +36 is their mean. The
	///             spread is real, not noise in the measurement: two characters at level 9 gained +20 and +52.
	///         </item>
	///     </list>
	///     The pool a login snapshot carries is what is left unspent, so it is never a function of level: two level-6
	///     characters carry 190 and 182. That is why the pool is stored per character and this only adds to it.
	///     Open work tracked in Gitea #507.
	/// </remarks>
	public static class SkillPointAward
	{
		/// <summary>The points reaching <paramref name="level" /> adds; level 1 adds none.</summary>
		public static uint For(uint level) => level switch
		{
			<= 1 => 0,
			<= 5 => 20,
			6 => 110,
			_ => 36
		};

		/// <summary>The points a jump from <paramref name="from" /> to <paramref name="to" /> adds, every level crossed.</summary>
		public static uint Between(uint from, uint to)
		{
			var total = 0u;
			for (var level = from + 1; level <= to; level++)
				total += For(level);
			return total;
		}
	}
}
