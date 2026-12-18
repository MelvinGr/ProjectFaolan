using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;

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
	/// </remarks>
	internal sealed record PlaySettings(string Server, bool DirectX10)
	{
		public const string FileName = "PlayFaolan.json";

		public static PlaySettings Load(string directory)
		{
			var server = typeof(PlaySettings).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
				.FirstOrDefault(a => a.Key == "PlayFaolanServer")?.Value ?? "127.0.0.1:7010";
			var dx10 = false;

			var path = Path.Combine(directory, FileName);
			if (!File.Exists(path))
				return new PlaySettings(server, dx10);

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
				}
			}
			catch (Exception e) when (e is JsonException or InvalidOperationException)
			{
				throw new PlayException($"{FileName} could not be read: {e.Message}");
			}

			return new PlaySettings(server, dx10);
		}
	}
}
