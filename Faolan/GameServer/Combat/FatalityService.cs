using System;
using System.Threading.Tasks;
using Faolan.Core.Network;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Combat
{
	/// <summary>
	///     The fatality burst a killing blow produces.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The corpus carries the server side of a fatality on a caster's kill in seven captures, and that is what
	///         this reproduces:
	///     </para>
	///     <code>
	///     s2c BccIIR seq=0x000A action=4          the killing cast completing
	///     s2c ApplySpell 5070797 "Fatality"       self, 0.1s
	///     s2c ApplySpell  791221 "Fatality"       self, 10s
	///     s2c StatDamage
	///     s2c ApplySpell 3666099 "Frozen Hatred"  self, 6s - only when that buff is up
	///     </code>
	///     <para>
	///         The mage-necromancer beach-to-city capture, frame 1267, is the worked example: 36 bursts carry both
	///         Fatality ids and 21 carry the Frozen Hatred proc. Both Fatality ids are applied together and always to
	///         the killer, never to the corpse.
	///     </para>
	///     <para>
	///         The two Fatality ids are what a fatality is, so they are constants here. What rides a fatality is not:
	///         a proc such as Frozen Hatred is a <c>SpellEffect</c> row with an OnFatality trigger, so the next buff
	///         that procs on a fatality is an imported row rather than an edit to this file.
	///     </para>
	///     <para>
	///         The roll starts from the client's RDB 1010219 tiers (<c>fatalitychance</c> by <c>minlevel</c>) and is
	///         raised to the rate retail shows for the killer-to-victim level gap - see <see cref="FatalityChancePercent" />.
	///     </para>
	///     <para>
	///         A melee fatality starts earlier, at the killing combo finisher's ack, because that is where the client
	///         learns which execution to play. In all 41 melee fatalities of the three local barbarian captures retail
	///         sends, in the finisher's ack frame, the killer's <see cref="ExecutionBuff" />, a LookAtIIR clearing the
	///         killer's selection and the ack naming the finisher (<c>BehaviorAcks.FatalityMark</c>). The victim's
	///         damage, death and this burst follow once the execution has played (<see cref="MeleeKillDelay" />).
	///         <see cref="ChooseMelee" /> is that first half's decision; <see cref="EmitBurst" /> is the second.
	///     </para>
	/// </remarks>
	public sealed class FatalityService
	{
		// The two self-buffs every captured fatality applies, in wire order.
		public const uint FatalityBuffA = 5070797; // 0.1s - the instantaneous "a fatality happened" marker
		public const uint FatalityBuffB = 791221; // 10s

		/// <summary>
		///     The killer's self-buff that opens a melee fatality, sent with the finisher's ack and ended by the client
		///     about 1.5 s later. 41 of 41 captured melee fatalities carry it; no caster fatality does.
		/// </summary>
		public const uint ExecutionBuff = 3385319;

		/// <summary>
		///     How long the execution plays before its killing blow lands: retail's gap from the finisher's ack to the
		///     victim's death and the burst is 0.5-4.3 s over the 41 captured melee fatalities, median 0.9 s (25 of
		///     them within 0.5-0.9 s). The animation's real length is the client's; this is the measured typical one.
		/// </summary>
		public static readonly TimeSpan MeleeKillDelay = TimeSpan.FromMilliseconds(900);

		private readonly ILogger _logger;
		private readonly ISpellEffectOutbound _outbound;
		private readonly SpellEffectService _spellEffects;

		public FatalityService(ILogger logger, ISpellEffectOutbound outbound, SpellEffectService spellEffects)
		{
			_logger = logger;
			_outbound = outbound;
			_spellEffects = spellEffects;
		}

		/// <summary>The chance on a victim at or above the killer's level, measured on retail below level 30.</summary>
		public const int AtOrAboveChancePercent = 12;

		/// <summary>The chance on a victim below the killer's level, measured on retail below level 30.</summary>
		public const int BelowChancePercent = 19;

		/// <summary>
		///     How often a killing blow on a victim of <paramref name="victimLevel" /> is a fatality for a killer of
		///     <paramref name="killerLevel" />: the client's level tier, raised to the rate retail shows for the level gap.
		/// </summary>
		/// <remarks>
		///     <para>
		///         The client's fatality groups (RDB 1010219) list <c>fatality</c> entries whose <c>fatalitychance</c> is a
		///         straight percent. Across the 58 groups and 205 real entries (3 dev rows at 9980% excluded)
		///         <c>minlevel</c> maps onto chance exactly:
		///     </para>
		///     <code>
		///     minlevel  1 -> 5%     minlevel 30 -> 15%     minlevel 80 -> 30%
		///     minlevel  5 -> 10%    minlevel 40/60 -> 20%
		///     </code>
		///     <para>
		///         Retail fires more often than those tiers below level 30, and more often on a victim below the killer's
		///         level. Over the 939 player killing blows in the retail corpus (<c>--report daily-kills</c>, the level
		///         gap taken at the moment of the kill): a victim at or above the killer's level is a fatality 47/376 times
		///         (12.5%), one below it 106/563 (18.8%); at levels 1-4 that is 6/69 against 32/156, at 5-29 40/305 against
		///         64/367. Level 80 runs 11/42 (26%), on victims almost all ten or more levels below, which is the client's
		///         30% tier within the sample. So the tier is the floor and the gap's measured rate
		///         (<see cref="AtOrAboveChancePercent" />, <see cref="BelowChancePercent" />) lifts it; the corpus has no
		///         kills between levels 19 and 79. A victim of unknown level (0) counts as at the killer's level.
		///     </para>
		///     <para>
		///         The group is chosen by <c>criteria</c> (weapon or stance: 23 = 1H-Sword family, 24 = 1H-Axe, 27 = stealth
		///         1hb, 30 = stealth dual-dagger, ...), which only picks which animation plays - client-side either way -
		///         and the captures show casters getting fatalities with no weapon group at all.
		///     </para>
		/// </remarks>
		public static int FatalityChancePercent(uint killerLevel, uint victimLevel)
		{
			var tier = killerLevel switch
			{
				>= 80 => 30,
				>= 40 => 20,
				>= 30 => 15,
				>= 5 => 10,
				_ => 5
			};
			var gap = victimLevel != 0 && victimLevel < killerLevel
				? BelowChancePercent
				: AtOrAboveChancePercent;
			return Math.Max(tier, gap);
		}

		/// <summary>
		///     A killing blow landed: rolls the fatality chance for the killer's and the victim's levels and, when it hits, emits the
		///     burst on the killer (both Fatality buffs) plus whatever the killer's own live buffs arm on a fatality.
		/// </summary>
		/// <param name="killerEntity">
		///     Carries those buffs - the proc reads the killer's state, never the corpse's.
		/// </param>
		public async Task OnKill(INetworkClient killer, WorldEntity? killerEntity, WorldEntity victim)
		{
			var chance = FatalityChancePercent(killer.Session.Character.Level, victim.Level);
			if (Random.Shared.Next(100) >= chance)
				return;

			await EmitBurst(killer, killerEntity, victim);
		}

		/// <summary>
		///     Whether a killing combo finisher is a fatality, and which execution it plays: the levels' chance, then a
		///     finisher the wielded weapons and the level qualify for (<see cref="FatalityGroups.Choose" />). Null for an
		///     ordinary kill, and always for a wielder no group covers.
		/// </summary>
		public static FatalityGroups.Pick? ChooseMelee(uint level, uint victimLevel, uint? mainHandCategory, uint? offHandCategory, Random random)
		{
			return random.Next(100) < FatalityChancePercent(level, victimLevel)
				? FatalityGroups.Choose(mainHandCategory, offHandCategory, level, random)
				: null;
		}

		/// <summary>
		///     Opens a melee fatality on the killer: the <see cref="ExecutionBuff" /> that rides the finisher's ack.
		/// </summary>
		public Task AnnounceExecution(INetworkClient killer)
		{
			return _outbound.ApplySelfBuff(killer, ExecutionBuff << 8, walkChain: false);
		}

		/// <summary>
		///     The burst itself, unrolled - for a kill already known to be a fatality (a melee execution landing), and
		///     the tail of <see cref="OnKill" />.
		/// </summary>
		public async Task EmitBurst(INetworkClient killer, WorldEntity? killerEntity, WorldEntity victim)
		{
			var level = killer.Session.Character.Level;

			// `walkChain: false`, because a Fatality row's 53051 elements are a candidate registry rather than "when
			// this lands, also run X". 791221's five edges are `Frozen Hatred`, `Companion Spirit`, `Furious
			// Inspiration`, `XX Daily Fatality Counter` and a second `Fatality` row: three different classes' fatality
			// procs, a dev counter and a sibling carrier. They are what can hang off a fatality, and the killer's own
			// state decides which one does - which is what `ForFatality` below resolves.
			//
			// The capture settles it: over its 36 fatality bursts all 36 carry the two Fatality ids and only 21 carry
			// the Frozen Hatred proc. Applied wholesale, the other four edges would be in all 36; they are in none.
			await _outbound.ApplySelfBuff(killer, FatalityBuffA << 8, walkChain: false);
			await _outbound.ApplySelfBuff(killer, FatalityBuffB << 8, walkChain: false);

			// Whatever the killer is carrying that procs on a fatality rides the same burst in the capture (frame 1267:
			// both Fatality ids then Frozen Hatred's 3666099, in one frame).
			var procs = killerEntity != null
				? await _spellEffects.ForFatality(killerEntity)
				: [];
			await _spellEffects.RunAll(killer, procs);

			_logger.LogInformation("Fatality on {Victim} by '{Killer}' (level {Level}){Procs}.", victim.Name, killer.Session.Character?.Name, level, procs.Count > 0
				? $", {procs.Count} triggered effect(s)"
				: "");
		}
	}
}
