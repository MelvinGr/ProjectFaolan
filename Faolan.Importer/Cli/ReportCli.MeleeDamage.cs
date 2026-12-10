using System;
using System.Collections.Generic;
using System.Linq;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.Importer.Captures;
using Faolan.Importer.Extractors;

namespace Faolan.Importer.Cli
{
	// `--report melee-damage`: every landed armed player swing on its selected NPC, keyed by the swinger's level, the
	// main-hand weapon it held and the victim's level. The evidence for CombatResolver.ResolveMeleeDamage.
	//
	// The weapon is read off the wire, never off a capture name: the login snapshot's Equipped container (101) names
	// the main hand (slot 6) by its ProtoAcgItem, and every later `DispatchSetItemStat Equipped slot 6 StaticInstance`
	// names the item now in that slot by its static instance, which the snapshot entry or the item's
	// `DispatchAddItem` mapped to a ProtoAcgItem first. A swing whose main hand cannot be resolved is counted, not
	// guessed.
	//
	// The damage a swing lands is already through the victim's shield rose, so the neutral value is read the way
	// `--report unarmed-damage` reads it: the unguarded hits (outcome 0x16) over the rose's 1.2. Combo steps carry
	// their own damage, so the tables use plain swings (no combo id) and list combo steps apart.
	public static partial class ReportCli
	{
		// The item stat a container slot's registration carries: the item's static instance (SetItemStatCodec).
		private const uint StaticInstanceStat = SetItemStatCodec.SlotRegistrationStat;

		private static void MeleeDamage(IReadOnlyList<NamedCapture> captures, string? csvPath)
		{
			Dictionary<uint, (string Name, uint Level, int? Min, int? Max)> items;
			using (var db = OpenDb())
				items = db.Items.Select(i => new { i.Id, i.Name, i.Level, i.MinDamage, i.MaxDamage }).ToList()
					.ToDictionary(i => i.Id, i => (i.Name, (uint)i.Level, i.MinDamage, i.MaxDamage));

			var rows = new List<MeleeHit>();
			int swings = 0, unresolvedWeapon = 0, nonNpcVictim = 0;
			foreach (var c in captures)
			{
				var npcLevels = new Dictionary<uint, uint>();
				var npcNames = new Dictionary<uint, string>();
				foreach (var e in NpcSpawnExtractor.Extract(c.Packets))
				{
					var body = e.Data is { Length: >= 12 } ? e.Data[(12 + (int)e.Data.ReadU32Be(8))..] : null;
					if (body != null && SpawnBodyReader.TryReadCharacterMessage(body, out var read) && read.Message.Stats is { } st)
					{
						npcLevels[e.Handle] = st.Level;
						npcNames[e.Handle] = e.Name ?? "";
					}
				}

				var players = new HashSet<uint>();
				foreach (var p in c.Packets)
					if (p is { IsDownload: false, IsIirCarrier: true, SubOpcode: BehaviorControlCenterCodec.Opcode } && p.TryParse(BehaviorControlCenterCodec.Parse, out var up))
						players.Add(up.Actor);

				var level = new Dictionary<uint, uint>();
				var cls = new Dictionary<uint, uint>();
				var byInstance = new Dictionary<(uint Owner, uint Instance), ProtoAcgItem>();
				var mainHand = new Dictionary<uint, ProtoAcgItem?>();
				var seen = new HashSet<string>(StringComparer.Ordinal);
				foreach (var p in c.Packets)
				{
					if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem))
					{
						if (TryParseCodec(p.Body, AddItemCodec.Parse, out var add) && add.Entry?.ItemData is { } acg
						                                                         && add.Entry.StatLists.FirstOrDefault(s => s.Stat == StaticInstanceStat) is { } si)
							byInstance[(add.CharId, si.Value)] = acg;
						continue;
					}

					if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchSetItemStat))
					{
						if (TryParseCodec(p.Body, SetItemStatCodec.Parse, out var set) && set is { Container: ContainerKind.Equipped, StatId: StaticInstanceStat }
						                                                            && set.Slot == (uint)CharacterEquipmentSlot.MainWeapon)
							mainHand[set.CharInstance] = byInstance.GetValueOrDefault((set.CharInstance, set.Value));
						continue;
					}

					if (!p.IsIirCarrier)
						continue;

