using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Numerics;
using Faolan.Core.Database.Attributes;
using Faolan.Core.Enums;
using Faolan.Core.Protobuf;

namespace Faolan.Core.Database.Tables
{
	/// <summary>
	///     A captured static world object on a map - the decor/props (66AEDD50), interactive containers (F096251E),
	///     zone/city labels (33A56FB0), destructibles (6BD56736) and climbing dynels (1FD6412B) that build the world
	///     alongside the NPC spawns (<see cref="NpcSpawn" />'s sibling). Imported from captures by Faolan.Importer
	///     (WorldObjectExtractor); built into a wire body by WorldObjectBuilder.
	/// </summary>
	/// <remarks>
	///     The whole object body is constructed from typed columns: the SubOpcode (object class), the transform
	///     (position + rotation), the object message's id + name/DisplayName, and the geometry tail. These share the
	///     FA015807 transform grammar but have no pre-IIR block - the object message's length prefix follows the
	///     transform directly. Nothing of the captured packet is persisted as a blob: the importer lifts these
	///     columns from the dump body at import time.
	///     <para>
	///         Transform (PositionX/Y/Z + the RotationX/Y/Z/W quaternion + the Position/Rotation accessors) is
	///         inherited from <see cref="Base3DEntity" />, shared with the player Character and the NPC spawns.
	///     </para>
	///     <para>
	///         Identified by where it is plus which string it shows - (map, position, display reference). Position
	///         alone is not enough: exactly one pair of objects shares an exact coordinate and is identical in every
	///         structural field (same ObjectId, GeometryAssetId, Name, SubOpcode), differing only in which LDB
	///         string it displays, so dropping that from the identity collapses them into one row. What is keyed is
	///         the localized reference (kind + id/token), not the serialized display string: an id is content
	///         identity, a blob is not. Identity-less classes have a null DisplayName; SQLite treats NULLs as
	///         distinct, so they fall back to position-only dedup, which the importer's in-memory Merge enforces.
	///     </para>
	///     <para>
	///         A derived id rather than a composite because the identity contains floats and this is a parent
	///         (<see cref="WorldObjectWord" />) - see DerivedKey.
	///     </para>
	/// </remarks>
	public class WorldObject : Base3DEntity, IDerivedKey
	{
		public static uint ComputeId(uint mapId, float x, float y, float z, InnerElementKind? displayKind, uint? displayId, string? displayToken)
		{
			return DerivedKey.From(mapId, x, y, z, displayKind, displayId, displayToken);
		}

		public uint ComputeId()
		{
			return ComputeId(MapId, PositionX, PositionY, PositionZ, DisplayKind, DisplayId, DisplayToken);
		}

		// The teleport destination (map + arrival position), populated for Teleport/ProxyTeleport. Extracted from the
		// N3Teleport PlayfieldProxy (dest map) + spawn-position blob in the capture where the door was used; the
		// arrival matches the destination map's reciprocal zone-line. Null when the object is not a teleporter or its
		// destination has not been captured. Nullable floats mirror Base3DEntity's transform columns.
		//
		// The map and the arrival are independently sourced: a door no capture walked through gets its map from its own
		// name against the client's playfield table, and no arrival at all - see DestinationPosition.
		public uint? DestinationMapId { get; set; }

		// The destination playfield's class word, when a capture watched this object be used and the server answered
		// with an ACG bind box rather than teleporting. Null on every ordinary zone-line.
		//
		// Stored as the wire value rather than as a bool, because the bool would be an interpretation that cannot yet
		// be justified. 0xC7A6 is what the Tortage rowboat's `DispatchACGTeleportChoice` carries, where an ordinary
		// cross-map announce carries `PlayfieldProxy.PlayfieldClass` (0xC79C) - one observation, so the server tests
		// for the value it has actually seen and a second ACG destination can either confirm it or show the marker is
		// something else.
		//
		// It cannot be derived from `Maps`: `PlayfieldInstanced` is 1 on 529 of the 530 maps we hold, so ordinary doors
		// point at "instanced" maps constantly - City of Tortage included - and `InstanceMode` and `PlayfieldFieldA`
		// are both 0 for White Sands Night. Nothing stored about a map distinguishes it; only the wire does, which is
		// why this is harvested per object.
		public uint? DestinationPlayfieldClass { get; set; }

		// An after-quest effect. When the viewing player has EffectQuestId active or completed, this object is shown
		// with the SimpleDynel visual-change state EffectDynelState (instead of its default), pushed both at world entry
		// and the instant the player reaches that quest state. Covers the Casilda beach "wall drop" (the chain decor's
		// collision, dropped when the escort begins - EffectQuestId 12407, state 5) as data rather than a hard-coded
		// lookup. null = no effect (the default). Business columns, not wire fields.
		public uint? EffectQuestId { get; set; }

