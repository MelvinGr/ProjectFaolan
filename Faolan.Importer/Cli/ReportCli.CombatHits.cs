using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using Faolan.Importer.Captures;

namespace Faolan.Importer.Cli
{
	// `--report combat-hits --out <dir>`: every hit in the corpus in both directions, one row each, for fitting outside
	// the report. `<dir>/hits.csv` is every result of every melee, ranged and unarmed attack ack; `<dir>/spellhits.csv`
	// every health record of a StatDamageIIR; `<dir>/loadouts.csv` the worn items a row's loadout number stands for.
	//
	// Attackers and victims are whoever the wire names, not only the capturing client, so a player's hits do not depend
	// on whose capture they are in. Their class, level and worn items come from their own spawn record, or for the
	// capturing client from its snapshot and equip messages, exactly as `--report ranged-damage` reads them.
	public static partial class ReportCli
	{
		private static async Task<int> CombatHits(string capturesDir, string? outDir)
		{
			if (outDir == null)
			{
				Console.Error.WriteLine("combat-hits writes its rows to files; pass --out <dir>");
				return 1;
			}

			Directory.CreateDirectory(outDir);
			var sessions = Directory.EnumerateFiles(capturesDir, "*.tshark.json").Order(StringComparer.Ordinal)
				.GroupBy(f => SessionPartSuffix().Replace(Path.GetFileName(f)[..^".tshark.json".Length], ""))
				.OrderByDescending(g => g.Sum(f => new FileInfo(f).Length)).ToList();

			var loadouts = new ConcurrentDictionary<string, int>();
			var unreadable = new ConcurrentBag<string>();
			var (hitCount, spellCount) = (0, 0);
			await using var hits = TextWriter.Synchronized(new StreamWriter(Path.Combine(outDir, "hits.csv")));
			await using var spells = TextWriter.Synchronized(new StreamWriter(Path.Combine(outDir, "spellhits.csv")));
			hits.WriteLine("session,ticks,behavior,akind,aown,actor,aclass,alevel,atemplate,ahealth,aload,vkind,vown,victim,vclass,vlevel,vtemplate,vhealth,vload,rose,damage,outcome,type,k1,k2,lead,marker,t0,t1,results,index,combo,step,flags,activation,recharge,action");
			spells.WriteLine("session,ticks,akind,aown,actor,aclass,alevel,atemplate,ahealth,aload,vkind,vown,victim,vclass,vlevel,vtemplate,vhealth,vload,delta,school,spell,reason,magnitude,idx");

			await Parallel.ForEachAsync(sessions, new ParallelOptions { MaxDegreeOfParallelism = RangedReportParallelism }, (session, _) =>
			{
				var state = new ShotState([]);
				foreach (var file in session)
				{
					try
					{
						var (h, s) = ReadHits(session.Key, TsharkCaptureReader.Read(file), state, loadouts, hits, spells);
						System.Threading.Interlocked.Add(ref hitCount, h);
						System.Threading.Interlocked.Add(ref spellCount, s);
					}
					catch (InvalidDataException e)
					{
						unreadable.Add(e.Message);
					}
				}

				return ValueTask.CompletedTask;
			});

			await File.WriteAllLinesAsync(Path.Combine(outDir, "loadouts.csv"), loadouts.OrderBy(kv => kv.Value).Select(kv => $"{kv.Value},{kv.Key}").Prepend("loadout,worn"));
			Console.WriteLine($"{hitCount} attack results and {spellCount} spell health records over {sessions.Count} sessions, {loadouts.Count} loadouts; unreadable dumps: {unreadable.Count}");
			foreach (var e in unreadable)
				Console.WriteLine($"  {e}");
			return 0;
		}

