using System;
using System.IO;
using System.Linq;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Extensions;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core;
using Faolan.Core.Cli;
using Faolan.Core.Enums;
using Faolan.Core.Helpers;
using Faolan.Core.Rdb.Assets;
using Faolan.Web.Auth;
using Faolan.Web.Components;
using Faolan.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Faolan.Web
{
	public class Program
	{
		private const string RegisterRateLimit = "register";
		private const string ForgotRateLimit = "forgot";

		public static int Main(string[] args)
		{
			var builder = WebApplication.CreateBuilder(args);

			// appsettings.json FIRST: it is the app's own defaults (logging), and the shared faolan.json is
			// deployment config, so the shared file has to win over it - not the other way round.
			//
			// An empty value is still a value, so an `"RdbDir": ""` in appsettings.json would override a perfectly good
			// RdbDir in faolan.json and leave the viewer reporting the folder as unconfigured. Absent means unset; ""
			// does not.
			builder.Configuration.Sources.Clear();
			builder.Configuration.AddJsonFile("appsettings.json", true);
			builder.Configuration.AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", true);

			// Then the shared layers, in the order every Faolan executable uses: faolan.json < command line < env.
			// Resolved by the parse itself, so this file never handles an override layer.
			var config = WebCommand.Configuration(args, out var parseExit);
			if (config == null)
				return parseExit;

			builder.Configuration.AddConfiguration(config);

			builder.Services.AddRazorComponents().AddInteractiveServerComponents();

			// faolan.db (read-only here, for the character roster) via the shared pooled-factory registration.
			builder.Services.ConfigureFaolanDatabase(builder.Configuration);

			// The RDB-backed character model builder.
			builder.Services.AddSingleton<CharacterModelService>();

			// Cache for the expensive deterministic renders (item glbs, map pngs). Size is counted in bytes; cap the
			// cache so a scrape can't grow it unbounded.
			builder.Services.AddMemoryCache(o => o.SizeLimit = 256 * 1024 * 1024);

			// Live presence: queries the running game server's MCP endpoint (separate process) for connected players.
			builder.Services.AddSingleton<LiveSessionService>();

			// Admin tools over the shared Accounts table (ban/unban, account type).
			builder.Services.AddScoped<AccountAdminService>();

			// In-game mail (read/compose) directly against the shared Mail table.
			builder.Services.AddScoped<MailService>();

			// Password resets: signed links, the SMTP mail that carries them, and the password change itself.
			builder.Services.AddSingleton(TimeProvider.System);
			builder.Services.AddSingleton<PasswordResetService>();

			// The keys that sign the auth cookie and the reset links. Kept in Web:KeysDir when it is set (relative to
			// faolan.json, like the database), so a restart or a recreated container does not sign everyone out and
			// spend every link in flight.
			var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Faolan.Web");
			if (builder.Configuration.WebKeysDir is { Length: > 0 } keysDir)
				dataProtection.PersistKeysToFileSystem(new DirectoryInfo(Path.GetFullPath(keysDir, Global.ConfigDirectory)));

			// Behind a reverse proxy or tunnel on this machine, the connection comes from loopback; these headers carry
			// the visitor's address and scheme instead. Only loopback proxies are believed (the options' default), so
			// a visitor cannot forge an address by sending the header themselves.
			var forwardedHeaders = builder.Configuration.WebForwardedHeaders;
			if (forwardedHeaders)
				builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

			// Identity Core (UserManager only — no SignInManager/cookie schema) over the game's Accounts table via a
			// custom store. UserManager handles register (CreateAsync) and login (CheckPasswordAsync); the password
			// hasher delegates to the shared PasswordHashing format so the game-server login stays compatible, and
			// CheckPasswordAsync auto-rehashes a legacy plaintext password. Cookie sign-in (below) is still ours.
			builder.Services.AddIdentityCore<Account>(o =>
			{
				// The retail client's login box only accepts alphanumeric usernames - no symbols, not even Identity's
				// default `-._@+` - so the web registration has to be at least as strict, or an account registered here
				// cannot be typed into the game at all. An empty allowed-character set would disable the check.
				o.User.AllowedUserNameCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

				// Passwords are deliberately not restricted the same way: the client sends whatever is typed, so
				// Identity's complexity defaults would reject passwords that work in-game.
				o.Password.RequiredLength = 1;
				o.Password.RequiredUniqueChars = 1;
				o.Password.RequireDigit = false;
				o.Password.RequireLowercase = false;
				o.Password.RequireUppercase = false;
				o.Password.RequireNonAlphanumeric = false;
			});
			builder.Services.AddScoped<IUserStore<Account>, AccountUserStore>();
			builder.Services.AddScoped<IPasswordHasher<Account>, AccountPasswordHasher>();

			// Failed sign-ins per account name and per address, the same rule the game's UniverseAgent applies
			// (LoginThrottle). Counted by the address the connection comes from, which behind a reverse proxy is the
			// proxy's unless Web:ForwardedHeaders is on.
			builder.Services.AddSingleton(new LoginThrottle(TimeProvider.System));

			// Registration is limited by request rate instead: it has no failure to count, and unlimited it lets one
			// address create accounts without end. A refusal goes back to the form with its reason, as a taken name does;
			// a bare 429 would be re-executed by the status-code pages as a POST to /not-found, which antiforgery fails.
			builder.Services.AddRateLimiter(o =>
			{
				o.OnRejected = (context, _) =>
				{
					context.HttpContext.Response.Redirect(context.HttpContext.Request.Path.StartsWithSegments("/auth/forgot")
						? "/forgot?error=throttled"
						: "/register?error=throttled");
					return ValueTask.CompletedTask;
				};
				o.AddPolicy(RegisterRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "", _ => new FixedWindowRateLimiterOptions
				{
					PermitLimit = 5,
					Window = TimeSpan.FromHours(1)
				}));
				// Reset requests send mail to whoever the account names, so one address cannot flood an inbox.
				o.AddPolicy(ForgotRateLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "", _ => new FixedWindowRateLimiterOptions
				{
					PermitLimit = 5,
					Window = TimeSpan.FromMinutes(15)
				}));
			});

			// Cookie auth over the shared game Accounts table. The viewer is public; signing in scopes the roster to
			// your own characters.
			builder
				.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
				.AddCookie(o =>
				{
					o.LoginPath = "/login";
					o.AccessDeniedPath = "/login";
					o.ExpireTimeSpan = TimeSpan.FromDays(14);
					// The cookie holds the account as it was at sign-in; this re-reads it, so a ban or a role change
					// reaches a signed-in user within a minute rather than at the cookie's expiry.
					o.Events.OnValidatePrincipal = AccountPrincipal.ValidateAsync;
				});
			builder.Services.AddAuthorization();
			builder.Services.AddCascadingAuthenticationState();
			// The same re-check for an open interactive circuit, which never sends the cookie again.
			builder.Services.AddScoped<AuthenticationStateProvider, AccountAuthenticationStateProvider>();

			var app = builder.Build();

			// Mail is configured but has no public address to link to, so PasswordResetService sends none; say so
			// rather than leave /forgot refusing with no reason in the log.
			if (!string.IsNullOrWhiteSpace(app.Configuration.SmtpHost) && PasswordResetService.PublicSite(app.Configuration) == null)
				app.Logger.LogWarning("{Host} is set but {PublicUrl} is not an absolute http(s) URL, so no password-reset mail will be sent", FaolanSettings.Keys.SmtpHost, FaolanSettings.Keys.WebPublicUrl);

			// First, so everything after it - HTTPS redirection, the throttles, the reset links - sees the visitor.
			if (forwardedHeaders)
				app.UseForwardedHeaders();

			if (!app.Environment.IsDevelopment())
			{
				app.UseExceptionHandler("/Error", true);
				app.UseHsts();
			}

			app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
			app.UseHttpsRedirection();
			app.UseAuthentication();
			app.UseAuthorization();
			app.UseRateLimiter();
			app.UseAntiforgery();
			app.MapStaticAssets();

			// Auth form posts, via Identity's UserManager (hashing + legacy-plaintext auto-rehash). Antiforgery
			// disabled here to keep the simple HTML forms.
			app
				.MapPost("/auth/register", async (HttpContext ctx, UserManager<Account> users, [FromForm] string username, [FromForm] string password, [FromForm] string? email) =>
				{
					if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
						return Results.Redirect("/register?error=invalid");

					if (!PasswordResetService.IsAcceptableEmail(email))
						return Results.Redirect("/register?error=email");

					var account = new Account
					{
						UserName = username,
						Type = WebAccountType.Normal,
						State = AccountState.Active,
						CreationDate = DateTimeOffset.UtcNow,
						LastIpAddress = "",
						Email = string.IsNullOrWhiteSpace(email)
							? null
							: email.Trim()
					};
					// CreateAsync hashes the password, so it takes a hashing slot like a sign-in (PasswordHashGate).
					var (ran, result) = await PasswordHashGate.Shared.TryRunAsync(() => users.CreateAsync(account, password), ctx.RequestAborted);
					if (!ran)
						return Results.Redirect("/register?error=busy");

					if (!result.Succeeded)
					{
						var taken = result.Errors.Any(e => e.Code.Contains("Duplicate", StringComparison.OrdinalIgnoreCase));
						return Results.Redirect(taken
							? "/register?error=taken"
							: "/register?error=invalid");
					}

					await SignIn(ctx, account);
					return Results.Redirect("/characters");
				})
				.DisableAntiforgery()
				.RequireRateLimiting(RegisterRateLimit);

			app
				.MapPost("/auth/login", async (HttpContext ctx, UserManager<Account> users, IAccountRepository accounts, LoginThrottle throttle, [FromForm] string username, [FromForm] string password) =>
				{
					// Decided before the password is checked, so a blocked guesser costs no hash either.
					var address = ctx.Connection.RemoteIpAddress?.ToString();
					if (throttle.IsBlocked(username, address))
						return Results.Redirect("/login?error=throttled");

					var account = await users.FindByNameAsync(username);
					var matches = false;
					if (account != null)
					{
						// A busy refusal is not a failure: the password was never checked (PasswordHashGate).
						(var ran, matches) = await PasswordHashGate.Shared.TryRunAsync(() => users.CheckPasswordAsync(account, password), ctx.RequestAborted);
						if (!ran)
							return Results.Redirect("/login?error=busy");
					}

					if (account == null || !matches)
					{
						throttle.RecordFailure(username, address);
						return Results.Redirect("/login?error=1");
					}

					throttle.RecordSuccess(username);

					// The game's login rule: a lapsed timed ban lifts, then only an active account gets in.
					account = await AccountPrincipal.SignInable(accounts, account.Id);
					if (account == null)
						return Results.Redirect("/login?error=banned");

					await SignIn(ctx, account);
					return Results.Redirect("/characters");
				})
				.DisableAntiforgery();

			// Forgotten password: mail a reset link to the account named, by user name or by address. The answer is the
			// same whether or not one matched.
			app
				.MapPost("/auth/forgot", async (HttpContext ctx, PasswordResetService resets, [FromForm] string? name) =>
				{
					if (!resets.CanMail)
						return Results.Redirect("/forgot?error=nomail");

					await resets.RequestAsync(name ?? "");
					return Results.Redirect("/forgot?sent=1");
				})
				.DisableAntiforgery()
				.RequireRateLimiting(ForgotRateLimit);

			// A reset link redeemed: the new password replaces the old, which spends the link.
			app
				.MapPost("/auth/reset", async (HttpContext ctx, PasswordResetService resets, LoginThrottle throttle, [FromForm] string? token, [FromForm] string? password, [FromForm] string? confirm) =>
				{
					var back = $"/reset?token={Uri.EscapeDataString(token ?? "")}";
					if (string.IsNullOrEmpty(password))
						return Results.Redirect(back + "&error=empty");
					if (password != confirm)
						return Results.Redirect(back + "&error=mismatch");

					var account = await resets.RedeemAsync(token);
					if (account == null)
						return Results.Redirect("/reset?error=expired");

					// Hashing the new password takes a slot like a sign-in (PasswordHashGate).
					if (!(await PasswordHashGate.Shared.TryRunAsync(() => resets.SetPasswordAsync(account.Id, password), ctx.RequestAborted)).Ran)
						return Results.Redirect(back + "&error=busy");

					// The owner proved themselves another way, so the guesses against the old password stop counting.
					throttle.RecordSuccess(account.UserName);
					return Results.Redirect("/login?reset=1");
				})
				.DisableAntiforgery();

			// A signed-in player's own password change. The current password is asked for, so a borrowed session
			// cannot take the account over, and a wrong one counts against the login throttle as a failed sign-in does.
			app
				.MapPost("/auth/password", async (HttpContext ctx, UserManager<Account> users, IAccountRepository accounts, PasswordResetService resets, LoginThrottle throttle, [FromForm] string? current,
					[FromForm] string? password, [FromForm] string? confirm) =>
				{
					if (await SignedInAccount(ctx, users) is not { } account)
						return Results.Redirect("/login");
					if (string.IsNullOrEmpty(password))
						return Results.Redirect("/account?pw=empty");
					if (password != confirm)
						return Results.Redirect("/account?pw=mismatch");

					var address = ctx.Connection.RemoteIpAddress?.ToString();
					if (throttle.IsBlocked(account.UserName, address))
						return Results.Redirect("/account?pw=throttled");

					// Both the check and the new hash take a slot like a sign-in (PasswordHashGate).
					var (ran, ok) = await PasswordHashGate.Shared.TryRunAsync(async () => await users.CheckPasswordAsync(account, current ?? "") && await resets.SetPasswordAsync(account.Id, password), ctx.RequestAborted);
					if (!ran)
						return Results.Redirect("/account?pw=busy");
					if (!ok)
					{
						throttle.RecordFailure(account.UserName, address);
						return Results.Redirect("/account?pw=wrong");
					}

					throttle.RecordSuccess(account.UserName);
					await ReissueCookie(ctx, accounts, account.Id);
					return Results.Redirect("/account?pw=ok");
				})
				.DisableAntiforgery();

			// A signed-in player's reset address. Behind the current password too, throttled the same way: whoever
			// controls the address controls the account.
			app
				.MapPost("/auth/email", async (HttpContext ctx, UserManager<Account> users, IAccountRepository accounts, PasswordResetService resets, LoginThrottle throttle, [FromForm] string? current,
					[FromForm] string? email) =>
				{
					if (await SignedInAccount(ctx, users) is not { } account)
						return Results.Redirect("/login");
					if (!PasswordResetService.IsAcceptableEmail(email))
						return Results.Redirect("/account?mail=invalid");

					var address = ctx.Connection.RemoteIpAddress?.ToString();
					if (throttle.IsBlocked(account.UserName, address))
						return Results.Redirect("/account?mail=throttled");

					var (ran, matches) = await PasswordHashGate.Shared.TryRunAsync(() => users.CheckPasswordAsync(account, current ?? ""), ctx.RequestAborted);
					if (!ran)
						return Results.Redirect("/account?mail=busy");
					if (!matches)
					{
						throttle.RecordFailure(account.UserName, address);
						return Results.Redirect("/account?mail=wrong");
					}

					throttle.RecordSuccess(account.UserName);
					await resets.SetEmailAsync(account.Id, email);
					// The check may have rehashed a legacy password, which changes the stamp this session carries.
					await ReissueCookie(ctx, accounts, account.Id);
					return Results.Redirect("/account?mail=ok");
				})
				.DisableAntiforgery();

			app
				.MapPost("/auth/logout", async (HttpContext ctx) =>
				{
					await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
					return Results.Redirect("/");
				})
				.DisableAntiforgery();

			// glTF endpoints: a character's assembled model, and any single RDB model by id.
			app.MapGet("/api/character/{race}/{sex}/model.glb", (Race race, Sex sex, HttpContext ctx, CharacterModelService models) =>
			{
				var glb = models.BuildCharacter(race, sex);
				if (glb == null)
					return Results.NotFound();

				CacheADay(ctx);
				return Results.File(glb, "model/gltf-binary");
			});

			// ?equip=290301,290354 overlays those armour MeshIndexFile ids on the character (the gear preview).
			// ?rig=1 returns the character's body as a posable skinned rig instead of the static assembled model.
			app.MapGet("/api/character/{id:long}/model.glb", (long id, string? equip, string? rig, string? hide, CharacterModelService models) =>
			{
				// ?hide=Chest,Legs drops those equipment slots from the auto-resolved gear (the viewer's per-slot toggle).
				var hidden = hide?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

				if (rig is "1" or "true" or "True")
				{
					var rigGlb = models.BuildCharacterRig((uint)id, hidden);
					return rigGlb == null
						? Results.NotFound()
						: Results.File(rigGlb, "model/gltf-binary");
				}

				var equipIds = equip
					?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.Select(s => uint.TryParse(s, out var v)
						? v
						: 0u)
					.Where(v => v != 0)
					.ToList();
				var glb = models.BuildCharacterById((uint)id, equipIds is { Count: > 0 }
					? equipIds
					: null, hiddenSlots: hidden);
				return glb == null
					? Results.NotFound()
					: Results.File(glb, "model/gltf-binary");
			});

			// Appearance-editor live preview: builds a character glb from explicit query parameters, persisting nothing.
			// Strict - a missing asset returns 422 with the reason (no silent fallback), which the editor displays.
			app.MapGet("/api/character/custom/model.glb", (Sex sex, Race race, uint? hair, uint? head, float? arm, float? chest, float? bosom, float? stomach, float? arse, float? thigh, float? leg,
				string? tex, CharacterModelService models) =>
			{
				var refs = (tex ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
				var morphs = new BodyMorphDeformer.Morphs(arm ?? 0, chest ?? 0, bosom ?? 0, stomach ?? 0, arse ?? 0, thigh ?? 0, leg ?? 0);
				var (glb, error) = models.BuildCharacterCustom(sex, race, hair, head, morphs, refs);
				return glb == null
					? Results.Problem(error, statusCode: 422)
					: Results.File(glb, "model/gltf-binary");
			});

			// The appearance choices legal for a sex and race (hair, colours, body and face tattoo, heads and morph
			// limits), from the CHARACTERCREATOR table, for the editor's pickers. Saving is a direct server-side
			// service call from the Blazor component; there is no open write endpoint.
			app.MapGet("/api/appearance/options", (Sex sex, Race race, CharacterModelService models) => Results.Json(models.GetAppearanceOptions(sex, race)));

			// ANIMSYS clips for the viewer's animation dropdown. ?skeleton=ID overrides the default humanoid rig.
			// Returns [{name, rdbname, duration}] sorted by name.
			app.MapGet("/api/animations", (uint? skeleton, CharacterModelService models) => Results.Json(models.ListAnimations(skeleton)));

			// One clip's decoded keyframes, by rdbname, for THREE.AnimationClip. CDN-only clips resolve via the mirror.
			app.MapGet("/api/animation/{rdbname:long}.json", (long rdbname, HttpContext ctx, CharacterModelService models) =>
			{
				var clip = models.GetAnimation((uint)rdbname);
				if (clip == null)
					return Results.NotFound();

				CacheADay(ctx);
				return Results.Json(clip);
			});

			// Wearable armour-set catalogue (optionally filtered by ?sex=Female/Male), for the viewer's wardrobe picker.
			app.MapGet("/api/armorsets", (Sex? sex, CharacterModelService models) => Results.Json(models
				.ArmorSets(sex)
				.Select(s => new
				{
					s.Number,
					s.Gender,
					s.Name,
					label = $"{s.Number:0000} {s.Name} ({s.Gender})",
					equip = string.Join(',', s.PieceMeshIndexIds)
				})));

			// ?rig=1 (or rig=true) returns the skinned model - body and equipment plus the character skeleton as a
			// posable glTF skin; ?skeleton=ID overrides the default humanoid rig (14853). Without ?rig it is the static mesh.
			app.MapGet("/api/model/{meshIndexId:long}.glb", (long meshIndexId, string? rig, long? skeleton, CharacterModelService models) =>
			{
				var wantRig = rig is "1" or "true" or "True";
				var glb = wantRig
					? models.BuildRig((uint)meshIndexId, skeleton is { } s
						? (uint)s
						: null)
					: models.BuildModel((uint)meshIndexId);
				return glb == null
					? Results.NotFound()
					: Results.File(glb, "model/gltf-binary");
			});

			app.MapGet("/api/rm/{renderMeshId:long}.glb", (long renderMeshId, CharacterModelService models) =>
			{
				var glb = models.BuildRenderMesh((uint)renderMeshId);
				return glb == null
					? Results.NotFound()
					: Results.File(glb, "model/gltf-binary");
			});

			// The character's held items and the bones they hang from drawn and sheathed, for the viewer's weapon toggle.
			app.MapGet("/api/character/{id:long}/weapons", (long id, CharacterModelService models) => Results.Json(models.Weapons((uint)id)));

			// An item's 3D display model for the equipment-slot thumbnails (404 when the item has no display mesh).
			app.MapGet("/api/item/{itemId:long}/model.glb", (long itemId, HttpContext ctx, CharacterModelService models) =>
			{
				var glb = models.ItemModel((uint)itemId);
				if (glb == null)
					return Results.NotFound();

				CacheADay(ctx);
				return Results.File(glb, "model/gltf-binary");
			});

			// Live world radar feed (admin only): the map's entities (from the running server via MCP) + world bounds.
			app.MapGet("/api/zone/{mapId:long}", async (long mapId, HttpContext ctx, LiveSessionService live, CharacterModelService models) =>
			{
				if (!(ctx.User?.IsInRole(AccountPrincipal.StaffRole) ?? false))
					return Results.StatusCode(StatusCodes.Status403Forbidden);

				var entities = await live.GetZoneEntitiesAsync((uint)mapId);
				var bounds = models.MapBounds((uint)mapId);
				return Results.Json(new
				{
					online = entities != null,
					bounds = bounds is { } b
						? new
						{
							w = b.Width,
							h = b.Height
						}
						: null,
					hasMap = models.HasMapImage((uint)mapId),
					entities = entities ?? []
				});
			});

			// A map's top-down terrain image (RDB type 1010209), for the radar background. Admin only; 404 when the
			// map has no local image.
			app.MapGet("/api/zone/{mapId:long}/map.png", (long mapId, HttpContext ctx, CharacterModelService models) =>
			{
				if (!(ctx.User?.IsInRole(AccountPrincipal.StaffRole) ?? false))
					return Results.StatusCode(StatusCodes.Status403Forbidden);

				var png = models.MapImage((uint)mapId);
				if (png == null)
					return Results.NotFound();

				CacheADay(ctx);
				return Results.File(png, "image/png");
			});

			if (app.Environment.IsDevelopment())
			{
				app.MapGet("/api/debug/char/{id:long}", (long id, CharacterModelService models) => Results.Json(models.DebugCharacter((uint)id)));

				// Body UV mirror diagnostic: is the body's left/right unwrap mirrored?
				app.MapGet("/api/debug/bodyuv/{id:long}", (long id, CharacterModelService models) => Results.Json(models.DescribeBodyUv((uint)id)));

				// Decode an FCTX texture (type and id) to PNG - for inspecting tattoo decal textures.
				app.MapGet("/api/debug/tex/{type:long}/{id:long}.png", (long type, long id, CharacterModelService models) =>
				{
					var png = models.DecodeTexture((uint)type, (uint)id);
					return png == null
						? Results.NotFound()
						: Results.Bytes(png, "image/png");
				});

				// Raw RDB resource text (e.g. a TexScript 1010035 XML) for protocol/asset RE.
				app.MapGet("/api/debug/raw/{type:long}/{id:long}", (long type, long id, CharacterModelService models) =>
				{
					var text = models.RawResourceText((uint)type, (uint)id);
					return text == null
						? Results.NotFound()
						: Results.Text(text, "text/plain");
				});

				// Raw decompressed RDB resource bytes (binary blob analysis, e.g. the rendermesh DPPM morph-target chunk).
				app.MapGet("/api/debug/blob/{type:long}/{id:long}", (long type, long id, CharacterModelService models) =>
				{
					var bytes = models.RawResourceBytes((uint)type, (uint)id);
					return bytes == null
						? Results.NotFound()
						: Results.Bytes(bytes, "application/octet-stream");
				});
			}

			app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

			app.Run();
			return 0;

			// Browser cache for deterministic-by-id renders (item models, race/sex base, map images): a day, immutable.
			static void CacheADay(HttpContext ctx)
			{
				ctx.Response.Headers.CacheControl = "public, max-age=86400, immutable";
			}
		}

		// The signed-in account, read fresh, or null when signed out or gone.
		private static async Task<Account?> SignedInAccount(HttpContext ctx, UserManager<Account> users)
		{
			return ctx.User.Identity?.IsAuthenticated == true && ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is { } id
				? await users.FindByIdAsync(id)
				: null;
		}

		// After the signed-in player changed their own password or address: this session takes the current password's
		// stamp, so it stays signed in while every other session of the account is put out at its next re-check.
		private static async Task ReissueCookie(HttpContext ctx, IAccountRepository accounts, uint accountId)
		{
			if (await AccountPrincipal.SignInable(accounts, accountId) is { } account)
				await SignIn(ctx, account);
		}

		// Issue the auth cookie for an account (see AccountPrincipal for its claims and the re-check that keeps them true).
		private static Task SignIn(HttpContext ctx, Account account)
		{
			return ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, AccountPrincipal.Create(account));
		}
	}
}
