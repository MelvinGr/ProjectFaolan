using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Web.Auth;
using Faolan.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Faolan.Web.Components.Pages
{
	/// <summary>
	///     The staff console of who is connected: account, character, level, class, race, zone, position and address.
	/// </summary>
	/// <remarks>
	///     Server-rendered rather than interactive, so every view is an HTTP request that <see cref="LocalRequest" /> can
	///     judge: an interactive circuit, reached by navigating within the site, would carry no request of its own. It
	///     shows players' addresses and positions, so it opens only from this machine, never through the public URL.
	/// </remarks>
	public partial class Online
	{
		private DateTime _at;
		private bool _local;
		private List<Row>? _rows;

		[Inject] private IDbContextFactory<DatabaseContext> DbFactory { get; set; } = null!;
		[Inject] private LiveSessionService Live { get; set; } = null!;

		[CascadingParameter] private HttpContext? HttpContext { get; set; }

		protected override async Task LoadAsync()
		{
			_local = LocalRequest.IsLocal(HttpContext);
			if (!_local)
				return;

			_at = DateTime.Now;
			var sessions = await Live.GetSessionsAsync();
			if (sessions == null)
				return;

			// Each connected character's live map and position, fetched side by side.
			var live = await Task.WhenAll(sessions.Select(s => s.CharacterId is { } id
				? Live.GetCharacterLiveAsync(id)
				: Task.FromResult<CharLive?>(null)));

			var characterIds = sessions.Where(s => s.CharacterId != null).Select(s => s.CharacterId!.Value).ToList();
			var accountIds = sessions.Where(s => s.AccountId != null).Select(s => s.AccountId!.Value).ToList();

			await using var db = await DbFactory.CreateDbContextAsync();
			var characters = await db.Characters.AsNoTracking().Where(c => characterIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id);
			var addresses = await db.Accounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.LastIpAddress);
			var maps = await db.Maps.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.Name);

			_rows = sessions
				.Select((s, i) =>
				{
					var character = s.CharacterId is { } cid ? characters.GetValueOrDefault(cid) : null;
					var at = live[i];
					var mapId = at?.MapId ?? character?.MapId;
					return new Row(s.AccountId, s.AccountName ?? "—", s.CharacterId, s.CharacterName, s.CharacterLevel ?? character?.Level, character?.Class.ToString(), character?.Race.ToString(),
						mapId is { } m ? maps.TryGetValue(m, out var name) && !string.IsNullOrEmpty(name) ? $"{name} ({m})" : m.ToString() : null,
						at == null ? null : $"{at.X:0.0}, {at.Y:0.0}, {at.Z:0.0}",
						s.AccountId is { } aid && addresses.GetValueOrDefault(aid) is { Length: > 0 } ip ? ip : null);
				})
				.OrderBy(r => r.AccountName, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		private sealed record Row(uint? AccountId, string AccountName, uint? CharacterId, string? CharacterName, ushort? Level, string? Class, string? Race, string? Zone, string? Position, string? LastIp);
	}
}
