using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Faolan.Core.Crypt;
using Faolan.Core.Database.Tables;
using Faolan.Core.Extensions;

namespace Faolan.Core.Network.Codecs.Text
{
	// Byte-exact parse/build of a `remoteformat` dialogue screen, so a Knubot screen can be generated from structured
	// fields instead of replaying captured XML. A screen is:
	//   <remoteformat (id="I" | token="T") category="C" key="K" knubot="N" {antitag="A"} >( <parameter> )*</remoteformat>
	// each parameter:
	//   <parameter value="7;{xml-escaped inner element}" {name="P"} />
	// The root names its LDB string either by numeric id or by name token, the same two spellings an inner
	// `<localized>` has. Every captured AppendText / AnswerList screen and all but one close screen use `id=`; the
	// close Hortensia sends after the line that starts her server-side scry script (`token="KnubotConversationOver"`,
	// her localized name, 51000:10993, in its one parameter) uses `token=`, and its parameter is the only one in the corpus without a `name=`
	// (Captchabarb_rogue-barbarian_login_level18-20.tshark.json: 2 of the 1,137 close screens the corpus captures; over all 22,188
	// captured Knubot screens `name=` is otherwise always present and never empty).
	// The inner element (a <localized .../> or <stringentry .../>) is carried as its once-escaped raw string; the
	// builder re-escapes it for the parameter value, so the model stays agnostic of the inner element shape. The
	// `key` is the per-string LDB decryption key, carried verbatim as-escaped.
	//
	// A string codec. The session-slot substitution that runs over a parsed screen before it is sent is
	// RemoteFormatSession next door: that is live-value policy, not encoding.
	public static class RemoteFormatScreenCodec
	{
		private static readonly Regex ParamRx = new Regex("<parameter value=\"7;(?<inner>[^\"]*)\"(?: name=\"(?<name>[^\"]*)\")? />", RegexOptions.Compiled);

		// The whole string, anchored: root attrs, then the `knubot="X" {antitag} >` slot - antitag sits between two
		// spaces (empty when absent, giving the double space `knubot="0"  >`), so the optional group must not eat the
		// trailing space - then the parameters and the close tag, so anything else in the string fails the parse
		// instead of being skipped.
		private static readonly Regex ScreenRx = new Regex(
			"^<remoteformat (?:id=\"(?<id>[^\"]*)\"|token=\"(?<token>[^\"]*)\") category=\"(?<cat>[^\"]*)\" key=\"(?<key>[^\"]*)\" knubot=\"(?<knubot>[^\"]*)\" " +
			"(?:antitag=\"(?<antitag>[^\"]*)\")? >(?<params>(?:<parameter value=\"7;[^\"]*\"(?: name=\"[^\"]*\")? />)*)</remoteformat>$",
			RegexOptions.Compiled);

		public static string Build(RemoteFormatScreen value)
		{
			ArgumentNullException.ThrowIfNull(value);
			var sb = new StringBuilder();
			var root = value.Token == null
				? $"id=\"{value.Id}\""
				: $"token=\"{value.Token}\"";
			var antitag = string.IsNullOrEmpty(value.Antitag)
				? ""
				: $"antitag=\"{value.Antitag}\"";
			sb.Append($"<remoteformat {root} category=\"{value.Category}\" key=\"{value.Key}\" knubot=\"{value.Knubot}\" {antitag} >");
			foreach (var p in value.Parameters)
			{
				var name = p.Name == null
					? ""
					: $" name=\"{p.Name}\"";
				sb.Append($"<parameter value=\"7;{RemoteFormatSession.Escape(p.InnerRaw)}\"{name} />");
			}

			sb.Append("</remoteformat>");

			return sb.ToString();
		}

		public static RemoteFormatScreen Parse(string text)
		{
			var screen = ScreenRx.Match(text ?? "");
			if (!screen.Success)
				throw new CodecParseException($"RemoteFormatScreenCodec: not a remoteformat screen: {text}");

			var pars = new List<RemoteFormatParameter>();
			foreach (Match m in ParamRx.Matches(screen.Groups["params"].Value))
				pars.Add(new RemoteFormatParameter(m.Groups["name"].Success
					? m.Groups["name"].Value
					: null, RemoteFormatSession.Unescape(m.Groups["inner"].Value)));

			var token = screen.Groups["token"].Success
				? screen.Groups["token"].Value
				: null;

			return new RemoteFormatScreen(screen.Groups["id"].Value, screen.Groups["cat"].Value, screen.Groups["key"].Value, screen.Groups["knubot"].Value,
				screen.Groups["antitag"].Success
					? screen.Groups["antitag"].Value
					: null, pars, token);
		}
	}

	/// <summary>One <c>&lt;parameter&gt;</c> of a screen.</summary>
	/// <param name="Name">The <c>name=</c> attribute; null when the parameter carries none.</param>
	/// <param name="InnerRaw">The once-escaped inner element.</param>
	public sealed record RemoteFormatParameter(string? Name, string InnerRaw);

	// The screen forms our own senders build, as value factories - row-to-value mapping, not encoding.
	public static class RemoteFormatScreens
	{
		/// <summary>The cutscene stock-phrase payload.</summary>
		/// <remarks>
		///     Every captured phrase is a parameter-less root, so a <see cref="StockPhrase" /> row's four attribute
		///     columns rebuild the exact text the 0x205D reply carries. The result is a string because it is composed
		///     into ReceivedStockPhraseTextCodec, which owns the Latin1 encoding through its own `WriteString`.
		/// </remarks>
		public static RemoteFormatScreen ForStockPhrase(StockPhrase row)
		{
			ArgumentNullException.ThrowIfNull(row);

			return new RemoteFormatScreen($"{row.RemoteFormatId}", $"{row.Category}", LdbKey.ToWire(row.FormatKey), $"{row.Knubot}", null, []);
		}
	}

	/// <summary>A parsed screen.</summary>
	/// <param name="Id">The root's numeric <c>id=</c>; empty when the root names a <paramref name="Token" /> instead.</param>
	/// <param name="Token">The root's <c>token=</c>; null for the <c>id=</c> form.</param>
	public sealed record RemoteFormatScreen(
		string Id,
		string Category,
		string Key,
		string Knubot,
		string? Antitag,
		IReadOnlyList<RemoteFormatParameter> Parameters,
		string? Token = null);
}
