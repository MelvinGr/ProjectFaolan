using System;
using System.Net;
using Microsoft.AspNetCore.Http;

namespace Faolan.Web.Auth
{
	/// <summary>
	///     Whether a request came from a browser on this machine, not through a tunnel or proxy.
	/// </summary>
	/// <remarks>
	///     A loopback address alone is not enough: a tunnel or reverse proxy on this machine connects from loopback too,
	///     and with <c>Web:ForwardedHeaders</c> off the site sees every visitor as 127.0.0.1. So the request must also be
	///     addressed to a loopback name, and carry none of the headers a proxy adds (Cloudflare always sends
	///     <c>Cf-Connecting-IP</c>; <c>X-Original-For</c> is where <c>UseForwardedHeaders</c> moves the forwarded address).
	/// </remarks>
	public static class LocalRequest
	{
		public static bool IsLocal(HttpContext? ctx)
		{
			if (ctx?.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote))
				return false;

			var headers = ctx.Request.Headers;
			if (headers.ContainsKey("Cf-Connecting-IP") || headers.ContainsKey("X-Forwarded-For") || headers.ContainsKey("X-Original-For") || headers.ContainsKey("Forwarded"))
				return false;

			var host = ctx.Request.Host.Host;
			return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
		}
	}
}
