using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.CommandLine;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Faolan.Core.Crypt;
using Faolan.Core.Enums;
using Faolan.Core.Extensions;
using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;

namespace Faolan.Core.Cli
{
	// [NoReorder] because this file is three views of one list - the catalog, the accessors, the key constants - and
	// they are all in the same order, ordinal by key, so a reader can scan them side by side and a missing entry shows
	// up as a gap. ReSharper's layout would otherwise regroup the accessors by return type, which interleaves the
	// sections into an order nothing else in the tree shares. The solution's own layout pattern exempts a type
	// carrying this attribute (see ProjectFaolan.sln.DotSettings, "Non-reorderable types"), and
	// FaolanSettingsTests.TheCatalog_IsInKeyOrder pins the catalog half, which no editor setting can.
	[NoReorder]
	public static class FaolanSettings
	{
		public static readonly ImmutableArray<Option> All =
		[
			Setting(Keys.AccountFreeCharSlots, "How many character slots an account gets when it is not premium.", 4u),
			Setting(Keys.AccountPremium, "Tell every client its account is subscribed, so nothing is gated behind a subscription.", true),
			Setting(Keys.AccountPremiumCharSlots, "How many character slots an account gets when it is premium.", 10u),
			Setting(Keys.CdnListenAddress, "The interface the CDN mirror BINDS. Not an address to dial - that is Cdn:PublicAddress.", "0.0.0.0"),
			Setting<ushort>(Keys.CdnListenPort, "The port the CDN mirror BINDS, on Cdn:ListenAddress. Not a port to dial - that is Cdn:PublicAddress.", 7081),
			Setting(Keys.CdnPublicAddress, "The full URL every mirror CLIENT dials, scheme and port included. http ONLY - the game client's libcurl has no SSL.", "http://127.0.0.1:7081"),
			Setting(Keys.CdnStore, "Where the CDN mirror keeps the blobs it has fetched.", "./cdn-store"),
			Setting(Keys.ContentClientVersion, "The client build the protocol was decoded against. Another build is WARNED about, never refused.", "v5.01.0@602248"),
			Setting(Keys.ContentKillStreaks, "Announce a player's kill STREAK - the running count of kills strung together inside nine seconds. Off, no chain is tracked and the client is told nothing.", true),
			Optional<string>(Keys.ContentRdbDir, "The client's RDB folder, part of the game INSTALL. Read by the importer, the RDB tools and Faolan.Web's model viewer - the server itself never needs it."),
			Setting(Keys.ContentTerrainDir, "Where the baked terrain lives. Without it the server still runs, with ground-snap and line-of-sight disabled.", "./terrain"),
			Setting(Keys.DatabaseConnectionString, "The database to serve from. One with no game content in it is filled from faolan.sql on first run.", "Data Source=faolan.db"),
			Setting(Keys.DatabaseProvider, $"The engine that database runs on. [{Enum.GetValues<FaolanDbProvider>().JoinAsString(", ")}]", FaolanDbProvider.Sqlite),
			Setting(Keys.LogFile, "Where the server writes its log, alongside the console.", "faolan.log"),
			Setting(Keys.LogPacketBytes, "Add the raw byte dump to every packet log line. Verbose - for protocol work.", false),
			Setting(Keys.McpEnabled, "Host the in-process MCP endpoint: database queries, live-session inspection and GM commands.", false),
			Setting<ushort>(Keys.McpPort,
				"The BASE port the MCP endpoint binds. Loopback only, so there is no address to configure. A realm host adds its realm's offset from the first realm (realm 1 = this port, realm 2 = +1, ...), so a multi-realm run does not collide.",
				7099),
			Setting(Keys.ServerCompressGameStream, "Compress the GameServer stream as retail does: the 9-byte marker, then every frame in one zlib stream, flushed whenever the send queue empties. Fewer bytes, so the world-entry burst lands sooner. The other tiers stay raw, as in retail.", false),
			Setting(Keys.ServerHeartbeatSeconds, "Seconds between the heartbeat control frames ([80 00 00 05][crc][01]) every Conan connection sends to the client; the client answers each with flag 02. Retail sends one every 66 s on every tier. 0 (the default) sends none.", 0u),
			Setting(Keys.ServerInboundRateLimits, "Rate-limit each client's movement, combat, chat and economy frames with per-connection token buckets. A frame over its limit is dropped; five in a row disconnect the client. The rates pass every retail capture without a drop.", false),
			Setting(Keys.ServerListenAddress, "The interface the server BINDS. Not an address to dial - that is Server:PublicAddress.", "0.0.0.0"),
			Setting<ushort>(Keys.ServerPlayerAgentPort, "The port the PlayerAgent binds - the tier the UniverseAgent hands a client on to.", 7011),
			Optional<string>(Keys.ServerPrivateKey, $"The login DH private key, {ClientLoginEncryption.PrivateHexLength} hex characters - generate one with --generate-login-key. Unset, no password is ever checked; set, every client must be patched (Faolan.ClientLauncher --patch-login) or it is refused."),
			Setting(Keys.ServerPublicAddress, "The address the login tier ADVERTISES to clients - no port, and it must be reachable FROM the client. A DNS name is fine.", "127.0.0.1"),
			Optional<string>(Keys.ServerPublicKey, $"Patch THIS public key into clients, {ClientLoginEncryption.PublicHexLength} hex characters, instead of the one derived from Server:PrivateKey - for a client that talks to somebody ELSE's server. Only Faolan.ClientLauncher reads it."),
			Setting<ushort>(Keys.ServerUniverseAgentPort, "The port the UniverseAgent binds - where a client enters, and the only port it has to be told about.", 7010),
			Setting(Keys.ServerValidateMovement, "Refuse a player move faster than 30 units a second (with two seconds of travel banked, so a stall does not trip it) and snap the client back with a SetPos, as retail does. Height is not counted, so falls are unaffected.", false),
			Setting(Keys.ServerWelcomeString, "The message a client is greeted with at login. $BUILDSTRING expands to this server's build.", "Welcome to Project Faolan!"),
			Optional<string>(Keys.SmtpFrom, "The From address of the mail Faolan.Web sends (password-reset links). Unset, Smtp:UserName is used."),
			Optional<string>(Keys.SmtpHost, "The SMTP server Faolan.Web sends password-reset mail through; mail also needs Web:PublicUrl. Unset, no mail is sent and only staff can hand out a reset link (the account's admin page)."),
			Optional<string>(Keys.SmtpPassword, "The SMTP password. A secret: set it in faolan.user.json or the environment (Smtp__Password), never in faolan.json."),
			Setting<ushort>(Keys.SmtpPort, "The SMTP server's port. 587 is submission with STARTTLS; implicit TLS on 465 is not supported.", 587),
			Setting(Keys.SmtpStartTls, "Upgrade the SMTP connection with STARTTLS before signing in.", true),
			Optional<string>(Keys.SmtpUserName, "The SMTP sign-in name. Unset, mail is sent without signing in (a local relay)."),
			Setting(Keys.WebForwardedHeaders, "Trust X-Forwarded-For and X-Forwarded-Proto from a reverse proxy or tunnel on this machine (loopback only), so login throttling counts the visitor's address rather than the proxy's. Turn it on only behind such a proxy.", false),
			Optional<string>(Keys.WebKeysDir, "Where Faolan.Web keeps the keys that sign its sign-in cookies and reset links. Unset, the platform default, which a container loses on recreate - signing everyone out."),
			Optional<string>(Keys.WebPublicUrl, "The site's public URL, scheme included (https://faolan.example.org). Links in password-reset mail point here, and without it no reset mail is sent: a link built from the address a request came in on would follow its Host header, which the sender chooses."),
			Setting(Keys.WorldBossesEnabled, "Summon each world boss in its month's window, again 30-60 minutes after each kill. Off, only the `.worldboss start` GM command summons one.", true),
			Setting(Keys.WorldBossesStartHourUtc, "The hour (UTC) a world boss's window opens on its Wednesday.", 0u),
			Setting(Keys.WorldBossesWindowDays, "How many days a world boss's window stays open from the first Wednesday of its month (the third in December).", 7u)
		];

