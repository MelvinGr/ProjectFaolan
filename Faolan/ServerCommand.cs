using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Globalization;
using System.Text;
using Faolan.Core;
using Faolan.Core.Cli;
using Faolan.Core.Crypt;
using Faolan.Core.Extensions;
using Microsoft.Extensions.Configuration;
using Keys = Faolan.Core.Cli.FaolanSettings.Keys;

namespace Faolan
{
	// The server's command line. One real flag - `--role` - plus the configuration keys, declared so `--help` lists
	// them and a misspelling is an error rather than a setting that silently stays on its default.
	//
	// `--role` is repeatable (`--role login --role realm=2` co-hosts both in one process), which the parser handles
	// natively. It cannot be an ordinary configuration key: the binder keeps only the last value of a repeated key.
	public static class ServerCommand
	{
		private static readonly Option<string[]> Role = BuildRoleOption();

		private static Option<string[]> BuildRoleOption()
		{
			var option = new Option<string[]>("--role")
			{
				Description = "login | realm | realm=<id>. Repeatable: `--role login --role realm=2`. Omitted = all-in-one (login + the first realm).",
				AllowMultipleArgumentsPerToken = false
			};

			// A bad role set is a command-line error, reported like any other bad option (usage plus a non-zero exit)
			// rather than as an unhandled exception. The validator and the reader share `TryParseRoles`, so what
			// --help promises and what the process runs cannot drift apart.
			option.Validators.Add(result =>
			{
				if (!TryParseRoles(result.GetValueOrDefault<string[]>() ?? [], out _, out _, out _, out var error))
					result.AddError($"--role: {error}");
			});

			return option;
		}

