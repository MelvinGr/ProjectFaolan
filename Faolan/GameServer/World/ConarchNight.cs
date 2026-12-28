using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Faolan.Core;
using Faolan.Core.Enums;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Scripting;
using Faolan.GameServer.Wire;

namespace Faolan.GameServer.World
{
	/// <summary>How far a player has come with the night's quests.</summary>
	/// <param name="OpenGoals">The goals they could meet now.</param>
	/// <param name="Active">The quests they are on.</param>
	/// <param name="Completed">The quests they have done.</param>
	public sealed record NightProgress(IReadOnlySet<uint> OpenGoals, IReadOnlySet<uint> Active, IReadOnlySet<uint> Completed);

	/// <summary>What <see cref="ConarchNight" /> asks of the quest side, bound once that side exists.</summary>
	public interface INightQuests
	{
		Task<NightProgress> ProgressOf(uint characterId);

		Task SolveGoal(INetworkClient client, uint goalId);

		/// <summary>Gives the player a quest and shows it to them; nothing when they have it or have done it.</summary>
		Task Give(INetworkClient client, uint questId);

		/// <summary>Moves the player to another map.</summary>
		Task Travel(INetworkClient client, uint mapId, Vector3 spot);
	}

	/// <summary>One player's night in Conarch Village: what has already come, and what is on its way.</summary>
	public sealed class NightRun
	{
		public double Clock { get; set; }

		/// <summary>How long until the player's quests are read again.</summary>
		public double PollIn { get; set; }

		public NightProgress? Progress { get; set; }

		/// <summary>What is still to happen, by the clock.</summary>
		public List<(double At, Func<Task> What)> Due { get; } = [];

		/// <summary>The stand the player is holding, the pack of it that is out or on its way, and the wait for the next.</summary>
		public NightStand? Stand { get; set; }

		public int Pack { get; set; }

		public double Wait { get; set; }

		public bool PackOut { get; set; }

		public List<uint> Wolves { get; } = [];

		/// <summary>The stands held and goals acted on here; a quest read before the solve landed must not start them again.</summary>
		public HashSet<uint> Handled { get; } = [];

		public HashSet<int> Sprung { get; } = [];

		public bool Blessed { get; set; }

		public bool HorrorsPlaced { get; set; }

		/// <summary>How long an NPC whose fight is on has stood friendly.</summary>
		public double FriendlySeconds { get; set; }

		public double SceneSeconds { get; set; }

		/// <summary>The player has taken the wolf's shape for the last fight.</summary>
		public bool Changed { get; set; }

		/// <summary>How long the last fight has been free to begin.</summary>
		public double ChangedSeconds { get; set; }

		/// <summary>Ulfheoinn has turned on the player.</summary>
		public bool Fighting { get; set; }

		public bool Leaving { get; set; }

		public double MoonlightClock { get; set; }

		/// <summary>What is left of each pool of moonlight. Kept here because a creature out of combat heals to full.</summary>
		public Dictionary<uint, uint> Moonlight { get; } = [];

		/// <summary>The quest whose end last set each door, so each is set once.</summary>
		public Dictionary<uint, WorldObjectLook> Doors { get; } = [];
	}

	/// <summary>
	///     Conarch Village by night (map 1011), the 2013 Halloween event: the ambushes on the road, the stands that meet a goal,
	///     the doors that open with one, the last fight's moonlight and the way home.
	/// </summary>
	/// <remarks>
	///     <para>
	///         The map is solo, so a copy of it has one player and is new each time they come: everything here is read off
	///         that player's quests, and one who left half way finds the doors as they left them.
	///     </para>
	///     <para>
	///         The scene before the last fight is <see cref="QuestCutsceneCatalog" />'s. The one after it plays without its
	///         Play or Skip question, since the player is moved home either way. [V2: a level 41 barbarian's capture, frames
	///         55117 to 106758.]
	///     </para>
	/// </remarks>
	internal sealed class ConarchNight(EncounterService encounters)
	{
		internal const uint Blessing = 4995351, WolfShape = 4995352;
		internal const uint WakeScript = 0x42D136, PoisonScript = 4087199, FarewellGroup = 4998037, PoisonSpell = 4998039;
		internal const uint SpeakerAction = 41413, PoisonAction = 177217;

		/// <summary>The duration both of the player's effects carry: they run until ended.</summary>
		private const uint UntilEnded = 1;