		public static IEnumerable<KeyValuePair<string, string?>> Defaults => All.Select(setting => new KeyValuePair<string, string?>(setting.Key(), DefaultText(setting)));

		// Declared after All on purpose: a static field initializer runs in textual order, so this one needs the
		// catalog to exist already.
		private static readonly Dictionary<string, Option> ByKey = All.ToDictionary(Key, StringComparer.OrdinalIgnoreCase);

		// One accessor per catalog entry, in catalog order (see [NoReorder] above), named for its key with the colon
		// dropped - `Server:UniverseAgentPort` reads back as `config.ServerUniverseAgentPort`, exactly as the Keys
		// const beside it is named. So a key and its accessor are one grep, and an accessor cannot drift into naming a
		// section it does not belong to (`UniverseAgentPort`, `WelcomeString`, `RdbDir` all read as global).
		//
		// One kind of member is legitimately not a key: a derived value (`McpUrl`, `ServerUniverseAddress`), which sits
		// directly under the setting it is derived from.
		extension(IConfiguration config)
		{
			public uint AccountFreeCharSlots => Value<uint>(config, Keys.AccountFreeCharSlots);
			public bool AccountPremium => Value<bool>(config, Keys.AccountPremium);
			public uint AccountPremiumCharSlots => Value<uint>(config, Keys.AccountPremiumCharSlots);