		// Quest gate - when set, this object is delivered only to a player who has this quest active (the world-object
		// analogue of an NPC's GateQuestIds / IsVisibleTo). null = ungated (delivered to everyone, the default). A
		// business column, not a wire field, so it never affects the byte-exact rebuild. Nothing is gated today; the
		// mechanism is in place for quest-conditional decor and pickups. Only filtered at world entry - mid-session
		// appear/disappear on quest state change (as RefreshQuestVisibility does for NPCs) is not implemented.
		public uint? GateQuestId { get; set; }
		public uint MapId { get; set; }

		[ForeignKey(nameof(MapId))]
		public virtual Map Map { get; set; } = null!;

		public uint ObjectId { get; set; }
		public uint? TemplateItemId { get; set; } // proto field 8 (present on ~25%)

		// What using this object does (see InteractAction). Default None = no column-driven interaction (decor, or a
		// door handled by the subop-based open/loot path). Teleport/ProxyTeleport carry a Destination* below; the
		// world-teleports importer sets these from captured UseObject->N3Teleport sequences. A zone-line marked
		// Teleport/ProxyTeleport with a null DestinationMapId is a teleporter whose destination has not been sourced
		// yet (the server surfaces a message rather than dropping the player) - distinct from a None object that is
		// simply not a teleporter.
		public InteractAction InteractAction { get; set; }

		// Where on the destination map the player lands. Null is a real state, not a missing one: only a door a capture
		// was walked through carries an arrival, because only the wire ever states one. A name-resolved door knows its
		// map and nothing else, and the teleport falls back to that map's default spawn - the same fallback
		// `.teleport <map>` takes. The three coordinates are written together, so a partial one is still a bug.
		[NotMapped]
		public Vector3? DestinationPosition => DestinationX == null
			? null
			: new Vector3(DestinationX.Value, DestinationY!.Value, DestinationZ!.Value);

		// (proto field 12, "is closed", is not a column - it is live door state on LiveWorldObject; see the note on
		// WorldObjectColumns.ToMessage.)

		// proto field 4 - "using this object opens a popup". Nullable because absent and false are different bytes and
		// the identity rebuild is byte-compared: exactly one captured object sets it (the map 11040 "Siege Camp"), and
		// without the column that row fails the all-or-nothing lift and ships as an un-lifted row.
		public bool? ShowPopupOnUse { get; set; }
		public byte EffectDynelState { get; set; }

		// The geometry record after the identity message (the client's shared bounds reader FUN_0080c620), per-object
		// but session-independent: it is the object's geometry truth, not re-derivable, and not a per-template cache
		// (identical name + transform can still carry different values). Lifted from the captured packet so the
		// world-entry build constructs the whole object from the DB - identity (columns above) plus this.
		// WorldObjectGeometryCodec re-emits it byte-exact and documents the grammar. The transform (pos/rot) is rebuilt
		// from Base3DEntity's columns and the live playfield token comes from the burst.
		//
		// The record opens with an RDB asset reference: GeometryAssetType is 1010030 meshindexfile / 1010001
		// RenderMesh / 1010201 monsterdata, nothing else across the corpus.
		public uint GeometryAssetId { get; set; }
		public uint GeometryAssetType { get; set; }

		// A length-prefixed name inside the record - null when empty, which is 1029 of 1052 captured rows (the only
		// value seen is "object_closed").
		[MaxLength(64)]
		public string? GeometryName { get; set; }

		// The object's AABB. An object with no bounds writes an inverted box - min = +FLT_MAX, max = -FLT_MAX - rather
		// than zeros, and those values are kept verbatim so the record round-trips bit-for-bit. A reader that treats
		// min > max as corrupt is wrong.
		public float BoundsMinX { get; set; }
		public float BoundsMinY { get; set; }
		public float BoundsMinZ { get; set; }
		public float BoundsMaxX { get; set; }
		public float BoundsMaxY { get; set; }
		public float BoundsMaxZ { get; set; }

		// The two words + bool that close the record (client obj+0x30 / +0x31 / +0x32). Raw bits: GeometryWord0 reads
		// as a float in most rows (1.0 in 813 of them) but not all, so it is not typed as one.
		public uint GeometryWord0 { get; set; }
		public uint GeometryWord1 { get; set; }
		public bool GeometryFlag { get; set; }

		// The kd-tree node list + the per-class trailer words, one row per u32 - see WorldObjectWord.
		//
		// The LootBag class (chests) has no trailer columns at all: its captured trailer is the container's loot
		// contents, which is session state rather than placement truth, so it is deliberately not persisted -
		// WorldObjectBuilder appends a clean empty scaffold instead (LootContainerTemplate).
		public virtual ICollection<WorldObjectWord> Words { get; set; } = [];

