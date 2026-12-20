using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Faolan.Core.Crypt;

namespace Faolan.Play
{
	/// <summary>
	///     What a launch connects to and which client it starts.
	/// </summary>
	/// <remarks>
	///     The server is built into the exe (the <c>PlayFaolanServer</c> MSBuild property), so a player needs nothing
	///     but the exe. A <c>PlayFaolan.json</c> beside it overrides that, for a server operator who hands out one build
	///     to several servers or a player who wants a different one:
	///     <code>{ "Server": "play.example.org:7010", "DirectX10": true }</code>
	///     <para>
	///         <see cref="LoginKey" /> is the server's DH public key (the <c>PlayFaolanLoginKey</c> property, or
	///         <c>"LoginKey"</c> in the file). Set, the mirror's client carries it, so the server can check passwords;
	///         empty, the client keeps retail's key and the server accepts any password.
	///     </para>
	///     <para>
	///         <see cref="Cdn" /> is the server's CDN mirror, its <c>Cdn:PublicAddress</c> (the <c>PlayFaolanCdn</c>
	///         property, or <c>"Cdn"</c> in the file). Set, the client fetches its streamed content there; empty, from
	///         retail's CDN. It must be <c>http://</c>: the client's HTTP library has no TLS.
	///     </para>
	/// </remarks>
	internal sealed record PlaySettings(string Server, bool DirectX10, string? LoginKey, string? Cdn = null)
	{
		public const string FileName = "PlayFaolan.json";

		public static PlaySettings Load(string directory)
		{
			var server = BuiltIn("PlayFaolanServer") ?? "127.0.0.1:7010";
			var loginKey = BuiltIn("PlayFaolanLoginKey");
			var cdn = BuiltIn("PlayFaolanCdn");
			var dx10 = false;

			var path = Path.Combine(directory, FileName);
			if (!File.Exists(path))
				return new PlaySettings(server, dx10, ValidKey(loginKey, "built-in login key"), ValidCdn(cdn, "built-in CDN address"));

			try
			{
				using var json = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
				{
					AllowTrailingCommas = true,
					CommentHandling = JsonCommentHandling.Skip
				});

				foreach (var property in json.RootElement.EnumerateObject())
				{
					if (property.NameEquals("Server") && property.Value.GetString() is { Length: > 0 } s)
						server = s.Trim();
					else if (property.NameEquals("DirectX10"))
						dx10 = property.Value.GetBoolean();
					else if (property.NameEquals("LoginKey"))
						loginKey = property.Value.GetString();
					else if (property.NameEquals("Cdn"))
						cdn = property.Value.GetString();
				}
			}
			catch (Exception e) when (e is JsonException or InvalidOperationException)
			{
				throw new PlayException($"{FileName} could not be read: {e.Message}");
			}

			return new PlaySettings(server, dx10, ValidKey(loginKey, $"LoginKey in {FileName}"), ValidCdn(cdn, $"Cdn in {FileName}"));
		}

		private static string? BuiltIn(string key)
		{
			return typeof(PlaySettings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
				.FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } value
				? value.Trim()
				: null;
		}

		/// <summary>The mirror's base address without a trailing slash, null when there is none.</summary>
		private static string? ValidCdn(string? cdn, string source)
		{
			if (string.IsNullOrWhiteSpace(cdn))
				return null;

			cdn = cdn.Trim().TrimEnd('/');
			if (!Uri.TryCreate(cdn, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp)
				throw new PlayException($"The {source} must be an http:// address, such as http://play.example.org:7081.");

			return cdn;
		}

		/// <summary>The key itself, null when there is none; a malformed one is refused rather than patched in.</summary>
		private static string? ValidKey(string? key, string source)
		{
			if (string.IsNullOrWhiteSpace(key))
				return null;

			key = key.Trim();
			if (key.Length != ClientLoginEncryption.PublicHexLength || !key.All(Uri.IsHexDigit))
				throw new PlayException($"The {source} is not a login key: it must be {ClientLoginEncryption.PublicHexLength} hexadecimal characters.");

			return key;
		}
	}
}