			public IPAddress CdnListenAddress => IPAddress.Parse(config[Keys.CdnListenAddress]!);
			public ushort CdnListenPort => Value<ushort>(config, Keys.CdnListenPort);
			public string? CdnPublicAddress => config[Keys.CdnPublicAddress];
			public string CdnStore => config[Keys.CdnStore]!;

			public string ContentClientVersion => config[Keys.ContentClientVersion]!;
			public bool ContentKillStreaks => Value<bool>(config, Keys.ContentKillStreaks);
			public string? ContentRdbDir => config[Keys.ContentRdbDir];
			public string? ContentTerrainDir => config[Keys.ContentTerrainDir];

			public string DatabaseConnectionString => config[Keys.DatabaseConnectionString]!;
			public FaolanDbProvider DatabaseProvider => Choice<FaolanDbProvider>(config, Keys.DatabaseProvider);

			public string LogFile => config[Keys.LogFile]!;
			public bool LogPacketBytes => Value<bool>(config, Keys.LogPacketBytes);

			public bool McpEnabled => Value<bool>(config, Keys.McpEnabled);
			public ushort McpPort => Value<ushort>(config, Keys.McpPort);
			// The base port, so this is the first realm's endpoint. A realm host adds its offset
			// (`FaolanMcpServiceCollectionExtensions.McpPortFor`), so in a multi-realm run this URL reaches realm 1 only.
			// That is right for Faolan.Web, which is not realm-aware; anything that needs another realm's endpoint has
			// to derive it the same way the host does.
			public string McpUrl => $"http://127.0.0.1:{config.McpPort}/mcp";

			public bool ServerCompressGameStream => Value<bool>(config, Keys.ServerCompressGameStream);
			public uint ServerHeartbeatSeconds => Value<uint>(config, Keys.ServerHeartbeatSeconds);
			public bool ServerInboundRateLimits => Value<bool>(config, Keys.ServerInboundRateLimits);
			public IPAddress ServerListenAddress => IPAddress.Parse(config[Keys.ServerListenAddress]!);
			public ushort ServerPlayerAgentPort => Value<ushort>(config, Keys.ServerPlayerAgentPort);

			public BigInteger? ServerPrivateKey => config[Keys.ServerPrivateKey] is {} pk
				? pk.Length == ClientLoginEncryption.PrivateHexLength
					? HexExtensions.ToBigInteger(pk)
					: throw new InvalidOperationException($"{Keys.ServerPrivateKey} must be {ClientLoginEncryption.PrivateHexLength} characters long")
				: null;

