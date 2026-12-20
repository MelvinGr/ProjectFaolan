namespace Faolan.Core.Network.Codecs.Text
{
	/// <summary>
	///     The fieldless feedback strings: captured <c>remoteformat</c> literals a FormatFeedbackIIR carries verbatim,
	///     with nothing substituted into them.
	/// </summary>
	/// <remarks>
	///     They are constants rather than codecs - there is no value to encode, so a <c>Build(T)</c> would take a
	///     parameterless record purely to satisfy a signature. The feedback messages that do carry fields each get their
	///     own string codec next door (<see cref="AttributeChangedCodec" />, <see cref="AreaNameBannerCodec" />,
	///     <see cref="RespawnPointDiscoveredCodec" />).
	///     <para>
	///         Both <c>key</c> values are client-validated content hashes harvested from the capture: they cannot be
	///         derived or edited, which is exactly why these two messages have no fields.
	///     </para>
	/// </remarks>
	public static class FeedbackXml
	{
		// The "you have lost the grace" on-screen line retail shows when Shield of the Risen's grace runs out, sent right
		// before the buff-removal twin (NecroL80_..._conans-castle-exit rec#508: LostGraceEffect feedback then the shield
		// remove, 22.1 s after the shield went on). BuffTickService.TickBuffExpiry sends it. It is not sent on a playfield
		// swap of the shield, and an attack sends PerformedHostileActionLostGraceEffect instead. Framed with
		// FormatFeedbackCodec.EffectLineTypeFlags.
		public const string LostGraceEffect = "<remoteformat token=\"LostGraceEffect\" category=\"100\" key=\"RO5SQlZn.h/DvvaH&#36;WGu\" knubot=\"0\"  ></remoteformat>";

		// The line retail shows when an attack ends Shield of the Risen early, in place of LostGraceEffect, sent right
		// before the buff's end twin (chat-annotated gameplay capture f13966: the player's attack, then this and the end
		// in one frame, 18 s into the grace). Framed with FormatFeedbackCodec.FifoBannerTypeFlags (0), where
		// LostGraceEffect carries 0x42000020.
		public const string PerformedHostileActionLostGraceEffect = "<remoteformat token=\"PerformedHostileActionLostGraceEffect\" category=\"100\" key=\".5gF0WCDyG[q@&amp;?qL1%0\" knubot=\"0\"  ></remoteformat>";

		// The "trade completed" toast both parties get the instant a player trade commits, immediately after the empty
		// partner-cash update. Verbatim from login_2-clients_group-trade-friend f1335/f1337.
		public const string TradeCompletedSuccessfully = "<remoteformat token=\"TradeCompletedSuccessfully\" category=\"100\" key=\"O?&#36;+s,!?Ry4)b+&#39;?h(_n\" knubot=\"0\"  ></remoteformat>";

		// The "trade was aborted" line retail shows when the player presses Keep in an NPC hand-in's trade window, right
		// after the DispatchAbortTrade and before the NPC's refusal. Verbatim from a 17-18 barbarian capture, frame 19282.
		public const string TradeWasAborted = "<remoteformat token=\"TradeWasAborted\" category=\"100\" key=\"KngZ?EG@QnyplaSHeo&#36;&#36;\" knubot=\"0\"  ></remoteformat>";

		// The "door is closed" banner retail shows a player who uses the door to a quest instance without a quest inside
		// it, in place of any handoff (WorldObject.QuestEntryOnly). Verbatim from the level 20-21 barbarian capture, frame
		// 74042 (Ulric's Mansion); framed with FormatFeedbackCodec.FifoBannerTypeFlags and footer 1.
		public const string GenericAcgDoorClosed = "<remoteformat token=\"showfifomessagefromserver(11)|onuse(2)|GenericACGDoor\" category=\"50018\" key=\"c_dc1&#92;H84c%Ha_-[i3!?\" knubot=\"0\"  ><parameter value=\"7;&lt;localized token=&quot;DoorClosedMessage(32)|GenericACGDoor|initialvalue&quot; category=&quot;50025&quot; flags=&quot;&quot; key=&quot;M?%HNR/9n931U&amp;quot;Ras[8w&quot; &gt;\" name=\"DoorClosedMessage\" /></remoteformat>";
	}
}
