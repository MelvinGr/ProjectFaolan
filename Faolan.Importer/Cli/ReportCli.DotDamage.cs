using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	public static partial class ReportCli
	{
		/// <summary>
		///     <c>--report dot-damage</c>: every NPC spell tick (<c>StatDamageIIR</c> naming a spell, from a spawned NPC)
		///     by spell, caster level and victim level, with the victim's kind - the evidence for how a captured
		///     damage-over-time delta scales with its caster.
		/// </summary>
		/// <remarks>
		///     One spell's ticks span two orders of magnitude across the corpus (Ripper Volley: -8 wire from a level-3
		///     beach archer, -878 from a level-30 one), so a single stored delta is only right for the level it was
		///     captured at. The rows are in wire units (x100 of the displayed health).
		/// </remarks>
		private static void DotDamage(IReadOnlyList<NamedCapture> captures)
		{
			// (spell, caster level, victim level or 0, victim is player) -> every tick's magnitude, wire.
			var ticks = new Dictionary<(uint Spell, uint CasterLevel, uint VictimLevel, bool VictimIsPlayer), List<int>>();

			foreach (var c in captures)
			{
				var levels = new Dictionary<uint, uint>();
				foreach (var e in NpcSpawnExtractor.Extract(c.Packets))
				{
					var spawnBody = e.Data is { Length: >= 12 }
						? e.Data[(12 + (int)e.Data.ReadU32Be(8))..]
						: null;
					if (spawnBody != null && SpawnBodyReader.TryReadCharacterMessage(spawnBody, out var read) && read.Message.Stats is { } st)
						levels[e.Handle] = st.Level;
				}

				var players = new Dictionary<uint, uint>(); // player handle -> last-seen level (0 if unknown)
				foreach (var p in c.Packets)
				{
					if (!p.IsIirCarrier || p.Body is not { Length: >= 8 })
						continue;

					if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
					{
						var sheet = SubClassStatBlock.ExtractFromSnapshot(p.Record);
						players[p.Record.ReadU32Be(8)] = sheet?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
						continue;
					}

					if (p.SubOpcode == StatCodec.Opcode)
					{
						if (p.TryParse(StatCodec.Parse, out var stat) && stat.StatId == (uint)CharacterStatId.Level && players.ContainsKey(stat.Handle))
							players[stat.Handle] = stat.Value;
						continue;
					}

					if (p.SubOpcode != StatDamageCodec.Opcode || !p.TryParse(StatDamageCodec.Parse, out var dmg))
						continue;

					if (dmg.Delta >= 0 || dmg.SpellBaseId == 0 || !levels.TryGetValue(dmg.Caster, out var casterLevel))
						continue;

					var victimIsPlayer = players.TryGetValue(dmg.Handle, out var victimLevel);
					if (!victimIsPlayer)
						victimLevel = levels.GetValueOrDefault(dmg.Handle);

					var key = (dmg.SpellBaseId, casterLevel, victimLevel, victimIsPlayer);
					(ticks.TryGetValue(key, out var list) ? list : ticks[key] = []).Add(-dmg.Delta);
				}
			}

			Console.WriteLine($"{"spell",9} {"caster",6} {"victim",6} {"kind",6} {"ticks",6} {"median",7} {"min",6} {"max",6}   (wire, x100 of displayed health)");
			foreach (var ((spell, casterLevel, victimLevel, isPlayer), list) in ticks.OrderBy(k => k.Key.Spell).ThenBy(k => k.Key.CasterLevel).ThenBy(k => k.Key.VictimLevel))
			{
				list.Sort();
				Console.WriteLine($"{spell,9} {casterLevel,6} {(victimLevel == 0 ? "-" : victimLevel.ToString()),6} {(isPlayer ? "player" : "npc"),6} {list.Count,6} {list[list.Count / 2],7} {list[0],6} {list[^1],6}");
			}
		}
	}
}