			public string ServerPublicAddress => config[Keys.ServerPublicAddress] ?? throw new InvalidOperationException($"{Keys.ServerPublicAddress} is required");

			// 256, not the private key's 64: a DH public key is a value mod the 1024-bit prime, and 256 hex chars is
			// the fixed ASCII field the exe stores one in - the width the launcher patches and the width somebody
			// else's server would hand you.
			public BigInteger? ServerPublicKey => config[Keys.ServerPublicKey] is {} pk
				? pk.Length == ClientLoginEncryption.PublicHexLength
					? HexExtensions.ToBigInteger(pk)
					: throw new InvalidOperationException($"{Keys.ServerPublicKey} must be {ClientLoginEncryption.PublicHexLength} characters long")
				: null;

			// Where a client dials to log in - the advertised address (never Server:ListenAddress, which is an
			// interface: 0.0.0.0 is by design unreachable as a destination) and the UniverseAgent port, which is the
			// pair the client's LocalConfig.xml <UniverseAddr> holds. Derived rather than a setting of its own, like
			// McpUrl: a second copy of either half is a copy that can disagree with the port the server binds.
			public string ServerUniverseAddress => $"{config.ServerPublicAddress}:{config.ServerUniverseAgentPort}";
			public ushort ServerUniverseAgentPort => Value<ushort>(config, Keys.ServerUniverseAgentPort);
			public bool ServerValidateMovement => Value<bool>(config, Keys.ServerValidateMovement);
			public bool WorldBossesEnabled => Value<bool>(config, Keys.WorldBossesEnabled);
			public uint WorldBossesStartHourUtc => Value<uint>(config, Keys.WorldBossesStartHourUtc);
			public uint WorldBossesWindowDays => Value<uint>(config, Keys.WorldBossesWindowDays);

			public string ServerWelcomeString => config[Keys.ServerWelcomeString] ?? "";

			public string? SmtpFrom => config[Keys.SmtpFrom];
			public string? SmtpHost => config[Keys.SmtpHost];
			public string? SmtpPassword => config[Keys.SmtpPassword];
			public ushort SmtpPort => Value<ushort>(config, Keys.SmtpPort);
			public bool SmtpStartTls => Value<bool>(config, Keys.SmtpStartTls);
			public string? SmtpUserName => config[Keys.SmtpUserName];

			public bool WebForwardedHeaders => Value<bool>(config, Keys.WebForwardedHeaders);
			public string? WebKeysDir => config[Keys.WebKeysDir];
			public string? WebPublicUrl => config[Keys.WebPublicUrl];
		}

		public static string DefaultJson()
		{
			var text = new StringBuilder()
				.AppendLine("// Project Faolan configuration - every setting, at its default.")
				.AppendLine("//")
				.AppendLine("// GENERATED by FaolanSettings.WriteDefaultJson(); the catalog it comes from (Faolan.Core/Cli/FaolanSettings.cs) is")
				.AppendLine("// also the bottom layer of the configuration stack, so a key deleted from this file still has its default. The")
				.AppendLine("// layering is: defaults < faolan.json < faolan.user.json < command line < environment.")
				.AppendLine("//")
				.AppendLine("// Machine-specific values do NOT belong here - this file is committed and must stay machine-agnostic. Put them")
				.AppendLine("// in faolan.user.json for example.")
				.AppendLine("{");

			var blocks = new List<Block>();
			for (var i = 0; i < All.Length; i++)
			{
				var section = Section(All[i]);
				if (section == null)
				{
					blocks.Add(Entry(All[i], 1));
					continue;
				}

				var run = new List<Option>();
				while (i < All.Length && Section(All[i]) == section)
					run.Add(All[i++]);
				i--;

				blocks.Add(Object(section, run));
			}

			// The declared realms are the one part of this file that is not a catalog setting (a list of records fits
			// neither the flat key/accessor shape nor the command line), so the block is rendered by its own owner and
			// spliced in here - at the position "Realms" sorts to among the section names, keeping the whole file in
			// one ordinal order.
			blocks.Insert(blocks.Count(b => string.CompareOrdinal(b.Section, FaolanRealms.Section) < 0), new Block(FaolanRealms.DefaultJsonLines(), FaolanRealms.Section));

			Join(blocks);
			for (var i = 0; i < blocks.Count; i++)
			{
				if (i > 0 && (blocks[i].Section != null || blocks[i - 1].Section != null))
					text.AppendLine();

				foreach (var line in blocks[i].Lines)
					text.AppendLine(line);
			}

			return text.AppendLine("}").ToString();
		}