		/// <summary>
		///     Reads the process role set (multi-realm, process-per-realm). <c>--role</c> is repeatable, so one process
		///     can compose roles (<c>--role login --role realm=2</c> is login plus realm 2 in one process):
		///     <list type="bullet">
		///         <item><description><c>--role login</c> - the shared login/router tier (UniverseAgent + PlayerAgent); owns no world.</description></item>
		///         <item><description><c>--role realm=&lt;id&gt;</c> - a game host for one realm (GameServer + realm-local chat + guilds), bound to that realm's ports; the login tier routes players to it.</description></item>
		///         <item><description><c>--role realm</c> - the same, for the first realm (id omitted).</description></item>
		///         <item><description>no <c>--role</c> - all-in-one: login plus a game host for the first realm, which is the usual development run.</description></item>
		///     </list>
		/// </summary>
		/// <remarks>
		///     At most one realm role per process: co-hosting several realms in one process would share the chat and
		///     world dispatchers and the session aggregation across realms - a cross-realm leak that fails quietly,
		///     which is why it is refused at the command line before anything is constructed or bound.
		/// </remarks>
		internal static bool TryParseRoles(IReadOnlyList<string> roles, out bool runLogin, out bool runRealm, out uint? realmId, out string? error)
		{
			runLogin = runRealm = false;
			realmId = null;
			error = null;

			if (roles.Count == 0)
			{
				runLogin = runRealm = true; // default: all-in-one

				return true;
			}

			foreach (var role in roles)
			{
				if (role.Equals("login", StringComparison.OrdinalIgnoreCase))
					runLogin = true;
				else if (role.Equals("realm", StringComparison.OrdinalIgnoreCase) || role.StartsWith("realm=", StringComparison.OrdinalIgnoreCase))
				{
					if (runRealm)
					{
						error = "at most one 'realm' role per process - run one process per realm (co-hosting realms would leak chat and session state across them).";

						return false;
					}

					runRealm = true;
					var eq = role.IndexOf('=');
					if (eq < 0)
						continue;

					if (!uint.TryParse(role[(eq + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
					{
						error = $"'{role}' - a realm id must be a number, as in 'realm=2'.";

						return false;
					}

					realmId = id;
				}
				else
				{
					error = $"must be 'login' or 'realm[=<id>]', got '{role}'.";

					return false;
				}
			}

			return true;
		}

		// Configuration keys - the option name is the config path, so it is spelled the same here, in faolan.json and
		// (with __) in the environment. The description and the default come from FaolanSettings, the one catalog, so
		// `--help` cannot describe a default the code does not use.
		//
		// This is a view of that catalog rather than the whole of it: Server:PublicKey is launcher-side and stays off
		// the server's line, and the Cdn keys belong to another executable. They still get their defaults, because the
		// defaults layer is built from the catalog rather than from this list.
		//
		// Each one is typed as the setting is (Option<ushort> for a port, Option<FaolanDbProvider> for the engine), so
		// `--Mcp:Port banana` is a parse error here rather than a crash at whatever startup first reads it - hence the
		// non-generic Option[]: this is a list of settings, not a list of strings.
		private static readonly Option[] ConfigOptions = FaolanSettings.Options(
			Keys.DatabaseProvider, Keys.DatabaseConnectionString, Keys.ServerPublicAddress, Keys.ServerUniverseAgentPort, Keys.ServerPlayerAgentPort,
			Keys.ServerWelcomeString, Keys.ContentTerrainDir, Keys.ContentClientVersion, Keys.ContentKillStreaks, Keys.ServerPrivateKey,
			Keys.McpEnabled, Keys.McpPort, Keys.LogFile, Keys.LogPacketBytes,
			Keys.AccountPremium, Keys.AccountPremiumCharSlots, Keys.AccountFreeCharSlots,
			Keys.WorldBossesEnabled, Keys.WorldBossesStartHourUtc, Keys.WorldBossesWindowDays);

		// Writes a faolan.json holding every setting at its default, then exits - the `--help` list as an editable
		// file. It overwrites what is there, which is why it is an explicit flag that nothing calls on startup.
		private static readonly Option<string> WriteDefaultConfig = new Option<string>("--write-default-config")
		{
			Description = "Write a faolan.json containing every setting at its default (to the given path, or the one in use) and exit. OVERWRITES.",
			Arity = ArgumentArity.ZeroOrOne
		};

		// Prints the keypair and writes nothing. Editing faolan.user.json here would need a JSON-with-comments text
		// editor: a JsonNode round-trip drops every comment in the user file, so the edit would have to be made with
		// regexes and re-read to prove it valid - a lot of machinery, and a lot of ways to damage a file, for one key
		// going into a file the operator already has open.
		private static readonly Option<bool> GenerateLoginKey = new Option<bool>("--generate-login-key")
		{
			Description = "Print a new login DH keypair to paste into faolan.user.json, and exit. Every client must then be re-patched (Faolan.ClientLauncher --patch-login)."
		};

		// Returns null when the parser handled the invocation itself (--help, --write-default-config,
		// --generate-login-key, or it reported a parse error); the caller should exit with `exitCode`.
		public static ServerOptions? Parse(string[] args, out int exitCode)
		{
			var command = new RootCommand("Project Faolan - Age of Conan server protocol emulator.") { Role, WriteDefaultConfig, GenerateLoginKey };
			foreach (var option in ConfigOptions)
				command.Options.Add(option);

			if (FaolanCommandLine.Parse(command, args, out exitCode) is not { } result)
				return null;

			// Both flags ask whether they were given, and `GetResult(...) != null` is not that question: an
			// Option<bool> the user never mentioned still has a result - an implicit one carrying false, which would
			// make --generate-login-key fire on every run. A flag reads as its value; --write-default-config takes an
			// optional value, so it asks for a non-implicit result, present with or without a path.
			if (result.GetResult(WriteDefaultConfig) is { Implicit: false })
			{
				var path = result.GetValue(WriteDefaultConfig) is { Length: > 0 } given ? given : Global.ConfigPath;
				FaolanSettings.WriteDefaultJson(path);
				Console.WriteLine($"Wrote {FaolanSettings.All.Length} settings to {path}");

				return null;
			}

			if (result.GetValue(GenerateLoginKey))
			{
				GenerateKey();

				return null;
			}

			// The roles are already validated by the option's own validator, which is what turned a bad set into a
			// parse error above - so this cannot fail, and the parse lives in one place rather than being repeated
			// by the caller.
			TryParseRoles(result.GetValue(Role) ?? [], out var runLogin, out var runRealm, out var realmId, out _);

			return new ServerOptions(runLogin, runRealm, realmId, FaolanCommandLine.Build(result, ConfigOptions));
		}

		// Both halves are printed, the private one included: nothing writes the key, so the operator cannot paste a
		// value they are not shown. The exposure is small - the value is one deployment's DH exponent for a private
		// emulator, and the pair it belongs to is regenerated by running this again.
		//
		// The public half is derived, not stored: `ClientLoginEncryption.PublicHexFor` computes `g^serverPrivate mod N`
		// from the private key it is handed, so the two cannot drift. Printing it is not decoration - it is the value
		// every client has to be patched with.
		private static void GenerateKey()
		{
			// Left-padded to the width the accessor requires: ToHex trims leading zeros, so roughly one generated key
			// in 16 renders shorter than 64 characters and Server:PrivateKey would refuse the value this command just
			// told the operator to paste. Padding does not change it - ToBigInteger reads leading zeros as nothing.
			var hex = ClientLoginEncryption.GeneratePrivate().ToHex(ClientLoginEncryption.PrivateHexLength);
			var text = new StringBuilder()
				.AppendLine($"A new login DH keypair. NOTHING was written - paste the private half into {Global.UserConfigPath} (gitignored):")
				.AppendLine()
				.AppendLine("\t\"Server\": {")
				.AppendLine($"\t\t\"PrivateKey\": \"{hex}\"")
				.AppendLine("\t}")
				.AppendLine()
				.AppendLine($"Its public key is {ClientLoginEncryption.PublicHexFor(HexExtensions.ToBigInteger(hex))} - derived from the private one, so the pair cannot drift.")
				.Append("⚠️  Every client must then be re-patched (Faolan.ClientLauncher --patch-login) - one that still carries the old key cannot be decrypted, and that fails SILENTLY back to accept-any.");

			Console.WriteLine(text.ToString());
		}
	}

	// The command line, resolved: the roles this process runs, and the configuration its options contributed to - built
	// once here rather than handed on as an override layer for each consumer to re-resolve.
	public sealed record ServerOptions(bool RunLogin, bool RunRealm, uint? RealmId, IConfiguration Configuration);
}
