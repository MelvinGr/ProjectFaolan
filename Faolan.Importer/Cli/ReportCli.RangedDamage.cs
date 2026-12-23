using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Faolan.Core.Constants;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Economy;
using Faolan.Core.Network.Codecs.FullCharSnapshot;
using Faolan.Core.Network.Codecs.Spawn;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Protobuf;
using Faolan.GameServer.Combat;
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report ranged-damage`: every landed bow, crossbow or thrown shot (Combat:Ranged) in the corpus, whoever fired
	// it, keyed by the shooter's class and level, the weapon it held and the victim's level. The evidence for
	// CombatResolver.ResolveRangedDamage.
	//
	// The capturing player's weapon is read as `--report melee-damage` reads it: the login snapshot's Equipped
	// container, then every `DispatchSetItemStat Equipped` registration. Another player's comes from the worn list of
	// their own spawn record, which is all the wire says about them.
	//
	// The model table divides each plain shot by the rose step its own ack states, and sets the median per shooter and
	// loadout beside what ResolveRangedDamage gives for that weapon, Dexterity, Combat Rating and level gap. Dexterity is
	// the class base plus what the shooter wears; buffs and feats are not on the wire, so they show up as error.
	//
	// The captures are streamed, several sessions at a time; the corpus does not fit in memory as a whole. A long
	// session is stored as parts `_a`, `_b`, ... and only its first part holds the login snapshot, so the parts are read
	// in order with one running state.
	public static partial class ReportCli
	{
		private const int RangedReportParallelism = 10;

		// Bow, crossbow, thrown and quivered-thrown search categories: the weapon a shot is fired with, whichever hand holds it.
		private static readonly uint[] RangedCategories = [30017, 30018, 30019, 30062];

		// Ack outcomes of a plain hit whose rose step is the struck arc's shields; an unguarded one states UnguardedOutcome.
		private const uint GuardedOutcome = 0;

		private static async Task<int> RangedDamage(string capturesDir, string? csvPath)
		{
			var sessions = Directory.EnumerateFiles(capturesDir, "*.tshark.json").Order(StringComparer.Ordinal)
				.GroupBy(f => SessionPartSuffix().Replace(Path.GetFileName(f)[..^".tshark.json".Length], ""))
				.OrderByDescending(g => g.Sum(f => new FileInfo(f).Length)).ToList();

			Dictionary<uint, (string Name, int? Min, int? Max, uint? Category)> items;
			Dictionary<uint, Dictionary<CharacterStatId, int>> gear;
			Dictionary<(uint, uint), int> baseDexterity;
			using (var db = OpenDb())
			{
				items = db.Items.Select(i => new { i.Id, i.Name, i.MinDamage, i.MaxDamage, i.SearchCategory }).ToList()
					.ToDictionary(i => i.Id, i => (i.Name, i.MinDamage, i.MaxDamage, (uint?)i.SearchCategory));
				gear = db.ItemStatModifiers.Where(m => m.StatId == CharacterStatId.Dexterity || m.StatId == CharacterStatId.CombatRating).ToList()
					.GroupBy(m => m.ItemId).ToDictionary(g => g.Key, g => g.ToDictionary(m => m.StatId, m => m.Amount / (int)m.StatId.GetScale()));
				baseDexterity = db.ClassAttributeBases.Where(b => b.StatId == CharacterStatId.Dexterity).ToList()
					.ToDictionary(b => ((uint)b.Class, (uint)b.Level), b => b.Amount / (int)CharacterStatId.Dexterity.GetScale());
			}

			var rangedItems = items.Where(i => i.Value.Category is { } c && RangedCategories.Contains(c)).Select(i => i.Key).ToHashSet();

			var bag = new ConcurrentBag<ShotRow>();
			var unreadable = new ConcurrentBag<string>();
			await Parallel.ForEachAsync(sessions, new ParallelOptions { MaxDegreeOfParallelism = RangedReportParallelism }, (session, _) =>
			{
				var state = new ShotState(rangedItems);
				foreach (var file in session)
				{
					try
					{
						ReadShots(Path.GetFileName(file)[..^".tshark.json".Length], TsharkCaptureReader.Read(file), state, bag);
					}
					catch (InvalidDataException e)
					{
						unreadable.Add(e.Message);
					}
				}

				return ValueTask.CompletedTask;
			});

			var rows = bag.OrderBy(r => r.Capture, StringComparer.Ordinal).ThenBy(r => r.Frame).ToList();
			Console.WriteLine($"{rows.Count} landed shots over {sessions.Count} sessions; unreadable dumps: {unreadable.Count}");
			foreach (var e in unreadable)
				Console.WriteLine($"  {e}");
			foreach (var g in rows.GroupBy(r => (r.Shooter, r.Own)))
				Console.WriteLine($"  shooter {g.Key.Shooter}{(g.Key.Own ? " (the capturing client)" : "")}: {g.Count()} shots, {g.Select(r => r.Actor).Distinct().Count()} actors, weapon known on {g.Count(r => r.Weapon != 0)}");

			PrintRangedModel(rows, items, gear, baseDexterity);

			Console.WriteLine();
			Console.WriteLine("player shots on NPCs, plain only (no combo), displayed = wire / 100:");
			Console.WriteLine("class plvl weapon                          avg  vlvl    n    min    med    max");
			foreach (var g in rows.Where(r => r is { Shooter: "player", Victim: "npc", ComboId: 0 }).GroupBy(r => (r.Class, r.Level, r.Weapon, r.VictimLevel))
				         .Where(g => g.Count() >= 3).OrderBy(g => g.Key.Level).ThenBy(g => g.Key.Class).ThenBy(g => g.Key.Weapon).ThenBy(g => g.Key.VictimLevel))
			{
				var item = items.GetValueOrDefault(g.Key.Weapon);
				var d = g.Select(r => r.Damage / 100.0).ToList();
				Console.WriteLine($"{g.Key.Class,5} {g.Key.Level,4} {Trunc(string.IsNullOrEmpty(item.Name) ? $"#{g.Key.Weapon}" : item.Name, 28),-28} {(item.Min + item.Max) / 200.0,6:0.0} {g.Key.VictimLevel,5} {d.Count,4} {d.Min(),6:0.0} {Quantile(d, .5),6:0.0} {d.Max(),6:0.0}");
			}

			// Every shot, one row each, for fitting outside the report: `--out <dir>` writes <dir>/ranged-damage.csv.
			if (csvPath != null)
			{
				await using var w = new StreamWriter(Path.Combine(csvPath, "ranged-damage.csv"));
				await w.WriteLineAsync("capture,frame,seq,shooter,own,actor,class,level,weapon,wmin,wmax,category,worn,victim,vhandle,vlevel,vtemplate,vhealth,rose,damage,outcome,type,k1,k2,lead,marker,t0,t1,results,index,combo,step,flags,activation,recharge,cmd,middle");
				foreach (var r in rows)
				{
					var item = items.GetValueOrDefault(r.Weapon);
					await w.WriteLineAsync($"\"{r.Capture}\",{r.Frame},{r.Seq},{r.Shooter},{(r.Own ? 1 : 0)},{r.Actor},{r.Class},{r.Level},{r.Weapon},{item.Min},{item.Max},{item.Category},{r.Worn},{r.Victim},{r.VictimHandle},{r.VictimLevel},{r.VictimTemplate},{r.VictimHealth},{r.Rose},{r.Damage},{r.Hit.Outcome},{r.Hit.ResultType},{r.Hit.K1},{r.Hit.K2},{r.Hit.Lead},{r.Hit.Marker},{r.Hit.Trailer0},{r.Hit.Trailer1},{r.Results},{r.Index},{r.ComboId},{r.Step},{r.Flags},{r.Activation},{r.Recharge},{r.Command},{r.Middle}");
				}
			}

			return 0;
		}

		private static void PrintRangedModel(List<ShotRow> rows, Dictionary<uint, (string Name, int? Min, int? Max, uint? Category)> items,
			Dictionary<uint, Dictionary<CharacterStatId, int>> gear, Dictionary<(uint, uint), int> baseDexterity)
		{
			// Per (shooter, loadout, level, gap): the retail median and the model's average.
			var groups = new List<(uint Actor, uint Level, long Gap, int Hits, double Ratio)>();
			var hits = rows.Where(r => r is { Shooter: "player", Victim: "npc", ComboId: 0, Index: 0, VictimLevel: > 0 } && r.Damage < int.MaxValue)
				.Select(r => (Row: r, Neutral: RoseNeutral(r))).Where(h => h.Neutral != null);
			foreach (var g in hits.GroupBy(h => (h.Row.Actor, h.Row.Worn, h.Row.Class, h.Row.Level, h.Row.Weapon, h.Row.VictimLevel)))
			{
				var item = items.GetValueOrDefault(g.Key.Weapon);
				if (item.Max is null || !baseDexterity.TryGetValue((g.Key.Class, g.Key.Level), out var dexterity))
					continue;

				var combatRating = 0;
				foreach (var piece in g.Key.Worn.Split(';').Select(x => x.Split(':')).Where(x => uint.Parse(x[0]) <= MaxWornSlot))
				{
					var mods = gear.GetValueOrDefault(uint.Parse(piece[1]));
					dexterity += mods?.GetValueOrDefault(CharacterStatId.Dexterity) ?? 0;
					combatRating += mods?.GetValueOrDefault(CharacterStatId.CombatRating) ?? 0;
				}

				var model = CombatResolver.ResolveRangedDamage(item.Min, item.Max, (ushort)g.Key.Level, 50, (uint)Math.Max(0, dexterity), (uint)Math.Max(0, combatRating), g.Key.VictimLevel);
				groups.Add((g.Key.Actor, g.Key.Level, (long)g.Key.Level - g.Key.VictimLevel, g.Count(), Quantile(g.Select(h => h.Neutral!.Value).ToList(), .5) / model));
			}

			Console.WriteLine();
			Console.WriteLine("retail / CombatResolver.ResolveRangedDamage, plain rose-neutral hits; median over shooters:");
			Console.WriteLine("group                 shooters   hits  retail/model  median error");
			PrintRow("all, gap >= 0", groups.Where(g => g.Gap >= 0));
			foreach (var (low, high) in new[] { (1, 9), (10, 19), (20, 49), (50, 79), (80, 80) })
				PrintRow($"level {low}-{high}, gap >= 0", groups.Where(g => g.Gap >= 0 && g.Level >= low && g.Level <= high));
			foreach (var gap in groups.GroupBy(g => g.Gap).OrderByDescending(g => g.Key))
				PrintRow($"gap {gap.Key:+0;-0;0}", gap);

			static void PrintRow(string label, IEnumerable<(uint Actor, uint Level, long Gap, int Hits, double Ratio)> selected)
			{
				var shooters = selected.GroupBy(g => g.Actor).Select(g => (Hits: g.Sum(x => x.Hits), Log: g.Sum(x => Math.Log(x.Ratio) * x.Hits) / g.Sum(x => x.Hits))).ToList();
				if (shooters.Count > 0)
					Console.WriteLine($"{label,-22} {shooters.Count,7} {shooters.Sum(x => x.Hits),6}  {Math.Exp(Quantile(shooters.Select(x => x.Log).ToList(), .5)),12:0.00}  {Math.Exp(Quantile(shooters.Select(x => Math.Abs(x.Log)).ToList(), .5)) - 1,12:P0}");
			}
		}

		// The equipment slots proper; a spawn's entries past them are not worn.
		private const uint MaxWornSlot = 999;

		// The hit with the rose's step divided out, or null when the ack does not say which step it took. K1 names the arc
		// the shot struck: 1 the left, 2 the right, 3 the middle, and 0 a shot from behind, which no shield covers.
		private static double? RoseNeutral(ShotRow r)
		{
			var damage = r.Damage / 100.0;
			if (r.Hit.Outcome == UnguardedOutcome)
				return damage / 1.2;
			if (r.Hit.Outcome != GuardedOutcome || r.Rose == 0)
				return null;

			ShieldArc? arc = r.Hit.K1 switch { 1 => ShieldArc.Left, 2 => ShieldArc.Right, 3 => ShieldArc.Mid, _ => null };
			var step = CombatShieldRose.DamageMultiplier(r.Rose, arc);
			return arc == null || step > 1 ? null : damage / step;
		}

		private static void ReadShots(string capture, List<CapturedPacket> packets, ShotState s, ConcurrentBag<ShotRow> rows)
		{
			foreach (var p in packets)
			{
				if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem))
				{
					if (TryParseCodec(p.Body, AddItemCodec.Parse, out var add) && add.Entry?.ItemData is { } acg
					                                                         && add.Entry.StatLists.FirstOrDefault(x => x.Stat == StaticInstanceStat) is { } si)
						s.ByInstance[(add.CharId, si.Value)] = acg.Template1;
					continue;
				}

				if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchSetItemStat))
				{
					if (TryParseCodec(p.Body, SetItemStatCodec.Parse, out var set) && set is { Container: ContainerKind.Equipped, StatId: StaticInstanceStat })
						{
						// An equip renumbers the instance, so one nothing has named yet leaves the last known item standing.
						if (set.Value == 0)
							s.Of(set.CharInstance).Worn.Remove(set.Slot);
						else if (s.ByInstance.TryGetValue((set.CharInstance, set.Value), out var item))
							s.Of(set.CharInstance).Worn[set.Slot] = item;
					}

					continue;
				}

				if (!p.IsIirCarrier)
					continue;

				switch (p.SubOpcode)
				{
					case SimpleCharFullUpdateCodec.Opcode when p.IsDownload:
						ReadShooterSpawn(p, s);
						break;
					case FullPlayerCharacterCodec.Opcode when p.Record.Length >= 12:
						ReadShooterSnapshot(p, s);
						break;
					case NewLevelCodec.Opcode when p.TryParse(NewLevelCodec.Parse, out var ding):
						if (ding.NewLevel is > 0 and <= 80)
							s.Of(ding.Instance).Level = ding.NewLevel;
						break;
					case CombatShieldCodec.Opcode when p.TryParse(CombatShieldCodec.Parse, out var shield):
						s.Of(shield.Handle).Rose = shield.Value;
						break;
					case BehaviorControlCenterCodec.Opcode when p.IsDownload && p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc) && bcc.BehaviorId == (uint)BehaviorId.CombatRanged:
						AddShot(capture, p, bcc, s, rows);
						break;
				}
			}
		}

		private static void ReadShooterSpawn(CapturedPacket p, ShotState s)
		{
			if (!SpawnBodyReader.TryParse(p.Body, out var spawn) || !SpawnBodyReader.TryReadCharacterMessage(p.Body, out var read) || read.Message is not { } message)
				return;

			// The capturing client's own character keeps the state its snapshot and equip messages give it.
			var known = s.Of(spawn.Handle);
			if (known.Own)
				return;

			var player = SpawnBodyReader.IsPlayer(spawn);
			var actor = new ShotActor
			{
				Kind = player ? "player" : "npc",
				Class = player && p.Body.Length > 136 ? p.Body[136] : 0u,
				Level = message.Stats?.Level ?? 0,
				Health = message.Stats?.Health ?? 0,
				Template = message.npc_stats?.TemplateId ?? 0
			};
			foreach (var entry in message.InventoryEntries)
				if (entry.Item is { } item)
					actor.Worn[entry.Pos] = item.Template1;
			s.Actors[spawn.Handle] = actor;
		}

		private static void ReadShooterSnapshot(CapturedPacket p, ShotState s)
		{
			var owner = p.Record.ReadU32Be(8);
			var actor = s.Of(owner);
			actor.Kind = "player";
			actor.Own = true;
			var level = SubClassStatBlock.ExtractFromSnapshot(p.Record)?.Find(kv => kv.Id == (uint)CharacterStatId.Level).Value ?? 0;
			if (level is > 0 and <= 80)
				actor.Level = level;

			ProtoFullCharacterIIR root;
			try
			{
				root = SnapshotRoot.Of(p.Record);
			}
			catch
			{
				return; // a truncated snapshot states nothing about the hands
			}

			actor.Worn.Clear();
			foreach (var container in root.Inventories)
			foreach (var entry in SnapshotRoot.EntriesOf(container))
			{
				if (entry.Item?.ItemData is not { } acg)
					continue;

				if (entry.Item.StatLists.FirstOrDefault(x => x.Stat == StaticInstanceStat) is { } si)
					s.ByInstance[(owner, si.Value)] = acg.Template1;
				if (SnapshotRoot.KindOf(container) == (uint)ContainerKind.Equipped)
					actor.Worn[entry.Pos] = acg.Template1;
			}
		}

		private static void AddShot(string capture, CapturedPacket p, BehaviorControlCenterIIR bcc, ShotState s, ConcurrentBag<ShotRow> rows)
		{
			AttackResultBlock block;
			CommandMessage args;
			try
			{
				block = AttackResultBlockCodec.Parse(bcc.Tail);
				args = bcc.Args.FromProtobuf<CommandMessage>();
			}
			catch
			{
				return;
			}

			// The begin and the complete are one shot under two phases: the first of the pair counts.
			if (block.Results.Count == 0 || !s.Seen.Add((p.Stream, bcc.Actor, args.CommandqueueServerId, block.Results[0].VictimHandle, block.Results[0].Damage)))
				return;

			var shooter = s.Of(bcc.Actor);
			for (var i = 0; i < block.Results.Count; i++)
			{
				var r = block.Results[i];
				var victim = s.Of(r.VictimHandle);
				rows.Add(new ShotRow(capture, p.Frame, bcc.Seq, shooter.Kind, shooter.Own, bcc.Actor, shooter.Class, shooter.Level,
					s.RangedWeaponOf(shooter), string.Join(';', shooter.Worn.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}")),
					victim.Kind, r.VictimHandle, victim.Level, victim.Template, victim.Health, victim.Rose, r.Damage, r, block.Results.Count, i,
					args.ComboId, args.ComboAttackNum, args.Flags, args.ActivationTime, args.RechargeTime, args.CommandqueueServerId, string.Join('|', block.Middle)));
			}
		}

		[GeneratedRegex("_[a-z]$")]
		private static partial Regex SessionPartSuffix();

		/// <summary>What the wire has said so far in one session: every actor's last state, and which item each instance is.</summary>
		private sealed class ShotState(HashSet<uint> rangedItems)
		{
			public readonly Dictionary<uint, ShotActor> Actors = [];
			public readonly Dictionary<(uint Owner, uint Instance), uint> ByInstance = [];
			public readonly HashSet<(int, uint, uint, uint, uint)> Seen = [];

			public ShotActor Of(uint handle)
			{
				if (!Actors.TryGetValue(handle, out var actor))
					Actors[handle] = actor = new ShotActor();
				return actor;
			}

			// The drawn set sits in the main hand and the other in the swap slot; a shot comes from whichever is ranged.
			public uint RangedWeaponOf(ShotActor shooter)
			{
				return shooter.Worn.OrderBy(kv => kv.Key).Select(kv => kv.Value).FirstOrDefault(rangedItems.Contains);
			}
		}

		private sealed class ShotActor
		{
			public readonly Dictionary<uint, uint> Worn = [];
			public uint Class, Level, Health, Template, Rose;
			public string Kind = "unknown";
			public bool Own;
		}

		private sealed record ShotRow(string Capture, int Frame, ushort Seq, string Shooter, bool Own, uint Actor, uint Class, uint Level, uint Weapon, string Worn,
			string Victim, uint VictimHandle, uint VictimLevel, uint VictimTemplate, uint VictimHealth, uint Rose, uint Damage, BehaviorAcks.HitResult Hit, int Results, int Index,
			uint ComboId, uint Step, uint Flags, uint Activation, uint Recharge, uint Command, string Middle);
	}
}