					// The class is the player spawn's byte 136 (CaptureCharacterImporter reads it the same way); an
					// editor-preview spawn has an empty sublist and no real class byte.
					if (p.SubOpcode == SimpleCharFullUpdateCodec.Opcode && p.Body.Length > 136 && SpawnBodyReader.TryParse(p.Body, out var scaffold)
					    && SpawnBodyReader.IsPlayer(scaffold) && scaffold.PreIir.Sublist.Count > 0)
					{
						cls[scaffold.Handle] = p.Body[136];
						continue;
					}

					if (p.SubOpcode == FullPlayerCharacterCodec.Opcode && p.Record.Length >= 12)
					{
						var owner = p.Record.ReadU32Be(8);
						var block = SubClassStatBlock.ExtractFromSnapshot(p.Record);
						var lvl = block?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
						if (lvl is > 0 and <= 80)
							level[owner] = lvl;
						ProtoFullCharacterIIR root;
						try
						{
							root = SnapshotRoot.Of(p.Record);
						}
						catch
						{
							continue; // a truncated snapshot states nothing about the hands
						}

						ProtoAcgItem? held = null;
						foreach (var container in root.Inventories)
						foreach (var entry in SnapshotRoot.EntriesOf(container))
						{
							if (entry.Item?.ItemData is not { } acg)
								continue;

							if (entry.Item.StatLists.FirstOrDefault(s => s.Stat == StaticInstanceStat) is { } si)
								byInstance[(owner, si.Value)] = acg;
							if (SnapshotRoot.KindOf(container) == (uint)ContainerKind.Equipped && entry.Pos == (uint)CharacterEquipmentSlot.MainWeapon)
								held = acg;
						}

						mainHand[owner] = held;
						continue;
					}

					if (p.SubOpcode == NewLevelCodec.Opcode && p.TryParse(NewLevelCodec.Parse, out var ding))
					{
						if (ding.NewLevel is > 0 and <= 80)
							level[ding.Instance] = ding.NewLevel;
						continue;
					}

					if (p is not { IsDownload: true, SubOpcode: BehaviorControlCenterCodec.Opcode }
					    || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
					    || !players.Contains(bcc.Actor)
					    || bcc.BehaviorId != (uint)BehaviorId.CombatMelee)
						continue;

					AttackResultBlock result;
					CommandMessage args;
					try
					{
						result = AttackResultBlockCodec.Parse(bcc.Tail);
						args = bcc.Args.FromProtobuf<CommandMessage>();
					}
					catch
					{
						continue;
					}

					var selected = args.Target?.Instance ?? 0;
					if (result.Results.Count == 0 || result.Results[0].VictimHandle != selected || result.Results[0].Damage == 0)
						continue;

					if (!seen.Add(Convert.ToHexString(bcc.Tail) + bcc.Actor))
						continue;

					swings++;
					var r = result.Results[0];
					if (!npcLevels.TryGetValue(r.VictimHandle, out var victimLevel))
					{
						nonNpcVictim++;
						continue;
					}

					if (mainHand.GetValueOrDefault(bcc.Actor) is not { } weapon)
					{
						unresolvedWeapon++;
						continue;
					}