		private const uint OutpostDoor = 2844343104, PalisadeObject = 1229960608, SquareBarrier = 2030281618;
		private const uint PalisadeShut = 0x1C758, PalisadeBrokenMesh = 0x385A, PalisadeBrokenMeshType = 0xF696E, PalisadeBroken = 0x1C747;
		private const uint BarrierShut = 0x4B1E7F, BarrierEffect = 0x4A5806, EffectAttractor = 0x23;

		internal const double PollSeconds = 0.5, BlessingSeconds = 16.4, SoundSeconds = 3.1, ShapeSeconds = 26.3, FightSeconds = 2;
		private const double StillFriendlySeconds = 8, SheepSeconds = 600;
		private const float BossReach = 30f;
		private const int LevelOfTheNight = 41;

		private static readonly Vector3 SpeakerSpot = new(189.2f, 96.9f, 459.2f), FarewellSpot = new(179.0f, 97.0f, 459.0f), HomeSpot = new(144.4f, 102.0f, 484.8f);
		private static readonly Vector3[] PeacefulHorrors = [new(412.2f, 67.3f, 331.4f), new(411.6f, 66.3f, 333.9f)];
		private static readonly Vector3 HostileHorror = new(426.6f, 67.0f, 331.3f);
		private static readonly Vector3[] SheepSpots = [new(174f, 98f, 444f), new(175f, 98f, 446f), new(177f, 98f, 444f), new(176f, 98f, 448f), new(177f, 98f, 447f)];

		private static readonly CreatureKit PeacefulKit = new(true, true, 0, []) { Untouchable = true };

		/// <summary>The quest side, bound once it exists; without it the night stands still.</summary>
		public INightQuests? Quests { get; set; }

		public async Task Tick(Zone zone, double deltaSeconds)
		{
			ArgumentNullException.ThrowIfNull(zone);
			if (zone.MapId != ConarchNightCatalog.Map || Quests is not { } quests ||
			    zone.Entities.FirstOrDefault(e => e is { IsPlayer: true, Client.Session.WorldEntered: true }) is not { } player)
				return;

			var run = zone.Night ??= new NightRun();
			run.Clock += deltaSeconds;
			foreach (var due in run.Due.Where(d => d.At <= run.Clock).OrderBy(d => d.At).ToList())
			{
				run.Due.Remove(due);
				await due.What();
			}

			run.PollIn -= deltaSeconds;
			if (run.PollIn <= 0 || run.Progress == null)
			{
				run.PollIn = PollSeconds;
				run.Progress = await quests.ProgressOf(player.Handle);
			}

			var progress = run.Progress;
			// Red from the start, but he waits for the player to be sent for him and for the scene to end.
			if (!run.Fighting && Boss(zone) is { Hostile: true } waiting)
				waiting.Hostile = false;
			await SetDoors(zone, run, progress);
			await Bless(zone, run, progress, player, quests);
			await PlaceHorrors(zone, run, progress);
			await Moonlight(zone, run, player, deltaSeconds);

			if (player.Vitals is not { IsDead: false })
				return;

			await SpringAmbushes(zone, run, player);
			await HoldStand(zone, run, progress, player, quests, deltaSeconds);
			await TurnThoseWhoseFightIsOn(zone, run, progress, deltaSeconds);
			await LastFight(zone, run, progress, player, deltaSeconds);
			if (!run.Leaving && progress.Completed.Contains(ConarchNightCatalog.Pack))
				Leave(zone, run, player, quests);
		}

		// ---- The road ----

		private static async Task Bless(Zone zone, NightRun run, NightProgress progress, WorldEntity player, INightQuests quests)
		{
			if (run.Blessed || run.Clock < BlessingSeconds || progress.Completed.Contains(ConarchNightCatalog.Pack))
				return;

			run.Blessed = true;
			await EncounterService.ToViewers(zone, player, BlessingRecord(player.Handle, player.Level, ServerUptimeClock.Milliseconds));
			await WorldIir.Send(player.Client!, QuestGoalSceneService.BuildPlayerScript(player.Handle, WakeScript));
			await quests.Give(player.Client!, ConarchNightCatalog.First);
			run.PollIn = 0;
		}