		public static string? DefaultText(Option setting)
		{
			return setting.HasDefaultValue
				? Text(setting.GetDefaultValue())
				: null;
		}

		public static Option Get(string key)
		{
			return ByKey.TryGetValue(key, out var setting)
				? setting
				: throw new ArgumentException($"'{key}' is not a Faolan setting. Add it to FaolanSettings.All - that is the only list.", nameof(key));
		}

		public static string Key(this Option setting)
		{
			return setting.Name.TrimStart('-');
		}

		public static class Keys
		{
			public const string AccountFreeCharSlots = "Account:FreeCharSlots";
			public const string AccountPremium = "Account:Premium";
			public const string AccountPremiumCharSlots = "Account:PremiumCharSlots";
			public const string CdnListenAddress = "Cdn:ListenAddress";
			public const string CdnListenPort = "Cdn:ListenPort";
			public const string CdnPublicAddress = "Cdn:PublicAddress";
			public const string CdnStore = "Cdn:Store";
			public const string ContentClientVersion = "Content:ClientVersion";
			public const string ContentKillStreaks = "Content:KillStreaks";
			public const string ContentRdbDir = "Content:RdbDir";
			public const string ContentTerrainDir = "Content:TerrainDir";
			public const string DatabaseConnectionString = "Database:ConnectionString";
			public const string DatabaseProvider = "Database:Provider";
			public const string LogFile = "Log:File";
			public const string LogPacketBytes = "Log:PacketBytes";
			public const string McpEnabled = "Mcp:Enabled";
			public const string McpPort = "Mcp:Port";
			public const string ServerCompressGameStream = "Server:CompressGameStream";
			public const string ServerHeartbeatSeconds = "Server:HeartbeatSeconds";
			public const string ServerInboundRateLimits = "Server:InboundRateLimits";
			public const string ServerListenAddress = "Server:ListenAddress";
			public const string ServerPlayerAgentPort = "Server:PlayerAgentPort";
			public const string ServerPrivateKey = "Server:PrivateKey";
			public const string ServerPublicAddress = "Server:PublicAddress";
			public const string ServerPublicKey = "Server:PublicKey";
			public const string ServerUniverseAgentPort = "Server:UniverseAgentPort";
			public const string ServerValidateMovement = "Server:ValidateMovement";
			public const string ServerWelcomeString = "Server:WelcomeString";
			public const string SmtpFrom = "Smtp:From";
			public const string SmtpHost = "Smtp:Host";
			public const string SmtpPassword = "Smtp:Password";
			public const string SmtpPort = "Smtp:Port";
			public const string SmtpStartTls = "Smtp:StartTls";
			public const string SmtpUserName = "Smtp:UserName";
			public const string WebForwardedHeaders = "Web:ForwardedHeaders";
			public const string WebKeysDir = "Web:KeysDir";
			public const string WebPublicUrl = "Web:PublicUrl";
			public const string WorldBossesEnabled = "WorldBosses:Enabled";
			public const string WorldBossesStartHourUtc = "WorldBosses:StartHourUtc";
			public const string WorldBossesWindowDays = "WorldBosses:WindowDays";
		}

		public static Option[] Options(params string[] keys)
		{
			return [.. keys.Select(Get)];
		}

		public static void WriteDefaultJson(string path)
		{
			File.WriteAllText(path, DefaultJson());
		}