					rows.Add(new MeleeHit(c.Name, bcc.Actor, cls.GetValueOrDefault(bcc.Actor), level.GetValueOrDefault(bcc.Actor), weapon.Template1, weapon.Template2, weapon.Level, victimLevel,
						npcNames.GetValueOrDefault(r.VictimHandle, ""), r.Damage, r.Outcome, args.ComboId, args.ComboAttackNum, p.Frame));
				}
			}

			// A template the catalog holds without a name or damage still names itself by id, so the row can be chased.
			string WeaponName(uint template) => items.TryGetValue(template, out var i) && !string.IsNullOrEmpty(i.Name) ? i.Name : $"#{template}";

			double? WeaponAvg(uint template) => items.TryGetValue(template, out var i) && i is { Min: { } min, Max: { } max and > 0 }
				? (min + max) / 2.0 / 100
				: null;

			Console.WriteLine("armed player swings on the selected NPC, plain swings only (combo id 0); displayed = wire / 100");
			Console.WriteLine("neutral = the unguarded hits' median / 1.2 (the rose-neutral hit); avg = the weapon template's (min+max)/2/100");
			Console.WriteLine("capture                        player      plvl weapon                    t2==t1 ilvl  avg  vlvl    n    med  ungd neutral  neutral/avg");
			foreach (var g in rows.Where(r => r.ComboId == 0)
				         .GroupBy(r => (r.Capture, r.Player, r.PLevel, r.Template1, r.Template2, r.ItemLevel, r.VLevel))
				         .Where(g => g.Count() >= 3)
				         .OrderBy(g => g.Key.Capture).ThenBy(g => g.Key.Player).ThenBy(g => g.Key.PLevel).ThenBy(g => g.Key.VLevel))
			{
				var d = g.Select(r => r.Damage / 100.0).ToList();
				var unguarded = g.Where(r => r.Outcome == UnguardedOutcome).Select(r => r.Damage / 100.0).ToList();
				var neutral = unguarded.Count == 0 ? double.NaN : Quantile(unguarded, .5) / 1.2;
				var avg = WeaponAvg(g.Key.Template1);
				Console.WriteLine($"{Trunc(g.Key.Capture, 30),-30} 0x{g.Key.Player:X8} {g.Key.PLevel,4} {Trunc(WeaponName(g.Key.Template1), 25),-25} {(g.Key.Template2 == 0 || g.Key.Template2 == g.Key.Template1 ? "  yes" : "   NO")} {g.Key.ItemLevel,4} {avg,5:0.0} {g.Key.VLevel,4} {d.Count,4} {Quantile(d, .5),6:0.00} {unguarded.Count,5} {neutral,7:0.00}  {neutral / avg,10:0.000}");
			}

			Console.WriteLine();
			Console.WriteLine("combo steps (any combo id), by combo and attack number - their damage is not the plain swing's:");
			foreach (var g in rows.Where(r => r.ComboId != 0).GroupBy(r => (r.ComboId, r.ComboAttackNum)).Where(g => g.Count() >= 5).OrderBy(g => g.Key.ComboId).ThenBy(g => g.Key.ComboAttackNum))
				Console.WriteLine($"  combo {g.Key.ComboId,8} step {g.Key.ComboAttackNum}: {g.Count(),4} hits, median {Quantile(g.Select(r => r.Damage / 100.0).ToList(), .5),7:0.00}");

			Console.WriteLine();
			Console.WriteLine("weapons whose two templates differ (an interpolated item), with both halves' stored damage:");
			foreach (var w in rows.Where(r => r.Template2 != 0 && r.Template2 != r.Template1).Select(r => (r.Template1, r.Template2, r.ItemLevel)).Distinct())
				Console.WriteLine($"  {WeaponName(w.Template1)} ({w.Template1}, avg {WeaponAvg(w.Template1):0.0}) -> {WeaponName(w.Template2)} ({w.Template2}, avg {WeaponAvg(w.Template2):0.0}) at item level {w.ItemLevel}");

			// Every kept hit, one row each, for fitting outside the report: `--out <dir>` writes <dir>/melee-damage.csv.
			if (csvPath != null)
			{
				using var w = new System.IO.StreamWriter(System.IO.Path.Combine(csvPath, "melee-damage.csv"));
				w.WriteLine("capture,player,class,plevel,template1,itemlevel,wmin,wmax,vlevel,damage,outcome,combo,step");
				foreach (var r in rows)
				{
					var (_, _, min, max) = items.GetValueOrDefault(r.Template1);
					w.WriteLine($"\"{r.Capture}\",{r.Player},{r.Class},{r.PLevel},{r.Template1},{r.ItemLevel},{min},{max},{r.VLevel},{r.Damage},{r.Outcome},{r.ComboId},{r.ComboAttackNum}");
				}
			}

			Console.WriteLine();
			Console.WriteLine($"landed swings on the selected target: {swings}; on a non-NPC victim (skipped): {nonNpcVictim}; main hand unresolved (skipped): {unresolvedWeapon}; kept: {rows.Count} ({rows.Count(r => r.ComboId == 0)} plain)");
		}

		private static bool TryParseCodec<T>(byte[] body, CodecParser<T> parse, out T value)
		{
			try
			{
				value = parse(body);
				return true;
			}
			catch (CodecParseException)
			{
				value = default!;
				return false;
			}
		}

		private delegate T CodecParser<out T>(in ReadOnlySpan<byte> data);

		private static string Trunc(string s, int n)
		{
			return s.Length <= n ? s : s[..n];
		}

		private sealed record MeleeHit(string Capture, uint Player, uint Class, uint PLevel, uint Template1, uint Template2, uint ItemLevel, uint VLevel, string Victim,
			uint Damage, uint Outcome, uint ComboId, uint ComboAttackNum, int Frame);
	}
}