		public float? DestinationX { get; set; }
		public float? DestinationY { get; set; }
		public float? DestinationZ { get; set; }

		// The facing the player arrives with, as the same-map n3Teleport states it inline. Only a same-playfield door
		// carries one: a cross-map announce leaves its transform at identity and states the arrival in its spawn blob,
		// and the destination map faces the player. The four components are written together. The Thirsty Dog Inn's
		// door turns the player to (0, 0.7934, 0, 0.6087) on day Tortage and (0, 0.7660, 0, 0.6428) on night Tortage
		// in a level 1-10 barbarian capture.
		public float? DestinationRotationX { get; set; }
		public float? DestinationRotationY { get; set; }
		public float? DestinationRotationZ { get; set; }
		public float? DestinationRotationW { get; set; }

		/// <summary>The facing a player arrives with through this door, or null when it states none.</summary>
		/// <exception cref="System.IO.InvalidDataException">
		///     Some of the four components are stored and some are not: a malformed row, named in the message. A partial
		///     facing is not completed with zeros, because a broken row would then pass for a valid yaw.
		///     <c>SeedContentTests.EveryDoorFacing_IsStoredWhole</c> keeps such rows out of the shipped data.
		/// </exception>
		[NotMapped]
		public Quaternion? DestinationRotation
		{
			get
			{
				if (DestinationRotationX == null && DestinationRotationY == null && DestinationRotationZ == null && DestinationRotationW == null)
					return null;
				if (DestinationRotationX is not { } x || DestinationRotationY is not { } y || DestinationRotationZ is not { } z || DestinationRotationW is not { } w)
					throw new System.IO.InvalidDataException(
						$"World object {Id} ('{Name}', map {MapId}) has a partial destination facing: ({DestinationRotationX?.ToString() ?? "null"}, {DestinationRotationY?.ToString() ?? "null"}, {DestinationRotationZ?.ToString() ?? "null"}, {DestinationRotationW?.ToString() ?? "null"}).");

				return new Quaternion(x, y, z, w);
			}
		}

		// --- the display element, columnized (see InnerElement) ---------------------------------------------------
		// Proto field 3 is a string, and every captured value is a serialized remoteformat inner element: an LDB
		// reference (by id or name token) or a nested parameter-less remoteformat root. It is stored as columns and
		// rebuilt by BuildDisplayName.
		//
		// DisplayKind null = no display element, which is also the "row is not lifted" signal the build path checks
		// (SimpleDynelMessageCodec.TryLiftColumns leaves it null when the identity does not rebuild byte-exact, so
		// an un-modelled shape degrades to un-lifted rather than being half-stored).
		[ConstrainToEnumValues]
		public InnerElementKind? DisplayKind { get; set; }

		public uint? DisplayId { get; set; }

		[MaxLength(64)]
		public string? DisplayToken { get; set; }

		public uint? DisplayCategory { get; set; }

		[MaxLength(16)]
		public string? DisplayFlags { get; set; }

		// The per-string LDB decryption key (LdbKey), stored as the 128-bit TEA key - the same ProtoDecryptionKey an
		// item template carries - rather than as the 20-character wire string, which LdbKey.ToWire regenerates from it
		// exactly, retail's attribute escaping included.
		//
		// It is not a content hash and the client is not validating anything with it: eleven LDB categories are
		// encrypted and this is the key. Text that comes out blank is the client failing to decrypt.
		public virtual ProtoDecryptionKey DisplayKey { get; set; } = new ProtoDecryptionKey();

		public uint? DisplayKnubot { get; set; }


		// The wire string these rebuild into lives in the codec layer (WorldObjectDisplay.Build) - Faolan.Core.Database
		// does not reference Faolan.Core.Network, which is where the InnerElement grammar lives.

		// ProtoSimpleDynelIIR field 2, sent as captured. On an object with a RemoteFormat display reference retail fills it
		// with a leftover item or template name that changes from one capture to the next (a Kaphil Bloom has arrived as
		// `NPC_Stygia_silk_cloth_belt_(A0003/A0108) using (A0001/A0106)`), so it is not a name to read: that is
		// DisplayText. The importer also tells a static chest from a dropped bag by the `[tag]` it carries.
		[MaxLength(128)]
		public string? Name { get; set; }

		// The English text of the display reference, which is the name the client shows (`rdb-world-object-names`). For
		// this server's own use - logs, GM text, the "not imported yet" bubble - and never sent: the wire carries the
		// reference, and Name in field 2. Null where the reference has no plain English text.
		[MaxLength(128)]
		public string? DisplayText { get; set; }

