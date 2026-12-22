using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Core.Rdb.Assets;
using Faolan.Core.Extensions;
using Faolan.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;

namespace Faolan.Web.Components.Pages
{
	public partial class Characters
	{
		// Carried items, split into Normal/Quest/Resources tabs and paged into the grid (AoC-style backpack: 4×6 per page).
		private const int InvPageSize = 24;
		private static readonly string[] InvTabs = ["Normal", "Quest", "Resources"];

		// Paper-doll equipment slots in the game's equipment window order: head above the figure, boots below, these two
		// columns either side, and the weapon/utility bar across the bottom.
		private static readonly string[] LeftSlots = ["Cloak", "Wrist", "Ring L", "Belt", "Legs"];
		private static readonly string[] RightSlots = ["Neck", "Shoulder", "Hands", "Ring R", "Chest"];
		private static readonly string[] WeaponSlots = ["Main Hand", "Off Hand", "Ranged", "Tokens", "Bag"];

		// Which equipment slots are hidden from the 3D render (the per-slot paper-doll toggle). The animation
		// dropdown + pose sliders are owned client-side by viewer.js. (Each floating Window component owns its own
		// collapse state + drag registration.)
		private readonly HashSet<string> _hiddenSlots = [];

		// --- Appearance editor (floating window) -------------------------------------------------------------
		// The pickable resources (loaded once) + the live edit state seeded from the character on select. Body
		// morphs are the decoded signed slider values (the unit CharacterBody stores / BodyMorphDeformer takes);
		// _eHead is the head monsterdataid, as CharacterBody stores it. Preview is a strict ad-hoc build (no fallback) - _editError shows why it failed.
		private CharacterModelService.AppearanceOptions? _appOptions;
		private Character? _selected;
		private IJSObjectReference? _module;
		private IJSObjectReference? _weapons;
		private bool _weaponsDrawn;
		private IReadOnlyDictionary<string, ItemInfo> _equipment = new Dictionary<string, ItemInfo>();
		private IReadOnlyList<(ItemInfo Info, string Tab)> _inventory = [];
		private IReadOnlyList<(string Name, byte Level, float Range, float SplashDamage)> _spells = [];

		private List<Character>? _characters;
		private List<Character>? _searchResults;
		private string _search = "";
		private bool _ownsSelected;
		private bool _refreshThumbs;
		private int _eArm, _eChest, _eBosom, _eStomach, _eArse, _eThigh, _eLeg;
		private int _invPage;
		private string _eHairStyle = "", _eHairColor = "", _eEyes = "", _eSkin = "", _eBodyTat = "", _eFaceTat = "";

		private string _editStatus = "";
		private string _invTab = "Normal";
		private string _mapName = "—";
		private string _money = "0";
		private string _status = "";
		private string? _editError;
		private string? _guildName;
		private uint _eHead;

		// Selected character's sheet: vitals (player-facing MaxStats) + a few resolved fields.
		private uint _health, _mana, _stamina;

		// The signed-in account (null = anonymous public viewer). Ownership gates the inventory panel + appearance editing.
		private uint? _accountId;

		[SupplyParameterFromQuery(Name = "char")]
		public long? CharId { get; set; }

		private List<(ItemInfo Info, string Tab)> TabItems => _inventory.Where(i => i.Tab == _invTab).ToList();

		[CascadingParameter]
		private Task<AuthenticationState>? AuthState { get; set; }

		private int InvPageCount => Math.Max(1, (int)Math.Ceiling(TabItems.Count / (double)InvPageSize));

		protected override async Task OnAfterRenderAsync(bool firstRender)
		{
			try
			{
				if (firstRender)
				{
					_module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/viewer.js");
					_weapons = await JS.InvokeAsync<IJSObjectReference>("import", "./js/weapons.js");
					await _module.InvokeVoidAsync("initItemTooltips");

					// Deep-link: ?char=<id> auto-loads that character once the viewer module is ready - any character, so
					// a player can share a link to theirs.
					if (CharId is { } id && (_characters?.FirstOrDefault(c => c.Id == id) ?? await FindCharacter((uint)id)) is { } c)
						await Select(c);
				}

				// Every render: a re-render puts the Pose/Edit windows' own anchors back, so they are placed on the stage
				// again (a window the player dragged keeps its place).
				if (_module != null)
					await _module.InvokeVoidAsync("placeStageWindows", "pose-window", "edit-window");

				// After an inventory page flip the new slots exist in the DOM — (re)render their item thumbnails.
				if (_refreshThumbs && _module != null)
				{
					_refreshThumbs = false;
					await _module.InvokeVoidAsync("populateItemThumbs");
				}
			}
			catch (JSDisconnectedException)
			{
				// The circuit is gone: there is no page left to render into.
			}
		}