		private async Task SpringAmbushes(Zone zone, NightRun run, WorldEntity player)
		{
			for (var i = 0; i < ConarchNightCatalog.Ambushes.Length; i++)
			{
				var ambush = ConarchNightCatalog.Ambushes[i];
				if (Across(player, ambush.Spot) > ConarchNightCatalog.AmbushReach || !run.Sprung.Add(i))
					continue;

				foreach (var sound in ambush.Sounds)
				{
					await At(run, sound.AtSeconds, () => Sound(zone, sound, true));
					await At(run, sound.AtSeconds + SoundSeconds, () => Sound(zone, sound, false));
				}

				foreach (var pack in ambush.Packs)
					await At(run, pack.AfterSeconds, () => Bring(zone, pack, player));
			}
		}

		// The two that stand by the farm from the start; the one that fights rises once a player has seen them.
		private async Task PlaceHorrors(Zone zone, NightRun run, NightProgress progress)
		{
			if (!run.HorrorsPlaced)
			{
				run.HorrorsPlaced = true;
				foreach (var spot in PeacefulHorrors)
				{
					if (await encounters.Bring(zone, ConarchNightKits.PumpkinHorror, spot, null, null, hostile: false) is { } peaceful)
					{
						peaceful.Hostile = false;
						peaceful.Disposition = WorldEntity.DispositionFriendly;
						peaceful.Kit = PeacefulKit;
					}
				}
			}

			if (progress.OpenGoals.Contains(ConarchNightCatalog.HorrorFightGoal) && run.Handled.Add(ConarchNightCatalog.HorrorFightGoal))
				await At(run, 0.8, () => encounters.Bring(zone, ConarchNightKits.PumpkinHorror, HostileHorror, null, null));
		}

		// ---- The stands and what opens with them ----

		private async Task HoldStand(Zone zone, NightRun run, NightProgress progress, WorldEntity player, INightQuests quests, double deltaSeconds)
		{
			if (progress.OpenGoals.Contains(ConarchNightCatalog.BisclavretTalkGoal) && run.Handled.Add(ConarchNightCatalog.BisclavretTalkGoal))
				await At(run, ConarchNightCatalog.WolfsbanePack.AfterSeconds, () => Bring(zone, ConarchNightCatalog.WolfsbanePack, player));

			if (run.Stand is not { } stand)
			{
				if (ConarchNightCatalog.Stands.FirstOrDefault(s => progress.OpenGoals.Contains(s.GoalId) && !run.Handled.Contains(s.GoalId) && Across(player, s.Anchor) <= s.Within) is not { } next)
					return;

				run.Stand = next;
				run.Pack = 0;
				run.PackOut = false;
				run.Wait = next.Packs[0].AfterSeconds;
				return;
			}

			if (run.PackOut)
			{
				if (run.Wolves.Any(w => zone.TryGet(w, out var wolf) && !wolf.IsDead))
					return;

				run.PackOut = false;
				run.Pack++;
				run.Wait = run.Pack < stand.Packs.Length ? stand.Packs[run.Pack].AfterSeconds : stand.SolveSeconds;
			}

			run.Wait -= deltaSeconds;
			if (run.Wait > 0)
				return;

			if (run.Pack < stand.Packs.Length)
			{
				run.Wolves.Clear();
				run.Wolves.AddRange(await Bring(zone, stand.Packs[run.Pack], player));
				run.PackOut = true;
				return;
			}

			run.Stand = null;
			run.Handled.Add(stand.GoalId);
			run.PollIn = 0;
			await quests.SolveGoal(player.Client!, stand.GoalId);
			if (stand.GoalId == ConarchNightCatalog.ClearGoal)
				await Bring(zone, ConarchNightCatalog.OutpostPack, null);
			else if (stand.GoalId == ConarchNightCatalog.PalisadeGoal)
				await Bring(zone, ConarchNightCatalog.PalisadePack, null);
		}

		private static async Task SetDoors(Zone zone, NightRun run, NightProgress progress)
		{
			if (progress.Completed.Contains(ConarchNightCatalog.Outpost))
				await SetDoor(zone, run, OutpostDoor, look => look with { BaseAnim = "object_opened", Kdtree = 0 });
			await SetDoor(zone, run, PalisadeObject, look => progress.Completed.Contains(ConarchNightCatalog.Palisade)
				? look with { GeometryAssetId = PalisadeBrokenMesh, GeometryAssetType = PalisadeBrokenMeshType, Kdtree = PalisadeBroken }
				: look with { Kdtree = PalisadeShut });

			// The square is shut while Ulfheoinn fights there, and only then: a player he has killed can walk back in.
			if (progress.Completed.Contains(ConarchNightCatalog.Wolfsbane))
				await SetDoor(zone, run, SquareBarrier, look => look with { Kdtree = Boss(zone) is { IsDead: false, Hostile: true, InCombat: true } ? BarrierShut : 0 });
		}

