using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Faolan.Core.Database;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Web.Auth;
using Faolan.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Faolan.Tests
{
	/// <summary>
	///     Faolan.Web's password reset: the signed link (expiry, tampering, spending), where a mailed link may point, who
	///     may hand out a staff link, and the password stamp that signs a stolen session out after a reset.
	/// </summary>
	public class PasswordResetServiceTests
	{
		private const uint AdminId = 1;
		private const uint GmId = 2;
		private const uint PlayerId = 3;
		private const uint MaskedPlayerId = 4;
		private const uint OtherGmId = 5;
		private const uint BannedGmId = 6;

		private const string PublicUrl = "https://faolan.example.org";
		private const string StaffBase = "http://127.0.0.1:7080/";

		[Fact]
		public async Task ALink_RedeemsForItsAccount_AndIsSpentByTheReset()
		{
			await WithService(PublicUrl, async (resets, _, _) =>
			{
				var link = await resets.CreateStaffLinkAsync(AdminId, PlayerId, StaffBase);
				var token = Token(link!);
				Assert.Equal(PlayerId, (await resets.RedeemAsync(token))?.Id);

				Assert.True(await resets.SetPasswordAsync(PlayerId, "new password"));
				Assert.Null(await resets.RedeemAsync(token));
			});
		}

		[Fact]
		public async Task ALink_LapsesAfterItsLifetime()
		{
			await WithService(PublicUrl, async (resets, _, time) =>
			{
				var token = Token((await resets.CreateStaffLinkAsync(AdminId, PlayerId, StaffBase))!);

				time.Advance(PasswordResetService.LinkLifetime - TimeSpan.FromMinutes(1));
				Assert.NotNull(await resets.RedeemAsync(token));

				time.Advance(TimeSpan.FromMinutes(2));
				Assert.Null(await resets.RedeemAsync(token));
			});
		}

		[Fact]
		public async Task ATamperedLink_OrOneSignedByOtherKeys_IsRefused()
		{
			await WithService(PublicUrl, async (resets, factory, time) =>
			{
				var token = Token((await resets.CreateStaffLinkAsync(AdminId, PlayerId, StaffBase))!);
				var flipped = token[..^2] + (token[^2] == 'A' ? 'B' : 'A') + token[^1];
				Assert.Null(await resets.RedeemAsync(flipped));
				Assert.Null(await resets.RedeemAsync("not a token"));
				Assert.Null(await resets.RedeemAsync(""));

				var otherKeys = new PasswordResetService(new EphemeralDataProtectionProvider(), factory, Config(PublicUrl), time, NullLogger<PasswordResetService>.Instance);
				Assert.Null(await otherKeys.RedeemAsync(token));
			});
		}

		[Fact]
		// The mailed link must never follow the request: its Host header is the sender's to choose.
		public void MailNeedsAPublicUrl_AndOnlyAnAbsoluteHttpOne()
		{
			Assert.Equal(PublicUrl, PasswordResetService.PublicSite(Config(PublicUrl + "/")));
			Assert.Null(PasswordResetService.PublicSite(Config(null)));
			Assert.Null(PasswordResetService.PublicSite(Config("")));
			Assert.Null(PasswordResetService.PublicSite(Config("faolan.example.org")));
			Assert.Null(PasswordResetService.PublicSite(Config("ftp://faolan.example.org")));

			var factory = new ContextFactory(new DbContextOptions<DatabaseContext>());
			Assert.False(Service(factory, Config(null, "smtp.example.org")).CanMail);
			Assert.False(Service(factory, Config(PublicUrl)).CanMail);
			Assert.True(Service(factory, Config(PublicUrl, "smtp.example.org")).CanMail);
		}

		[Fact]
		public async Task AStaffLink_PointsAtThePublicUrl_ElseAtTheStaffMembersOwnSite()
		{
			await WithService(PublicUrl, async (resets, _, _) =>
				Assert.StartsWith(PublicUrl + "/reset?token=", await resets.CreateStaffLinkAsync(AdminId, PlayerId, StaffBase)));
			await WithService(null, async (resets, _, _) =>
				Assert.StartsWith("http://127.0.0.1:7080/reset?token=", await resets.CreateStaffLinkAsync(AdminId, PlayerId, StaffBase)));
		}

		[Theory]
		[InlineData(AdminId, PlayerId, true)]
		[InlineData(AdminId, GmId, true)]
		[InlineData(AdminId, AdminId, true)]
		[InlineData(GmId, PlayerId, true)]
		[InlineData(GmId, AdminId, false)]
		[InlineData(GmId, OtherGmId, false)]
		[InlineData(GmId, MaskedPlayerId, false)]
		[InlineData(PlayerId, MaskedPlayerId, false)]
		[InlineData(BannedGmId, PlayerId, false)]
		// An Administrator for anyone; a GameMaster only for an account that is neither staff nor holds a GM mask, or
		// the link would let them sign in as an account above their own.
		public async Task WhoMayHandOutAStaffLink(uint caller, uint target, bool allowed)
		{
			await WithService(PublicUrl, async (resets, _, _) =>
			{
				var link = await resets.CreateStaffLinkAsync(caller, target, StaffBase);
				Assert.Equal(allowed, link != null);
			});
		}

		[Fact]
		// The cookie is bound to the password it was issued under, so a reset puts out a session taken before it.
		public async Task ASession_StopsHoldingOnceThePasswordChanges()
		{
			await WithService(PublicUrl, async (resets, factory, _) =>
			{
				var accounts = new DatabaseRepository(factory);
				var session = AccountPrincipal.Create((await accounts.GetAccount(PlayerId))!);
				Assert.True(await AccountPrincipal.StillHolds(accounts, session));

				await resets.SetPasswordAsync(PlayerId, "new password");
				Assert.False(await AccountPrincipal.StillHolds(accounts, session));

				Assert.True(await AccountPrincipal.StillHolds(accounts, AccountPrincipal.Create((await accounts.GetAccount(PlayerId))!)));
			});
		}

		private static string Token(string link)
		{
			return Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..]);
		}

		private static IConfiguration Config(string? publicUrl, string? smtpHost = null)
		{
			return new ConfigurationBuilder()
				.AddInMemoryCollection(new Dictionary<string, string?>
				{
					["Web:PublicUrl"] = publicUrl,
					["Smtp:Host"] = smtpHost
				})
				.Build();
		}

		private static PasswordResetService Service(IDbContextFactory<DatabaseContext> factory, IConfiguration config, TimeProvider? time = null)
		{
			return new PasswordResetService(new EphemeralDataProtectionProvider(), factory, config, time ?? TimeProvider.System, NullLogger<PasswordResetService>.Instance);
		}

		private static async Task WithService(string? publicUrl, Func<PasswordResetService, IDbContextFactory<DatabaseContext>, ManualTime, Task> body)
		{
			var dbPath = Path.Combine(Path.GetTempPath(), $"faolan-reset-{Guid.NewGuid():N}.db");
			try
			{
				IDbContextFactory<DatabaseContext> factory = new ContextFactory(TestDb.Options(dbPath));
				await using (var ctx = await factory.CreateDbContextAsync(TestContext.Current.CancellationToken))
				{
					await ctx.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
					ctx.Accounts.AddRange(
						Account(AdminId, "admin", WebAccountType.Administrator),
						Account(GmId, "gm", WebAccountType.GameMaster),
						Account(PlayerId, "player", WebAccountType.Normal),
						Account(MaskedPlayerId, "masked", WebAccountType.Normal, GmRoles.Support2),
						Account(OtherGmId, "othergm", WebAccountType.GameMaster),
						Account(BannedGmId, "bannedgm", WebAccountType.GameMaster, state: AccountState.Banned));
					await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
				}

				var time = new ManualTime();
				await body(Service(factory, Config(publicUrl), time), factory, time);
			}
			finally
			{
				TestDb.Delete(dbPath);
			}
		}

		private static Account Account(uint id, string name, WebAccountType type, uint? gmLevel = null, AccountState state = AccountState.Active)
		{
			return new Account
			{
				Id = id,
				UserName = name,
				Password = $"hash-of-{name}",
				Type = type,
				GmLevel = gmLevel,
				State = state
			};
		}

		private sealed class ContextFactory : IDbContextFactory<DatabaseContext>
		{
			private readonly DbContextOptions<DatabaseContext> _options;

			public ContextFactory(DbContextOptions<DatabaseContext> options)
			{
				_options = options;
			}

			public DatabaseContext CreateDbContext()
			{
				return new DatabaseContext(_options);
			}
		}

		private sealed class ManualTime : TimeProvider
		{
			private DateTimeOffset _now = DateTimeOffset.UtcNow;

			public override DateTimeOffset GetUtcNow()
			{
				return _now;
			}

			public void Advance(TimeSpan by)
			{
				_now += by;
			}
		}
	}
}