		private static (int Hits, int Spells) ReadHits(string session, List<CapturedPacket> packets, ShotState s, ConcurrentDictionary<string, int> loadouts, TextWriter hits, TextWriter spells)
		{
			var (hitCount, spellCount) = (0, 0);
			foreach (var p in packets)
			{
				if (ReadActorState(p, s) || !p.IsDownload)
					continue;

				if (p.SubOpcode == StatDamageCodec.Opcode && p.TryParse(StatDamageCodec.Parse, out var hit))
				{
					if (hit.StatId != (uint)CharacterStatId.HealthCurrent || hit.Delta == 0)
						continue;

					spells.WriteLine($"{session},{p.Ticks},{Describe(hit.Caster)},{Describe(hit.Handle)},{hit.Delta},{(uint)hit.School},{hit.SpellBaseId},{hit.DeathReason},{hit.Magnitude},{hit.Idx}");
					spellCount++;
					continue;
				}

				if (p.SubOpcode != BehaviorControlCenterCodec.Opcode || !p.TryParse(BehaviorControlCenterCodec.Parse, out var bcc)
				                                                     || bcc.BehaviorId is not ((uint)BehaviorId.CombatMelee or (uint)BehaviorId.CombatRanged or (uint)BehaviorId.CombatUnarmed))
					continue;

				AttackResultBlock block;
				CommandMessage args;
				try
				{
					block = AttackResultBlockCodec.Parse(bcc.Tail);
					args = bcc.Args.FromProtobuf<CommandMessage>();
				}
				catch
				{
					continue;
				}

				// A shot's begin and complete, and a combo finisher's completion, restate one attack.
				if (block.Results.Count == 0 || !s.Seen.Add((p.Stream, bcc.Actor, args.CommandqueueServerId, block.Results[0].VictimHandle, block.Results[0].Damage)))
					continue;

				var attacker = Describe(bcc.Actor);
				for (var i = 0; i < block.Results.Count; i++)
				{
					var r = block.Results[i];
					hits.WriteLine($"{session},{p.Ticks},{bcc.BehaviorId},{attacker},{Describe(r.VictimHandle)},{s.Of(r.VictimHandle).Rose},{r.Damage},{r.Outcome},{r.ResultType},{r.K1},{r.K2},{r.Lead},{r.Marker},{r.Trailer0},{r.Trailer1},{block.Results.Count},{i},{args.ComboId},{args.ComboAttackNum},{args.Flags},{args.ActivationTime},{args.RechargeTime},{args.BccActionId}");
					hitCount++;
				}
			}

			return (hitCount, spellCount);

			string Describe(uint handle)
			{
				var a = s.Of(handle);
				var worn = string.Join(';', a.Worn.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
				return $"{a.Kind},{(a.Own ? 1 : 0)},{handle},{a.Class},{a.Level},{a.Template},{a.Health},{loadouts.GetOrAdd(worn, _ => loadouts.Count)}";
			}
		}

		// Folds a packet into the running state; false when it is one the caller still has to look at.
		private static bool ReadActorState(CapturedPacket p, ShotState s)
		{
			if (p.WireOpcode == CapturedPacket.Wire(GameCharInterfaceMethods.DispatchAddItem))
			{
				if (TryParseCodec(p.Body, AddItemCodec.Parse, out var add) && add.Entry?.ItemData is { } acg
				                                                         && add.Entry.StatLists.FirstOrDefault(x => x.Stat == StaticInstanceStat) is { } si)
					s.ByInstance[(add.CharId, si.Value)] = acg.Template1;
				return true;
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

				return true;
			}

			if (!p.IsIirCarrier)
				return true;

			switch (p.SubOpcode)
			{
				case SimpleCharFullUpdateCodec.Opcode when p.IsDownload:
					ReadShooterSpawn(p, s);
					return true;
				case FullPlayerCharacterCodec.Opcode when p.Record.Length >= 12:
					ReadShooterSnapshot(p, s);
					return true;
				case NewLevelCodec.Opcode when p.TryParse(NewLevelCodec.Parse, out var ding):
					if (ding.NewLevel is > 0 and <= 80)
						s.Of(ding.Instance).Level = ding.NewLevel;
					return true;
				case CombatShieldCodec.Opcode when p.TryParse(CombatShieldCodec.Parse, out var shield):
					s.Of(shield.Handle).Rose = shield.Value;
					return true;
				default:
					return false;
			}
		}
	}
}