		protected override async Task OnInitializedAsync()
		{
			await using var db = await DbFactory.CreateDbContextAsync();
			// Skip blank-name rows: unfinished/placeholder characters with nothing to show.
			var query = db.Characters.Where(c => c.Name != null && c.Name != "");

			// Public viewer: when signed in, scope the roster to this account's own characters; otherwise show all.
			if (AuthState != null)
			{
				var user = (await AuthState).User;
				if (user.Identity?.IsAuthenticated == true && uint.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var accountId))
				{
					_accountId = accountId;
					query = query.Where(c => c.AccountId == accountId);
				}
			}

			// Order by creation date client-side: SQLite can't ORDER BY a DateTimeOffset column.
			_characters = (await query.ToListAsync()).OrderBy(c => c.CreationDate).ToList();
		}

		/// <summary>The most characters one search lists.</summary>
		private const int SearchLimit = 25;

		/// <summary>
		///     Lists the characters whose name contains the search text (SQLite's LIKE: case-insensitive for ASCII),
		///     exact and leading matches first. Two characters minimum, so one keystroke does not list the realm.
		/// </summary>
		/// <remarks>
		///     The ranking runs in the query, before the limit, so an exact name is never among the rows left unfetched.
		///     It runs on every keystroke: a reply for text the box no longer holds is dropped, so a slow earlier query
		///     cannot replace a newer one's results.
		/// </remarks>
		private async Task Search()
		{
			var text = _search.Trim();
			if (text.Length < 2)
			{
				_searchResults = null;
				return;
			}

			var escaped = text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
			var contains = "%" + escaped + "%";
			var leading = escaped + "%";
			await using var db = await DbFactory.CreateDbContextAsync();
			var found = await db.Characters.AsNoTracking()
				.Where(c => c.Name != null && c.Name != "" && EF.Functions.Like(c.Name, contains, @"\"))
				.OrderBy(c => EF.Functions.Like(c.Name!, escaped, @"\")
					? 0
					: EF.Functions.Like(c.Name!, leading, @"\")
						? 1
						: 2)
				.ThenBy(c => c.Name!.ToLower())
				.Take(SearchLimit)
				.ToListAsync();
			if (_search.Trim() == text)
				_searchResults = found;
		}

		private async Task<Character?> FindCharacter(uint id)
		{
			await using var db = await DbFactory.CreateDbContextAsync();
			return await db.Characters.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.Name != null && c.Name != "");
		}

		private string BuildPreviewUrl()
		{
			var tex = new[] { _eHairColor, _eEyes, _eSkin, _eBodyTat, _eFaceTat }.Where(s => !string.IsNullOrEmpty(s));
			var texJoined = string.Join(',', tex);
			var hair = ParseRefId(_eHairStyle);
			var head = _eHead; // already a head monsterdataid

			var q = $"/api/character/custom/model.glb?sex={_selected!.Sex}&race={_selected.Race}" + (hair > 0
					? $"&hair={hair}"
					: "") + (head > 0
					? $"&head={head}"
					: "") + $"&arm={_eArm}&chest={_eChest}&bosom={_eBosom}&stomach={_eStomach}&arse={_eArse}&thigh={_eThigh}&leg={_eLeg}" + (texJoined.Length > 0
					? $"&tex={Uri.EscapeDataString(texJoined)}"
					: "") + $"&t={DateTimeOffset.UtcNow.Ticks}";
			return q;
		}

		// Seed the editor state from the character's stored appearance (called on select). Body morphs come back as
		// floats (whole-number slider values); keep them as ints for clean slider binding + preview URLs.
		private void LoadEditState(Character c)
		{
			// Options are gated to this character's race+sex (CHARACTERCREATOR table).
			_appOptions = Models.GetAppearanceOptions(c.Sex, c.Race);

			var a = Models.GetCurrentAppearance(c.Id);
			_eArm = (int)a.Arm;
			_eChest = (int)a.Chest;
			_eBosom = (int)a.Bosom;
			_eStomach = (int)a.Stomach;
			_eArse = (int)a.Arse;
			_eThigh = (int)a.Thigh;
			_eLeg = (int)a.Leg;
			_eHead = a.HeadMesh;
			_eHairStyle = a.HairStyle;
			_eHairColor = a.HairColor;
			_eEyes = a.Eyes;
			_eSkin = a.Skin;
			_eBodyTat = a.BodyTattoo;
			_eFaceTat = a.FaceTattoo;
			_editError = null;
			_editStatus = "";
		}

		// Load the selected character's sheet data: vitals (MaxStats, regenerated from class/level if missing), the map
		// name and guild, and a formatted wallet.
		private async Task LoadSheet(Character c)
		{
			await using var db = await DbFactory.CreateDbContextAsync();
			var full = await db.Characters.Include(x => x.Map).Include(x => x.Guild).FirstOrDefaultAsync(x => x.Id == c.Id);

			// Vitals are derived rather than stored, so there is no row to include and none to back-fill. The
			// derivation scales off the character's attributes, which are the class/level base plus worn gear; this page
			// reads the base only, so the numbers here are the character's pools ungeared - a floor rather than what the
			// client draws. Aggregating equipped items is the game server's job (MaxStatAggregator).
			var classBase = full == null
				? null
				: await db.ClassAttributeBases.AsNoTracking()
					.Where(r => r.Class == full.Class && r.Level == full.Level)
					.ToDictionaryAsync(r => r.StatId, r => r.Amount);
			var stats = full?.MaxVitals(VitalAttributes.From(classBase, null), classBase);

			_health = stats?.Health ?? 0;
			_mana = stats?.Mana ?? 0;
			_stamina = stats?.Stamina ?? 0;
			_mapName = full?.Map?.Name ?? "—";
			_guildName = full?.Guild?.Name;
			_money = FormatMoney(full?.Money ?? 0);
			_spells = Models.Spells(c.Id);
		}

		private int MorphMax(string morph)
		{
			return _appOptions?.MorphLimits.TryGetValue(morph, out var v) == true
				? v[1]
				: 250;
		}

		private int MorphMin(string morph)
		{
			return _appOptions?.MorphLimits.TryGetValue(morph, out var v) == true
				? v[0]
				: -250;
		}

		private void PageInventory(int delta)
		{
			_invPage = Math.Clamp(_invPage + delta, 0, InvPageCount - 1);
			_refreshThumbs = true;
		}

		// Live-preview the current edit state via the strict ad-hoc build endpoint. show() returns null on success or
		// the server's error text (missing asset) on failure - surfaced in _editError, no silent fallback.
		private async Task PreviewEdit()
		{
			if (_selected == null || _module == null)
				return;

			_editStatus = "building…";
			StateHasChanged();
			try
			{
				// keepCamera: true - preserve the user's orbit/zoom across an edit (don't reframe on every tweak).
				_editError = await _module.InvokeAsync<string?>("show", "char-canvas", BuildPreviewUrl(), true);
			}
			catch (JSDisconnectedException)
			{
				// The circuit is gone: there is no page left to show the preview on.
				return;
			}

			_editStatus = _editError == null
				? "preview"
				: "";
			StateHasChanged();
		}

		// (Re)build the selected character's model, overlaying the chosen armour set. Cache-bust so a rebuilt/redressed
		// model isn't masked by the browser's cached glb.
		private async Task Render(bool keepCamera = false)
		{
			if (_selected == null)
				return;

			_status = "building…";
			StateHasChanged();

			// The posable character rig (skinned body + head + hair). ?hide= drops the slots toggled off in the paper-doll.
			var hide = _hiddenSlots.Count > 0
				? "&hide=" + Uri.EscapeDataString(string.Join(',', _hiddenSlots))
				: "";
			var url = $"/api/character/{_selected.Id}/model.glb?rig=1{hide}&t={DateTimeOffset.UtcNow.Ticks}";
			if (_module != null)
			{
				try
				{
					await _module.InvokeVoidAsync("show", "char-canvas", url, keepCamera);
					// The held weapons hang from the rig's bones, so they go on after each (re)build of the model.
					if (_weapons != null)
						await _weapons.InvokeAsync<int>("attachWeapons", "char-canvas", _selected.Id, _weaponsDrawn, _hiddenSlots.ToArray());
				}
				catch (JSDisconnectedException)
				{
					// The circuit is gone: there is no page left to show the model on.
					return;
				}
			}

			_status = "loaded";
			StateHasChanged();
		}

		private async Task RevertEdit()
		{
			if (_selected == null)
				return;

			LoadEditState(_selected);
			await PreviewEdit();
		}

		// Persist the current edit state to the character (direct server-side service call - no open write endpoint).
		private void SaveEdit()
		{
			// The Save button is only rendered for the owner; this keeps the rule even for an event the page did not offer.
			if (_selected == null || !_ownsSelected)
				return;

			var refs = new[] { _eHairStyle, _eHairColor, _eEyes, _eSkin, _eBodyTat, _eFaceTat }.Where(s => !string.IsNullOrEmpty(s)).ToList();
			var spec = new CharacterModelService.AppearanceSpec(_eArm, _eChest, _eBosom, _eStomach, _eArse, _eThigh, _eLeg, _eHead, refs);
			_editStatus = Models.SaveAppearance(_selected.Id, spec)
				? "saved ✓"
				: "save failed";
		}

		private async Task Select(Character c)
		{
			_selected = c;
			_ownsSelected = _accountId is { } aid && c.AccountId == aid;
			_hiddenSlots.Clear();
			// Start from what the player hides in game: the helmet and cloak hide switches of their vanity mask.
			if ((c.VanityShownMask & (1u << Character.VanityFilterHideHelmetSlot)) != 0)
				_hiddenSlots.Add("Head");
			if ((c.VanityShownMask & (1u << Character.VanityFilterHideCloakSlot)) != 0)
				_hiddenSlots.Add("Cloak");
			_equipment = Models.Equipment(c.Id);
			_inventory = _ownsSelected
				? Models.Inventory(c.Id)
				: [];
			// Open on the first tab that actually has items (most characters only carry Normal).
			_invTab = InvTabs.FirstOrDefault(t => _inventory.Any(i => i.Tab == t)) ?? "Normal";
			_invPage = 0;
			LoadEditState(c);
			await LoadSheet(c);
			await Render();
			if (_module != null)
			{
				try
				{
					// Build the per-joint pose sliders + the authentic-animation dropdown (in the floating pose Window; the
					// Window components self-register their own drag), then render a 3D thumbnail into each equipped slot.
					await _module.InvokeVoidAsync("buildPoseControls", "char-canvas", "pose-controls");
					// A character stands in its own sex's idle, from that sex's clip set.
					var female = _selected.Sex == Sex.Female;
					await _module.InvokeVoidAsync("buildAnimationControls", "char-canvas", "anim-select", AnimationCatalog.PlayerSkeleton(female), AnimationCatalog.PlayerIdle(female));
					await _module.InvokeVoidAsync("populateItemThumbs");
				}
				catch (JSDisconnectedException)
				{
					// The circuit is gone: there is no page left to build the controls on.
				}
			}
		}

		private async Task ToggleWeaponsDrawn()
		{
			_weaponsDrawn = !_weaponsDrawn;
			try
			{
				if (_weapons != null)
					await _weapons.InvokeVoidAsync("setWeaponsDrawn", "char-canvas", _weaponsDrawn);
			}
			catch (JSDisconnectedException)
			{
				// The circuit is gone: there is no page left to move the weapons on.
			}
		}

		private void SelectInvTab(string tab)
		{
			_invTab = tab;
			_invPage = 0;
			_refreshThumbs = true;
		}

		// Equipment paper-doll slot by name (placeholder label = the slot name).
		private RenderFragment Slot(string slot, string extra = "")
		{
			return ItemSlot(_equipment.TryGetValue(slot, out var it)
				? it
				: null, slot, extra, slot);
		}

		// Show/hide one equipped piece in the 3D render (per-slot paper-doll toggle). Keeps the camera so toggling doesn't
		// reframe the view.
		private async Task ToggleSlotHidden(string slot)
		{
			if (!_hiddenSlots.Add(slot))
				_hiddenSlots.Remove(slot);

			await Render(true);
		}

		// Wallet in tin -> gold/silver/copper/tin (100 tin = 1 copper, 100 copper = 1 silver, 100 silver = 1 gold).
		private static string FormatMoney(ulong tin)
		{
			return tin.ToCurrencyString();
		}

		private static uint ParseRefId(string reference)
		{
			var i = reference.LastIndexOf('_');
			return i >= 0 && uint.TryParse(reference.AsSpan(i + 1), out var v)
				? v
				: 0;
		}
	}
}