		private static async Task SetDoor(Zone zone, NightRun run, uint worldObjectId, Func<WorldObjectLook, WorldObjectLook> set)
		{
			if (zone.WorldObjects.FirstOrDefault(o => o.Row.Id == worldObjectId) is not { } door)
				return;

			var was = run.Doors.GetValueOrDefault(worldObjectId) ?? WorldObjectLook.Of(door.Row);
			var look = set(WorldObjectLook.Of(door.Row));
			if (look == was)
				return;

			run.Doors[worldObjectId] = look;
			door.MovedLook = look;
			foreach (var record in DoorRecords(WorldObjectColumns.TypeTagForClass(door.SubOpcode), door.Handle, was, look, worldObjectId == SquareBarrier))
				await WorldObjectService.BroadcastToViewers(zone, door, record);
		}

		/// <summary>What changes about a door, in retail's order; the square's barrier has an effect that goes with it.</summary>
		internal static IEnumerable<byte[]> DoorRecords(uint typeTag, uint handle, WorldObjectLook was, WorldObjectLook look, bool barrier)
		{
			if (look.BaseAnim != was.BaseAnim)
				yield return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(typeTag, handle, look.BaseAnim!));
			if (look.GeometryAssetId != was.GeometryAssetId)
				yield return SimpleDynelVisualChangeCodec.Build(new SimpleDynelVisualChangeIIR(typeTag, handle, (uint)DynelVisualChange.ChangeMesh, null, [look.GeometryAssetId, look.GeometryAssetType]));
			yield return SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetKdTree(typeTag, handle, look.Kdtree));
			if (barrier)
				yield return EffectRecord(typeTag, handle, BarrierEffect, look.Kdtree != 0);
		}

		/// <summary>An effect on a world object, starting or stopping.</summary>
		internal static byte[] EffectRecord(uint typeTag, uint handle, uint effect, bool on)
		{
			return SimpleDynelVisualChangeCodec.Build(on
				? SimpleDynelVisualChanges.StartParticleEffect(typeTag, handle, effect, EffectAttractor, 0, Vector3.Zero)
				: SimpleDynelVisualChanges.StopParticleEffect(typeTag, handle));
		}

		// ---- The fights ----

		// Their talk turns them on the player. One whose talk was cut short, or who came back after killing the player's
		// first try, would leave the quest with nobody to fight.
		private static async Task TurnThoseWhoseFightIsOn(Zone zone, NightRun run, NightProgress progress, double deltaSeconds)
		{
			var template = progress.OpenGoals.Contains(ConarchNightCatalog.WerewolfFightGoal) ? ConarchNightKits.FirstWerewolf
				: progress.OpenGoals.Contains(ConarchNightCatalog.BisclavretFightGoal) ? ConarchNightKits.Bisclavret : 0;
			if (template == 0 || zone.Entities.FirstOrDefault(e => e.NpcTemplateId == template && e is { IsDead: false, Hostile: false }) is not { } npc)
			{
				run.FriendlySeconds = 0;
				return;
			}

			run.FriendlySeconds += deltaSeconds;
			if (run.FriendlySeconds >= StillFriendlySeconds)
				await TurnHostile(zone, npc);
		}

		private static async Task LastFight(Zone zone, NightRun run, NightProgress progress, WorldEntity player, double deltaSeconds)
		{
			if (!progress.OpenGoals.Contains(ConarchNightCatalog.UlfheoinnFightGoal) || Boss(zone) is not { IsDead: false } boss)
				return;

			if (boss.InScene)
				run.SceneSeconds += deltaSeconds;
			if (!run.Changed && (boss.InScene ? run.SceneSeconds >= ShapeSeconds : Vector3.Distance(boss.Position, player.Position) <= BossReach))
			{
				run.Changed = true;
				await EncounterService.ToViewers(zone, player, BlessingEndRecord(player.Handle));
				await EncounterService.ToViewers(zone, player, ShapeRecord(player.Handle, player.Level, ServerUptimeClock.Milliseconds));
			}

			if (!run.Changed || boss.InScene || run.Fighting)
				return;

			run.ChangedSeconds += deltaSeconds;
			if (run.ChangedSeconds < FightSeconds)
				return;

			run.Fighting = true;
			boss.Hostile = true;
			boss.LastAttackerHandle = player.Handle;
			boss.LastCombatAt = DateTimeOffset.UtcNow;
		}

		private static async Task TurnHostile(Zone zone, WorldEntity npc)
		{
			npc.Disposition = WorldEntity.DispositionHostile;
			npc.Hostile = true;
			await EncounterService.ToViewers(zone, npc, NpcBroadcaster.TurnedHostileRecord(npc.Handle));
			await EncounterService.ToViewers(zone, npc, NpcBroadcaster.TurnedHostileRecord(npc.Handle));
		}

		// Each pool heals itself and Ulfheoinn by a hundredth, and a player standing in it burns a tenth of it away. What it
		// does to the player is its kit's aura.
		private async Task Moonlight(Zone zone, NightRun run, WorldEntity player, double deltaSeconds)
		{
			run.MoonlightClock += deltaSeconds;
			if (run.MoonlightClock < ConarchNightKits.MoonlightSeconds)
				return;

			run.MoonlightClock -= ConarchNightKits.MoonlightSeconds;
			foreach (var pool in zone.Entities.Where(e => e is { NpcTemplateId: ConarchNightKits.Moonlight, IsDead: false, Vitals: not null }).ToList())
			{
				pool.Vitals!.Health = run.Moonlight.GetValueOrDefault(pool.Handle, pool.Vitals.MaxHealth);
				if (player.Vitals is { IsDead: false } && WorldState.HorizontalDistance(player.Position, pool.Position) <= ConarchNightKits.MoonlightReach)
					await Shift(zone, pool, pool, -10);
				if (pool.Vitals.Health == 0)
				{
					await encounters.Dismiss(pool);
					continue;
				}

				await Shift(zone, pool, pool, 1);
				run.Moonlight[pool.Handle] = pool.Vitals.Health;
				if (Boss(zone) is { IsDead: false } boss && WorldState.HorizontalDistance(boss.Position, pool.Position) <= ConarchNightKits.MoonlightReach)
					await Shift(zone, pool, boss, 1);
			}
		}

		private static async Task Shift(Zone zone, WorldEntity pool, WorldEntity on, int percent)
		{
			var delta = (int)(on.Vitals!.MaxHealth * percent / 100.0);
			on.Vitals.ApplyHealthDelta(delta);
			await EncounterService.ToViewers(zone, on, CombatService.CreatureSpellRecord(on.Handle, on.Vitals.Health, delta, (uint)DamageSchool.Generic, pool.Handle, ConarchNightKits.MoonlightHeal, pool.Level));
		}

		// ---- The way home ----

		private void Leave(Zone zone, NightRun run, WorldEntity player, INightQuests quests)
		{
			run.Leaving = true;
			var client = player.Client!;
			var self = player.Handle;
			var boss = Boss(zone)?.Handle ?? 0;
			WorldEntity? speaker = null;

			Then(1.0, () => quests.Give(client, ConarchNightCatalog.After));
			Then(3.1, () => WorldIir.Send(client, ScryScriptCodec.Build(self, FarewellGroup * 2)));
			Then(5.2, async () =>
			{
				speaker = await encounters.Bring(zone, ConarchNightKits.Ryarm, SpeakerSpot, null, null, hostile: false);
				if (speaker != null)
					await EncounterService.ToViewers(zone, speaker, QuestCutsceneService.BuildBehavior(speaker.Handle, SpeakerAction, speaker.NextBehaviorPhase()));
			});
			Then(6.2, async () =>
			{
				if (speaker != null)
					await WorldIir.Send(client, QuestCutsceneService.BuildActorMessage(self, "StartPoison", speaker.Handle));
				await WorldIir.Send(client, QuestGoalSceneService.BuildPlayerScript(self, PoisonScript));
			});
			Then(7.2, () => encounters.Sim.RelocateSameMap(client, FarewellSpot));
			Then(15.2, () => Poison(NpcCastPhase.Begin));
			Then(25.2, () => Poison(NpcCastPhase.Complete));
			Then(32.7, () => WorldIir.Send(client, QuestCutsceneService.BuildActorMessage(self, "EndPoison", boss)));
			Then(34.7, () => quests.Travel(client, ConarchNightCatalog.Day, HomeSpot));

			void Then(double seconds, Func<Task> what) => run.Due.Add((run.Clock + seconds, what));

			Task Poison(NpcCastPhase phase) => speaker == null
				? Task.CompletedTask
				: EncounterService.ToViewers(zone, speaker, PoisonRecord(speaker.Handle, self, phase == NpcCastPhase.Begin ? speaker.NextBehaviorPhase() : speaker.CurrentBehaviorPhase, phase));
		}

		/// <summary>The five sheep that follow the player who has taken them on, unless theirs already do.</summary>
		public async Task BringSheep(Zone zone, WorldEntity player)
		{
			if (zone.Entities.Any(e => e is { NpcTemplateId: ConarchNightKits.Sheep, IsDead: false } && e.FollowTargetHandle == player.Handle))
				return;

			for (var i = 0; i < SheepSpots.Length; i++)
			{
				if (await encounters.Bring(zone, ConarchNightKits.Sheep, SheepSpots[i], null, SheepSeconds, hostile: false) is not { } sheep)
					return;

				sheep.FollowSlot = ((i - 2) * 1.2f, -2f - i % 2);
				sheep.FollowTargetHandle = player.Handle;
			}
		}

		// ---- Records ----

		/// <summary>The blessing on the player, which no one casts and which runs until it is ended.</summary>
		internal static byte[] BlessingRecord(uint player, uint level, ulong stamp)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(player, 0x00, Blessing, MagicBuffIds.FormApply, null, MagicBuffDataCodec.Build(MagicBuffDatas.ApplyNoCaster(Blessing, UntilEnded, stamp, level))));
		}

		/// <summary>The blessing's end.</summary>
		internal static byte[] BlessingEndRecord(uint player)
		{
			return MagicBuffCodec.Build(new MagicBuffIIR(player, 0x00, Blessing, MagicBuffIds.FormEnd, null, []));
		}

		/// <summary>The wolf's shape on the player, their own.</summary>
		internal static byte[] ShapeRecord(uint player, uint level, ulong stamp)
		{
			return KunWhuSacrifice.EffectRecord(player, player, level, WolfShape, UntilEnded, stamp);
		}

		/// <summary>Ryarm's poison on the player.</summary>
		internal static byte[] PoisonRecord(uint speaker, uint player, uint counter, NpcCastPhase phase)
		{
			return BehaviorControlCenterCodec.Build(BehaviorAnimations.NpcMagicAttack(speaker, player, PoisonAction, counter, PoisonSpell, 1000, 45, phase));
		}

		// ---- Helpers ----

		private static WorldEntity? Boss(Zone zone) => zone.Entities.FirstOrDefault(e => e.NpcTemplateId == ConarchNightKits.Ulfheoinn);

		private static float Across(WorldEntity player, Vector2 spot) => Vector2.Distance(new Vector2(player.Position.X, player.Position.Z), spot);

		private static Task At(NightRun run, double seconds, Func<Task> what)
		{
			if (seconds <= 0)
				return what();

			run.Due.Add((run.Clock + seconds, what));
			return Task.CompletedTask;
		}

		private static async Task Sound(Zone zone, NightSound sound, bool on)
		{
			if (zone.WorldObjects.FirstOrDefault(o => o.Row.Id == sound.WorldObjectId) is { } marker)
				await WorldObjectService.BroadcastToViewers(zone, marker, EffectRecord(WorldObjectColumns.TypeTagForClass(marker.SubOpcode), marker.Handle, sound.EffectId, on));
		}

		// A pack goes for the player who drew it; one behind a door waits for them to come near.
		private async Task<List<uint>> Bring(Zone zone, NightPack pack, WorldEntity? player)
		{
			var wolves = new List<uint>();
			foreach (var spot in pack.Spots)
			{
				if (await encounters.Bring(zone, ConarchNightKits.Werewolf, spot, null, null) is not { } wolf)
					continue;

				wolves.Add(wolf.Handle);
				if (player == null)
					continue;

				wolf.LastAttackerHandle = player.Handle;
				wolf.LastCombatAt = DateTimeOffset.UtcNow;
			}

			return wolves;
		}
	}
}