		/// <summary>What to call this object in text of our own: <see cref="DisplayText" />, else the captured name.</summary>
		[NotMapped]
		public string? ReadableName => DisplayText ?? Name;

		public uint CarsGroup { get; set; } // proto field 5

		// SimpleDynelFullUpdateIIR (0x66AEDD50) identity, lifted into typed columns so the dynel's ProtoSimpleDynelIIR
		// message is constructed from the DB rather than replayed (reader decoded in docs/re/iir-subclass-readers.md,
		// codec SimpleDynelMessageCodec). Name (above) is proto field 2. The two nullable columns are absent on most
		// dynels (3 captured field-shapes), so null = "field not present" - which keeps the rebuilt message byte-exact
		// to the capture. Non-dynel object classes leave these null/default. (Kdtree is always 0 on world dynels,
		// emitted by the builder.)
		public uint Kdtree { get; set; } // proto field 1 (nonzero on ~32% - a kd-tree node ref)
		public uint SubOpcode { get; set; }
		public uint? QuestItemEffect { get; set; } // proto field 6 (present on ~23%)

		// The item a QuestItemEffect pickup hands over, harvested from a capture where it was used: the player's
		// UseDynel on this object and the DispatchAddItem that followed (QuestPickupExtractor). Each pickup is one
		// item - the Tortage stall props give a Rolling Pin, a Roll of Leather and a Meat Cleaver - so the pickup is
		// keyed here and never guessed from the player's quests. Null where no capture used the object.
		public uint? PickupItemId { get; set; }
		public uint? WaypointType { get; set; } // proto field 7 (present on zone-label objects)

		// How long a door opened by use stands open before it closes itself, in seconds. Null is the common case,
		// `Zone.DoorOpenSeconds` (15.5 s on 60 of 63 captured open/close pairs). Hand-authored, because the close comes
		// a long time after the open and nothing on the wire states the timer: the Acheronian Ruins (4025) Strong Gate
		// never closes while a capture is still in its instance, and stands open 955 s after its use at the longest (the
		// level 18-20 barbarian capture, frames 74198 to 96974), so its value is that lower bound.
		public float? OpenSeconds { get; set; }

		// A door to a quest instance that only opens for a player on a quest with an objective inside: an active quest
		// with a goal on the destination map. Anyone else is refused with FeedbackXml.GenericAcgDoorClosed and stays
		// where they are. Retail answers a use of Ulric's Mansion by a player without Slaying Ulric (11901, whose kill
		// goal is on its map 4555) with that banner and no handoff (the level 20-21 barbarian capture, frame 74042); the
		// same banner refuses the Acheronian Temple Backside, the Preparation Chamber and Renton's House. The Volcano
		// (4015) and Mithrelle's Mansion (4557) doors are flagged too: every captured entry through them is by a player
		// holding a quest with a goal inside (Letter to the King I or II; The Magical Barrier, or the mage chain's
		// Deceitful Strategies / Preparations and Deceptions), five entries over three captures. Hand-authored:
		// the wire names no quest, and the White Sands rowboat is an instanced trip anyone takes, so it cannot be
		// derived from the destination alone.
		public bool QuestEntryOnly { get; set; }

		// A door that stays shut until the player has completed this quest, and opens for good after it, refusing with
		// the GenericACGDoor banner (FeedbackXml.GenericAcgDoorClosed) until then. Null is the common door, and no door
		// carries one yet: set it only where a capture shows retail refusing the door before the quest. The Abandoned
		// Warehouse in Tortage is not one - retail sends its door to every player with the same bytes, and a level
		// 14-19 necromancer capture walks in on the first click with Strom alive (frame 198604).
		public uint? EntryAfterQuestId { get; set; }

		// A door that swings through a transition rather than snapping open: the use drops its collision at once and
		// plays `object_opening`, and `object_open` follows this many seconds later. Null is the common door, which
		// plays `object_open` first and drops its collision `Zone.DoorCollisionDropSeconds` after. The Strong Gate is
		// one: kd-tree 0 and `object_opening` in the use's own frame, `object_open` 1.0 s later, in all three captured
		// opens (the level 18-20, 20-21 and 21-22 barbarian captures, frames 74198/74258, 38257/38356 and
		// 41010/41066). Hand-authored: the client's mesh decides which doors have the animation, and that is not
		// lifted.
		public float? OpeningSeconds { get; set; }

		// Whether this object spawns for a player holding `activeQuestIds` - i.e. whether it is sent at world entry. A
		// gated object the player does not qualify for is simply not delivered (it never spawns; it is not
		// spawned-and-hidden). Ungated objects always spawn.
		public bool SpawnsFor(IReadOnlySet<uint> activeQuestIds)
		{
			return GateQuestId is not { } gate || (activeQuestIds != null && activeQuestIds.Contains(gate));
		}
	}
}
