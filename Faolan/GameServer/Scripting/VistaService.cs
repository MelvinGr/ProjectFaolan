using System;
using System.Threading.Tasks;
using Faolan.Core.Extensions;
using Faolan.Core.Network;
using Faolan.Core.Network.Codecs.Combat;
using Faolan.Core.Network.Codecs.Dialogue;
using Faolan.Core.Network.Codecs.World;
using Faolan.Core.Progression;
using Faolan.GameServer.Combat;
using Faolan.GameServer.Progression;
using Faolan.GameServer.World;
using Microsoft.Extensions.Logging;

namespace Faolan.GameServer.Scripting
{
	// The achievement vista: using a viewpoint object plays a client-side camera fly-through and awards an achievement
	// tag. The whole chain is decoded off one 50-second capture window, and every record it sends is one the codecs
	// already build.
	//
	// Retail's order, and ours:
	//
	//   1. c2s `BccIIR UseDynel` on the object, and our ordinary ack.
	//   2. s2c `SimpleDynelVisualChangeIIR` `object_opened` - the lid.
	//   3. s2c `BccIIR ObjectInteraction` - the player's five-second `social_item_accept_2` gesture, carrying the
	//      `GenericAchievementVista` feedback remoteformat.
	//   4. …that gesture's blend later: the casterless scene buff, then `GameActionListIIR` 0xD00C, whose params name
	//      the camera path, its duration and the object to attach to.
	//   5. the client answers `CinematicTransition …01` and runs the camera itself; the lid shuts behind it.
	//   6. the client answers `CinematicTransition …00` when it is out. Only then does the server close the scene, over
	//      retail's 3.7 s: `ScryScriptIIR "EndPath"`, `GameActionListIIR` 0xCFEF, then `DispatchAddTag` and the buff's
	//      end twin (see OnVistaCinematicLeft).
	//
	// The timers are the gesture and that closing spacing. `PathDuration` is told to the client and never read back: the
	// scene ends when the client says it has left the cinematic, which is what handles a player who skips out early by
	// construction. A client that never reports leaving simply never gets the tag, which is also retail - there is no
	// server-side fallback in the capture.
	public sealed class VistaService(TagService tags, WorldSimulation sim, ILogger logger)
	{
		// A player used a vista object. Returns false when it is not one, so the UseObject switch falls through to the
		// harvest / door / loot paths exactly as before.
		public async Task<bool> TryStartAchievementVista(INetworkClient client, LiveWorldObject live)
		{
			if (VistaCatalog.VistaFor(live.Row.DisplayCategory, live.Row.DisplayId) is not { } vista)
				return false;

			var player = client.Session.Character;
			var typeTag = WorldObjectColumns.TypeTagForClass(live.SubOpcode);

			// The lid, then the gesture. Both are addressed to the object rather than the player, under the object's own
			// class word, like every other world-object record.
			await WorldIir.Send(client, SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(typeTag, live.Handle, VistaOpenedAnimation)));
			await WorldIir.Send(client,
				BehaviorControlCenterCodec.Build(BehaviorAnimations.PlayerViewVista(player.Id, live.Handle, BehaviorAnimations.VistaRemoteformat(vista.ObjectActionIndex),
					client.Session.Commands.Next())));

			client.Session.ActiveVista = new ActiveVistaScene(vista, live.Handle, typeTag);
			logger.LogInformation("Vista: {Player} is viewing '{Vista}' 0x{Handle:X8} (path {Path}, {Duration}s).", player.Name, vista.Name, live.Handle, vista.CameraPath,
				vista.PathDurationSeconds);

			// The camera starts when the gesture ends - retail's own 5.04 s gap, which is that animation's blend.
			// Fire-and-forget, the same shape as the ground-AoE channel: the client is not waiting on a reply, it is
			// waiting on the animation. The start runs on the player's zone loop, and not at all once they have left.
			Task.RunAfter(TimeSpan.FromSeconds(BehaviorAnimations.VistaGestureSeconds), () => sim.RunInZoneOf(client, async () =>
			{
				if (client.Session.ActiveVista is not { } scene || scene.ObjectHandle != live.Handle)
					return; // the player used something else in the meantime

				await SendVistaCameraStart(client, scene);
			}), logger);

			return true;
		}

		// The two records that start the fly-through: the scene buff (casterless - retail writes a zero class
		// word where the caster reference would be) and the client-side scry script.
		private static async Task SendVistaCameraStart(INetworkClient client, ActiveVistaScene scene)
		{
			var self = client.Session.Character.Id;
			var vista = scene.Vista;

			await WorldIir.Send(client,
				MagicBuffCodec.Build(new MagicBuffIIR(self, 0x00, vista.BuffSpellBaseId, MagicBuffIds.FormApply, null,
					MagicBuffDataCodec.Build(MagicBuffDatas.ApplyNowNoCaster(vista.BuffSpellBaseId, vista.BuffDurationCentiseconds, BuffService.CasterLevel(client))))));

			var start = VistaScryActions.Start(vista.ScryScriptId, vista.CameraPath, vista.PathDurationSeconds, scene.ObjectClass, scene.ObjectHandle);
			await SendVistaAction(client, start);
		}