		internal static string? Text(object? value)
		{
			return value switch
			{
				null => null,
				bool b => b
					? "true"
					: "false",
				string s       => s,
				Enum e         => e.ToString(),
				IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
				_              => value.ToString()
			};
		}

		private static T Choice<T>(IConfiguration config, string key) where T : struct, Enum
		{
			if (config[key] is not { } text)
				throw new InvalidOperationException($"'{key}' has no value. Every setting has one - it comes from FaolanSettings.All, the bottom layer of the configuration stack.");

			return Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value)
				? value
				: throw new InvalidOperationException(
					$"'{key}' is set to '{text}', which is not one of {Enum.GetValues<T>().JoinAsString(", ")}. Fix it in faolan.json, faolan.user.json, the command line or the environment.");
		}

		// An optional setting is written as JSON `null`, not as a commented-out line and not as "": the file then names
		// every key the catalog holds, which is the point of generating it, and null is what an unset setting resolves
		// to anyway (the configuration provider reads a JSON null back as no value, so the accessor sees exactly the
		// state it would if the line were absent). An empty string would not be that state - it is a value, and a key
		// that parses its text has to reject it.
		private static Block Entry(Option setting, int depth)
		{
			var indent = new string('\t', depth);
			var name = depth == 1
				? setting.Key()
				: Name(setting);

			return new Block([
				$"{indent}// {setting.Description}",
				$"{indent}\"{name}\": {Literal(setting)}"
			]);
		}

		private static void Join(List<Block> blocks)
		{
			for (var i = 0; i < blocks.Count - 1; i++)
				blocks[i].Lines[^1] += ",";
		}

		private static string Literal(Option setting)
		{
			return setting.HasDefaultValue
				? Literal(setting.GetDefaultValue())
				: "null";
		}

		private static string Literal(object? value)
		{
			return value switch
			{
				null => "null",
				bool b => b
					? "true"
					: "false",
				string s       => JsonSerializer.Serialize(s),
				Enum e         => JsonSerializer.Serialize(e.ToString()),
				IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
				_              => JsonSerializer.Serialize(value.ToString())
			};
		}

		private static string Name(Option setting)
		{
			var key = setting.Key();
			return key[(key.IndexOf(':') + 1)..];
		}

		private static Block Object(string section, List<Option> settings)
		{
			var entries = settings.Select(s => Entry(s, 2)).ToList();
			Join(entries);

			var lines = new List<string>
			{
				$"\t\"{section}\": {{"
			};
			lines.AddRange(entries.SelectMany(e => e.Lines));
			lines.Add("\t}");

			return new Block(lines, section);
		}


		private static Option<T> Optional<T>(string key, string description)
		{
			return new Option<T>($"--{key}")
			{
				Description = description
			};
		}

		private static string? Section(Option setting)
		{
			var key = setting.Key();
			var colon = key.IndexOf(':');

			return colon < 0
				? null
				: key[..colon];
		}

		private static Option<T> Setting<T>(string key, string description, T @default)
		{
			return new Option<T>($"--{key}")
			{
				Description = description,
				DefaultValueFactory = _ => @default
			};
		}

		private static T Value<T>(IConfiguration config, string key) where T : IParsable<T>
		{
			if (config[key] is not { } text)
				throw new InvalidOperationException($"'{key}' has no value. Every setting has one - it comes from FaolanSettings.All, the bottom layer of the configuration stack.");

			return T.TryParse(text, CultureInfo.InvariantCulture, out var value)
				? value
				: throw new InvalidOperationException($"'{key}' is set to '{text}', which is not a {typeof(T).Name}. Fix it in faolan.json, faolan.user.json, the command line or the environment.");
		}

		// Section carries the section name, not a bare flag: the generated file is ordinal by key, and the Realms
		// block (which is not a catalog setting - see FaolanRealms) has to be inserted at the position its name sorts
		// to rather than appended, or the file stops being scannable in one order.
		private sealed record Block(List<string> Lines, string? Section = null);
	}
}
