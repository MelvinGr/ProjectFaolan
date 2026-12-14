using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Faolan.Core.Cli;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Repositories;
using Faolan.Core.Enums;
using Faolan.Core.Helpers;
using Faolan.Core.Network;
using Faolan.Core.Network.Logging;
using Faolan.Core.Network.Protocol;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faolan.UniverseAgent
{
	public partial class UniverseAgentListener : RpcServer
	{
		// Failed logins per account name and per address (see LoginThrottle). This process's own: the UniverseAgent runs
		// in the one login process of a deployment, so there is no second copy to keep in step.
		private readonly LoginThrottle _throttle = new(TimeProvider.System);

		public UniverseAgentListener(ILogger<UniverseAgentListener> logger, IConfiguration configuration, IDatabaseRepository database) : base(configuration.ServerUniverseAgentPort, logger, configuration,
			database, new ConanPacketTracer(logger, "UniverseAgent", typeof(UniverseInterfaceMethods)), new ConnectionRegistry())
		{
		}

		protected override async Task ReceivedPacket(INetworkClient client, Rpc packet)
		{
			var method = (UniverseAgentMethods)packet.Method;
			LogPacketReceived(packet);

			var body = packet.BodyReader();
			switch (method)
			{
				case UniverseAgentMethods.InitiateAuthentication:
				{
					// UniverseAgent.InitiateAuthentication(const std::string& username, const uint32 nGameID) - the
					// client's own signature (docs/re/aoc-client-rpc-methods.json). nGameID is the product id the login
					// is for; the retail client hardcodes 1 (all 116 captured logins across the corpus, three different
					// accounts). Read and ignored, because this server serves one game.
					var accountName = body.ReadString();
					var gameId = body.ReadUInt32();
					if (gameId != 1)
						Logger.LogWarning("UniverseAgent login: unexpected nGameID {GameId} for '{Account}' (retail always sends 1).", gameId, accountName);

					// Refused before anything is looked up, with the same reply as a wrong password: retail shows no other
					// refusal for a login, and a distinct one would tell a guesser which names exist.
					if (Throttled(client, accountName))
					{
						await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.InvalidLogin);
						break;
					}

					if (await Database.GetAccount(accountName) is {} account)
					{
						client.Session.Account = account;
						client.Session.Account.AuthChallenge = Guid.NewGuid();

						await Database.SetAccountAuthChallenge(client.Session.Account.Id, client.Session.Account.AuthChallenge);
						await InitAuth(client);
					}
					else
					{
						Logger.LogWarning("UniverseAgent login: unknown account '{Account}' - rejecting (invalid login).", accountName);
						_throttle.RecordFailure(accountName, client.IpAddress);
						await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.InvalidLogin);
					}

					break;
				}

				case UniverseAgentMethods.AnswerChallenge:
				{
					var loginKey = body.ReadString();
					var account = client.Session.Account;

					// Checked again here and not only at InitiateAuthentication: failures on other connections may have run
					// the count up since the challenge went out, and this is where a guess costs a password hash.
					if (Throttled(client, account.UserName))
					{
						await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.InvalidLogin);
						break;
					}

					// Three outcomes, and Server:PrivateKey alone decides which two are reachable: with a key, the block
					// either decrypted (validate the password) or it did not (refuse - the client is unpatched, and a
					// server that holds a key holds it to make the password required); with no key there is nothing to
					// decrypt with, so every client takes the accept-any path on its account name alone.
					//
					// "Could not decrypt" is not the same as "no key is held" - it is also every unpatched client on a
					// server that does hold one, which is the common case. The key is therefore read first, so the
					// decrypt failure below it can only mean an unpatched client.
					bool authenticated;
					if (Configuration.ServerPrivateKey is { } privateKey)
					{
						if (ClientLoginEncryption.Decrypt(loginKey, privateKey) is { } credentials)
						{
							authenticated = false;
							if (credentials.Username == account.UserName && credentials.Challenge == account.AuthChallenge.ToString("N"))
							{
								// Bounded (PasswordHashGate): a login that finds every slot taken is refused as busy, and
								// not counted as a failure, since its password was never checked.
								var (ran, matches) = await PasswordHashGate.Shared.TryRunAsync(() => Task.FromResult(PasswordHashing.Verify(credentials.Password, account.Password)));
								if (!ran)
								{
									Logger.LogWarning("UniverseAgent login: {UserName} refused - password hashing is at capacity.", account.UserName);
									await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.InternalSystemError);
									break;
								}

								authenticated = matches;
							}

							if (authenticated)
								Logger.LogInformation("UniverseAgent login: password validated for {UserName} (patched client).", account.UserName);
							else
								Logger.LogWarning("UniverseAgent login: WRONG PASSWORD for {UserName} (patched client).", account.UserName);
						}
						else
						{
							authenticated = false;

							Logger.LogWarning("UniverseAgent login: REFUSED {UserName} - unpatched client and this server has a Server:PrivateKey (patch it with Faolan.ClientLauncher --patch-login).", account.UserName);
						}
					}
					else
					{
						authenticated = true;

						Logger.LogDebug("UniverseAgent login: no Server:PrivateKey; accepting {UserName} without password check.", account.UserName);
					}

					if (!authenticated)
					{
						_throttle.RecordFailure(account.UserName, client.IpAddress);
						await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.InvalidLogin);
						break;
					}

					_throttle.RecordSuccess(account.UserName);

					// A timed ban lifts itself here rather than on a background timer: the expiry is a column, so a
					// restart inside the window still holds the ban and one that spanned the whole window releases it.
					// This is the one place that transition happens, which is why it sits before the state check rather
					// than beside it.
					if (await Database.ClearExpiredBan(account.Id, DateTimeOffset.UtcNow))
					{
						Logger.LogInformation("UniverseAgent login: timed ban on '{UserName}' had expired - lifted.", account.UserName);
						account.State = AccountState.Active;
					}

					if (account.State != AccountState.Active)
					{
						await SendInvalidLogin(client, packet.Sender, InvalidLoginReasons.AccountFrozen);
						break;
					}

					await Database.SetAccountLastInfo(account.Id, client.IpAddress!);

					// The proof of this login that every later tier checks (Account.LoginCookie). Issued only here, after
					// every refusal above, so no other path can hold one.
					var cookie = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue);
					await Database.SetAccountLoginCookie(account.Id, cookie);
					account.LoginCookie = cookie;

					await SetRegionState(client, packet.Sender);
					await SendPlayerAgentRealm(client, packet.Sender);

					break;
				}

				default:
				{
					LogUnknownPacket(packet);
					break;
				}
			}
		}

		// True, logged, when this name or address has failed too often lately (LoginThrottle).
		private bool Throttled(INetworkClient client, string accountName)
		{
			if (!_throttle.IsBlocked(accountName, client.IpAddress))
				return false;

			Logger.LogWarning("UniverseAgent login: '{Account}' from {IpAddress} refused - too many failed logins recently.", accountName, client.IpAddress);
			return true;
		}
	}
}
