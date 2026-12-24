using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Faolan.Core.Cli;
using Faolan.Core.Crypt;
using Faolan.Core.Database;
using Faolan.Core.Database.Tables;
using Faolan.Core.Enums;
using Faolan.Web.Auth;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faolan.Web.Services
{
	/// <summary>
	///     Password resets for the shared Accounts table: the signed reset link, the mail that carries it, and the
	///     password change itself.
	/// </summary>
	/// <remarks>
	///     A link is the account id plus a stamp of the account's current password hash, signed and timed by ASP.NET
	///     data protection, so it needs no table: it lapses after <see cref="LinkLifetime" />, and the reset it allows
	///     changes the hash, which spends the link and every other one issued before it. The keys that sign it are the
	///     ones that sign the auth cookie (<c>Web:KeysDir</c>).
	///     <para>
	///         A mailed link always points at <c>Web:PublicUrl</c>, never at the address a request came in on: the
	///         request's <c>Host</c> header is the sender's to choose, and a link built from it would carry a valid token
	///         to a site of the sender's making. Without <c>Web:PublicUrl</c> no mail is sent (<see cref="CanMail" />).
	///     </para>
	/// </remarks>
	public sealed class PasswordResetService
	{
		public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(1);

		private readonly IConfiguration _config;
		private readonly IDbContextFactory<DatabaseContext> _dbFactory;
		private readonly ILogger<PasswordResetService> _log;
		private readonly ITimeLimitedDataProtector _protector;
		private readonly TimeProvider _time;

		public PasswordResetService(IDataProtectionProvider protection, IDbContextFactory<DatabaseContext> dbFactory, IConfiguration config, TimeProvider time, ILogger<PasswordResetService> log)
		{
			_protector = protection.CreateProtector("Faolan.Web.PasswordReset").ToTimeLimitedDataProtector();
			_dbFactory = dbFactory;
			_config = config;
			_time = time;
			_log = log;
		}

		/// <summary>
		///     Whether reset mail can be sent at all: <c>Smtp:Host</c> is set, and so is <c>Web:PublicUrl</c> for the link
		///     to point at.
		/// </summary>
		public bool CanMail => !string.IsNullOrWhiteSpace(_config.SmtpHost) && PublicSite(_config) != null;

		/// <summary>
		///     <c>Web:PublicUrl</c> when it is an absolute http(s) URL, else null.
		/// </summary>
		public static string? PublicSite(IConfiguration config)
		{
			return Uri.TryCreate(config.WebPublicUrl?.Trim(), UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
				? url.AbsoluteUri.TrimEnd('/')
				: null;
		}

		/// <summary>
		///     Whether <paramref name="caller" /> may hand out a reset link for <paramref name="target" />, both as stored
		///     now. An Administrator may for anyone. A GameMaster only for a player account: one that is not staff and
		///     holds no GM mask, since a link for a higher or equal account would let them sign in as it.
		/// </summary>
		public static bool MayIssueStaffLink(Account caller, Account target)
		{
			if (caller.State != AccountState.Active || caller.Type < WebAccountType.GameMaster)
				return false;
			if (caller.Type >= WebAccountType.Administrator)
				return true;

			return target.Type < WebAccountType.GameMaster && target.GmLevel is null;
		}

		/// <summary>
		///     The reset link for one account, for staff to hand over by other means. Null when either account is gone
		///     or <paramref name="callerId" /> may not issue one for it (<see cref="MayIssueStaffLink" />).
		/// </summary>
		/// <param name="staffBase">
		///     The site as the staff member's own browser reached it; used only when <c>Web:PublicUrl</c> is unset.
		/// </param>
		public async Task<string?> CreateStaffLinkAsync(uint callerId, uint targetId, string staffBase)
		{
			await using var db = await _dbFactory.CreateDbContextAsync();
			var caller = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == callerId);
			var target = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == targetId);
			if (caller == null || target == null || !MayIssueStaffLink(caller, target))
			{
				_log.LogWarning("Refused a staff reset link for account {Target} to account {Caller}", targetId, callerId);
				return null;
			}

			_log.LogInformation("Staff account {Caller} made a password-reset link for account {Target}", caller.UserName, target.UserName);
			return LinkFor(target, PublicSite(_config) ?? staffBase);
		}

		/// <summary>
		///     Mails a reset link to every account <paramref name="nameOrEmail" /> names - by user name, or by the address
		///     on file. Says nothing about whether one matched, so the form cannot be used to find accounts.
		/// </summary>
		/// <remarks>
		///     The mail goes out in the background, so the answer takes as long whether or not an account matched.
		/// </remarks>
		public async Task RequestAsync(string nameOrEmail)
		{
			var key = nameOrEmail.Trim();
			if (key.Length == 0 || !CanMail || PublicSite(_config) is not { } site)
				return;

			await using var db = await _dbFactory.CreateDbContextAsync();
			var upper = key.ToUpper();
			var accounts = await db
				.Accounts.AsNoTracking()
				.Where(a => a.Email != null && a.Email != "" && (a.UserName.ToUpper() == upper || a.Email.ToUpper() == upper))
				.ToListAsync();

			var mails = accounts.Select(a => (a.UserName, Email: a.Email!, Link: LinkFor(a, site))).ToList();
			if (mails.Count > 0)
				_ = Task.Run(() => SendAllAsync(mails));
		}

		/// <summary>
		///     The account a reset link is for, while the link holds: unexpired, signed by these keys, and issued for the
		///     password the account still has. Null otherwise.
		/// </summary>
		public async Task<Account?> RedeemAsync(string? token)
		{
			if (string.IsNullOrEmpty(token))
				return null;

			string payload;
			try
			{
				payload = _protector.Unprotect(token, out var expires);
				if (expires <= _time.GetUtcNow())
					return null;
			}
			catch (CryptographicException)
			{
				return null;
			}

			var parts = payload.Split(':');
			if (parts.Length != 2 || !uint.TryParse(parts[0], out var accountId))
				return null;

			await using var db = await _dbFactory.CreateDbContextAsync();
			var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId);
			return account != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(AccountPrincipal.PasswordStamp(account)), Encoding.ASCII.GetBytes(parts[1]))
				? account
				: null;
		}

		/// <summary>Stores a new password for the account, in the format the game's login checks.</summary>
		public async Task<bool> SetPasswordAsync(uint accountId, string password)
		{
			await using var db = await _dbFactory.CreateDbContextAsync();
			var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId);
			if (account == null)
				return false;

			account.Password = PasswordHashing.Hash(password);
			await db.SaveChangesAsync();
			return true;
		}

		/// <summary>Stores the account's reset address; null or blank removes it.</summary>
		public async Task<bool> SetEmailAsync(uint accountId, string? email)
		{
			await using var db = await _dbFactory.CreateDbContextAsync();
			var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId);
			if (account == null)
				return false;

			account.Email = string.IsNullOrWhiteSpace(email)
				? null
				: email.Trim();
			await db.SaveChangesAsync();
			return true;
		}

		/// <summary>Whether <paramref name="email" /> is blank (no address) or one address that mail can go to.</summary>
		public static bool IsAcceptableEmail(string? email)
		{
			if (string.IsNullOrWhiteSpace(email))
				return true;

			var trimmed = email.Trim();
			return trimmed.Length <= 256 && MailAddress.TryCreate(trimmed, out var parsed) && parsed.Address == trimmed;
		}

		private string LinkFor(Account account, string site)
		{
			var token = _protector.Protect($"{account.Id}:{AccountPrincipal.PasswordStamp(account)}", _time.GetUtcNow() + LinkLifetime);
			return $"{site.TrimEnd('/')}/reset?token={Uri.EscapeDataString(token)}";
		}

		private async Task SendAllAsync(List<(string UserName, string Email, string Link)> mails)
		{
			try
			{
				using var client = new SmtpClient(_config.SmtpHost, _config.SmtpPort)
				{
					EnableSsl = _config.SmtpStartTls,
					DeliveryMethod = SmtpDeliveryMethod.Network
				};
				if (!string.IsNullOrEmpty(_config.SmtpUserName))
					client.Credentials = new NetworkCredential(_config.SmtpUserName, _config.SmtpPassword);

				var from = _config.SmtpFrom ?? _config.SmtpUserName ?? throw new InvalidOperationException($"Set {FaolanSettings.Keys.SmtpFrom} (or {FaolanSettings.Keys.SmtpUserName}) to send mail.");
				foreach (var (userName, email, link) in mails)
				{
					using var message = new MailMessage(from, email)
					{
						Subject = "Project Faolan - reset your password",
						Body = $"Someone asked to reset the password of the Project Faolan account \"{userName}\".\n\n" +
							$"To choose a new password, open this link within {LinkLifetime.TotalMinutes:0} minutes:\n\n{link}\n\n" +
							"If it was not you, ignore this mail: the password stays as it is."
					};
					await client.SendMailAsync(message);
					_log.LogInformation("Sent a password-reset link for account {Account}", userName);
				}
			}
			catch (Exception e)
			{
				_log.LogError(e, "Could not send password-reset mail through {Host}:{Port}", _config.SmtpHost, _config.SmtpPort);
			}
		}
	}
}