		// The client has entered the cinematic. Retail answers with the lid shutting behind the camera and nothing else
		// - the fly-through is the client's own from here.
		public static async Task OnVistaCinematicEntered(INetworkClient client, ActiveVistaScene scene)
		{
			await WorldIir.Send(client, SimpleDynelVisualChangeCodec.Build(SimpleDynelVisualChanges.SetBaseAnim(scene.ObjectClass, scene.ObjectHandle, VistaClosedAnimation)));
		}

		/// <summary>
		///     The client has left the cinematic: close the scene and award the achievement, in retail's order and at
		///     retail's spacing.
		/// </summary>
		/// <remarks>
		///     Retail does not answer the exit at once. <c>EndPath</c> follows it by 2.1-2.9 s, the 0xCFEF stop follows
		///     <c>EndPath</c> by 1.0-1.4 s, and the tag lands 0.04-0.33 s after that, ahead of the buff's end twin in
		///     the same frame. The spacing matters: the client is still restoring its interface from the cinematic,
		///     and an award sent inside that window shows its pop-up and drops it at once. Each step runs on the player's
		///     zone loop, and not at all once they have left it.
		///     [V2: Bshamcap_priest-bearshaman_login_level10.tshark.json frames 8254-8334]
		///     [V2: NecroL80_mage-necromancer_login_gameplay_annotated_2.tshark.json frames 4265-4299]
		///     [V2: Captchabarb_rogue-barbarian_login_level15-17.tshark.json frames 42561-42623]
		/// </remarks>
		public Task OnVistaCinematicLeft(INetworkClient client, ActiveVistaScene scene)
		{
			var self = client.Session.Character.Id;
			var vista = scene.Vista;
			client.Session.ActiveVista = null;

			var stopAt = VistaEndPathDelay + VistaStopDelay;
			Task.RunAfter(VistaEndPathDelay, () => sim.RunInZoneOf(client, () => WorldIir.Send(client, ScryScriptCodec.Build(self, VistaEndPathStep))), logger);
			Task.RunAfter(stopAt, () => sim.RunInZoneOf(client, () => SendVistaAction(client, VistaScryActions.Stop(vista.ScryScriptId))), logger);
			Task.RunAfter(stopAt + VistaAwardDelay, () => sim.RunInZoneOf(client, async () =>
			{
				var (granted, achievement) = await tags.GrantTag(client, vista.AchievementTagId);

				// The buff's end twin: the same spell id with the end form selector and no data region at all.
				await WorldIir.Send(client, MagicBuffCodec.Build(new MagicBuffIIR(self, 0x00, vista.BuffSpellBaseId, MagicBuffIds.FormEnd, null, [])));

				logger.LogInformation("Vista: {Player} finished '{Vista}'; achievement {Tag} ({Name}) {Outcome}.", client.Session.Character.Name, vista.Name,
					vista.AchievementTagId, achievement?.Name ?? "?", granted
						? "awarded"
						: "already held");
			}), logger);

			return Task.CompletedTask;
		}

		// Retail's gaps after the client's cinematic exit, the middle of the three captured uses (see
		// OnVistaCinematicLeft): exit to EndPath, EndPath to the stop, the stop to the award.
		private static readonly TimeSpan VistaEndPathDelay = TimeSpan.FromSeconds(2.4);
		private static readonly TimeSpan VistaStopDelay = TimeSpan.FromSeconds(1.04);
		private static readonly TimeSpan VistaAwardDelay = TimeSpan.FromSeconds(0.32);

		// One vista camera action, wrapped in the GameActionListIIR the client reads them out of. `field` is 0 and the
		// element's seed is the template-loaded one: retail's vista is world content rather than a constructed action,
		// the opposite of the travel trip's `GameActionInstanceId` (see VistaScryActionCodec).
		private static Task SendVistaAction(INetworkClient client, VistaScryAction action)
		{
			return WorldIir.Send(client, GameActionListCodec.Build(new GameActionListIIR(client.Session.Character.Id, action.TypeId, 0, VistaScryActionCodec.Build(action))));
		}

		// The base animations the object plays either side of the scene, under retail's own names.
		private const string VistaOpenedAnimation = "object_opened";
		private const string VistaClosedAnimation = "object_closed";

		// The scry step retail sends once the client reports it is out of the cinematic.
		private const string VistaEndPathStep = "EndPath";
	}
}
